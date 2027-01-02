using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Core.Queue;
using Ferry.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Ferry.App.Pages;

/// <summary>The top of the page: how it is going, and what to do with no files or no server.</summary>
public sealed partial class DownloadsPage
{
    private QueueHeadline? _headline;

    private void UpdateStatus()
    {
        var status = _app.Queue.Status;
        SayRowsAgain();
        ShowWhere();
        OpenBrowserButton.Visibility = _app.Browse.IsOffered ? Visibility.Visible : Visibility.Collapsed;
        ShowLimit();
        ServerBar.IsOpen = status == ModeStatus.NotSetUp;
        QueueUnreadBar.IsOpen = _app.Queue.QueueUnread;
        var offline = status == ModeStatus.Offline;
        OfflineHero.Visibility = offline ? Visibility.Visible : Visibility.Collapsed;
        OfflineMark.ShowWaits(ActualTheme);
        OfflineWho.Text = $"{_app.Queue.WhereDisplay} can't be reached";
        OfflineDetail.Text = offline ? $"The server keeps downloading. What it finishes comes here once it answers. {_app.Queue.StatusDetail}" : "";
        ShowSections();
        UpdateTotals();
    }

    /// <summary>Where the files go, on the button that opens it.</summary>
    private void ShowWhere()
    {
        var folder = _context.DownloadFolder;
        ToolTipService.SetToolTip(HeroFolder, _context.Where == DownloadPlace.Server
            ? $"Open {folder}, where files come to from {_context.WhereDisplay}"
            : $"Open {folder}");
        // a remote queue's files stay on its machine
        HeroFolder.Visibility = _context.Where == DownloadPlace.RemoteQueue ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The queue as a whole: what is shown for how it stands, and the figures.</summary>
    private void UpdateTotals()
    {
        var items = AllItems();
        ShowQueueState(items);
        ShowFigures(items);
    }

    /// <summary>What only changes when a file comes, goes or changes state.</summary>
    private void ShowQueueState(List<QueueItem> items)
    {
        if (items.Count == 0)
        {
            // in server mode an empty list may only mean the queue hasn't come from the server yet
            (EmptyTitle.Text, EmptyDetail.Text) = OnServer && _app.Queue.Status == ModeStatus.NotSetUp
                ? ("No server yet", "Links you add now wait until one is set up.")
                : OnServer && Queue is null
                ? ("Getting your queue", "It shows here once the server answers; the server keeps downloading meanwhile.")
                : _app.Browse.IsOffered
                    ? ("Nothing to carry", "Paste links in the box at the top (Ctrl+K), drop links or a .txt of them here, or find albums in the Browser.")
                    : ("Nothing to carry", "Paste links in the box at the top (Ctrl+K), or drop links or a .txt of them here.");
        }
        var offline = _app.Queue.Status == ModeStatus.Offline;
        EmptyState.Visibility = items.Count == 0 && !offline ? Visibility.Visible : Visibility.Collapsed;
        // with the server away there is nothing to say of how it goes, or to do to all of it: only to find a file
        Find.Visibility = Tools.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        LimitButton.Visibility = WhenDoneButton.Visibility = offline ? Visibility.Collapsed : Visibility.Visible;
    }

    private List<QueueItem> AllItems() => [.. _byId.Values.Select(row => row.Item)];

    /// <summary>The figures of what is going on, for progress alone.</summary>
    private void ShowFigures() => ShowFigures(AllItems());

    private void ShowFigures(List<QueueItem> items)
    {
        if (_opened is { } opened)
            ShowFile(opened);
        _headline = QueueHeadline.Of(_app, items);
        ShowGoing();
        ShowSummaries();
    }

    /// <summary>The heads of the albums and the Done strip.</summary>
    private void ShowSummaries()
    {
        var byAlbum = _byId.Values.Where(row => row.HasAlbum).ToLookup(row => row.Album, StringComparer.Ordinal);
        var place = _context.Where != DownloadPlace.RemoteQueue ? $"In {Folders.Shorten(_context.DownloadFolder)}" : $"On {_context.WhereDisplay}";
        foreach (var group in _groups)
            group.RefreshSummaries(byAlbum, place, ActualTheme);
    }

    private void OnSpeedSampled() => ShowGoing();

    /// <summary>How fast or what the queue is doing instead, and the button for all of it: here when the sidebar has no room for them.</summary>
    private void ShowGoing()
    {
        var shows = App.Window?.SaysGoing != true && _app.Queue.Status != ModeStatus.Offline;
        GoingLine.Visibility = ForAll.Visibility = shows && _byId.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        GoingNote.Visibility = shows && _headline?.Note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        PauseAllButton.Visibility = _headline?.CanPause == true ? Visibility.Visible : Visibility.Collapsed;
        ResumeAllButton.Visibility = _headline?.CanResume == true ? Visibility.Visible : Visibility.Collapsed;
        if (!shows || _headline is null)
            return;
        var (figure, unit, words) = _headline.Say();
        (GoingLine.Text, GoingNote.Text) = ($"{figure}{unit}, {words}", _headline.Note);
    }

    /// <summary>The choice of what to do when the queue finishes, marked as it stands.</summary>
    private void ShowWhenDone()
    {
        WhenDoneMenu.Items.Clear();
        foreach (var action in Enum.GetValues<WhenDone>())
        {
            var item = new RadioMenuFlyoutItem { Text = WhenDoneActions.Label(action), GroupName = nameof(WhenDone), IsChecked = action == _app.Queue.WhenDone };
            item.Click += (_, _) => _app.Queue.WhenDone = action;
            WhenDoneMenu.Items.Add(item);
        }
        WhenDoneText.Text = _app.Queue.WhenDone == WhenDone.Nothing ? "When done" : $"Then: {WhenDoneActions.InSentence(_app.Queue.WhenDone)}";
    }

    /// <summary>The speed limit for everything, with some to pick and a way to give another.</summary>
    private void ShowLimit()
    {
        LimitText.Text = SpeedLimits.Label(_app.Settings);
        LimitButton.IsEnabled = !SpeedLimits.IsLocked(_app.Settings);
        SpeedLimits.Fill(LimitMenu, () => XamlRoot, _app, SettingKey.SpeedLimit);
    }

    private async void OnRetryServer(object sender, RoutedEventArgs e) => await ServerRetry.RunAsync(XamlRoot, _app);

    private void OnOpenBrowser(object sender, RoutedEventArgs e) => App.Window?.ShowBrowser();

    private void OnFocusCommandBox(object sender, RoutedEventArgs e) => App.Window?.FocusCommandBox();
}
