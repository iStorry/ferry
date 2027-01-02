using Ferry.Core.Browse;

namespace Ferry.Core.Tests;

/// <summary>The Search page's tabs and sessions, and the file the kept ones are in.</summary>
public sealed class TabSessionsTests
{
    private const string Site = "https://sample.test/a/";

    [Fact]
    public void ItStartsWithOneSessionWithOneBlankTab()
    {
        var sessions = new TabSessions();

        var session = Assert.Single(sessions.Sessions);
        Assert.Equal("Session 1", session.Name);
        Assert.False(session.IsKept);
        Assert.True(Assert.Single(session.Tabs).IsBlank);
        Assert.Same(session.Tabs[0], sessions.Showing);
    }

    [Fact]
    public void TabsOpenedBehindStayUnderTheOneTheyCameFromInTheirOrder()
    {
        var sessions = new TabSessions();
        var first = sessions.Showing;
        sessions.NewTab();
        sessions.Show(first);

        sessions.OpenBehind(Site + "a", "a");
        sessions.OpenBehind(Site + "b", "b");

        Assert.Equal([null, "a", "b", null], sessions.Current.Tabs.Select(tab => tab.Name));
        Assert.Same(first, sessions.Showing);
    }

    [Fact]
    public void ClosingTheOneShowingGoesToTheOneThatTakesItsPlace()
    {
        var (sessions, a, b, c) = Three();
        sessions.Show(b);

        sessions.Close(b);
        Assert.Same(c, sessions.Showing);
        sessions.Close(c);
        Assert.Same(a, sessions.Showing); // none under it: the one above
    }

    [Fact]
    public void ClosingTheLastTabLeavesAFreshOne()
    {
        var sessions = new TabSessions();
        var only = sessions.Showing;
        only.Open(Site + "a", "a");

        sessions.Close(only);

        Assert.NotSame(only, sessions.Showing);
        Assert.True(Assert.Single(sessions.Current.Tabs).IsBlank);
    }

    [Fact]
    public void AClosedTabComesBackWhereItWasToBeReadAgain()
    {
        var (sessions, a, b, c) = Three();
        var view = new View();
        b.View = view;
        b.ShowRead("b", 3, 100);

        sessions.Close(b);
        Assert.True(view.Closed);
        Assert.Null(b.View);
        Assert.Equal(TabState.Unread, b.State);

        sessions.Reopen();
        Assert.Equal([a, b, c], sessions.Current.Tabs);
        Assert.Same(b, sessions.Showing);
        Assert.False(sessions.CanReopen);
    }

    [Fact]
    public void ABlankTabThatClosesIsNotOneToReopen()
    {
        var sessions = new TabSessions();
        sessions.Close(sessions.NewTab());
        Assert.False(sessions.CanReopen);
    }

    [Fact]
    public void ClosingTheOthersOrThoseBelow()
    {
        var (sessions, a, b, c) = Three();
        sessions.CloseBelow(a);
        Assert.Equal([a], sessions.Current.Tabs);

        (sessions, a, b, c) = Three();
        sessions.Show(a);
        sessions.CloseOthers(b);
        Assert.Equal([b], sessions.Current.Tabs);
        Assert.Same(b, sessions.Showing);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(-1, 2)]
    [InlineData(3, 0)]
    public void TheOneBesideGoesRoundAtTheEnds(int by, int expected)
    {
        var (sessions, a, _, _) = Three();
        sessions.Show(a);
        Assert.Same(sessions.Current.Tabs[expected], sessions.Beside(by));
    }

    [Fact]
    public void ATabMovesToAnotherSessionWithoutTheBrowserFollowing()
    {
        var (sessions, a, b, c) = Three();
        var first = sessions.Current;
        var view = new View();
        b.View = view;

        sessions.MoveTo(b, null);

        Assert.Same(first, sessions.Current);
        Assert.Equal([a, c], first.Tabs);
        var second = sessions.HolderOf(b)!;
        Assert.Equal("Session 2", second.Name);
        Assert.Same(view, b.View); // it moves as it is
        Assert.False(view.Closed);

        sessions.MoveTo(c, second);
        Assert.Equal([b, c], second.Tabs);
    }

    [Fact]
    public void DraggingReordersAndATabItDoesntKnowStaysLast()
    {
        var (sessions, a, b, c) = Three();
        sessions.Arrange(sessions.Current, [c, a]);
        Assert.Equal([c, a, b], sessions.Current.Tabs);
    }

    [Fact]
    public void KeptSessionsComeAfterTheOthersInTheOrderTheyWereKept()
    {
        var sessions = new TabSessions();
        var first = sessions.Current;
        sessions.NewSession();
        var second = sessions.Current;
        sessions.NewSession();

        sessions.Keep(second, " Harbours ");
        sessions.Keep(first, "Signs");

        Assert.Equal(["Session 3", "Harbours", "Signs"], sessions.Sessions.Select(session => session.Name));
        sessions.Keep(first, "  "); // a name of nothing isn't one
        Assert.Equal("Signs", first.Name);
        sessions.StopKeeping(second);
        Assert.Equal(["Harbours"], sessions.Sessions.Where(session => !session.IsKept && session != sessions.Current).Select(session => session.Name));
    }

    [Fact]
    public void RemovingASessionForgetsWhatClosedInIt()
    {
        var (sessions, a, b, _) = Three();
        var first = sessions.Current;
        sessions.Close(b);
        var view = new View();
        a.View = view;

        sessions.Remove(first);

        Assert.True(view.Closed);
        Assert.False(sessions.CanReopen);
        Assert.NotSame(first, Assert.Single(sessions.Sessions));
        Assert.True(sessions.Showing.IsBlank);
    }

    [Fact]
    public void ChangesMadeInOneGoAreToldOnce()
    {
        var (sessions, a, _, _) = Three();
        var told = 0;
        sessions.Changed += () => told++;

        sessions.CloseOthers(a);
        Assert.Equal(1, told);
        a.ShowRead("a", 1, null);
        Assert.Equal(2, told);
        a.SetNewFiles(0); // as it was
        Assert.Equal(2, told);
    }

    [Fact]
    public void GoingBackToTheAlbumsKeepsTheSearch()
    {
        var tab = new TabSessions().Showing;
        tab.ShowListed("harbour", ["a", "b"]);
        tab.Open(Site + "a", "a");
        Assert.Equal("harbour", tab.Search);

        tab.ToAlbums();

        Assert.Null(tab.Link);
        Assert.Equal(TabState.Read, tab.State);
        Assert.Equal("harbour", tab.Search);
    }

    [Fact]
    public void AKeptSessionComesBackUnreadAtTheTabItWasLeftAt()
    {
        using var folder = new Folder();
        var (sessions, _, b, _) = Three();
        b.ShowRead("Night ferries", 181, 4_600);
        sessions.Show(b);
        sessions.Keep(sessions.Current, "Harbours");
        Assert.Null(new KeptSessions(folder.File, Fail).Save(sessions.Kept()));

        var again = new TabSessions();
        again.Add(new KeptSessions(folder.File, Fail).Load());

        Assert.Equal(["Session 1", "Harbours"], again.Sessions.Select(session => session.Name));
        Assert.Equal("Session 1", again.Current.Name);
        var kept = again.Sessions[1];
        Assert.Equal(["a", "Night ferries", "c"], kept.Tabs.Select(tab => tab.Name));
        Assert.Equal(Site + "b", kept.Showing.Link);
        Assert.All(kept.Tabs, tab => Assert.Equal(TabState.Unread, tab.State));
        Assert.DoesNotContain("181", File.ReadAllText(folder.File), StringComparison.Ordinal); // where it was, not what was on it
    }

    [Fact]
    public void NothingIsWrittenUntilASessionIsKept()
    {
        using var folder = new Folder();
        var kept = new KeptSessions(folder.File, Fail);
        Assert.Empty(kept.Load());
        Assert.Null(kept.Save(new TabSessions().Kept()));
        Assert.False(File.Exists(folder.File));
    }

    [Fact]
    public void AFileEditedByHandGivesTheSessionsThatAreWhole()
    {
        using var folder = new Folder();
        File.WriteAllText(folder.File, """
            [{ "name": "No tabs" }, null, { "name": "Empty", "tabs": [], "showing": 7 }, { "name": "No search", "tabs": [{ "link": "x" }] }]
            """);
        var sessions = new TabSessions();
        sessions.Add(new KeptSessions(folder.File, Fail).Load());

        Assert.Equal(["Session 1", "Empty"], sessions.Sessions.Select(session => session.Name));
        Assert.True(Assert.Single(sessions.Sessions[1].Tabs).IsBlank);
    }

    [Fact]
    public void AFileThatCantBeOpenedIsLeftAsItIs()
    {
        using var folder = new Folder();
        File.WriteAllText(folder.File, "[]");
        var told = 0;
        var kept = new KeptSessions(folder.File, (_, _) => told++);
        using (new FileStream(folder.File, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Empty(kept.Load());

        Assert.Equal(1, told);
        Assert.NotNull(kept.Save([new KeptSession("Harbours", [], 0)]));
        Assert.Equal("[]", File.ReadAllText(folder.File));
    }

    private static void Fail(string what, Exception why) => Assert.Fail($"{what}: {why}");

    /// <summary>A session with tabs at a, b and c, c showing.</summary>
    private static (TabSessions Sessions, BrowserTab A, BrowserTab B, BrowserTab C) Three()
    {
        var sessions = new TabSessions();
        var (a, b, c) = (sessions.Showing, sessions.NewTab(), sessions.NewTab());
        foreach (var (tab, name) in new[] { (a, "a"), (b, "b"), (c, "c") })
            tab.Open(Site + name, name);
        return (sessions, a, b, c);
    }

    private sealed class View : ITabView
    {
        public bool Closed { get; private set; }

        public void ReadAgain()
        {
        }

        public void Close() => Closed = true;
    }

    private sealed class Folder : IDisposable
    {
        private readonly string _path = Directory.CreateTempSubdirectory().FullName;

        public string File => Path.Combine(_path, "sessions.json");

        public void Dispose() => Directory.Delete(_path, recursive: true);
    }
}
