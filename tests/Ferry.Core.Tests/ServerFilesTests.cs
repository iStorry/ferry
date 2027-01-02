using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using Ferry.Core.Download;
using Ferry.Core.Http;
using Ferry.Plugins.Server;

namespace Ferry.Core.Tests;

/// <summary>The server's files over SFTP: looked through, read for the viewer, and brought here; against <see cref="FakeSftpServer"/>.</summary>
public sealed class ServerFilesTests : IDisposable
{
    private const int MiB = 1 << 20;
    private const string Clip = "/home/al/films/clip.mp4";
    private readonly string _folder = Directory.CreateTempSubdirectory("ferry_sftp_").FullName;
    private readonly FakeSftpServer _server = new();
    private readonly ConcurrentQueue<DownloadEvent> _events = new();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static byte[] Bytes(int size, int seed = 1)
    {
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        return data;
    }

    private byte[] AddClip(int size)
    {
        var data = Bytes(size);
        _server.Files[Clip] = data;
        return data;
    }

    private Task<DownloadResult> DownloadAsync(string path = Clip, int connections = 1, ExistingFile onExisting = ExistingFile.Rename, Action<DownloadEvent>? onEvent = null,
                                               Func<string, CancellationToken, Task<string?>>? checksum = null, CancellationToken cancel = default) =>
        new SftpDownload(_server.Open, "al@server", new TransferOptions(RetryPolicy.Untimed(3, TimeSpan.FromMilliseconds(1)), TimeSpan.FromSeconds(5), onExisting,
                                                                        Connections: connections, MinSegmentBytes: MiB), checksum)
            .RunAsync(path, _folder, onEvent ?? _events.Enqueue, cancel);

    private static async Task<byte[]> AllOf(Stream stream)
    {
        await using (stream)
        {
            using var all = new MemoryStream();
            await stream.CopyToAsync(all);
            return all.ToArray();
        }
    }

    [Fact]
    public async Task AFolderIsListedWithItsLinksAsWhatTheyLeadTo()
    {
        AddClip(10);
        _server.Files["/home/al/.profile"] = Bytes(3);
        _server.Files["/home/al/été 🎬.txt"] = Bytes(5);
        _server.Links["/home/al/latest"] = "/home/al/films";
        _server.Links["/home/al/best.mp4"] = Clip;
        _server.Links["/home/al/broken"] = "/gone";
        await using var files = _server.Open();

        Assert.Equal("/home/al", await files.HomeAsync(default));
        var found = (await files.ListAsync("/home/al", default)).ToDictionary(entry => entry.Name);

        Assert.Equal([".profile", "best.mp4", "broken", "films", "latest", "été 🎬.txt"], found.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(new SftpEntry("films", "/home/al/films", IsFolder: true, IsFile: false, 4096, FakeSftpServer.Changed), found["films"]);
        Assert.True(found["latest"] is { IsFolder: true, Path: "/home/al/latest" });
        Assert.True(found["best.mp4"] is { IsFile: true, Size: 10 });
        Assert.True(found["broken"] is { IsFile: false, IsFolder: false });
        Assert.Equal(1, _server.Connections);
    }

    [Fact]
    public async Task WhatCantBeReadSaysWhy()
    {
        AddClip(10);
        _server.Private.Add("/home/al/films");
        await using var files = _server.Open();

        Assert.Contains("There is no /nowhere on the server", (await Assert.ThrowsAsync<StageException>(() => files.ListAsync("/nowhere", default))).Message, StringComparison.Ordinal);
        Assert.Contains("doesn't let your user", (await Assert.ThrowsAsync<StageException>(() => files.ListAsync("/home/al/films", default))).Message, StringComparison.Ordinal);
        Assert.Equal(1, _server.Connections); // a refusal is an answer, not a lost connection
    }

    [Fact]
    public async Task AShellThatPrintsFirstIsNotSftp()
    {
        _server.Greeting = "Welcome back!\n";
        await Assert.ThrowsAsync<InvalidDataException>(() => _server.ConnectAsync(default));
    }

    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(5000)] // a server may answer with less than it was asked for
    public async Task AnyPartOfAFileIsRead(int mostPerRead)
    {
        var data = AddClip(3 * MiB + 17);
        _server.MostPerRead = mostPerRead;
        await using var files = _server.Open();

        Assert.Equal(data, await AllOf(await files.OpenReadAsync(Clip, 0, data.Length, default)));
        Assert.Equal(data[1_000_001..1_100_002], await AllOf(await files.OpenReadAsync(Clip, 1_000_001, 100_001, default)));
        Assert.Equal(data[^10..], await AllOf(await files.OpenReadAsync(Clip, data.Length - 10, 1000, default))); // more than there is
    }

    [Fact]
    public async Task ALostConnectionIsMadeAgainForTheNextQuestion()
    {
        var data = AddClip(MiB);
        _server.DropOnceAfter = 100_000;
        await using var files = _server.Open();

        var lost = await Assert.ThrowsAsync<StageException>(async () => await AllOf(await files.OpenReadAsync(Clip, 0, data.Length, default)));
        Assert.True(lost.IsRetryable);
        Assert.Equal(data, await AllOf(await files.OpenReadAsync(Clip, 0, data.Length, default)));
        Assert.Equal(2, _server.Connections);
    }

    [Fact]
    public async Task TheViewerReadsOnlyThePartItAsksFor()
    {
        var data = AddClip(20 * MiB);
        await using var files = _server.Open();
        await using var relay = new MediaRelay();
        var address = relay.ServeFile("clip.mp4", data.Length, (offset, length, cancel) => files.OpenReadAsync(Clip, offset, length, cancel));
        using var http = new HttpClient();

        async Task<HttpResponseMessage> AskAsync(long? from, long? to)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.Range = new RangeHeaderValue(from, to);
            return await http.SendAsync(request);
        }

        using var middle = await AskAsync(15 * MiB, 15 * MiB + 999);
        Assert.Equal(HttpStatusCode.PartialContent, middle.StatusCode);
        Assert.Equal("video/mp4", middle.Content.Headers.ContentType?.MediaType);
        Assert.Equal($"bytes {15 * MiB}-{15 * MiB + 999}/{20 * MiB}", middle.Content.Headers.ContentRange?.ToString());
        Assert.Equal(data[(15 * MiB)..(15 * MiB + 1000)], await middle.Content.ReadAsByteArrayAsync());
        Assert.Equal(1000, _server.Sent);

        using var end = await AskAsync(null, 500);
        Assert.Equal(data[^500..], await end.Content.ReadAsByteArrayAsync());
        using var past = await AskAsync(data.Length, null);
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, past.StatusCode);

        using var whole = await http.GetAsync(address);
        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        Assert.Equal(data, await whole.Content.ReadAsByteArrayAsync());

        var gone = relay.ServeFile("gone.mp4", 10, (offset, length, cancel) => files.OpenReadAsync("/gone.mp4", offset, length, cancel));
        using var none = await http.GetAsync(gone);
        Assert.Equal(HttpStatusCode.BadGateway, none.StatusCode);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task AFileIsBroughtHere(int connections)
    {
        var data = AddClip(9 * MiB + 5);

        var result = await DownloadAsync(connections: connections);

        Assert.Equal(new DownloadResult(Path.Combine(_folder, "clip.mp4"), Skipped: false), result);
        Assert.Equal(data, await File.ReadAllBytesAsync(result.Path));
        Assert.Equal(["clip.mp4"], Directory.GetFiles(_folder).Select(Path.GetFileName)); // nothing of the part is left
        Assert.Equal(new DownloadFinished(result.Path, data.Length), _events.Last());
        Assert.InRange(_server.Connections, 1, connections);
    }

    [Fact]
    public async Task AnEmptyFileIsBroughtHereToo()
    {
        AddClip(0);
        Assert.Empty(await File.ReadAllBytesAsync((await DownloadAsync()).Path));
    }

    [Fact]
    public async Task ADroppedConnectionCarriesOnFromWhereItGotTo()
    {
        var data = AddClip(8 * MiB);
        _server.DropOnceAfter = 5 * MiB;

        var result = await DownloadAsync();

        Assert.Equal(data, await File.ReadAllBytesAsync(result.Path));
        Assert.Equal(2, _server.Connections);
        Assert.Single(_events.OfType<DownloadRetrying>());
        Assert.True(_server.Sent < 12 * MiB); // not from the beginning again
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStoppedDownloadCarriesOnUnlessTheFileChanged(bool changed)
    {
        var data = AddClip(8 * MiB);
        _server.DropOnceAfter = 5 * MiB;
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DownloadAsync(cancel: stop.Token, onEvent: e =>
        {
            if (e is DownloadRetrying)
                stop.Cancel();
        }));
        _server.Reads.Clear();
        if (changed)
        {
            _server.Modified = FakeSftpServer.Changed.AddDays(1);
            data = _server.Files[Clip] = Bytes(8 * MiB, seed: 2);
        }

        var result = await DownloadAsync();

        Assert.Equal(data, await File.ReadAllBytesAsync(result.Path));
        Assert.Equal(Path.Combine(_folder, "clip.mp4"), result.Path);
        Assert.Equal(changed, _server.Reads.Min() == 0);
        Assert.Equal(!changed, _events.OfType<DownloadStarted>().Single().Resumed);
    }

    [Fact]
    public async Task AFileThatChangesWhileItComesIsNotKept()
    {
        AddClip(4 * MiB);
        var failure = await Assert.ThrowsAsync<StageException>(() => DownloadAsync(onEvent: e =>
        {
            if (e is DownloadStarted)
                _server.Modified = FakeSftpServer.Changed.AddSeconds(5);
        }));
        Assert.Contains("changed on the server", failure.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    private static string Sha256(byte[] data) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(data));

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task WhatCameIsHeldAgainstTheServersChecksum(int connections)
    {
        var right = Sha256(AddClip(9 * MiB + 5));
        Assert.Equal(right, (await DownloadAsync(connections: connections, checksum: (_, _) => Task.FromResult<string?>(right.ToUpperInvariant()))).Sha256?.ToLowerInvariant());
        Assert.Null((await DownloadAsync(connections: connections, checksum: (_, _) => Task.FromResult<string?>(null))).Sha256); // the server can't say: it is kept, unchecked
    }

    [Fact]
    public async Task WhatDoesntMatchComesOverOnceMoreAndIsThenNotKept()
    {
        var right = Sha256(AddClip(2 * MiB));
        var asked = 0;
        Assert.Equal(right, (await DownloadAsync(checksum: (_, _) => Task.FromResult<string?>(asked++ == 0 ? new string('0', 64) : right))).Sha256);
        Assert.Single(_events.OfType<DownloadRestarted>());
        File.Delete(Path.Combine(_folder, "clip.mp4"));

        var failure = await Assert.ThrowsAsync<StageException>(() => DownloadAsync(checksum: (_, _) => Task.FromResult<string?>(new string('0', 64))));
        Assert.Contains("SHA-256", failure.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task AChecksumWhoseConnectionWasLostIsAskedForAgain()
    {
        var right = Sha256(AddClip(MiB));
        var asked = 0;
        Assert.Equal(right, (await DownloadAsync(checksum: (_, _) => asked++ == 0
            ? Task.FromException<string?>(new StageException(Stage.Server, "lost", isRetryable: true)) : Task.FromResult<string?>(right))).Sha256);
    }

    [Theory]
    [InlineData("E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855  -\n", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")]
    [InlineData("none\n", null)]
    [InlineData("This service allows sftp connections only.\n", null)]
    [InlineData("", null)]
    public async Task AChecksumIsReadFromWhatTheServerPrints(string said, string? sha256) =>
        Assert.Equal(sha256, await new ServerChecksum((_, _) => Task.FromResult<Stream>(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(said)))).OfAsync("/f", default));

    [Fact]
    public async Task OnlyALostConnectionIsAFailedChecksum()
    {
        static ServerChecksum Failing(StageException e) => new((_, _) => Task.FromException<Stream>(e));
        Assert.Null(await Failing(new StageException(Stage.Transfer, "exit 1")).OfAsync("/f", default));
        await Assert.ThrowsAsync<StageException>(() => Failing(new StageException(Stage.Server, "gone", isRetryable: true)).OfAsync("/f", default));
        Assert.EndsWith("exec \"$@\" < '/it'\\''s'", ServerChecksum.Command("/it's"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task AFileEncryptedOnTheServerComesAsItWasAndPlaysFromAnywhere(int connections)
    {
        var (key, publicKey) = Core.Files.SealedFile.CreateKey();
        var data = Bytes((9 * MiB) + 5);
        var (from, to) = (Path.Combine(_folder, "from"), Path.Combine(_folder, "to"));
        await File.WriteAllBytesAsync(from, data);
        await Core.Files.SealedFile.SealAsync(from, to, publicKey, default);
        const string There = Clip + Core.Files.SealedFile.Suffix;
        _server.Files[There] = await File.ReadAllBytesAsync(to);
        File.Delete(from);
        File.Delete(to);

        var opener = new SealedServerFiles(() => key);
        Task<DownloadResult> BringAsync(SealedServerFiles with) =>
            new SftpDownload(_server.Open, "al@server", new TransferOptions(RetryPolicy.Untimed(3, TimeSpan.FromMilliseconds(1)), TimeSpan.FromSeconds(5), ExistingFile.Rename,
                                                                            Connections: connections, MinSegmentBytes: MiB), (_, _) => throw new InvalidOperationException(), with)
                .RunAsync(There, _folder, _events.Enqueue, default);
        var result = await BringAsync(opener);

        Assert.Equal(Path.Combine(_folder, Path.GetFileName(Clip)), result.Path);
        Assert.Equal(data, await File.ReadAllBytesAsync(result.Path));
        Assert.Equal(Sha256(data), result.Sha256);

        await using var files = _server.Open();
        var entry = await files.StatAsync(There, default);
        var shown = SealedServerFiles.Shown(entry);
        Assert.Equal((Path.GetFileName(Clip), (long)data.Length), (shown.Name, shown.Size));
        foreach (var at in new[] { 0, 65_535, 5_000_000 })
            Assert.Equal(data[at..(at + 100_000)], await AllOf(await opener.OpenReadAsync(files, entry, at, 100_000, default)));
        Assert.Contains("another PC", (await Assert.ThrowsAsync<StageException>(() => BringAsync(new SealedServerFiles(() => null)))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFileOfThatNameIsKeptBesideOrLeft()
    {
        AddClip(100);
        await File.WriteAllTextAsync(Path.Combine(_folder, "clip.mp4"), "mine");

        Assert.Equal(Path.Combine(_folder, "clip (1).mp4"), (await DownloadAsync()).Path);
        Assert.True((await DownloadAsync(onExisting: ExistingFile.Skip)).Skipped);
        Assert.Equal("mine", await File.ReadAllTextAsync(Path.Combine(_folder, "clip.mp4")));
    }

    [Fact]
    public async Task ANameWindowsCantHaveIsMadeOneItCan()
    {
        _server.Files["/home/al/a:b?.txt"] = Bytes(10);
        var result = await DownloadAsync("/home/al/a:b?.txt");
        Assert.Equal(_folder, Path.GetDirectoryName(result.Path));
        Assert.Equal(10, new FileInfo(result.Path).Length);
    }

    [Fact]
    public void SftpIsAskedForByItsNameNotOfTheShell()
    {
        var target = new SshTarget("server.example", 22, "al", "key", "known_hosts", "ssh-ed25519", TimeSpan.FromSeconds(30));
        Assert.Equal(["-s", "server.example", "--", "sftp"], SshArguments.For(target, SshLogin.Key, "sftp", subsystem: true).TakeLast(4));
        Assert.DoesNotContain("-s", SshArguments.For(target, SshLogin.Key, "true"));
    }
}
