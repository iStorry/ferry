using Ferry.Plugins.Server;
using System.Collections.ObjectModel;
using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Core.Browse;
using Ferry.Core;
using Ferry.Core.Files;
using Ferry.Core.Queue;
using Ferry.Core.Settings;
using Ferry.Core.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Ferry.App.Pages;

/// <summary>
/// A tab of the Search page, kept with its place while other tabs show (<see cref="BrowserPlace"/>). Open an album or file and
/// see what is on it (names, sizes, upload dates), narrow it down, and send the chosen
/// files to Downloads; watch albums for new files. Pages are read where downloads happen: on this PC, or by the
/// server in server mode. This part reads pages; BrowserPage.Filter.cs shows them, BrowserPage.Home.cs is what shows
/// with nothing open, and BrowserPage.Albums.cs and BrowserPage.AlbumCards.cs the albums the site lists there.
/// </summary>
public sealed partial class BrowserPage : Page, ITabView
{
    private readonly AppServices _app = App.Services;
    private const string ReadFailed = "Couldn't read the page";

    // the banner's cover as shown, twice over for a sharp screen
    private const int CoverPixels = 392;

    private readonly Throttle _refreshInDownloads;
    private CancellationTokenSource? _reading;

    /// <summary>The page open, or null.</summary>
    private BrowsedPage? _page;

    /// <summary>
    /// The page couldn't be read: its banner shows with why, and with an album opened from a card in its place among
    /// the cards, so Left and Right go on from it.
    /// </summary>
    private bool _notRead;

    /// <summary>The page is to be read once the server is back.</summary>
    private bool _waiting;

    /// <summary>A page is open, being read, waiting for the server, or shown as not read: the albums are not what shows.</summary>
    private bool IsOpen => _page is not null || _reading is not null || _notRead || _waiting;

    /// <summary>Files added to the open album since it was last looked at, when it is watched.</summary>
    private HashSet<string> _newSlugs = [];

    /// <summary>
    /// The open page's name as the card it was opened from has it (the list's), which is the album's folder name
    /// when it is downloaded whole; null when it was opened otherwise, and the page's own title is used.
    /// </summary>
    private string? _pageName;

    /// <summary>Reads of the open page's file pictures; cancelled when it closes.</summary>
    private CancellationTokenSource? _filePictures;

    public BrowserPage(BrowserTab tab)
    {
        Tab = tab;
        _albums = new AlbumList(_app.Browse);
        InitializeComponent();
        if (tab.Link is not null)
            Home.Visibility = Visibility.Collapsed; // or the albums would show until its page is looked for (OnLoaded)
        // the page can hold the focus itself, unseen, while an album opened from a card is read (OpenCard)
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        _refreshInDownloads = new Throttle(DispatcherQueue, RefreshInDownloads);
        SetUpFilters();
        SetUpAlbums();
        ToolTipService.SetToolTip(WatchButton, $"Check this album for new files every {IAlbumWatcher.Every.TotalMinutes:0} minutes");
        WatchEveryText.Text = $"Checked every {IAlbumWatcher.Every.TotalMinutes:0} min";
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        KeyDown += OnPageKeyDown;
        ActualThemeChanged += (_, _) => ShowFacts();
        AddHandler(PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(OnPagePointerPressed), handledEventsToo: true);
        // a row's container is what a screen reader names: the file, its size and date, whether it is new
        List.ContainerContentChanging += (_, args) =>
        {
            if (args.Item is not BrowsedFileViewModel row)
                return;
            if (args.InRecycleQueue)
            {
                row.SetPointerOver(false); // scrolled away under the pointer: no leaving it to say so
                return;
            }
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(args.ItemContainer, row.ToString());
            OnFileRowRealized(row);
        };
    }

    /// <summary>The tab this shows.</summary>
    public BrowserTab Tab { get; }

    public ObservableCollection<BrowsedFileViewModel> Files { get; } = [];

    private bool ServerMode => _app.Settings.Mode == DownloadMode.Server;

    /// <summary>
    /// The tab is looked at: its page is read if it hasn't been, and read again when files came to its watched album
    /// since, so they show.
    /// </summary>
    public void Look()
    {
        if (Tab.Link is { } link && (!IsOpen || (_waiting && _app.Browse.Browser is not null) || (_page is not null && Tab.NewFiles > 0)))
            Open(link, Tab.Name, _openCard?.Album.Thumbnail, _openCard);
    }

    public void ReadAgain()
    {
        if (Tab.Link is { } link)
            _ = OpenAsync(link, Tab.Name, _openCard?.Album.Thumbnail, fresh: true);
        else
            _ = ReadAlbumsAsync(more: false, fresh: true);
    }

    /// <summary>The tab closed: nothing more is read for it, and the viewer no longer goes by its albums.</summary>
    public void Close()
    {
        _reading?.Cancel();
        _readingAlbums?.Cancel();
        _fillingCards?.Cancel();
        _filePictures?.Cancel();
        _searchTimer?.Stop();
        MediaViewer.TabClosed(this);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _app.Queue.Changed += OnQueueChanged;
        _app.Queue.QueueReplaced += RefreshInDownloads;
        _app.Browse.Changed += OnBrowseChanged;
        if (App.Window is { } window)
        {
            window.Activated += OnWindowActivated;
            window.Content.PreviewKeyDown += OnWindowPreviewKeyDown;
        }
        FollowAlbumScrolling();
        RefreshInDownloads();
        ShowWhere();
        Look();
        ShowHome();
        PinTools();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _app.Queue.Changed -= OnQueueChanged;
        _app.Queue.QueueReplaced -= RefreshInDownloads;
        _app.Browse.Changed -= OnBrowseChanged;
        if (App.Window is { } window)
        {
            window.Activated -= OnWindowActivated;
            window.Content.PreviewKeyDown -= OnWindowPreviewKeyDown;
        }
        _refreshInDownloads.Stop(); // done on coming back
        StopFollowingAlbumScrolling();
        // the page is kept with its tab: what it is reading carries on, for when it shows again
    }

    /// <param name="title">what to call it while it is read, when it is known (an album card's name)</param>
    /// <param name="cover">its picture, when it is known (an album card's); else its first file's stands in</param>
    /// <param name="card">the album card it is opened from, when it is: the arrow keys then go to the cards beside it</param>
    private void Open(string link, string? title = null, Uri? cover = null, AlbumCardViewModel? card = null)
    {
        _openCard = card;
        _aheadCard?.SetPointerOver(false); // the albums go, and with them the pointer's leaving the card
        _ = OpenAsync(link, title, cover);
    }

    /// <summary>
    /// Read the page; a link opened meanwhile replaces the one being read. One read lately, or looked ahead at, shows at
    /// once; a watched album is read again, so what is new on it shows. With the server gone it waits for it.
    /// </summary>
    /// <param name="fresh">read it again even when it was read lately</param>
    private async Task OpenAsync(string text, string? title, Uri? cover, bool fresh = false)
    {
        Problem.IsOpen = false;
        StopReading();
        RememberHomePlace();
        Tab.Open(text, title);
        if (!_app.Browse.TryReadPage(text, out var link, out var reason))
        {
            ClosePage();
            ShowNotRead(text, text, title ?? text, reason);
            ShowHome();
            return;
        }
        var watched = _app.Browse.Watcher.Find(link) is not null;
        // what was read before the tab was looked at, unless files have come since
        var ahead = _app.Tabs.TakeAhead(Tab, link);
        if (fresh || Tab.NewFiles > 0)
            ahead = null;
        if (ahead is null && _app.Browse.Browser is null)
        {
            ShowWaiting(title ?? link.Slug);
            return;
        }
        using var reading = new CancellationTokenSource();
        _reading = reading;
        ShowReading(link, title);
        string? failed = null;
        try
        {
            var page = await (ahead ?? _app.Browse.OpenAsync(link, reading.Token, fresh: fresh || watched));
            reading.Token.ThrowIfCancellationRequested(); // read, but no longer what is wanted
            _pageName = title;
            Show(page, cover);
            Tab.ShowRead(title ?? page.Title, page.Files.Count, page.TotalSize);
            MediaViewer.AlbumOpened(this, Viewable(), title ?? page.Title);
            if (watched)
                await WithWatcherAsync(watcher => watcher.MarkSeenAsync(page));
        }
        catch (OperationCanceledException) when (reading.IsCancellationRequested)
        {
            return; // a newer link took over, or the page closed
        }
        catch (StageException ex)
        {
            failed = ex.Message;
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException)
        {
            CrashLog.Write("reading a page", ex);
            failed = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_reading, reading))
            {
                StopReading();
                if (failed is not null && _app.Browse.Browser is null)
                    ShowWaiting(title ?? link.Slug); // the server went while it was read: not the page's fault
                else if (failed is not null)
                    ShowNotRead($"{link.Original.Host}{link.Original.AbsolutePath}", link.Slug, title ?? link.Slug, failed);
                ShowHome();
            }
        }
    }

    /// <summary>What is being read, if anything, is given up, and no longer shown as being read.</summary>
    private void StopReading()
    {
        var reading = _reading;
        _reading = null;
        ReadingRing.IsActive = false;
        Reading.Visibility = Visibility.Collapsed;
        reading?.Cancel();
    }

    /// <summary>
    /// Why the page couldn't be read, under its banner, with no files and nothing to do but read it again, go back or on
    /// to the next: the albums would lose the place the arrow keys go on from.
    /// </summary>
    /// <param name="address">where the page is, as the banner says it</param>
    private void ShowNotRead(string address, string slug, string title, string why)
    {
        Tab.Set(TabState.Failed);
        MediaViewer.AlbumNotRead(this, title, why);
        _notRead = true;
        HeroCover.Background = AlbumCovers.Placeholder(slug);
        HeroInitial.Text = AlbumCovers.Initial(title);
        ShowCardPicture();
        KindText.Text = address;
        PageTitle.Text = title;
        ShowFacts();
        HeroActions.Visibility = Visibility.Collapsed;
        Result.Visibility = Visibility.Visible;
        ShowProblem(ReadFailed, why);
        var again = new Button { Content = "Read again" };
        again.Click += (_, _) => ReadAgain();
        Problem.ActionButton = again;
    }

    /// <summary>The server is gone and the page wasn't read before: it is once the server is back (OnBrowseChanged).</summary>
    private void ShowWaiting(string title)
    {
        ClosePage();
        _waiting = true;
        Tab.Set(TabState.Waiting);
        MediaViewer.AlbumNotRead(this, title, _app.Browse.Unavailable ?? "");
        ShowServerDown($"{title} hasn't been read yet. This tab reads it by itself once it can.");
        ShowHome();
        ScrollToTop();
    }

    private void ShowReading(PageLink link, string? title)
    {
        ClosePage();
        var where = ServerMode ? " on the server" : "";
        ReadingText.Text = title is not null
            ? $"Reading {title}{where}…"
            : $"Reading {(link.Kind == PageKind.Album ? "album" : "file")} {link.Slug}{where}…";
        ReadingRing.IsActive = true;
        Reading.Visibility = Visibility.Visible;
        ShowHome();
        ScrollToTop(); // where the reading, and then the page or what went wrong, show
    }

    private void Show(BrowsedPage page, Uri? cover)
    {
        var seen = _app.Browse.Watcher.Find(page.Link)?.Seen;
        _newSlugs = seen is null ? [] : [.. page.Files.Select(file => file.Link.Key).Except(seen)];
        _page = page;
        _filePictures?.Cancel();
        _filePictures?.Dispose();
        var pictures = new CancellationTokenSource();
        _filePictures = pictures;
        _selected = [.. page.Files.Select(file => file.Link.Key)]; // all of it is what is usually wanted
        var album = page.Link.Kind == PageKind.Album;
        HeroCover.Background = AlbumCovers.Placeholder(page.Link.Slug);
        HeroInitial.Text = AlbumCovers.Initial(page.Title);
        _ = ShowCoverAsync(page, cover ?? page.Files.Select(file => file.Thumbnail).OfType<Uri>().FirstOrDefault(), pictures.Token);
        KindText.Text = $"{page.Link.Original.Host}{page.Link.Original.AbsolutePath}";
        PageTitle.Text = page.Title;
        ShowFacts();
        var folder = Folders.Shorten(_app.Settings.DownloadFolder);
        IntoText.Text = OpenAlbumFolder is { } name ? $"Into {folder}\\{FileNames.Sanitize(name)}" : $"Into {folder}";
        SearchBox.PlaceholderText = album ? "Find in this album" : "Find on this page";
        ShowWatch();
        ShowKindCounts();
        Result.Visibility = Visibility.Visible;
        LandCover();
        Tools.Visibility = Visibility.Visible;
        ToolsSlot.Visibility = Visibility.Visible;
        SelectionBar.Visibility = Visibility.Visible;
        DownloadAllText.Text = page.Files.Count == 1 ? "Download" : $"Download all {page.Files.Count:N0}";
        DownloadAllButton.IsEnabled = page.Files.Count > 0;
        RefreshInDownloads(); // which of its files are queued or were downloaded, before its cards are made
        ResetFilters();
        SizeFileGrid(); // the grid's panel may have come only with the first files
    }

    /// <summary>
    /// The cover; until it is read, or without one, the album's colour shows there.
    /// In server mode the server reads it, as it does every picture.
    /// </summary>
    private async Task ShowCoverAsync(BrowsedPage page, Uri? cover, CancellationToken cancel)
    {
        ShowCardPicture();
        if (cover is null)
            return;
        var sharp = new BitmapImage { DecodePixelWidth = CoverPixels };
        var read = false;
        try
        {
            await InSlotAsync(PictureSlots, async () =>
            {
                read = await SetPictureAsync(cover, sharp, cancel);
            }, cancel);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return; // the page closed
        }
        if (!read || !ReferenceEquals(_page, page))
            return;
        HeroPicture.Background = new ImageBrush { ImageSource = sharp, Stretch = Stretch.UniformToFill };
    }

    /// <summary>The picture of the card it was opened from, which is there already, until the larger one is read.</summary>
    private void ShowCardPicture() =>
        HeroPicture.Background = _openCard is { PictureShown: true, Thumbnail: { } picture } ? new ImageBrush { ImageSource = picture, Stretch = Stretch.UniformToFill } : null;

    /// <summary>What the open page holds, in a line, and how much of it is downloaded, as how far the line on its card is filled.</summary>
    private void ShowFacts()
    {
        if (_page is not { } page)
        {
            PageFacts.Text = "";
            Had.Share = 0;
            return;
        }
        PageFacts.Text = string.Join(", ", new[]
        {
            page.Files.Count switch { 0 => "No files on this page", 1 => "1 file", var count => $"{count:N0} files" },
            page.TotalSize is { } total ? Units.Size(total) : null,
            _newSlugs.Count > 0 ? $"{_newSlugs.Count:N0} new" : null,
            ServerMode ? "read by your server" : null,
        }.OfType<string>());
        ShowHad();
    }

    private void ShowHad() => Had.Share = _page is { Files.Count: > 0 } page ? (double)_downloaded.Count / page.Files.Count : 0;

    private void OnClosePage(object sender, RoutedEventArgs e)
    {
        Focus(FocusState.Programmatic); // the button goes with the album, and the focus would go to the sidebar
        CloseToHome();
    }

    /// <summary>Close the page open, back to the albums where they were.</summary>
    private void CloseToHome()
    {
        if (!IsOpen && Tab.Link is null)
            return;
        StopReading();
        _openCard = null;
        ClosePage();
        Tab.ToAlbums();
        Problem.IsOpen = false;
        ShowHome();
        ReturnToHomePlace();
    }

    private void ClosePage()
    {
        _filePictures?.Cancel();
        _page = null;
        (_notRead, _waiting) = (false, false);
        HeroActions.Visibility = Visibility.Visible;
        Files.Clear();
        _fileRows.Clear();
        Result.Visibility = Visibility.Collapsed;
        Tools.Visibility = Visibility.Collapsed;
        ToolsSlot.Visibility = Visibility.Collapsed;
        NoMatch.Visibility = Visibility.Collapsed;
        SelectionBar.Visibility = Visibility.Collapsed;
    }

    private void ShowProblem(string title, string message)
    {
        (Problem.Title, Problem.Message, Problem.ActionButton) = (title, message, null);
        Problem.IsOpen = true;
        ScrollToTop();
    }

    private void ScrollToTop() => _scroller?.ChangeView(null, 0, null, disableAnimation: true);

    private void OnQueueChanged(QueueEvent e)
    {
        if (e is not QueueItemUpdated)
            _refreshInDownloads.Ask(); // a file came or went: its "In Downloads" tag follows
    }
}
