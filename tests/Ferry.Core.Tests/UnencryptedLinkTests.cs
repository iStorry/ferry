using System.Net;
using System.Net.Http.Headers;
using Ferry.Core.Download;
using Ferry.Core.Http;
using Ferry.Core.Settings;
using Ferry.Core.Sites;

namespace Ferry.Core.Tests;

/// <summary>http and ftp links: asked for over https first, and said or refused when there is no other way.</summary>
public sealed class UnencryptedLinkTests : IDisposable
{
    private readonly Web _web = new();
    private readonly HttpFetcher _http;
    private readonly string _folder = Directory.CreateTempSubdirectory("ferry_plain_").FullName;

    public UnencryptedLinkTests() => _http = new HttpFetcher(_web);

    public void Dispose()
    {
        _http.Dispose();
        _web.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private SiteCatalog Sites(bool refuse = false) => SiteCatalog.Standard(_http, "ferry-test", [], refuseUnencrypted: refuse);

    private static FileLink Link(SiteCatalog sites, string link)
    {
        Assert.True(sites.TryParse(link, out var file, out _));
        return file;
    }

    private static Task<ResolvedFile> ResolveAsync(SiteCatalog sites, string link, RequestDetails? details = null) =>
        sites.ResolveAsync(Link(sites, link), details ?? RequestDetails.None, default);

    [Theory]
    [InlineData("http://site.test/a?b=c#d", "https://site.test/a?b=c#d", true)]
    [InlineData("http://site.test:80/a", "https://site.test/a", true)]
    [InlineData("http://site.test:8080/a", null, true)] // https would be on another port
    [InlineData("ftp://site.test/a", null, true)]
    [InlineData("https://site.test/a", null, false)]
    [InlineData("ftps://site.test/a", null, false)]
    [InlineData("sftp://site.test/a", null, false)]
    [InlineData("http://127.0.0.1/a", null, false)] // crosses no network
    [InlineData("http://localhost/a", null, false)]
    public void WhatIsUnencryptedIsKnownByItsLink(string link, string? encrypted, bool plain)
    {
        Assert.Equal(plain, PlainLinks.IsPlain(new Uri(link)));
        Assert.Equal(encrypted is null ? null : new Uri(encrypted), PlainLinks.Encrypted(new Uri(link)));
    }

    [Fact]
    public async Task AnHttpLinkComesOverHttpsWhereItCan()
    {
        _web.Files["https://site.test/a.bin"] = "file";
        _web.Files["http://site.test/a.bin"] = "file";

        var found = await ResolveAsync(Sites(), "http://site.test/a.bin", new RequestDetails(Cookies: "login=1"));

        Assert.Equal("https", found.Url.Scheme);
        Assert.All(_web.Asked, asked => Assert.StartsWith("https:", asked.Url, StringComparison.Ordinal));
        Assert.All(_web.Asked, asked => Assert.Equal("login=1", asked.Cookie)); // what was given for the site still goes to it
    }

    [Fact]
    public async Task ASiteWithoutHttpsIsTakenAsItIsAndNotHeldUpEachTime()
    {
        _web.Files["http://old.test/a.bin"] = "file";
        _web.Files["http://old.test/b.bin"] = "file";
        var sites = Sites();

        Assert.Equal("http", (await ResolveAsync(sites, "http://old.test/a.bin")).Url.Scheme);
        Assert.Equal("http", (await ResolveAsync(sites, "http://old.test/b.bin")).Url.Scheme);

        Assert.Single(_web.Asked, asked => asked.Url.StartsWith("https:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task APageInPlaceOfTheFileOverHttpsIsNotTakenForIt()
    {
        _web.Files["https://site.test/download"] = "<html>";
        _web.Files["http://site.test/download"] = "file";
        _web.Files["https://site.test/page"] = "<html>";
        _web.Files["http://site.test/page"] = "<html>";

        Assert.Equal("http", (await ResolveAsync(Sites(), "http://site.test/download")).Url.Scheme);
        Assert.Equal("https", (await ResolveAsync(Sites(), "http://site.test/page")).Url.Scheme);
    }

    [Fact]
    public async Task AFileThatCameOverHttpsIsNotAskedForOverHttpLater()
    {
        _web.Files["https://site.test/a.bin"] = "file";
        _web.Files["http://site.test/a.bin"] = "another";
        var sites = Sites();
        await ResolveAsync(sites, "http://site.test/a.bin");

        _web.Files.Remove("https://site.test/a.bin"); // someone in the way blocks https

        await Assert.ThrowsAsync<StageException>(() => ResolveAsync(sites, "http://site.test/a.bin"));
        Assert.DoesNotContain(_web.Asked, asked => asked.Url.StartsWith("http:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RefusedLinksAreNeverAskedForUnencrypted()
    {
        _web.Files["http://old.test/a.bin"] = "file";
        _web.Files["https://site.test/a.bin"] = "file";
        var sites = Sites(refuse: true);

        var refused = await Assert.ThrowsAsync<StageException>(() => ResolveAsync(sites, "http://old.test/a.bin"));
        Assert.Contains("unencrypted", refused.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<StageException>(() => ResolveAsync(sites, "http://old.test:8080/a.bin"));
        Assert.Equal("https", (await ResolveAsync(sites, "http://site.test/a.bin")).Url.Scheme);
        Assert.DoesNotContain(_web.Asked, asked => asked.Url.StartsWith("http:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("http://old.test/a.bin", true)]
    [InlineData("http://site.test/a.bin", false)]
    public async Task ADownloadSaysWhenItCameUnencrypted(string link, bool unencrypted)
    {
        _web.Files["http://old.test/a.bin"] = "file";
        _web.Files["https://site.test/a.bin"] = "file";
        var sites = Sites();
        var events = new List<DownloadEvent>();

        var result = await new SegmentedDownload(_http, sites, DownloadOptions.For(DownloadProfile.Balanced))
            .RunAsync(new DownloadRequest(Link(sites, link), _folder), events.Add, default);

        Assert.Equal("file", await File.ReadAllTextAsync(result.Path));
        Assert.Equal(unencrypted, events.OfType<DownloadUnencrypted>().Any());
    }

    [Fact]
    public void TheChoiceIsASetting()
    {
        static FerrySettings With(string value) => FerrySettings.Build(new AppPaths("c", "d"), new Dictionary<string, string> { ["FERRY_UNENCRYPTED_LINKS"] = value }, new Dictionary<string, string>());
        Assert.False(With("allow").RefuseUnencrypted);
        Assert.True(With("block").RefuseUnencrypted);
    }

    /// <summary>A web of a few addresses; a host with nothing over https doesn't answer there.</summary>
    private sealed class Web : HttpMessageHandler
    {
        public Dictionary<string, string> Files { get; } = [];

        public List<(string Url, string? Cookie)> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            lock (Asked)
                Asked.Add((url, request.Headers.TryGetValues("Cookie", out var cookies) ? string.Join("; ", cookies) : null));
            if (!Files.TryGetValue(url, out var text))
                return Files.Keys.Any(known => HttpFetcher.IsSameSite(new Uri(known), request.RequestUri))
                    ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent(""), RequestMessage = request })
                    : throw new HttpRequestException("connection refused (test)");
            var content = new StringContent(text);
            content.Headers.ContentType = new MediaTypeHeaderValue(text[0] == '<' ? "text/html" : "application/octet-stream");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content, RequestMessage = request });
        }
    }
}
