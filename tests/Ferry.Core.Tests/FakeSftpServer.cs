using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Text;
using Ferry.Plugins.Server;

namespace Ferry.Core.Tests;

/// <summary>
/// A server's SFTP (version 3) in memory: files, folders and links, with what goes wrong on a real one to order: short
/// answers, a connection that drops, a file that changes. Each connection is a pair of pipes in place of ssh.
/// </summary>
internal sealed class FakeSftpServer
{
    private const uint FolderMode = 0x4000 | 0b111_101_101;
    private const uint FileMode = 0x8000 | 0b110_100_100;
    private const uint LinkMode = 0xA000 | 0b111_111_111;

    public static readonly DateTimeOffset Changed = new(2026, 9, 14, 8, 30, 0, TimeSpan.Zero);

    private int _connections;
    private long _sent;

    public ConcurrentDictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

    /// <summary>Links, by where they are, with what they lead to.</summary>
    public Dictionary<string, string> Links { get; } = new(StringComparer.Ordinal);

    /// <summary>Folders this user may not look into, and files they may not read.</summary>
    public HashSet<string> Private { get; } = new(StringComparer.Ordinal);

    public DateTimeOffset Modified { get; set; } = Changed;

    /// <summary>The most bytes one read is answered with, however many were asked for.</summary>
    public int MostPerRead { get; set; } = int.MaxValue;

    /// <summary>The connection drops, once, when this many bytes of files have been sent over all of them.</summary>
    public long? DropOnceAfter { get; set; }

    /// <summary>What the login's shell prints before anything else.</summary>
    public string Greeting { get; set; } = "";

    public int Connections => Volatile.Read(ref _connections);

    public long Sent => Interlocked.Read(ref _sent);

    /// <summary>Where each read began, in the order they came.</summary>
    public ConcurrentQueue<long> Reads { get; } = new();

    public ServerFiles Open() => new(ConnectAsync);

    public async Task<SftpSession> ConnectAsync(CancellationToken cancel)
    {
        Interlocked.Increment(ref _connections);
        var (up, down) = (new Pipe(), new Pipe());
        _ = ServeAsync(up.Reader.AsStream(), down.Writer.AsStream());
        var client = await SftpClient.ConnectAsync(down.Reader.AsStream(), up.Writer.AsStream(), cancel);
        return new SftpSession(client, () =>
        {
            up.Writer.Complete();
            down.Writer.Complete();
            return ValueTask.CompletedTask;
        });
    }

    private async Task ServeAsync(Stream from, Stream to)
    {
        var handles = new Dictionary<string, (string Path, Queue<string>? Names)>(StringComparer.Ordinal);
        try
        {
            await to.WriteAsync(Encoding.UTF8.GetBytes(Greeting));
            while (true)
            {
                var head = new byte[4];
                await from.ReadExactlyAsync(head);
                var packet = new byte[BinaryPrimitives.ReadUInt32BigEndian(head)];
                await from.ReadExactlyAsync(packet);
                if (Answer(packet, handles) is not { } answer)
                    break; // the connection drops
                BinaryPrimitives.WriteUInt32BigEndian(head, (uint)answer.Length);
                await to.WriteAsync(head);
                await to.WriteAsync(answer);
                await to.FlushAsync();
            }
        }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            // the client has gone
        }
        await to.DisposeAsync();
        await from.DisposeAsync();
    }

    private byte[]? Answer(byte[] packet, Dictionary<string, (string Path, Queue<string>? Names)> handles)
    {
        var at = 5;
        uint Number()
        {
            at += 4;
            return BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(at - 4));
        }
        string Text()
        {
            var length = (int)Number();
            at += length;
            return Encoding.UTF8.GetString(packet, at - length, length);
        }
        var answer = new List<byte>();
        void Put(uint value)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            answer.AddRange(bytes);
        }
        void Say(byte[] bytes)
        {
            Put((uint)bytes.Length);
            answer.AddRange(bytes);
        }
        void Start(byte kind)
        {
            answer.Add(kind);
            answer.AddRange(packet.AsSpan(1, 4));
        }
        byte[] Status(uint code)
        {
            Start(101);
            Put(code);
            Say("said"u8.ToArray());
            Say([]);
            return [.. answer];
        }
        void About(string path, bool follow)
        {
            var mode = !follow && Links.ContainsKey(path) ? LinkMode : IsFolder(Target(path)) ? FolderMode : FileMode;
            Put(0x8000000F);
            Put(0);
            Put(mode == FileMode ? (uint)Files[Target(path)].Length : 4096);
            Put(1000);
            Put(1000);
            Put(mode);
            Put((uint)Modified.ToUnixTimeSeconds());
            Put((uint)Modified.ToUnixTimeSeconds());
            Put(1); // something more, which a client may know nothing of
            Say("note@example"u8.ToArray());
            Say("x"u8.ToArray());
        }
        if (packet[0] == 1)
            return [2, 0, 0, 0, 3];
        switch (packet[0])
        {
            case 16: // the whole path
                var said = Text();
                Start(104);
                Put(1);
                Say(Encoding.UTF8.GetBytes(said == "." ? "/home/al" : said));
                Say([]);
                Put(0);
                return [.. answer];
            case 17: // about a file
                var asked = Text();
                if (!Exists(asked))
                    return Status(2);
                Start(105);
                About(asked, follow: true);
                return [.. answer];
            case 3 or 11: // open a file, or a folder
                var path = Target(Text());
                if (!Exists(path))
                    return Status(2);
                if (Private.Contains(path))
                    return Status(3);
                if (packet[0] == 11 != IsFolder(path))
                    return Status(4);
                var handle = $"h{handles.Count}";
                handles[handle] = (path, packet[0] == 11 ? new Queue<string>(Names(path)) : null);
                Start(102);
                Say(Encoding.UTF8.GetBytes(handle));
                return [.. answer];
            case 12: // the next few in a folder
                var (folder, names) = handles[Text()];
                if (names!.Count == 0)
                    return Status(1);
                Start(104);
                var some = Math.Min(3, names.Count);
                Put((uint)some);
                for (; some > 0; some--)
                {
                    var name = names.Dequeue();
                    Say(Encoding.UTF8.GetBytes(name));
                    Say([]);
                    About(name is "." or ".." ? folder : SftpClient.Join(folder, name), follow: false);
                }
                return [.. answer];
            case 5: // bytes of a file
                var data = Files[handles[Text()].Path];
                Number();
                long from = Number();
                var length = (int)Math.Min(Math.Min(Number(), MostPerRead), Math.Max(0, data.Length - from));
                Reads.Enqueue(from);
                if (length == 0)
                    return Status(1);
                if (Interlocked.Add(ref _sent, length) > DropOnceAfter)
                {
                    DropOnceAfter = null;
                    return null;
                }
                Start(103);
                Say(data[(int)from..((int)from + length)]);
                return [.. answer];
            default:
                return Status(packet[0] == 4 ? 0u : 8u);
        }
    }

    private string Target(string path) => Links.GetValueOrDefault(path, path);

    private bool IsFolder(string path) => path == "/" || Files.Keys.Any(file => file.StartsWith(path + "/", StringComparison.Ordinal));

    private bool Exists(string path) => Files.ContainsKey(Target(path)) || IsFolder(Target(path));

    private IEnumerable<string> Names(string folder)
    {
        var inside = folder == "/" ? folder : folder + "/";
        return Files.Keys.Concat(Links.Keys).Where(path => path.StartsWith(inside, StringComparison.Ordinal))
            .Select(path => path[inside.Length..].Split('/')[0]).Distinct().Order(StringComparer.Ordinal).Prepend("..").Prepend(".");
    }
}
