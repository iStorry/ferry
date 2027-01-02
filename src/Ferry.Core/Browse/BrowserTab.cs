namespace Ferry.Core.Browse;

/// <summary>How a Search tab's page stands.</summary>
public enum TabState
{
    /// <summary>Nothing has been read for it: it is read when it is looked at.</summary>
    Unread,
    Reading,
    Read,

    /// <summary>It couldn't be read.</summary>
    Failed,

    /// <summary>It was to be read while the server was gone.</summary>
    Waiting,
}

/// <summary>What shows a tab, made when the tab is first looked at. It keeps the tab's place, filters and selection.</summary>
public interface ITabView
{
    /// <summary>Read what the tab shows again.</summary>
    void ReadAgain();

    /// <summary>The tab closed: what is being read for it stops.</summary>
    void Close();
}

/// <summary>A tab of the Search page: an album's or a file's page, or the list of albums, latest or searched.</summary>
public sealed class BrowserTab
{
    private readonly Action _changed;

    internal BrowserTab(Action changed, string? link = null, string? name = null, string search = "") =>
        (_changed, Link, Name, Search) = (changed, link, name, search);

    /// <summary>The page it is at; null for the list of albums.</summary>
    public string? Link { get; private set; }

    /// <summary>What the page is called, once that is known.</summary>
    public string? Name { get; private set; }

    /// <summary>What its list of albums is searched for, also while a page is open over it; "" for the latest.</summary>
    public string Search { get; private set; }

    public TabState State { get; private set; }

    /// <summary>How many files the page has, and how large they are, once it is read.</summary>
    public int? Files { get; private set; }

    public long? Size { get; private set; }

    /// <summary>Files added to its watched album since it was last looked at.</summary>
    public int NewFiles { get; private set; }

    /// <summary>The slugs of the first albums on its list, once that is read.</summary>
    public IReadOnlyList<string> Listed { get; private set; } = [];

    /// <summary>What shows it, once it was looked at.</summary>
    public ITabView? View { get; set; }

    /// <summary>The tab it was opened from without going to it: those opened so stay in their order under that one.</summary>
    internal BrowserTab? OpenedFrom { get; init; }

    /// <summary>The latest albums, as a new tab has: nothing is lost when it closes.</summary>
    public bool IsBlank => Link is null && Search.Length == 0;

    /// <summary>It goes to a page, which is read now.</summary>
    public void Open(string link, string? name)
    {
        if (link != Link)
            (Files, Size, NewFiles) = (null, null, 0);
        (Link, Name, State) = (link, name, TabState.Reading);
        _changed();
    }

    /// <summary>Its page was read.</summary>
    public void ShowRead(string name, int files, long? size)
    {
        (Name, Files, Size, State) = (name, files, size, TabState.Read);
        _changed();
    }

    /// <summary>It goes back to its list of albums.</summary>
    public void ToAlbums()
    {
        (Link, Name, Files, Size, NewFiles) = (null, null, null, null, 0);
        State = Listed.Count > 0 ? TabState.Read : TabState.Unread;
        _changed();
    }

    /// <summary>Its list of albums was read for <paramref name="search"/>.</summary>
    public void ShowListed(string search, IEnumerable<string> slugs)
    {
        (Search, Listed) = (search, [.. slugs]);
        if (Link is null)
            State = TabState.Read;
        _changed();
    }

    /// <summary>It stands otherwise: being read, waiting, or not read after all.</summary>
    public void Set(TabState state)
    {
        if (state == State)
            return;
        State = state;
        _changed();
    }

    public void SetNewFiles(int count)
    {
        if (count == NewFiles)
            return;
        NewFiles = count;
        _changed();
    }
}

/// <summary>A set of tabs, with the one that shows. It goes when Ferry quits unless it is kept.</summary>
public sealed class TabSession
{
    internal TabSession(string name, bool kept) => (Name, IsKept) = (name, kept);

    public string Name { get; internal set; }

    public bool IsKept { get; internal set; }

    /// <summary>Its tabs, from the top. There is always one.</summary>
    public IReadOnlyList<BrowserTab> Tabs => List;

    public BrowserTab Showing { get; internal set; } = null!; // set with its first tab

    internal List<BrowserTab> List { get; } = [];
}
