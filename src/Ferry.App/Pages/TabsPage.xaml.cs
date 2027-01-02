using System.Collections.ObjectModel;
using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Core.Browse;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Ferry.App.Pages;

/// <summary>
/// The Browser's tabs as cards, a session at a time, over the tab that shows, which Escape goes
/// back to. Looking into another session reads nothing: that waits until it is opened.
/// </summary>
public sealed partial class TabsPage : Page
{
    // a session's chip is no wider than this, whatever its name
    private const double LongestChip = 260;

    // a card is its cell less its margin (5 a side); its picture is inside its edge (4 a side), over its name and facts
    private const double MinCard = 196;
    private const double MinNarrowCard = 150;
    private const double Margins = 10;
    private const double Edge = 4;
    private const double TextHeight = 58;

    private readonly AppServices _app = App.Services;
    private readonly TabSessions _sessions = App.Services.Tabs.Sessions;
    private readonly ObservableCollection<BrowserTabViewModel> _cards = [];
    private readonly Dictionary<TabSession, RadioButton> _rows = [];
    private TabSession _viewing;
    private BrowserTab? _dragged; // the cards are the drag's until it is done
    private string _listed = ""; // the sessions as they were last listed

    public TabsPage()
    {
        _viewing = _sessions.Current;
        InitializeComponent();
        Cards.ItemsSource = _cards;
        Cards.ContainerContentChanging += OnCardContainer;
        BackKeys.Invoked += OnBackAccelerator;
        Loaded += (_, _) =>
        {
            _sessions.Changed += Refresh;
            Refresh();
            Focus(FocusState.Programmatic); // so Escape reaches it
        };
        Unloaded += (_, _) => _sessions.Changed -= Refresh;
        ActualThemeChanged += (_, _) => Refresh();
    }

    private void Refresh()
    {
        if (_dragged is not null)
            return;
        if (!_sessions.Sessions.Contains(_viewing))
            _viewing = _sessions.Current;
        ShowSessions();
        ShowSession();
        ShowCards();
    }

    /// <summary>The sessions, each as a chip. They are made again only when it says something else, so the one with the focus keeps it.</summary>
    private void ShowSessions()
    {
        var sessions = _sessions.Sessions;
        var listed = string.Join('\n', sessions.Select(session => $"{session.IsKept} {session.Tabs.Count} {HasNew(session)} {session.Name}"));
        if (listed != _listed || !sessions.All(_rows.ContainsKey))
        {
            _listed = listed;
            _rows.Clear();
            SessionItems.Children.Clear();
            foreach (var session in sessions)
                SessionItems.Children.Add(_rows[session] = ChipFor(session));
        }
        foreach (var (session, row) in _rows)
            row.IsChecked = session == _viewing;
        SessionHint.Visibility = sessions.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool HasNew(TabSession session) => session.Tabs.Any(tab => tab.NewFiles > 0);

    private RadioButton ChipFor(TabSession session)
    {
        var layout = new Grid { ColumnSpacing = 8 };
        for (var column = 0; column < 4; column++)
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.Children.Add(new FontIcon { Glyph = TabMenus.GlyphOf(session), FontSize = 16 });
        var name = new TextBlock { Text = session.Name, MaxWidth = LongestChip - 90, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        Grid.SetColumn(name, 1);
        layout.Children.Add(name);
        if (HasNew(session))
        {
            var dot = new Ellipse { Width = 6, Height = 6, VerticalAlignment = VerticalAlignment.Center, Fill = ThemeBrushes.Get(ThemeBrushes.Accent, ActualTheme) };
            Grid.SetColumn(dot, 2);
            layout.Children.Add(dot);
        }
        var count = new TextBlock { Text = $"{session.Tabs.Count:N0}", Style = (Style)Application.Current.Resources["CaptionFaintStyle"], VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(count, 3);
        layout.Children.Add(count);

        var row = new RadioButton
        {
            Style = (Style)Application.Current.Resources["SegmentItemStyle"],
            GroupName = "TabSessions",
            Content = layout,
            AllowDrop = true,
            MaxWidth = LongestChip,
            Tag = session,
        };
        AutomationProperties.SetName(row, string.Join(", ", new[]
        {
            session.Name,
            BrowserTabViewModel.Count(session.Tabs.Count, "tab"),
            HasNew(session) ? "new files" : null,
        }.OfType<string>()));
        ToolTipService.SetToolTip(row, session.Name);
        row.Click += (_, _) => View(session);
        row.DragOver += OnSessionDragOver;
        row.Drop += OnSessionDrop;
        return row;
    }

    /// <summary>Look into a session, without going to it.</summary>
    private void View(TabSession session)
    {
        _viewing = session;
        FindBox.Text = "";
        Refresh();
    }

    /// <summary>The session looked into: its name, what there is to say about it, and what can be done with it.</summary>
    private void ShowSession()
    {
        var here = _viewing == _sessions.Current;
        BackText.Text = _app.Tabs.NameOf(_sessions.Showing);
        AutomationProperties.SetName(BackButton, $"Back to {BackText.Text}");
        SessionTitle.Text = _viewing.Name;
        ToolTipService.SetToolTip(SessionTitle, _viewing.Name);
        NewTabButton.Visibility = here ? Visibility.Visible : Visibility.Collapsed;
        KeepButton.Visibility = here && !_viewing.IsKept ? Visibility.Visible : Visibility.Collapsed;
        OpenButton.Visibility = here ? Visibility.Collapsed : Visibility.Visible;

        SessionFacts.Text = string.Join(", ", new[]
        {
            BrowserTabViewModel.Count(_viewing.Tabs.Count, "tab"),
            _viewing.Tabs.Sum(tab => tab.NewFiles) is var added and > 0 ? BrowserTabViewModel.Count(added, "new file") : null,
            here ? "in the Browser now" : null,
            _viewing.IsKept ? "kept on this PC" : "goes when Ferry quits",
        }.OfType<string>());
    }

    private void ShowCards()
    {
        var words = FindBox.Text.Trim();
        var known = _cards.ToDictionary(card => card.Tab);
        _cards.MatchTo([.. _viewing.Tabs
            .Where(tab => _app.Tabs.NameOf(tab).Contains(words, StringComparison.CurrentCultureIgnoreCase))
            .Select(tab => known.GetValueOrDefault(tab) ?? new BrowserTabViewModel(tab, _app.Tabs))]);
        foreach (var card in _cards)
        {
            card.Refresh(card.Tab == _viewing.Showing);
            if (Cards.ContainerFromItem(card) is { } container)
                AutomationProperties.SetName(container, Words(card));
        }
        Cards.CanReorderItems = words.Length == 0; // among only some of them, a place says nothing
        NoMatch.Text = $"No tabs match “{words}”.";
        NoMatch.Visibility = _cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Words(BrowserTabViewModel card) => $"{card}, {card.Facts}";

    private void OnFindChanged(object sender, TextChangedEventArgs e) => ShowCards();

    private void OnCardClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is BrowserTabViewModel card)
            App.Window?.ShowTab(card.Tab);
    }

    private static void OnCardContainer(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is not BrowserTabViewModel card)
            return;
        if (args.InRecycleQueue)
            card.SetPointer(false); // gone from under the pointer: no leaving it to say so
        else
            AutomationProperties.SetName(args.ItemContainer, Words(card));
    }

    private void OnCardEntered(object sender, PointerRoutedEventArgs e) => CardOf(sender)?.SetPointer(true);

    private void OnCardExited(object sender, PointerRoutedEventArgs e) => CardOf(sender)?.SetPointer(false);

    private void OnCloseCard(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is { } card)
            _sessions.Close(card.Tab);
    }

    /// <summary>Right-click, or the menu key with a card focused.</summary>
    private void OnCardMenu(UIElement sender, ContextRequestedEventArgs args)
    {
        if (App.Window is not { } window || CardOf(args.OriginalSource) is not { } card || Cards.ContainerFromItem(card) is not FrameworkElement container)
            return;
        args.Handled = true;
        var menu = TabMenus.ForTab(_app, window, card.Tab);
        if (args.TryGetPosition(container, out var point))
            menu.ShowAt(container, point);
        else
            menu.ShowAt(container);
    }

    /// <summary>The card an element in the grid belongs to.</summary>
    private static BrowserTabViewModel? CardOf(object? element)
    {
        for (var at = element as DependencyObject; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (at is GridViewItem item)
                return item.Content as BrowserTabViewModel;
        }
        return null;
    }

    private void OnCardsDragged(object sender, DragItemsStartingEventArgs e)
    {
        _dragged = (e.Items.FirstOrDefault() as BrowserTabViewModel)?.Tab;
        e.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private void OnCardsDropped(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        _dragged = null;
        if (Cards.CanReorderItems)
            _sessions.Arrange(_viewing, [.. _cards.Select(card => card.Tab)]);
        Refresh(); // what changed meanwhile, such as the tab going to another session
    }

    /// <summary>A card over a session, or over New session, which it can be dropped on.</summary>
    private void OnSessionDragOver(object sender, DragEventArgs e)
    {
        var to = (sender as FrameworkElement)?.Tag as TabSession;
        if (_dragged is null || to == _viewing)
            return;
        e.AcceptedOperation = DataPackageOperation.Move;
        e.DragUIOverride.Caption = to is null ? "Move to a new session" : $"Move to {to.Name}";
    }

    private void OnSessionDrop(object sender, DragEventArgs e)
    {
        if (_dragged is { } tab)
            _sessions.MoveTo(tab, (sender as FrameworkElement)?.Tag as TabSession);
    }

    private void OnNewSession(object sender, RoutedEventArgs e) => App.Window?.NewSession();

    private void OnNewTab(object sender, RoutedEventArgs e) => App.Window?.NewTab();

    private void OnKeep(object sender, RoutedEventArgs e) => App.Window?.KeepSession(_viewing);

    private void OnOpenSession(object sender, RoutedEventArgs e) => App.Window?.UseSession(_viewing);

    private void OnMore(object sender, RoutedEventArgs e)
    {
        if (App.Window is { } window)
            TabMenus.ForSession(window, _viewing).ShowAt(MoreButton);
    }

    private void OnBack(object sender, RoutedEventArgs e) => App.Window?.ShowBrowser();

    private static void OnBackAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        App.Window?.ShowBrowser();
    }

    /// <summary>Escape empties the find box first, then goes back to the tab that shows. Delete closes the card focused.</summary>
    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled)
            return;
        if (e.Key == VirtualKey.Delete && CardOf(e.OriginalSource) is { } card)
        {
            e.Handled = true;
            _sessions.Close(card.Tab);
        }
        else if (e.Key is VirtualKey.Escape or VirtualKey.GoBack)
        {
            e.Handled = true;
            if (FindBox.Text.Length > 0)
                FindBox.Text = "";
            else
                App.Window?.ShowBrowser();
        }
    }

    /// <summary>As many cards a row as fit, as wide as fills it; in a narrow window the page's edges come in, and the actions get a row of their own.</summary>
    private void OnCardsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < PageEdges.NarrowWidth;
        Cards.Padding = narrow ? new Thickness(7, 0, 11, 16) : new Thickness(19, 0, 27, 32);
        Grid.SetRow(Actions, narrow ? 1 : 0);
        Grid.SetColumn(Actions, narrow ? 0 : 1);
        Grid.SetColumnSpan(SessionSays, narrow ? 2 : 1);
        SizeCards();
    }

    private void SizeCards()
    {
        if (Cards.ItemsPanelRoot is not ItemsWrapGrid grid)
        {
            DispatcherQueue.TryEnqueue(SizeWhenThere); // its panel comes with the first cards
            return;
        }
        var width = Cards.ActualWidth - Cards.Padding.Left - Cards.Padding.Right;
        var least = (Cards.ActualWidth < PageEdges.NarrowWidth ? MinNarrowCard : MinCard) + Margins;
        var cell = Math.Floor(width / Math.Max(1, (int)(width / least)));
        if (cell <= 0 || cell == grid.ItemWidth)
            return;
        grid.ItemWidth = cell;
        grid.ItemHeight = Math.Ceiling((cell - Margins - 2 * Edge) * 10 / 16) + Edge + TextHeight + Margins;

        void SizeWhenThere()
        {
            if (Cards.ItemsPanelRoot is ItemsWrapGrid)
                SizeCards();
        }
    }
}
