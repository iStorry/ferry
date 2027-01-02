using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;
using Ferry.Core;

namespace Ferry.Plugins.Server;

/// <summary>A file or folder on the server, as SFTP lists it.</summary>
/// <param name="Path">its whole path on the server</param>
/// <param name="IsFolder">it is a folder, or a link to one</param>
/// <param name="IsFile">it is a file with bytes to read, or a link to one; neither for a device, a socket or a broken link</param>
/// <param name="Size">in bytes; 0 when the server doesn't say</param>
public sealed record SftpEntry(string Name, string Path, bool IsFolder, bool IsFile, long Size, DateTimeOffset? Modified);

/// <summary>
/// Enough of SFTP (version 3, what OpenSSH speaks) to look around a server and read its files, over two streams: the stdin
/// and stdout of an ssh running the "sftp" subsystem. It only ever reads: there is no request here that changes anything.
/// Requests are answered by their number, so a folder can be listed while a file is read.
/// </summary>
internal sealed class SftpClient : IAsyncDisposable
{
    private const uint Version = 3;
    private const int MaxPacket = 1 << 20; // OpenSSH's own are 256 KB at most
    private const int LinksAtOnce = 32;
    private const int MostListsAhead = 8;

    private enum Packet : byte
    {
        Init = 1,
        Version = 2,
        Open = 3,
        Close = 4,
        Read = 5,
        OpenDir = 11,
        ReadDir = 12,
        RealPath = 16,
        Stat = 17,
        Status = 101,
        Handle = 102,
        Data = 103,
        Name = 104,
        Attrs = 105,
    }

    private const uint StatusEof = 1;
    private const uint StatusNoSuchFile = 2;
    private const uint StatusPermissionDenied = 3;

    private readonly Stream _from;
    private readonly Stream _to;
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly ConcurrentDictionary<uint, TaskCompletionSource<Answer>> _waiting = new();
    private readonly CancellationTokenSource _closing = new();
    private Task _reading = Task.CompletedTask;
    private volatile Exception? _ended;
    private uint _lastId;

    private SftpClient(Stream from, Stream to) => (_from, _to) = (from, to);

    /// <summary>The connection is over: nothing more can be asked through it.</summary>
    public bool IsClosed => _ended is not null;

    /// <summary>Say hello over the two streams; the server must answer with its version.</summary>
    /// <exception cref="IOException">the stream ended first</exception>
    /// <exception cref="InvalidDataException">what answered isn't an SFTP server</exception>
    public static async Task<SftpClient> ConnectAsync(Stream fromServer, Stream toServer, CancellationToken cancel)
    {
        var client = new SftpClient(fromServer, toServer);
        await client.SendAsync(new Writer(Packet.Init).Number(Version), cancel);
        var hello = await client.ReadPacketAsync(cancel);
        if (hello.Length < 5 || hello[0] != (byte)Packet.Version)
            throw new InvalidDataException("The server's answer isn't SFTP.");
        client._reading = client.ReadAnswersAsync();
        return client;
    }

    /// <summary>A path as the server has it, whole and without "..": "." is the folder a login starts in.</summary>
    /// <exception cref="StageException">there is no such path, or the connection is lost</exception>
    public async Task<string> RealPathAsync(string path, CancellationToken cancel)
    {
        var answer = Expect(await AskAsync(Packet.RealPath, w => w.Text(path), cancel), Packet.Name, path);
        return answer.Number() > 0 ? answer.Text() : throw Odd();
    }

    /// <summary>What is in a folder, without "." and "..", links as what they lead to, in no order.</summary>
    /// <exception cref="StageException">it isn't there, isn't a folder or may not be read, or the connection is lost</exception>
    public async Task<IReadOnlyList<SftpEntry>> ListAsync(string folder, CancellationToken cancel)
    {
        var handle = Expect(await AskAsync(Packet.OpenDir, w => w.Text(folder), cancel), Packet.Handle, folder).Bytes();
        var found = new List<SftpEntry>();
        var links = new List<int>();
        try
        {
            // a server gives a hundred or so at a time: a big folder's next ones are asked for before the last have come
            var ended = false;
            for (var ahead = 1; !ended; ahead = Math.Min(MostListsAhead, ahead * 2))
            {
                foreach (var answer in await Task.WhenAll(Enumerable.Range(0, ahead).Select(_ => AskAsync(Packet.ReadDir, w => w.Bytes(handle), cancel))))
                {
                    ended |= answer.IsEof;
                    if (!answer.IsEof)
                        Read(Expect(answer, Packet.Name, folder));
                }
            }
            void Read(Answer answer)
            {
                for (var left = answer.Number(); left > 0; left--)
                {
                    var name = answer.Text();
                    var line = answer.Text(); // as "ls -l" writes it
                    var about = Attributes.Read(answer, line);
                    if (name is "." or "..")
                        continue;
                    if (about.IsLink)
                        links.Add(found.Count);
                    found.Add(about.Entry(name, Join(folder, name)));
                }
            }
        }
        finally
        {
            Forget(handle);
        }
        // a folder's listing says only that a link is one: what it leads to is asked for, many at once
        foreach (var some in links.Chunk(LinksAtOnce))
        {
            await Task.WhenAll(some.Select(async at =>
            {
                if (await TryStatAsync(found[at].Path, cancel) is { } target)
                    found[at] = target with { Name = found[at].Name };
            }));
        }
        return found;
    }

    /// <summary>A file or folder by its path; what it leads to, for a link.</summary>
    /// <exception cref="StageException">it isn't there or may not be seen, or the connection is lost</exception>
    public async Task<SftpEntry> StatAsync(string path, CancellationToken cancel) =>
        Attributes.Read(Expect(await AskAsync(Packet.Stat, w => w.Text(path), cancel), Packet.Attrs, path), "").Entry(NameOf(path), path);

    /// <summary><paramref name="length"/> bytes of a file from <paramref name="offset"/>, fewer when it ends first; the next are asked for before they are read.</summary>
    /// <exception cref="StageException">it isn't there or may not be read, or the connection is lost</exception>
    public async Task<Stream> OpenReadAsync(string path, long offset, long length, CancellationToken cancel)
    {
        const uint ForReading = 1;
        var handle = Expect(await AskAsync(Packet.Open, w => w.Text(path).Number(ForReading).Number(0), cancel), Packet.Handle, path).Bytes();
        return new SftpReadStream(this, path, handle, offset, offset + length);
    }

    /// <summary>"/a" and "b" are "/a/b".</summary>
    public static string Join(string folder, string name) => folder.EndsWith('/') ? folder + name : $"{folder}/{name}";

    private static string NameOf(string path) => path.TrimEnd('/') is { Length: > 0 } bare ? bare[(bare.LastIndexOf('/') + 1)..] : "/";

    public async ValueTask DisposeAsync()
    {
        End(new ObjectDisposedException(nameof(SftpClient)));
        await _closing.CancelAsync();
        // its read ends with the stream it waits on, which whoever gave it closes next
        _ = _reading.ContinueWith(_ => _closing.Dispose(), TaskScheduler.Default);
    }

    /// <summary>Up to <paramref name="length"/> bytes at <paramref name="offset"/> of an open file; none at its end.</summary>
    private async Task<ReadOnlyMemory<byte>> ReadAsync(string path, byte[] handle, long offset, int length, CancellationToken cancel)
    {
        var answer = await AskAsync(Packet.Read, w => w.Bytes(handle).Long(offset).Number((uint)length), cancel);
        return answer.IsEof ? default : Expect(answer, Packet.Data, path).Data();
    }

    private async Task<SftpEntry?> TryStatAsync(string path, CancellationToken cancel)
    {
        try
        {
            return await StatAsync(path, cancel);
        }
        catch (StageException) when (!IsClosed)
        {
            return null; // a link to nothing, or to what this user may not see
        }
    }

    /// <summary>Let go of an open file or folder; its answer says nothing anyone needs.</summary>
    private void Forget(byte[] handle)
    {
        if (!IsClosed)
            _ = AskAsync(Packet.Close, w => w.Bytes(handle), CancellationToken.None).ContinueWith(closed => _ = closed.Exception, TaskScheduler.Default);
    }

    private async Task<Answer> AskAsync(Packet what, Action<Writer> fill, CancellationToken cancel)
    {
        var id = Interlocked.Increment(ref _lastId);
        var request = new Writer(what).Number(id);
        fill(request);
        var answered = new TaskCompletionSource<Answer>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[id] = answered;
        try
        {
            if (_ended is { } ended) // after it is in the list: End answers what is in it, and this is for what came later
                throw Lost(ended);
            try
            {
                await SendAsync(request, cancel);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                End(e);
                throw Lost(e);
            }
            return await answered.Task.WaitAsync(cancel);
        }
        finally
        {
            _waiting.TryRemove(id, out _);
        }
    }

    private async Task SendAsync(Writer request, CancellationToken cancel)
    {
        var bytes = request.ToPacket();
        await _writing.WaitAsync(cancel);
        try
        {
            // never stopped half way: what follows half a request would be read as the rest of it
            await _to.WriteAsync(bytes, CancellationToken.None);
            await _to.FlushAsync(CancellationToken.None);
        }
        finally
        {
            _writing.Release();
        }
    }

    private async Task ReadAnswersAsync()
    {
        try
        {
            while (true)
            {
                var answer = new Answer(await ReadPacketAsync(_closing.Token));
                if (_waiting.TryRemove(answer.Id, out var asked))
                    asked.TrySetResult(answer);
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ObjectDisposedException or OperationCanceledException)
        {
            End(e);
        }
    }

    /// <summary>One packet, without its length.</summary>
    private async Task<byte[]> ReadPacketAsync(CancellationToken cancel)
    {
        var head = new byte[4];
        await _from.ReadExactlyAsync(head, cancel);
        var length = BinaryPrimitives.ReadUInt32BigEndian(head);
        if (length is 0 or > MaxPacket)
            throw new InvalidDataException("The server's answer isn't SFTP.");
        var packet = new byte[length];
        await _from.ReadExactlyAsync(packet, cancel);
        return packet;
    }

    /// <summary>No more answers will come: everyone who waits for one is told.</summary>
    private void End(Exception why)
    {
        _ended ??= why;
        foreach (var id in _waiting.Keys)
        {
            if (_waiting.TryRemove(id, out var asked))
                asked.TrySetException(Lost(why));
        }
    }

    private static StageException Lost(Exception why) => new(Stage.Server, "The connection to the server's files was lost.", isRetryable: true, inner: why);

    private static StageException Odd() => new(Stage.Server, "The server's SFTP gave an answer Ferry doesn't understand.");

    /// <summary>The answer when it is the one hoped for; the server's refusal, in words, when it isn't.</summary>
    private static Answer Expect(Answer answer, Packet kind, string path)
    {
        if (answer.Kind == kind)
            return answer;
        if (answer.Kind != Packet.Status)
            throw Odd();
        throw new StageException(Stage.Server, answer.Number() switch
        {
            StatusNoSuchFile => $"There is no {path} on the server.",
            StatusPermissionDenied => $"The server doesn't let your user read {path}.",
            _ => $"The server couldn't read {path}{(answer.TryText() is { Length: > 0 } said ? $": {said}" : ".")}",
        });
    }

    /// <summary>An answer, read from its start on.</summary>
    private sealed class Answer(byte[] packet)
    {
        private int _at = 5;

        public Packet Kind => (Packet)packet[0];

        public uint Id { get; } = packet.Length >= 5 ? BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(1)) : throw new InvalidDataException("The server's answer isn't SFTP.");

        public bool IsEof => Kind == Packet.Status && packet.Length >= 9 && BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(5)) == StatusEof;

        public uint Number() => BinaryPrimitives.ReadUInt32BigEndian(Take(4).Span);

        public long Long() => BinaryPrimitives.ReadInt64BigEndian(Take(8).Span);

        public ReadOnlyMemory<byte> Data() => Take(Number());

        public byte[] Bytes() => Data().ToArray();

        public string Text() => Encoding.UTF8.GetString(Data().Span);

        /// <summary>The words of a status, which an old server leaves out.</summary>
        public string TryText() => _at < packet.Length ? new string([.. Text().Where(c => !char.IsControl(c))]) : "";

        private ReadOnlyMemory<byte> Take(uint count)
        {
            if (count > packet.Length - _at)
                throw Odd();
            var taken = packet.AsMemory(_at, (int)count);
            _at += (int)count;
            return taken;
        }
    }

    /// <summary>A request as it is put together: its length goes in front at the end.</summary>
    private sealed class Writer
    {
        private readonly List<byte> _packet = [0, 0, 0, 0];

        public Writer(Packet kind) => _packet.Add((byte)kind);

        public Writer Number(uint value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            _packet.AddRange(bytes);
            return this;
        }

        public Writer Long(long value)
        {
            Span<byte> bytes = stackalloc byte[8];
            BinaryPrimitives.WriteInt64BigEndian(bytes, value);
            _packet.AddRange(bytes);
            return this;
        }

        public Writer Bytes(byte[] value)
        {
            Number((uint)value.Length);
            _packet.AddRange(value);
            return this;
        }

        public Writer Text(string value) => Bytes(Encoding.UTF8.GetBytes(value));

        public byte[] ToPacket()
        {
            var packet = _packet.ToArray();
            BinaryPrimitives.WriteUInt32BigEndian(packet, (uint)packet.Length - 4);
            return packet;
        }
    }

    /// <summary>What the server says a file is.</summary>
    private readonly record struct Attributes(long Size, uint Mode, DateTimeOffset? Modified)
    {
        private const uint TypeMask = 0xF000;
        private const uint Folder = 0x4000;
        private const uint Regular = 0x8000;
        private const uint Link = 0xA000;

        public bool IsLink => (Mode & TypeMask) == Link;

        public SftpEntry Entry(string name, string path) =>
            new(name, path, (Mode & TypeMask) == Folder, (Mode & TypeMask) == Regular, Size, Modified);

        /// <param name="line">the file as "ls -l" writes it: what it is, from a server that leaves that out of the rest</param>
        public static Attributes Read(Answer answer, string line)
        {
            const uint HasSize = 1, HasOwner = 2, HasMode = 4, HasTimes = 8, HasMore = 0x80000000;
            var has = answer.Number();
            var size = (has & HasSize) != 0 ? Math.Max(0, answer.Long()) : 0;
            if ((has & HasOwner) != 0)
                answer.Long();
            var mode = (has & HasMode) != 0 ? answer.Number() : line is [var first, ..] ? first switch { 'd' => Folder, 'l' => Link, '-' => Regular, _ => 0 } : 0;
            DateTimeOffset? modified = null;
            if ((has & HasTimes) != 0)
            {
                answer.Number();
                modified = DateTimeOffset.FromUnixTimeSeconds(answer.Number());
            }
            if ((has & HasMore) != 0)
            {
                for (var left = answer.Number(); left > 0; left--)
                {
                    answer.Data();
                    answer.Data();
                }
            }
            return new Attributes(size, mode, modified);
        }
    }

    /// <summary>
    /// A part of a file. A server far away answers each request a while after it, so the next ones are on their way before
    /// their bytes are wanted: a few at first, as a video skipped through wants only a little from each place, and more the longer it is read.
    /// </summary>
    private sealed class SftpReadStream(SftpClient client, string path, byte[] handle, long position, long end) : Stream
    {
        private const int Piece = 32 << 10; // what every server answers in one go
        private const int FewAtOnce = 4;
        private const int MostAtOnce = 64;

        private readonly Queue<(long From, int Length, Task<ReadOnlyMemory<byte>> Bytes)> _asked = new();
        private readonly CancellationTokenSource _stop = new();
        private ReadOnlyMemory<byte> _rest;
        private long _next = position; // the next byte to ask for
        private int _atOnce = FewAtOnce;
        private bool _closed;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (buffer.Length == 0)
                return 0;
            if (_rest.Length == 0 && !await FillAsync(cancel))
                return 0;
            var count = Math.Min(buffer.Length, _rest.Length);
            _rest[..count].CopyTo(buffer);
            _rest = _rest[count..];
            return count;
        }

        private async Task<bool> FillAsync(CancellationToken cancel)
        {
            while (_asked.Count < _atOnce && _next < end)
            {
                var length = (int)Math.Min(Piece, end - _next);
                _asked.Enqueue((_next, length, client.ReadAsync(path, handle, _next, length, _stop.Token)));
                _next += length;
            }
            _atOnce = Math.Min(MostAtOnce, _atOnce * 2);
            if (!_asked.TryPeek(out var first))
                return false;
            _rest = await first.Bytes.WaitAsync(cancel);
            _asked.Dequeue();
            if (_rest.Length == 0)
            {
                Abandon(); // the file ends here, whatever was said of its size: what follows is past it
                _next = end;
                return false;
            }
            if (_rest.Length < first.Length)
            {
                // the server gave less than asked, which it may: the rest of this piece comes before the next
                var from = first.From + _rest.Length;
                var missing = first.Length - _rest.Length;
                var later = _asked.ToArray();
                _asked.Clear();
                _asked.Enqueue((from, missing, client.ReadAsync(path, handle, from, missing, _stop.Token)));
                foreach (var piece in later)
                    _asked.Enqueue(piece);
            }
            return true;
        }

        /// <summary>Nobody waits for these any more; what becomes of them is no news.</summary>
        private void Abandon()
        {
            foreach (var (_, _, bytes) in _asked)
                _ = bytes.ContinueWith(read => _ = read.Exception, TaskScheduler.Default);
            _asked.Clear();
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_closed)
            {
                _closed = true;
                _stop.Cancel();
                Abandon();
                client.Forget(handle);
                _stop.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
