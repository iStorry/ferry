using Ferry.App.Services;
using Ferry.Core.Queue;
using Ferry.Core.Settings;
using Ferry.Plugins.RemoteQueues;
using Ferry.Plugins.Server;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace Ferry.App;

/// <summary>The sidebar: how the queue is going, what goes on in each place, and in its foot where downloads run.</summary>
public sealed partial class MainWindow
{
    // narrower than this, the sidebar is icons only
    private const double SidebarWidth = 900;
    private const double WideSidebar = 248;
    private const double CompactSidebar = 64;
    // lower than this, how the queue is going would leave no room for the places
    private const double GoingHeight = 600;
    // the same, with the Search page and its tabs among them
    private const double GoingHeightWithTabs = 740;
    // a place's own, with the gap after it
    private const double PlaceHeight = 44;
    // the sidebar's line on the queue, as a speed and as words
    private const double SpeedSize = 32;
    private const double SaidSize = 24;

    private readonly DriveRoom _room = new();
    private bool _compact;
    private RadioButton? _place; // the one marked

    /// <summary>The sidebar says how the queue is going, so the Downloads page needn't.</summary>
    public bool SaysGoing { get; private set; }

    public event Action? SaysGoingChanged;

    /// <summary>What plugins add to the window is there while they offer it: the Search page while one has a site to browse, the Library while one looks titles up, the server's files while there is a server.</summary>
    private void UpdatePlugins()
    {
        var browse = _app.Browse.IsOffered;
        BrowserItem.Visibility = browse ? Visibility.Visible : Visibility.Collapsed;
        CommandBox.PlaceholderText = _app.IsDecoy ? "Paste links" : browse ? "Paste a link, search or run a command" : "Paste a link or run a command";
        AutomationProperties.SetName(CommandBox, CommandBox.PlaceholderText);
        if (!browse && BrowserItem.IsChecked == true)
            ShowDownloads();
        var library = _app.LibraryPlugin is not null;
        LibraryItem.Visibility = library ? Visibility.Visible : Visibility.Collapsed;
        if (!library && LibraryItem.IsChecked == true)
            ShowDownloads();
        var files = _app.ServerFiles.IsOffered;
        FilesItem.Visibility = files ? Visibility.Visible : Visibility.Collapsed;
        if (!files && FilesItem.IsChecked == true)
            ShowDownloads();
        var plugins = PluginCatalog.CountOn(_app.Settings);
        PluginsCount.Text = plugins > 0 ? $"{plugins} on" : ""; // none is how it starts, and nothing to count
        AutomationProperties.SetName(PluginsItem, plugins > 0 ? $"Plugins, {plugins} on" : "Plugins");
        UpdateWatchBadge();
        UpdateAddedLabel();
        UpdateTabs();
        FitGoing(new Windows.Foundation.Size(Root.ActualWidth, Root.ActualHeight)); // before the first layout that is nothing, and OnRootSizeChanged follows
    }

    /// <summary>The fill of the place that is marked comes from the one before.</summary>
    private void SlideTo(RadioButton place)
    {
        if (_place is { } before && before != place)
            Motion.Slide(FilledFor(before), place, "Selected");
        _place = place;
    }

    private void UpdateWatchBadge()
    {
        var added = BrowserItem.Visibility == Visibility.Visible ? _app.Browse.Watcher.Albums.Sum(album => album.NewFiles) : 0;
        WatchBadge.Value = added;
        WatchBadge.Visibility = Wide(added > 0);
        WatchDot.Visibility = added > 0 && _compact ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(BrowserItem, added > 0 ? $"Search, {added} new in watched albums" : "Search");
    }

    /// <summary>The heading over what plugins add, while there is any; a line for it in a narrow window.</summary>
    private void UpdateAddedLabel()
    {
        var any = new[] { BrowserItem, LibraryItem, ServerItem, FilesItem }.Any(item => item.Visibility == Visibility.Visible);
        AddedLabel.Visibility = Wide(any);
        AddedLine.Visibility = any && _compact ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateUpdateLine()
    {
        var ready = _app.Updater.State == UpdateState.Available && _app.Updater.Available is not null;
        UpdateLine.Visibility = Wide(ready);
        if (_app.Updater.Available is { } release)
            UpdateText.Text = $"Ferry {release.Version.ToString(3)} is ready";
    }

    private void OnUpdateLine(object sender, RoutedEventArgs e) => ShowAbout();

    /// <summary>Whether what belongs in the wide sidebar shows: when it has something to say, and there is room.</summary>
    private Visibility Wide(bool show) => show && !_compact ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>How the queue is going, in the sidebar while every place still fits under it.</summary>
    private void FitGoing(Windows.Foundation.Size size)
    {
        var needed = (BrowserItem.Visibility == Visibility.Visible ? GoingHeightWithTabs : GoingHeight) + (FilesItem.Visibility == Visibility.Visible ? PlaceHeight : 0);
        var says = size.Width >= SidebarWidth && size.Height >= needed;
        if (says == SaysGoing)
            return;
        SaysGoing = says;
        ShowGoing();
        SaysGoingChanged?.Invoke();
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var compact = e.NewSize.Width < SidebarWidth;
        FitGoing(e.NewSize);
        PlaceCommands();
        if (compact == _compact)
            return;
        _compact = compact;
        var width = new GridLength(compact ? CompactSidebar : WideSidebar);
        SideColumn.Width = width;
        TitleText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        foreach (var place in new[] { DownloadsItem, BrowserItem, LibraryItem, ServerItem, FilesItem, PluginsItem, SettingsItem, AboutItem })
        {
            // with its word beside it, it needs no tooltip to say it again
            ToolTipService.SetToolTip(place, compact ? place.Tag : null);
            place.Padding = new Thickness(compact ? 10 : 12, 0, compact ? 10 : 12, 0);
            if (place.Content is not Grid row)
                continue;
            foreach (var word in row.Children.OfType<FrameworkElement>().Where(part => Grid.GetColumn(part) == 1))
                word.Visibility = Wide(true);
        }
        PluginsCount.Visibility = Wide(true);
        WhereCard.Padding = compact ? new Thickness(10, 12, 10, 12) : new Thickness(12, 8, 12, 8);
        WhereLines.Visibility = Wide(true);
        UpdateProgress();
        UpdateWatchBadge();
        UpdateAddedLabel();
        UpdateUpdateLine();
        UpdateModeLine();
        LayOutTabs();
    }

    /// <summary>
    /// The queue's progress outside the Downloads page too: on the taskbar button, and in the sidebar, as a ring around
    /// Downloads with the active count, or the files that need the user.
    /// </summary>
    private void UpdateProgress()
    {
        var items = _app.Queue.Queue?.Items ?? [];
        var fraction = QueueTotals.Fraction(items, _app.Settings.Mode == DownloadMode.Server);
        var busy = items.Any(QueueBatch.IsBusy);
        if (busy)
            Taskbar.Show(Taskbar.State.Normal, fraction);
        else if (items.Any(i => i.State == QueueState.Paused))
            Taskbar.Show(Taskbar.State.Paused, fraction);
        else
            Taskbar.Show(Taskbar.State.None);
        ShowGoing();
        KeepAwake.Follow(_app.Settings.Boolean(SettingKey.KeepAwake) && (_app.Queue.ComesHere(items) || _app.ServerFiles.Active > 0));
        QueueRing.Value = fraction;
        QueueRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        DownloadsGlyph.FontSize = busy ? 12 : 16;
        var active = items.Count(i => i.IsActive);
        var failed = items.Count(i => i.State == QueueState.Failed);
        DownloadsCount.Text = (failed > 0 ? failed : active).ToString(System.Globalization.CultureInfo.CurrentCulture);
        DownloadsCount.FontWeight = failed > 0 ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        DownloadsCount.Foreground = ThemeBrushes.Get(failed > 0 ? ThemeBrushes.Critical : ThemeBrushes.Tertiary, Root.ActualTheme);
        DownloadsCount.Visibility = Wide(failed > 0 || active > 0);
        DownloadsDot.Visibility = failed > 0 && _compact ? Visibility.Visible : Visibility.Collapsed;
        var parts = new[] { active > 0 ? $"{active} active" : null, failed > 0 ? $"{failed} failed" : null }.OfType<string>();
        AutomationProperties.SetName(DownloadsItem, string.Join(", ", parts.Prepend("Downloads")));
    }

    /// <summary>How fast, or what the queue is doing instead, and what is left. With nothing in the queue there is nothing to say.</summary>
    private void ShowGoing()
    {
        var items = _app.Queue.Queue?.Items ?? [];
        var offline = _app.Queue.Status == ModeStatus.Offline;
        var says = SaysGoing && _sessionStarted && (offline || items.Count > 0);
        Going.Visibility = says ? Visibility.Visible : Visibility.Collapsed;
        if (!says)
            return;
        if (offline)
        {
            (GoingFigure.FontSize, GoingFigure.Text, GoingUnit.Text, GoingWords.Text) = (SaidSize, "No word", "", $"From {_app.Queue.WhereDisplay}, which keeps downloading");
            return;
        }
        var headline = QueueHeadline.Of(_app, items);
        var (figure, unit, words) = headline.Say();
        (GoingFigure.FontSize, GoingFigure.Text, GoingUnit.Text, GoingWords.Text) = (unit.Length > 0 ? SpeedSize : SaidSize, figure, unit, words);
        ToolTipService.SetToolTip(GoingWords, headline.Note.Length > 0 ? headline.Note : null);
    }

    private void OnWhereCardClick(object sender, RoutedEventArgs e) => ShowWhere();

    /// <summary>Where downloads run, up close: the server's page when there is a server to show; else where this is chosen.</summary>
    private void ShowWhere()
    {
        if (_app.Queue.Where == DownloadPlace.RemoteQueue)
            ShowPlugin(RemoteQueuesPlugin.Plugin.Name);
        else if (_app.Queue.Status is not (ModeStatus.Local or ModeStatus.NotSetUp))
            Show(ServerItem, new EntranceNavigationTransitionInfo());
        else if (_app.Settings.ServerSupportIsOn)
            ShowServerPlugin();
        else
            ShowSettings();
    }

    /// <summary>
    /// The sidebar's foot: where downloads happen, how that is, and the room left there, with a dot in the colour of how it is or a
    /// spinner while that is changing. In a narrow window only its icon is left.
    /// </summary>
    private void UpdateModeLine()
    {
        if (!_sessionStarted)
            return;
        var queue = _app.Queue;
        var (title, detail, tone) = WhereWords(queue);
        var busy = queue.Status is ModeStatus.Connecting or ModeStatus.Reconnecting or ModeStatus.Disconnecting;
        var serverMode = _app.Settings.Mode == DownloadMode.Server;
        ServerItem.Visibility = serverMode ? Visibility.Visible : Visibility.Collapsed;
        if (!serverMode && ServerItem.IsChecked == true)
            ShowDownloads(); // back to this PC: that page has nothing to show
        UpdateAddedLabel();
        ShowRoom(queue);
        ModeTitle.Text = title;
        ModeDetail.Text = detail;
        ModeIcon.Glyph = Glyphs.For(queue.Where);
        ModeDot.Fill = ThemeBrushes.Get(tone, Root.ActualTheme);
        ModeDot.Visibility = !busy && tone != ThemeBrushes.Tertiary ? Visibility.Visible : Visibility.Collapsed;
        ModeSpinner.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ModeSpinner.IsActive = busy;
        ModeIcon.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(WhereCard, WhereTip(queue, title, detail));
        // in a narrow window the detail is hidden: a screen reader still hears it
        AutomationProperties.SetName(WhereCard, $"{title}, {detail}");
    }

    /// <summary>The card's words, and the colour of its dot: the tertiary one means there is nothing to mark.</summary>
    private (string Title, string Detail, string Tone) WhereWords(QueueHost queue) => queue.Status switch
    {
        ModeStatus.Connected => (queue.WhereDisplay, "Connected", ThemeBrushes.Accent),
        ModeStatus.Connecting => (queue.WhereDisplay, "Connecting…", ThemeBrushes.Tertiary),
        ModeStatus.Reconnecting => (queue.WhereDisplay, "Reconnecting…", ThemeBrushes.Tertiary),
        ModeStatus.Disconnecting => (queue.WhereDisplay, "Disconnecting…", ThemeBrushes.Tertiary),
        ModeStatus.Offline => (queue.WhereDisplay, "Not reachable", ThemeBrushes.Critical),
        ModeStatus.NotSetUp => ("No server set up", "Set one up in Plugins", ThemeBrushes.Critical),
        _ when queue.Where != DownloadPlace.RemoteQueue => ("This PC", Folders.Shorten(_app.Settings.DownloadFolder), ThemeBrushes.Tertiary),
        _ when HasRemoteProblem(queue) => (queue.WhereDisplay, "Not reachable", ThemeBrushes.Critical),
        _ => (queue.WhereDisplay, "Remote queue", ThemeBrushes.Tertiary),
    };

    /// <summary>A remote queue says what is wrong after its name; said without, all is well.</summary>
    private static bool HasRemoteProblem(QueueHost queue) => queue.StatusDetail.Length > queue.WhereDisplay.Length;

    /// <summary>Where downloads run, in a sentence, and why that isn't working if it isn't.</summary>
    private static string WhereTip(QueueHost queue, string title, string detail)
    {
        if (queue.Status == ModeStatus.NotSetUp)
            return $"{title}. {detail}.";
        var where = queue.Where switch
        {
            DownloadPlace.Server => $"Downloads run on {queue.WhereDisplay}, then come here.",
            DownloadPlace.RemoteQueue => $"Downloads run on {queue.WhereDisplay}.",
            _ => "Downloads run on this PC.",
        };
        return queue.Status == ModeStatus.Offline || (queue.Where == DownloadPlace.RemoteQueue && HasRemoteProblem(queue))
            ? $"{where} {queue.StatusDetail}"
            : where;
    }

    /// <summary>The room left where downloads land, here or as the server says it. A remote queue's isn't known.</summary>
    private void ShowRoom(QueueHost queue)
    {
        long? free = null;
        if (queue.Status == ModeStatus.Local && queue.Where == DownloadPlace.ThisPc)
        {
            _room.Refresh(_app.Settings.DownloadFolder);
            free = _room.Free;
        }
        else if (queue.Status == ModeStatus.Connected)
        {
            free = queue.ServerFreeBytes;
        }
        ModeFree.Visibility = Wide(free is not null);
        ModeFree.Text = free is { } room ? $"{Core.Text.Units.Size(room)} free" : "";
    }
}
