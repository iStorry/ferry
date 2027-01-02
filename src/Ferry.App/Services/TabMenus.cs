using Ferry.App.ViewModels;
using Ferry.Core.Browse;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Ferry.App.Services;

/// <summary>The menus of the Browser's tabs and sessions, the same in the sidebar and on the Tabs page (docs/mocks/browser-tabs.html).</summary>
public static class TabMenus
{
    public const string SessionGlyph = "\uE7C4";
    public const string KeptGlyph = "\uE841";
    private const string AddGlyph = "\uE710";

    public static string GlyphOf(TabSession session) => session.IsKept ? KeptGlyph : SessionGlyph;

    /// <summary>What can be done with a tab.</summary>
    public static MenuFlyout ForTab(AppServices app, MainWindow window, BrowserTab tab)
    {
        var (tabs, sessions) = (app.Tabs, app.Tabs.Sessions);
        var menu = new MenuFlyout();
        if (sessions.HolderOf(tab) is not { } session)
            return menu;
        menu.Items.Add(Item("Read again", "\uE72C", () => tabs.ReadAgain(tab)));
        menu.Items.Add(Item("Duplicate", "\uE8C8", () => tabs.Duplicate(tab)));
        if (tab.Link is { } link)
            menu.Items.Add(Item("Copy link", "\uE71B", () => window.CopyTabLink(link)));
        var move = new MenuFlyoutSubItem { Text = "Move to session", Icon = new FontIcon { Glyph = "\uE8DE" } };
        foreach (var other in sessions.Sessions.Where(other => other != session))
            move.Items.Add(Item(other.Name, GlyphOf(other), () => sessions.MoveTo(tab, other)));
        move.Items.Add(Item("New session", AddGlyph, () => sessions.MoveTo(tab, null)));
        menu.Items.Add(move);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Close", "\uE711", () => sessions.Close(tab), "Ctrl W"));
        menu.Items.Add(Item("Close the others", null, () => sessions.CloseOthers(tab), enabled: session.Tabs.Count > 1));
        menu.Items.Add(Item("Close those below", null, () => sessions.CloseBelow(tab), enabled: session.Tabs[^1] != tab));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Reopen closed tab", "\uE7A7", window.ReopenTab, "Ctrl Shift T", sessions.CanReopen));
        return menu;
    }

    /// <summary>The sessions to change to, and what can be done with the one in the Browser.</summary>
    public static MenuFlyout ForSessions(AppServices app, MainWindow window)
    {
        var sessions = app.Tabs.Sessions;
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        foreach (var session in sessions.Sessions)
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = session.Name,
                GroupName = "TabSessions",
                IsChecked = session == sessions.Current,
                KeyboardAcceleratorTextOverride = BrowserTabViewModel.Count(session.Tabs.Count, "tab"),
            };
            if (session.IsKept)
                item.Icon = new FontIcon { Glyph = KeptGlyph };
            item.Click += (_, _) => window.UseSession(session);
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        if (!sessions.Current.IsKept)
            menu.Items.Add(Item("Keep this session…", "\uE718", () => window.KeepSession(sessions.Current)));
        menu.Items.Add(Item("New session", AddGlyph, window.NewSession));
        menu.Items.Add(Item("All tabs", SessionGlyph, window.ShowTabs, "Ctrl Shift A"));
        return menu;
    }

    /// <summary>What else can be done with a session, on the Tabs page.</summary>
    public static MenuFlyout ForSession(MainWindow window, TabSession session)
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        if (session.IsKept)
        {
            menu.Items.Add(Item("Rename…", "\uE8AC", () => window.KeepSession(session)));
            menu.Items.Add(Item("Keep only until Ferry quits", "\uE77A", () => window.StopKeepingSession(session)));
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        menu.Items.Add(Item(session.IsKept ? "Delete session…" : "Close session…", "\uE74D", () => window.RemoveSession(session)));
        return menu;
    }

    private static MenuFlyoutItem Item(string text, string? glyph, Action click, string keys = "", bool enabled = true)
    {
        var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled, KeyboardAcceleratorTextOverride = keys };
        if (glyph is not null)
            item.Icon = new FontIcon { Glyph = glyph };
        item.Click += (_, _) => click();
        return item;
    }
}
