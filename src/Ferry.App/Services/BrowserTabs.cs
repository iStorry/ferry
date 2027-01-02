using System.Diagnostics.CodeAnalysis;
using Ferry.Core;
using Ferry.Core.Browse;
using Microsoft.UI.Dispatching;

namespace Ferry.App.Services;

/// <summary>
/// The Search page's tabs and sessions (docs/mocks/browser-tabs.html), for the sidebar, the Search page and the Tabs page. They are
/// in memory, and go when Ferry quits; only a session someone keeps is written down. A tab's page is read when it is looked
/// at, or right away when it is opened without going to it.
/// </summary>
public sealed class BrowserTabs
{
    // pages of tabs not looked at yet, read at the same time
    private const int BehindAtOnce = 3;

    // a change to a kept session is written down once it pauses this long
    private static readonly TimeSpan SaveAfter = TimeSpan.FromSeconds(1);

    private readonly AppServices _app;
    private readonly KeptSessions _kept;
    private readonly DispatcherQueueTimer _saving;
    private readonly Slots _behind = new(BehindAtOnce);

    // what was read for tabs not looked at yet, until they are
    private readonly Dictionary<BrowserTab, (string Slug, Task<BrowsedPage> Read)> _ahead = [];

    public BrowserTabs(AppServices app, DispatcherQueue ui)
    {
        _app = app;
        _kept = new KeptSessions(Path.Combine(app.ConfigFolder, "sessions.json"), CrashLog.Write);
        _saving = ui.CreateTimer();
        _saving.Interval = SaveAfter;
        _saving.IsRepeating = false;
        _saving.Tick += (_, _) => Save();
        Sessions.TabClosed += tab => _ahead.Remove(tab);
    }

    public TabSessions Sessions { get; } = new();

    /// <summary>The kept sessions come back, unread. Not before the lock is opened; a decoy has none.</summary>
    public void Start()
    {
        if (_app.IsDecoy)
            return;
        Sessions.Add(_kept.Load());
        Sessions.Changed += _saving.Start;
        _app.Browse.Changed += Follow;
    }

    /// <summary>Write the kept sessions down now, when they changed.</summary>
    /// <returns>why they couldn't be, or null when they are</returns>
    public string? Save()
    {
        _saving.Stop();
        return _app.IsDecoy ? null : _kept.Save(Sessions.Kept());
    }

    /// <summary>The album or file a tab is at; false for the list of albums, or when its link isn't one of the browsed site's.</summary>
    public bool TryPageOf(BrowserTab tab, [NotNullWhen(true)] out PageLink? page)
    {
        page = null;
        return tab.Link is { } link && _app.Browse.TryReadPage(link, out page, out _);
    }

    /// <summary>What to call a tab: its album's name, or what the link says until that is known; its search; or the albums.</summary>
    public string NameOf(BrowserTab tab) =>
        tab.Link is null ? tab.Search.Length > 0 ? $"“{tab.Search}”" : "Albums"
        : tab.Name ?? (TryPageOf(tab, out var page) ? page.Slug : tab.Link);

    /// <summary>A page in a tab of its own, under the one showing, read right away.</summary>
    public void OpenBehind(string link, string? name) => _ = ReadBehindAsync(Sessions.OpenBehind(link, name));

    /// <summary>Albums from elsewhere (pasted): each in a tab of its own, the first of them showing.</summary>
    public void OpenAlbums(IReadOnlyCollection<string> links)
    {
        var tabs = links.Select(link => Sessions.OpenBehind(link, null)).ToList();
        if (tabs.Count == 0)
            return;
        Sessions.Show(tabs[0]); // read as it shows
        foreach (var tab in tabs.Skip(1))
            _ = ReadBehindAsync(tab);
    }

    public void Duplicate(BrowserTab tab)
    {
        if (Sessions.Duplicate(tab) is { Link: not null } copy)
            _ = ReadBehindAsync(copy);
    }

    /// <summary>Read what a tab shows again, also one that isn't looked at.</summary>
    public void ReadAgain(BrowserTab tab)
    {
        if (tab.View is { } view)
            view.ReadAgain();
        else
            _ = ReadBehindAsync(tab, fresh: true);
    }

    /// <summary>What was read for a tab before it was looked at, handed over once; null when there is nothing, or it isn't done.</summary>
    public Task<BrowsedPage>? TakeAhead(BrowserTab tab, PageLink link) =>
        _ahead.Remove(tab, out var ahead) && ahead.Slug == link.Slug && ahead.Read.IsCompleted ? ahead.Read : null;

    /// <summary>Read a tab's page without showing it. What goes wrong is on the tab, and said when it is looked at.</summary>
    private async Task ReadBehindAsync(BrowserTab tab, bool fresh = false)
    {
        if (!TryPageOf(tab, out var link))
            return; // the list of albums is read when it shows, and a link that is none is said then
        if (_app.Browse.Browser is null)
        {
            tab.Set(TabState.Waiting);
            return;
        }
        tab.Set(TabState.Reading);
        var read = InTurnAsync(link, fresh || _app.Browse.Watcher.Find(link) is not null);
        _ahead[tab] = (link.Slug, read);
        try
        {
            var page = await read;
            if (IsStillAhead())
                tab.ShowRead(tab.Name ?? page.Title, page.Files.Count, page.TotalSize);
        }
        catch (Exception e) when (e is StageException or FormatException or InvalidOperationException or ArgumentException)
        {
            if (e is not StageException)
                CrashLog.Write("reading a page", e);
            if (!IsStillAhead())
                return;
            var gone = _app.Browse.Browser is null;
            if (gone)
                _ahead.Remove(tab); // it isn't the page's fault: read again when looked at
            tab.Set(gone ? TabState.Waiting : TabState.Failed);
        }

        // looked at, closed or read again meanwhile: what shows it says how it stands
        bool IsStillAhead() => _ahead.TryGetValue(tab, out var ahead) && ReferenceEquals(ahead.Read, read);
    }

    private async Task<BrowsedPage> InTurnAsync(PageLink link, bool fresh)
    {
        BrowsedPage? page = null;
        await _behind.RunAsync(async () => page = await _app.Browse.OpenAsync(link, CancellationToken.None, fresh), CancellationToken.None);
        return page!;
    }

    /// <summary>The server came or went, or watched albums changed: what waits is read when looked at, and each tab says what is new in its album.</summary>
    private void Follow()
    {
        var back = _app.Browse.Browser is not null;
        foreach (var tab in Sessions.AllTabs.ToList())
        {
            if (back && tab.State == TabState.Waiting)
                tab.Set(TabState.Unread);
            tab.SetNewFiles(TryPageOf(tab, out var page) ? _app.Browse.Watcher.Find(page)?.NewFiles ?? 0 : 0);
        }
    }
}
