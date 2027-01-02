using Ferry.Core.Browse;
using Microsoft.Extensions.Time.Testing;

namespace Ferry.Core.Tests;

/// <summary>The server's watched albums, checked one after another.</summary>
public sealed class AlbumWatcherTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ferry_watch_").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task ASiteThatTakesTooLongDoesntEndTheWatching()
    {
        var clock = new FakeTimeProvider();
        var site = new Site();
        await using var watcher = new AlbumWatcher(site, Path.Combine(_folder, "watched.json"), TimeSpan.FromHours(1), clock);
        watcher.Start();
        foreach (var slug in new[] { "slow", "quick" })
            await watcher.WatchAsync(new BrowsedPage(Link(slug), slug, []));

        for (var check = 1; check <= 2; check++)
        {
            var read = site.NextQuickRead();
            clock.Advance(TimeSpan.FromHours(1));
            await read.WaitAsync(TimeSpan.FromSeconds(10)); // the album after the slow one, at every check
        }

        Assert.NotNull(watcher.Find(Link("slow"))!.Problem);
    }

    private static PageLink Link(string slug) => new(new Uri($"https://sample.test/a/{slug}"), PageKind.Album, slug);

    /// <summary>A site whose slow album is given up as HttpClient gives up: cancelled, by nobody who asked for it.</summary>
    private sealed class Site : IPageBrowser
    {
        private TaskCompletionSource _quick = new();

        public Task NextQuickRead() => (_quick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

        public Task<BrowsedPage> OpenAsync(PageLink link, CancellationToken cancel)
        {
            if (link.Slug == "slow")
                throw new TaskCanceledException("The request timed out.");
            _quick.TrySetResult();
            return Task.FromResult(new BrowsedPage(link, link.Slug, []));
        }
    }
}
