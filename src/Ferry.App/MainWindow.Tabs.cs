using System.Collections.ObjectModel;
using Ferry.App.Pages;
using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Core.Browse;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace Ferry.App;

/// <summary>
/// The Search page's tabs, listed under it in the sidebar on every page (docs/mocks/browser-tabs.html): going to one, opening,
/// closing and reordering them, changing session, and their keys.
/// </summary>
public sealed partial class MainWindow
{
    private const string NotKept = "The session isn't kept";

    private readonly ObservableCollection<BrowserTabViewModel> _sideTabs = [];
    private readonly SolidColorBrush _noFill = new(Colors.Transparent);
    private BrowserTab? _shownTab; // the one last scrolled to
    private bool _draggingTab; // the list is the drag's until it is done

    /// <summary>The tabs under Search as they are now, with the one showing marked while the Search page shows.</summary>
    private void UpdateTabs()
    {
        var shown = BrowserItem.Visibility;
        (SessionLine.Visibility, TabList.Visibility, NewTabLine.Visibility) = (shown, shown, shown);
        if (shown != Visibility.Visible || _draggingTab)
            return;
        var browsing = ContentFrame.Content is BrowserPlace;
        // the tab showing has the fill then, and Search above it only the ink
        if (browsing)
            BrowserItem.BorderBrush = _noFill;
        else
            BrowserItem.ClearValue(Control.BorderBrushProperty);

        var session = _app.Tabs.Sessions.Current;
        var tabCount = BrowserTabViewModel.Count(session.Tabs.Count, "tab");
        SessionGlyph.Glyph = TabMenus.GlyphOf(session);
        SessionName.Text = session.Name;
        SessionCount.Text = $"{session.Tabs.Count:N0}";
        AutomationProperties.SetName(SessionLine, $"Session: {session.Name}, {tabCount}");
        ToolTipService.SetToolTip(SessionLine, $"Session: {session.Name}, {tabCount}");

        var known = _sideTabs.ToDictionary(row => row.Tab);
        _sideTabs.MatchTo([.. session.Tabs.Select(tab => known.GetValueOrDefault(tab) ?? new BrowserTabViewModel(tab, _app.Tabs))]);
        foreach (var row in _sideTabs)
        {
            row.Refresh(browsing && row.Tab == session.Showing, _compact);
            if (TabList.ContainerFromItem(row) is { } container)
                AutomationProperties.SetName(container, row.ToString());
        }
        if (_shownTab == session.Showing)
            return;
        _shownTab = session.Showing;
        TabList.ScrollIntoView(_sideTabs.First(row => row.Tab == session.Showing));
    }

    /// <summary>What has the fill for a place: with the Search page showing, the row of its tab.</summary>
    private FrameworkElement FilledFor(RadioButton place) =>
        place == BrowserItem && ContentFrame.Content is BrowserPlace && _sideTabs.FirstOrDefault(row => row.IsShowing) is { } showing
        && TabList.ContainerFromItem(showing) is FrameworkElement row ? row : place;

    /// <summary>In a narrow window only the icons of the session, its tabs and New tab are left.</summary>
    private void LayOutTabs()
    {
        SessionLine.Padding = NewTabLine.Padding = new Thickness(_compact ? 10 : 12, 0, _compact ? 10 : 12, 0);
        var words = Wide(true);
        (SessionName.Visibility, SessionCount.Visibility, SessionChevron.Visibility, NewTabText.Visibility) = (words, words, words, words);
        UpdateTabs();
    }

    /// <summary>To a tab, wherever the window is.</summary>
    public void ShowTab(BrowserTab tab)
    {
        _app.Tabs.Sessions.Show(tab);
        ShowTabs(looking: true);
    }

    /// <summary>The Tabs page: every tab of a session, and the sessions.</summary>
    public void ShowTabs()
    {
        if (BrowserItem.Visibility == Visibility.Visible)
            GoTo(BrowserItem, typeof(TabsPage), null);
    }

    /// <summary>The Search page, at the tab that shows.</summary>
    /// <param name="looking">the tab was chosen: what is new in it is read</param>
    private void ShowTabs(bool looking)
    {
        if (ContentFrame.Content is not BrowserPlace)
            ShowBrowser();
        else if (looking && ((BrowserPlace)ContentFrame.Content).Showing is { IsLoaded: true } page)
            page.Look(); // one shown only now looks as it loads
    }

    public void NewTab()
    {
        _app.Tabs.Sessions.NewTab();
        ShowTabs(looking: false);
    }

    public void ReopenTab()
    {
        if (!_app.Tabs.Sessions.CanReopen)
            return;
        _app.Tabs.Sessions.Reopen();
        ShowTabs(looking: false);
    }

    public void CopyTabLink(string link)
    {
        if (!ClipboardText.TryCopy(link))
            _ = Dialogs.ShowErrorAsync(Root.XamlRoot, "Couldn't copy the link", ClipboardText.Held);
    }

    public void NewSession()
    {
        _app.Tabs.Sessions.NewSession();
        ShowTabs(looking: false);
    }

    /// <summary>A session on the Search page, at the tab it was left at. Only that one is read.</summary>
    public void UseSession(TabSession session)
    {
        _app.Tabs.Sessions.Use(session);
        ShowTabs(looking: true);
    }

    /// <summary>Keep a session under a name, saying what is then written down; or give a kept one another name.</summary>
    public async void KeepSession(TabSession session)
    {
        var wasKept = session.IsKept;
        var name = await Dialogs.AskAsync(Root.XamlRoot, wasKept ? "Rename this session" : "Keep this session", "Name", wasKept ? session.Name : "", wasKept ? "Rename" : "Keep",
            wasKept
                ? "Its tabs stay as they are."
                : "Its links, their albums' names and its searches are written to this PC, readable in Ferry's folder, until you delete the session. What was on the pages is not.",
            TabSessions.LongestName);
        if (name is null)
            return;
        _app.Tabs.Sessions.Keep(session, name);
        if (_app.Tabs.Save() is not { } why)
            return;
        if (!wasKept)
            _app.Tabs.Sessions.StopKeeping(session); // or it would say it is kept
        await Dialogs.ShowErrorAsync(Root.XamlRoot, wasKept ? "The new name isn't written down" : NotKept, why);
    }

    public void StopKeepingSession(TabSession session)
    {
        _app.Tabs.Sessions.StopKeeping(session);
        SaveSessions();
    }

    /// <summary>Close a session, or delete a kept one, once that is confirmed: its tabs can't be brought back.</summary>
    public async void RemoveSession(TabSession session)
    {
        var (verb, button) = session.IsKept ? ("Delete", "Delete") : ("Close", "Close session");
        var tabs = session.Tabs.Count == 1 ? "Its tab closes" : $"Its {session.Tabs.Count:N0} tabs close";
        if (!await Dialogs.ConfirmAsync(Root.XamlRoot, $"{verb} {session.Name}?", $"{tabs} and can't be brought back. Files and watched albums stay.",
                button, "Cancel", primaryIsDefault: false, tone: DialogTone.Danger))
            return;
        _app.Tabs.Sessions.Remove(session);
        SaveSessions();
    }

    /// <summary>What was to go from the file goes now, and if it can't, that is said.</summary>
    private void SaveSessions()
    {
        if (_app.Tabs.Save() is { } why)
            _ = Dialogs.ShowErrorAsync(Root.XamlRoot, "The kept sessions' file wasn't changed", why);
    }

    private void OnSessionLine(object sender, RoutedEventArgs e) => TabMenus.ForSessions(_app, this).ShowAt(SessionLine);

    private void OnNewTab(object sender, RoutedEventArgs e) => NewTab();

    private void OnTabClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is BrowserTabViewModel row)
            ShowTab(row.Tab);
    }

    private static void OnTabContainer(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is not BrowserTabViewModel row)
            return;
        if (args.InRecycleQueue)
        {
            row.SetPointer(false); // gone from under the pointer: no leaving it to say so
            row.SetKeyboard(false);
            return;
        }
        AutomationProperties.SetName(args.ItemContainer, row.ToString());
    }

    private void OnCloseTab(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row)
            _app.Tabs.Sessions.Close(row.Tab);
    }

    private void OnTabEntered(object sender, PointerRoutedEventArgs e) => RowOf(sender)?.SetPointer(true);

    private void OnTabExited(object sender, PointerRoutedEventArgs e) => RowOf(sender)?.SetPointer(false);

    /// <summary>The middle button closes a tab.</summary>
    private void OnTabPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(null).Properties.IsMiddleButtonPressed || RowOf(sender) is not { } row)
            return;
        e.Handled = true;
        _app.Tabs.Sessions.Close(row.Tab);
    }

    /// <summary>Right-click, or the menu key with a tab focused.</summary>
    private void OnTabListMenu(UIElement sender, ContextRequestedEventArgs args)
    {
        if (RowOf(args.OriginalSource) is not { } row || TabList.ContainerFromItem(row) is not FrameworkElement container)
            return;
        args.Handled = true;
        var menu = TabMenus.ForTab(_app, this, row.Tab);
        if (args.TryGetPosition(container, out var point))
            menu.ShowAt(container, point);
        else
            menu.ShowAt(container);
    }

    private void OnTabListKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Delete || RowOf(e.OriginalSource) is not { } row)
            return;
        e.Handled = true;
        _app.Tabs.Sessions.Close(row.Tab);
    }

    // the close button shows for the keyboard too; a click also leaves the focus there, which isn't asking for it
    private void OnTabListGotFocus(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is ListViewItem { FocusState: FocusState.Keyboard, Content: BrowserTabViewModel row })
            row.SetKeyboard(true);
    }

    private void OnTabListLostFocus(object sender, RoutedEventArgs e) => RowOf(e.OriginalSource)?.SetKeyboard(false);

    private void OnTabsDragged(object sender, DragItemsStartingEventArgs e) => _draggingTab = true;

    private void OnTabsDropped(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        _draggingTab = false;
        // the drag had the pointer: the rows it left weren't told, and would keep their fill and close button
        foreach (var row in _sideTabs)
        {
            row.SetPointer(false);
            if (TabList.ContainerFromItem(row) is Control container)
                VisualStateManager.GoToState(container, "Normal", useTransitions: false);
        }
        _app.Tabs.Sessions.Arrange(_app.Tabs.Sessions.Current, [.. _sideTabs.Select(row => row.Tab)]);
        UpdateTabs(); // what changed meanwhile
    }

    /// <summary>The row an element in the list belongs to.</summary>
    private static BrowserTabViewModel? RowOf(object? element)
    {
        for (var at = element as DependencyObject; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (at is ListViewItem item)
                return item.Content as BrowserTabViewModel;
        }
        return null;
    }

    /// <summary>
    /// The tabs' keys, on every page, before the control with the focus sees them, as Ctrl+Tab would otherwise move the focus.
    /// Closing is only for a tab that is in view. Held down, only going from tab to tab repeats.
    /// </summary>
    private void OnTabKey(object sender, KeyRoutedEventArgs e)
    {
        if (!IsDown(VirtualKey.Control) || IsDown(VirtualKey.Menu) || Body.Visibility != Visibility.Visible || BrowserItem.Visibility != Visibility.Visible
            || ClosingOverlay.Visibility == Visibility.Visible)
            return; // Ctrl with Alt is AltGr, which types
        var browsing = ContentFrame.Content is BrowserPlace;
        var tabs = _app.Tabs.Sessions;
        Action? run = (e.Key, IsDown(VirtualKey.Shift)) switch
        {
            (VirtualKey.T, false) => NewTab,
            (VirtualKey.T, true) => ReopenTab,
            (VirtualKey.W, false) when browsing => () => tabs.Close(tabs.Showing),
            (VirtualKey.A, true) => ShowTabs,
            // from another page, to the tab that shows before going from it
            (VirtualKey.Tab, var back) => () => ShowTab(browsing ? tabs.Beside(back ? -1 : 1) : tabs.Showing),
            ( >= VirtualKey.Number1 and <= VirtualKey.Number9, false) => () => ShowTabAt(e.Key - VirtualKey.Number1),
            _ => null,
        };
        if (run is null)
            return;
        e.Handled = true;
        CloseCommands();
        if (!e.KeyStatus.WasKeyDown || e.Key == VirtualKey.Tab)
            run();

        void ShowTabAt(int index)
        {
            const int Last = 8; // Ctrl+9 is the last one, however many there are
            var list = tabs.Current.Tabs;
            if (index == Last)
                ShowTab(list[^1]);
            else if (index < list.Count)
                ShowTab(list[index]);
        }
    }

    private static bool IsDown(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
}
