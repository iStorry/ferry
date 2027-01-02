namespace Ferry.Core.Browse;

/// <summary>
/// The Search page's sessions and their tabs: which there are, in what order, and which one shows. A session is never empty:
/// closing its last tab leaves a fresh one, and removing the last session a fresh session. Used on one thread.
/// </summary>
public sealed class TabSessions
{
    /// <summary>A session's name is cut to this.</summary>
    public const int LongestName = 60;

    private const int MostClosed = 25;

    private readonly List<TabSession> _sessions = [];
    private readonly List<(BrowserTab Tab, TabSession Session, int Index)> _closed = [];

    // several changes in one go are told once
    private int _changing;

    public TabSessions() => Current = Make([NewTabFor()]);

    /// <summary>A tab or a session changed in any way.</summary>
    public event Action? Changed;

    /// <summary>A tab closed, whether or not it can be opened again; what showed it has gone already.</summary>
    public event Action<BrowserTab>? TabClosed;

    /// <summary>Those that go when Ferry quits, then the kept ones.</summary>
    public IReadOnlyList<TabSession> Sessions => [.. _sessions.Where(session => !session.IsKept), .. _sessions.Where(session => session.IsKept)];

    /// <summary>The session on the Search page.</summary>
    public TabSession Current { get; private set; }

    /// <summary>The tab on the Search page.</summary>
    public BrowserTab Showing => Current.Showing;

    public IEnumerable<BrowserTab> AllTabs => _sessions.SelectMany(session => session.Tabs);

    public bool CanReopen => _closed.Count > 0;

    /// <summary>The session a tab is in; null for one that closed.</summary>
    public TabSession? HolderOf(BrowserTab tab) => _sessions.FirstOrDefault(session => session.List.Contains(tab));

    /// <summary>Sessions kept before: their tabs are there, and nothing of them is read until it is looked at.</summary>
    public void Add(IEnumerable<KeptSession> kept) => Change(() =>
    {
        foreach (var session in kept)
        {
            var tabs = session.Tabs.Select(tab => NewTabFor(tab.Link, tab.Name, tab.Search)).ToList();
            var made = Make(tabs.Count > 0 ? tabs : [NewTabFor()], session.Name, kept: true);
            made.Showing = made.List[Math.Clamp(session.Showing, 0, made.List.Count - 1)];
        }
    });

    /// <summary>The kept sessions as they are now, to be written down.</summary>
    public List<KeptSession> Kept() =>
        [.. _sessions.Where(session => session.IsKept).Select(session => new KeptSession(
            session.Name, [.. session.List.Select(tab => new KeptTab(tab.Link, tab.Name, tab.Search))], session.List.IndexOf(session.Showing)))];

    /// <summary>Go to a tab, and to the session it is in.</summary>
    public void Show(BrowserTab tab) => Change(() =>
    {
        if (HolderOf(tab) is not { } session)
            return;
        session.Showing = tab;
        Current = session;
    });

    /// <summary>Go to a session, at the tab it was left at.</summary>
    public void Use(TabSession session) => Change(() =>
    {
        if (_sessions.Contains(session))
            Current = session;
    });

    /// <summary>The tab <paramref name="by"/> places below the one showing, going round at the ends.</summary>
    public BrowserTab Beside(int by)
    {
        var count = Current.List.Count;
        return Current.List[(((Current.List.IndexOf(Showing) + by) % count) + count) % count];
    }

    /// <summary>A tab at the list of albums, after the others, and showing.</summary>
    public BrowserTab NewTab()
    {
        var tab = NewTabFor();
        Change(() =>
        {
            Current.List.Add(tab);
            Current.Showing = tab;
        });
        return tab;
    }

    /// <summary>A tab at a page, under the one showing and those opened from it before, without going to it.</summary>
    public BrowserTab OpenBehind(string link, string? name)
    {
        var (list, from) = (Current.List, Showing);
        var tab = new BrowserTab(Tell, link, name) { OpenedFrom = from };
        var index = list.IndexOf(from) + 1;
        while (index < list.Count && ReferenceEquals(list[index].OpenedFrom, from))
            index++;
        Change(() => list.Insert(index, tab));
        return tab;
    }

    /// <summary>Another tab at the same page or search, under it. Null for a tab that closed.</summary>
    public BrowserTab? Duplicate(BrowserTab tab)
    {
        if (HolderOf(tab) is not { } session)
            return null;
        var copy = NewTabFor(tab.Link, tab.Name, tab.Search);
        Change(() => session.List.Insert(session.List.IndexOf(tab) + 1, copy));
        return copy;
    }

    public void Close(BrowserTab tab) => Change(() => TakeOut(tab, closing: true));

    public void CloseOthers(BrowserTab tab) => Change(() =>
    {
        if (HolderOf(tab) is not { } session)
            return;
        session.Showing = tab;
        foreach (var other in session.List.Where(other => other != tab).ToList())
            TakeOut(other, closing: true);
    });

    public void CloseBelow(BrowserTab tab) => Change(() =>
    {
        if (HolderOf(tab) is not { } session)
            return;
        foreach (var below in session.List.Skip(session.List.IndexOf(tab) + 1).ToList())
            TakeOut(below, closing: true);
    });

    /// <summary>The tab closed last, where it was, and showing; to be read again. Nothing when none closed.</summary>
    public void Reopen() => Change(() =>
    {
        if (_closed.Count == 0)
            return;
        var (tab, from, index) = _closed[^1];
        _closed.RemoveAt(_closed.Count - 1);
        var session = _sessions.Contains(from) ? from : Current;
        session.List.Insert(Math.Min(index, session.List.Count), tab);
        Show(tab);
    });

    /// <summary>Put a tab at the end of another session, or with null of a new one. What the Search page shows stays, unless it was that tab.</summary>
    public void MoveTo(BrowserTab tab, TabSession? to) => Change(() =>
    {
        if (HolderOf(tab) is not { } from || from == to)
            return;
        TakeOut(tab, closing: false);
        if (to is null)
            Make([tab]);
        else
            to.List.Add(tab);
    });

    /// <summary>A session's tabs in this order, as they were dragged.</summary>
    public void Arrange(TabSession session, IReadOnlyList<BrowserTab> order)
    {
        // one this doesn't name came meanwhile: it goes after the rest
        List<BrowserTab> arranged = [.. order.Where(session.List.Contains), .. session.List.Except(order)];
        if (arranged.SequenceEqual(session.List))
            return;
        Change(() =>
        {
            session.List.Clear();
            session.List.AddRange(arranged);
        });
    }

    /// <summary>A session with a tab at the list of albums, on the Search page.</summary>
    public void NewSession() => Change(() => Current = Make([NewTabFor()]));

    /// <summary>Keep a session under this name, or give a kept one another.</summary>
    public void Keep(TabSession session, string name) => Change(() =>
    {
        name = name.Trim();
        if (name.Length == 0)
            return;
        session.Name = name.Length > LongestName ? name[..LongestName].TrimEnd() : name;
        if (session.IsKept)
            return;
        session.IsKept = true;
        _sessions.Remove(session); // after those kept before it
        _sessions.Add(session);
    });

    /// <summary>A kept session stays as it is, and goes when Ferry quits.</summary>
    public void StopKeeping(TabSession session) => Change(() => session.IsKept = false);

    /// <summary>Close a session with all its tabs, which can't be opened again, nor can those closed in it before.</summary>
    public void Remove(TabSession session) => Change(() =>
    {
        if (!_sessions.Remove(session))
            return;
        _closed.RemoveAll(closed => closed.Session == session);
        foreach (var tab in session.List)
            Drop(tab);
        if (_sessions.Count == 0)
            Current = Make([NewTabFor()]);
        else if (Current == session)
            Current = Sessions[0];
    });

    private BrowserTab NewTabFor(string? link = null, string? name = null, string search = "") => new(Tell, link, name, search);

    private TabSession Make(List<BrowserTab> tabs, string? name = null, bool kept = false)
    {
        if (name is null)
        {
            var number = 1;
            while (_sessions.Any(session => session.Name == $"Session {number}"))
                number++;
            name = $"Session {number}";
        }
        var made = new TabSession(name, kept) { Showing = tabs[0] };
        made.List.AddRange(tabs);
        _sessions.Add(made);
        return made;
    }

    /// <summary>A tab out of its session, which goes on with the one that comes to its place.</summary>
    private void TakeOut(BrowserTab tab, bool closing)
    {
        if (HolderOf(tab) is not { } session)
            return;
        var index = session.List.IndexOf(tab);
        session.List.RemoveAt(index);
        if (session.List.Count == 0)
            session.List.Add(NewTabFor());
        if (session.Showing == tab)
            session.Showing = session.List[Math.Min(index, session.List.Count - 1)];
        if (!closing)
            return;
        Drop(tab);
        if (tab.IsBlank)
            return;
        _closed.Add((tab, session, index));
        if (_closed.Count > MostClosed)
            _closed.RemoveAt(0);
    }

    /// <summary>What a closed tab read goes, so what stays is only where it was.</summary>
    private void Drop(BrowserTab tab)
    {
        tab.View?.Close();
        tab.View = null;
        tab.Set(TabState.Unread);
        TabClosed?.Invoke(tab);
    }

    private void Change(Action change)
    {
        _changing++;
        try
        {
            change();
        }
        finally
        {
            _changing--;
        }
        Tell();
    }

    private void Tell()
    {
        if (_changing == 0)
            Changed?.Invoke();
    }
}
