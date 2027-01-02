using Ferry.Core;
using Ferry.Core.Files;
using Ferry.Core.Settings;

namespace Ferry.Plugins.Server;

/// <summary>
/// The server's files as the user Ferry logs in as sees them, over SFTP: folders to look through, and files to read from
/// any place in them. It connects when first asked something, again after the connection was lost, and lets go of a
/// connection nobody has used for a while. It needs no agent and no server mode, only a server that is set up.
/// </summary>
/// <param name="connect">logs in; called again for each new connection</param>
public sealed class ServerFiles : IAsyncDisposable
{
    private static readonly TimeSpan KeptIdle = TimeSpan.FromMinutes(3);

    private readonly Func<CancellationToken, Task<SftpSession>> _connect;
    private readonly SemaphoreSlim _connecting = new(1, 1);
    private readonly Lock _lock = new();
    private SftpSession? _session; // under _lock
    private int _uses; // under _lock: what reads through it now, of any connection
    private int _idleSince; // under _lock: counts up with every use, so a wait knows whether there was one
    private bool _closed;

    internal ServerFiles(Func<CancellationToken, Task<SftpSession>> connect) => _connect = connect;

    /// <summary>The server set up in the settings as they are when it connects, with its saved login.</summary>
    public static ServerFiles For(Func<FerrySettings> settings, SecretStore secrets) => new(async cancel =>
    {
        await using var connection = await ServerConnection.OpenAsync(settings(), secrets, cancel);
        return await connection.OpenSftpAsync(cancel);
    });

    /// <summary>The folder a login starts in: the user's own.</summary>
    /// <exception cref="StageException">the server can't be reached, or has no SFTP</exception>
    /// <exception cref="HostKeyChangedException">the server's key is not the confirmed one</exception>
    public Task<string> HomeAsync(CancellationToken cancel) => UseAsync(client => client.RealPathAsync(".", cancel), cancel);

    /// <summary>What is in a folder, in no order; links are what they lead to.</summary>
    /// <exception cref="StageException">it isn't there or may not be read, or the server can't be reached</exception>
    /// <exception cref="HostKeyChangedException">the server's key is not the confirmed one</exception>
    public Task<IReadOnlyList<SftpEntry>> ListAsync(string folder, CancellationToken cancel) => UseAsync(client => client.ListAsync(folder, cancel), cancel);

    /// <summary>A file or folder as it is now.</summary>
    /// <inheritdoc cref="ListAsync" path="/exception"/>
    public Task<SftpEntry> StatAsync(string path, CancellationToken cancel) => UseAsync(client => client.StatAsync(path, cancel), cancel);

    /// <summary><paramref name="length"/> bytes of a file from <paramref name="offset"/>.</summary>
    /// <inheritdoc cref="ListAsync" path="/exception"/>
    public async Task<Stream> OpenReadAsync(string path, long offset, long length, CancellationToken cancel)
    {
        Started();
        try
        {
            return new UsingStream(await AskAsync(client => client.OpenReadAsync(path, offset, length, cancel), cancel), Ended);
        }
        catch
        {
            Ended();
            throw;
        }
    }

    /// <summary>Let go of the connection, for a server that is another one now; the next question makes a new one.</summary>
    public async Task DisconnectAsync()
    {
        SftpSession? session;
        lock (_lock)
            (session, _session) = (_session, null);
        if (session is not null)
            await session.DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _closed = true;
        await DisconnectAsync();
    }

    private async Task<T> UseAsync<T>(Func<SftpClient, Task<T>> ask, CancellationToken cancel)
    {
        Started();
        try
        {
            return await AskAsync(ask, cancel);
        }
        finally
        {
            Ended();
        }
    }

    /// <summary>
    /// Ask over the connection there is. One that was kept may have gone since (the PC slept, the network changed), which
    /// shows only now: then a new one is asked once more.
    /// </summary>
    private async Task<T> AskAsync<T>(Func<SftpClient, Task<T>> ask, CancellationToken cancel)
    {
        var (session, kept) = await SessionAsync(cancel);
        try
        {
            return await ask(session.Client);
        }
        catch (StageException) when (kept && session.Client.IsClosed && !_closed)
        {
            (session, _) = await SessionAsync(cancel);
            return await ask(session.Client);
        }
    }

    /// <returns>the connection, and whether it was there before</returns>
    private async Task<(SftpSession Session, bool Kept)> SessionAsync(CancellationToken cancel)
    {
        await _connecting.WaitAsync(cancel);
        try
        {
            SftpSession? old;
            lock (_lock)
            {
                if (_session is { Client.IsClosed: false } open)
                    return (open, true);
                (old, _session) = (_session, null);
            }
            if (old is not null)
                await old.DisposeAsync();
            ObjectDisposedException.ThrowIf(_closed, this);
            var session = await _connect(cancel);
            lock (_lock)
            {
                if (!_closed)
                {
                    _session = session;
                    return (session, false);
                }
            }
            await session.DisposeAsync(); // closed while it logged in
            throw new StageException(Stage.Server, "The connection to the server's files was closed.");
        }
        finally
        {
            _connecting.Release();
        }
    }

    private void Started()
    {
        lock (_lock)
            (_uses, _idleSince) = (_uses + 1, _idleSince + 1);
    }

    private void Ended()
    {
        int since;
        lock (_lock)
        {
            if (--_uses > 0 || _session is null)
                return;
            since = _idleSince;
        }
        _ = LetGoAsync(since);
    }

    /// <summary>Nobody uses it: unless someone does meanwhile, the connection goes.</summary>
    private async Task LetGoAsync(int since)
    {
        await Task.Delay(KeptIdle);
        lock (_lock)
        {
            if (since != _idleSince)
                return;
        }
        await DisconnectAsync();
    }

    /// <summary>A file being read, which keeps the connection in use until it is closed.</summary>
    private sealed class UsingStream(Stream inner, Action ended) : Stream
    {
        private int _closed;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _closed, 1) == 0)
            {
                inner.Dispose();
                ended();
            }
            base.Dispose(disposing);
        }
    }
}
