using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Ferry.Core.Browse;
using Ferry.Core.Files;
using Ferry.Core.Sites;
using Ferry.Plugins.Server;

namespace Ferry.Core.Tests;

/// <summary>Videos and pictures looked at without downloading them: which files are, and the relay that hands them to the viewer.</summary>
public sealed class MediaTests
{
    [Theory]
    [InlineData("clip.mp4", FileKind.Video)]
    [InlineData("Clip.MKV", FileKind.Video)]
    [InlineData("photo.jpeg", FileKind.Image)]
    [InlineData("photo.webp", FileKind.Image)]
    [InlineData("show.avi", null)]
    [InlineData("pack.zip", null)]
    [InlineData("noextension", null)]
    public void KindOfAFileByItsName(string name, FileKind? kind) => Assert.Equal(kind, MediaSource.KindOf(name));

    [Fact]
    public void AResolvedVideoIsOneToPlay()
    {
        var file = Resolved("clip.mp4") with { Cookie = "a=1", Size = 42 };
        var source = MediaSource.From(file);
        Assert.Equal(FileKind.Video, source.Kind);
        Assert.Equal(file.Url, source.Url);
        Assert.Equal(file.Referer, source.Referer);
        Assert.Equal("a=1", source.Cookie);
        Assert.Equal(42, source.Size);
    }

    [Fact]
    public void WhatIsNoVideoOrPictureIsNotShown()
    {
        Assert.Equal(Stage.Link, Assert.Throws<StageException>(() => MediaSource.From(Resolved("pack.zip"))).Stage);
        Assert.Equal(Stage.Link, Assert.Throws<StageException>(() => MediaSource.From(Resolved("clip.mp4") with { IsWebPage = true })).Stage);
    }

    [Fact]
    public async Task TheRelaySendsWhatTheSiteAsksForAndPassesRangesOn()
    {
        var data = Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray();
        await using var site = new MediaSite(data);
        await using var relay = new MediaRelay();
        var address = relay.Serve(site.Source("clip.mp4"));
        using var http = new HttpClient();

        using var whole = await http.GetAsync(address);
        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        Assert.Equal(data, await whole.Content.ReadAsByteArrayAsync());
        // the site's "octet-stream" is said as what the name is, and its "download" is never passed on
        Assert.Equal("video/mp4", whole.Content.Headers.ContentType?.MediaType);
        Assert.Null(whole.Content.Headers.ContentDisposition);

        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Range = new RangeHeaderValue(1000, 1999);
        using var part = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal(data[1000..2000], await part.Content.ReadAsByteArrayAsync());
        Assert.Equal("bytes 1000-1999/5000", part.Content.Headers.ContentRange?.ToString());

        Assert.All(site.Asked, asked =>
        {
            Assert.Equal("https://site.test/f/clip", asked.Referer);
            Assert.Equal("Viewer/1.0", asked.UserAgent);
            Assert.Equal("pass=yes", asked.Cookie);
        });
    }

    [Fact]
    public async Task AnAddressTheSiteNoLongerTakesIsAskedForAgainOnce()
    {
        await using var site = new MediaSite("picture"u8.ToArray()) { Refuse = "old" };
        await using var relay = new MediaRelay();
        var asked = 0;
        var address = relay.Serve(site.Source("photo.png", token: "old"), again: _ =>
        {
            Interlocked.Increment(ref asked);
            return Task.FromResult(site.Source("photo.png", token: "new"));
        });
        using var http = new HttpClient();
        using var answer = await http.GetAsync(address);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal("picture", await answer.Content.ReadAsStringAsync());
        Assert.Equal("image/png", answer.Content.Headers.ContentType?.MediaType);
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task OnlyWhatWasHandedOverIsServed()
    {
        await using var relay = new MediaRelay();
        using var http = new HttpClient();
        using var unknown = await http.GetAsync(new Uri($"http://127.0.0.1:{relay.Port}/0123456789abcdef0123456789abcdef/clip.mp4"));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        using var post = await http.PostAsync(relay.ServePage("<p>hi</p>"), new StringContent(""));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, post.StatusCode);
    }

    [Fact]
    public async Task AnAddressIsServedUntilTheOldestGo()
    {
        await using var relay = new MediaRelay();
        await using var other = new MediaRelay();
        MediaSource Clip(int n) => new($"clip{n}.mp4", FileKind.Video, new Uri($"https://cdn.site.test/clip{n}.mp4"), null, "Agent/1", null, null);
        var first = relay.Serve(Clip(0));
        Assert.True(relay.Serves(first));
        Assert.False(other.Serves(first)); // another relay's
        Assert.False(relay.Serves(new Uri($"http://127.0.0.1:{relay.Port}/0123456789abcdef0123456789abcdef/clip0.mp4")));
        for (var n = 1; n <= 64; n++)
            relay.Serve(Clip(n));
        Assert.False(relay.Serves(first));
    }

    [Fact]
    public async Task ThePageIsServedFromTheRelayWithItsOwnRules()
    {
        await using var relay = new MediaRelay();
        using var http = new HttpClient();
        using var page = await http.GetAsync(relay.ServePage("<p>héllo</p>"));
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        Assert.Equal("<p>héllo</p>", await page.Content.ReadAsStringAsync());
        Assert.Contains("default-src 'self'", string.Join(";", page.Headers.GetValues("Content-Security-Policy")), StringComparison.Ordinal);
    }

    private static ResolvedFile Resolved(string name) =>
        new(new FileLink("site", new Uri("https://site.test/f/x"), "x"), "x", name, new Uri("https://cdn.site.test/x"),
            new Uri("https://site.test/f/x"), "Agent/1", DateTimeOffset.UtcNow.AddHours(1), IsWebPage: false, Size: null);

    /// <summary>A CDN that sends its files as "octet-stream" to download, with ranges, and refuses a token it was told to.</summary>
    private sealed class MediaSite : IAsyncDisposable
    {
        private readonly HttpListener _listener;
        private readonly Uri _url;
        private readonly byte[] _data;
        private readonly Task _serving;

        public MediaSite(byte[] data)
        {
            _data = data;
            (_listener, _url) = TestListener.Start();
            _serving = ServeAsync();
        }

        /// <summary>The token answered with 403.</summary>
        public string? Refuse { get; init; }

        public List<(string? Referer, string? UserAgent, string? Cookie)> Asked { get; } = [];

        public MediaSource Source(string name, string token = "t") =>
            new(name, MediaSource.KindOf(name)!.Value, new Uri(_url, $"file?token={token}"), new Uri("https://site.test/f/clip"), "Viewer/1.0",
                "pass=yes", DateTimeOffset.UtcNow.AddHours(1));

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }
                var (request, response) = (context.Request, context.Response);
                lock (Asked)
                    Asked.Add((request.Headers["Referer"], request.Headers["User-Agent"], request.Headers["Cookie"]));
                if (request.QueryString["token"] == Refuse)
                {
                    response.StatusCode = 403;
                    response.Close();
                    continue;
                }
                response.ContentType = "application/octet-stream";
                response.AddHeader("Content-Disposition", "attachment; filename=\"x\"");
                response.AddHeader("Accept-Ranges", "bytes");
                var (from, to) = (0, _data.Length - 1);
                if (request.Headers["Range"] is { } range && range.StartsWith("bytes=", StringComparison.Ordinal))
                {
                    var parts = range[6..].Split('-');
                    (from, to) = (int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture),
                                  int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture));
                    response.StatusCode = 206;
                    response.AddHeader("Content-Range", $"bytes {from}-{to}/{_data.Length}");
                }
                response.ContentLength64 = to - from + 1;
                await response.OutputStream.WriteAsync(_data.AsMemory(from, to - from + 1));
                response.Close();
            }
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            _listener.Close();
            await _serving;
        }
    }
}
