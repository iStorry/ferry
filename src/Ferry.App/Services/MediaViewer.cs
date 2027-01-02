using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ferry.Core;
using Ferry.Core.Browse;
using Ferry.Core.Files;
using Ferry.Core.Settings;
using Ferry.Core.Text;
using Ferry.Plugins.Server;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Web.WebView2.Core;
using Windows.System;

namespace Ferry.App.Services;

/// <summary>
/// A window that plays a video or shows a picture from the Search page without downloading it, goes to the one before or
/// after among the open album's videos and pictures, and to the album before or after (the arrow keys, as on the
/// Search page). The server's plugin says where each one is; the bytes come through the server or straight to this PC
/// (<see cref="SettingKey.MediaRoute"/>, switched here for what is open), through a <see cref="MediaRelay"/> that sends
/// what the site asks for with them. A folder of the server's own files plays here too (<see cref="ShowFolder"/>): those are
/// read from the server as they play, and have no albums beside them and no other way to come. One window at a time:
/// opening another file shows it in the window that is there.
/// </summary>
/// <remarks>
/// Its page (MediaPlayer.html) stays open from file to file: each is posted to it, so full screen, the volume and the
/// speed stay as they are. The keys work wherever the focus is in the window: the page has them when it has the focus,
/// and the window passes them on to it when its bar has.
/// </remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Its window owns it: what it holds goes when the window closes (CloseAsync).")]
internal sealed partial class MediaViewer
{
    private const string ServerRoute = "server";
    private const string PcRoute = "pc";
    private const string PrefsState = "viewer";

    // an address the site gave is used again until this long before it runs out
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(2);

    // the room the window's own buttons take at the end of its bar
    private const double CaptionsWidth = 144;

    private static readonly string PlayerHtml = ReadPlayer();

    private static MediaViewer? s_open;

    // where each video was left, by its link, so it carries on from there; kept while Ferry runs
    private static readonly Dictionary<string, double> s_positions = new(StringComparer.Ordinal);

    // the volume, speed, autoplay and repeat the page last had, as it posted them ({t:"prefs"}); kept in the app's state
    private static string? s_prefs;

    private readonly AppServices _app;
    private readonly Window _window;
    private readonly ViewerPlacement _placement;
    private readonly Grid _bar;
    private readonly WebView2 _view = new();
    private readonly TextBlock _name = new() { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _where = new() { FontSize = 12, LineHeight = 16, Foreground = ThemeBrushes.Get(ThemeBrushes.Secondary, ElementTheme.Dark), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _albumBefore = BarButton("\uE76B", "The album before (Left)");
    private readonly Button _albumAfter = BarButton("\uE76C", "The album after (Right)");
    private readonly ComboBox _route = new() { VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(20), Height = 40, Padding = new Thickness(16, 0, 0, 0) };
    // takes the focus for a moment where the bar has nothing else to (FocusView)
    private readonly ContentControl _focusRest = new() { Width = 1, Height = 1, Opacity = 0, IsHitTestVisible = false, IsTabStop = false, UseSystemFocusVisuals = false };
    private readonly CancellationTokenSource _closing = new();
    private readonly string _profile = Directory.CreateTempSubdirectory("ferry_viewer_").FullName;
    private readonly Dictionary<string, MediaSource> _sources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<MediaSource>> _asking = new(StringComparer.Ordinal);
    private readonly Dictionary<(MediaRelay, string), Uri> _addresses = [];
    private readonly Dictionary<string, ServerVideo> _looked = new(StringComparer.Ordinal); // the server's videos it said something of
    private readonly Task _ready;

    private IReadOnlyList<BrowsedFile> _files;
    private int _index;
    private string? _album;
    private Func<int, string?>? _stepAlbum;
    private Func<BrowsedFile, Task<bool>> _download;
    private object? _from; // the Search tab it follows
    private ServerFolder? _server; // reads the files when they are the server's own, not a site's
    private bool _awaitingAlbum;
    private CancellationTokenSource? _loading;
    private bool _closed;
    private string? _prefsAtStart;

    // the one page the window may go to besides Ferry's notes: the one it was last sent to
    private string? _expected;

    // the relay whose player page is open, and whether that page said it is ready for files
    private MediaRelay? _pageRelay;
    private TaskCompletionSource? _pageReady;
    private ulong? _pageNavigation; // the browser's number for opening it, once that has begun

    // the ways to the sites, made when first used and kept while the window is open
    private MediaRelay? _straight;
    private Task<(ServerConnection Connection, ServerTunnel Tunnel, MediaRelay Relay)>? _throughServer;

    /// <summary>Opens <paramref name="length"/> bytes of a file on the server, from <paramref name="offset"/>.</summary>
    public delegate Task<Stream> ReadFile(BrowsedFile file, long offset, long length, CancellationToken cancel);

    /// <summary>How the files of a folder on the server are come by.</summary>
    /// <param name="Look">says what a video is, for the qualities it can be had in</param>
    /// <param name="Convert">a video in one of them (<see cref="ServerVideos.OpenAsync"/>), from a second of it on</param>
    public sealed record ServerFolder(ReadFile Read, Func<BrowsedFile, CancellationToken, Task<ServerVideo>> Look,
                                      Func<BrowsedFile, ServerVideo, int, double, CancellationToken, Task<Stream>> Convert);

    private MediaViewer(AppServices app, IReadOnlyList<BrowsedFile> files, int index, string? album, Func<int, string?>? stepAlbum,
                        Func<BrowsedFile, Task<bool>> download, object? from, ServerFolder? folder)
    {
        (_app, _files, _index, _album, _stepAlbum, _download, _from, _server) = (app, files, index, album, stepAlbum, download, from, folder);
        s_prefs ??= Valid(app.State(PrefsState));
        _prefsAtStart = s_prefs;
        var server = app.Queue.ServerDisplay ?? "your server";
        _route.Items.Add(new ComboBoxItem { Content = $"Through {server}", Tag = ServerRoute });
        _route.Items.Add(new ComboBoxItem { Content = "Straight to this PC", Tag = PcRoute });
        _route.SelectedIndex = app.Settings.Text(SettingKey.MediaRoute) == PcRoute ? 1 : 0;
        ToolTipService.SetToolTip(_route, "Where the video or picture comes from. Through the server, the site sees the server, as it does for downloads.");
        _route.SelectionChanged += (_, _) => Load();
        _route.DropDownClosed += (_, _) => FocusView();
        _albumBefore.Click += (_, _) => { StepAlbum(-1); FocusView(); };
        _albumAfter.Click += (_, _) => { StepAlbum(+1); FocusView(); };

        // the window is dark in either theme, its bar the title bar: the album, and where what is open comes from
        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(_name);
        title.Children.Add(_where);
        var drag = new Grid { Padding = new Thickness(8, 0, 8, 0), Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { title } };
        _bar = new Grid { Height = 56, Padding = new Thickness(16, 0, 0, 0), ColumnSpacing = 4 };
        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            _bar.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        _bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(CaptionsWidth) });
        foreach (var (part, column) in new (FrameworkElement, int)[] { (_albumBefore, 0), (_albumAfter, 1), (drag, 2), (_route, 3) })
        {
            Grid.SetColumn(part, column);
            _bar.Children.Add(part);
        }
        _bar.Children.Add(_focusRest);
        var layout = new Grid
        {
            RequestedTheme = ElementTheme.Dark,
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x10, 0x15, 0x17)), // the page's ground
            RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition() },
        };
        layout.Children.Add(_bar);
        layout.Children.Add(_view);
        Grid.SetRow(_view, 1);
        layout.PreviewKeyDown += OnWindowKey;

        _window = new Window { Content = layout, ExtendsContentIntoTitleBar = true };
        _window.SetTitleBar(drag);
        _window.AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        _window.AppWindow.TitleBar.PreferredTheme = TitleBarTheme.Dark;
        _window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        _placement = new ViewerPlacement(_window.AppWindow, app);
        _window.Closed += (_, _) => _ = CloseAsync();
        // back in front (Alt+Tab): the page takes the keys again
        _window.Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated)
                _window.DispatcherQueue.TryEnqueue(FocusView);
        };
        _window.Activate();
        _ready = StartAsync();
        Load();
    }

    /// <summary>Show <paramref name="files"/>[<paramref name="index"/>], in the window that is open or a new one.</summary>
    /// <param name="files">the open album's videos and pictures, in the order it shows them</param>
    /// <param name="album">the album's name, when it has one</param>
    /// <param name="stepAlbum">
    /// opens the album <c>by</c> places before or after the open one on the Search page, which then hands it over
    /// (<see cref="AlbumOpened"/>); returns null when it does, else why it can't
    /// </param>
    /// <param name="download">adds one of them to Downloads; true when it is there</param>
    /// <param name="from">the Search tab it is opened from, whose albums it follows from now on</param>
    public static void Show(AppServices app, IReadOnlyList<BrowsedFile> files, int index, string? album, Func<int, string?>? stepAlbum,
                            Func<BrowsedFile, Task<bool>> download, object from) =>
        Show(app, files, index, album, stepAlbum, download, from, server: null);

    /// <summary>Show <paramref name="files"/>[<paramref name="index"/>] of a folder on the server, read from there as it plays.</summary>
    /// <param name="files">the folder's videos and pictures, in the order it shows them, each with its size</param>
    /// <param name="folder">the folder's name</param>
    /// <param name="download">starts bringing one of them to this PC; true when it is on its way</param>
    public static void ShowFolder(AppServices app, IReadOnlyList<BrowsedFile> files, int index, string folder, ServerFolder server, Func<BrowsedFile, Task<bool>> download) =>
        Show(app, files, index, folder, stepAlbum: null, download, from: null, server);

    private static void Show(AppServices app, IReadOnlyList<BrowsedFile> files, int index, string? album, Func<int, string?>? stepAlbum,
                             Func<BrowsedFile, Task<bool>> download, object? from, ServerFolder? server)
    {
        if (app.IsDecoy || index < 0 || index >= files.Count)
            return;
        if (s_open is { } open)
        {
            (open._files, open._index, open._album, open._stepAlbum, open._download, open._from, open._server, open._awaitingAlbum) =
                (files, index, album, stepAlbum, download, from, server, false);
            open.Load();
            open._window.Activate();
            return;
        }
        s_open = new MediaViewer(app, files, index, album, stepAlbum, download, from, server);
    }

    /// <summary>The album the viewer asked its tab for is open: its first video or picture shows.</summary>
    public static void AlbumOpened(object from, IReadOnlyList<BrowsedFile> files, string? album)
    {
        if (s_open is not { _awaitingAlbum: true } open || !ReferenceEquals(open._from, from))
            return;
        (open._files, open._index, open._album, open._awaitingAlbum) = (files, 0, album, false);
        open.Load();
    }

    /// <summary>The album the viewer asked its tab for couldn't be read.</summary>
    public static void AlbumNotRead(object from, string? album, string why)
    {
        if (s_open is { _awaitingAlbum: true } open && ReferenceEquals(open._from, from))
            open.ShowNotRead(album, why, "← → go on to the albums beside it.");
    }

    /// <summary>The tab the viewer follows closed: it plays on, without albums beside it.</summary>
    public static void TabClosed(object from)
    {
        const string Closed = "The tab this album was opened in was closed, so there are no albums beside it to go to.";
        if (s_open is not { } open || !ReferenceEquals(open._from, from))
            return;
        (open._from, open._stepAlbum) = (null, _ => Closed);
        if (open._awaitingAlbum)
            open.ShowNotRead(null, Closed, hint: null);
    }

    private void ShowNotRead(string? album, string why, string? hint)
    {
        _awaitingAlbum = false;
        (_files, _index, _album) = (Array.Empty<BrowsedFile>(), 0, album);
        ShowBar();
        Note(why, busy: false, hint: hint);
    }

    private static Button BarButton(string glyph, string tip)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 16 }, Style = (Style)Application.Current.Resources["RoundButtonStyle"], VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(button, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
        return button;
    }

    private static string ReadPlayer()
    {
        using var stream = typeof(MediaViewer).Assembly.GetManifestResourceStream("Ferry.App.MediaPlayer.html")
            ?? throw new InvalidOperationException("The viewer's page isn't in the app.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>The page, with the accent in use in it.</summary>
    private static string PlayerPage()
    {
        var wash = ThemeBrushes.ColorOf(ThemeBrushes.Wash, dark: true);
        return PlayerHtml.Replace("/*wash*/#12574f", $"#{wash.R:x2}{wash.G:x2}{wash.B:x2}", StringComparison.Ordinal);
    }

    private bool ThroughServer => (_route.SelectedItem as ComboBoxItem)?.Tag as string != PcRoute;

    /// <summary>The video or picture <paramref name="by"/> places on, in the album open.</summary>
    private void Go(int by)
    {
        var to = _index + by;
        if (_awaitingAlbum || to < 0 || to >= _files.Count)
            return;
        _index = to;
        Load();
    }

    /// <summary>The album before or after, opened on the Search page; this shows it when it is read.</summary>
    private void StepAlbum(int by)
    {
        if (_server is not null)
            return; // a folder has none beside it
        if (_stepAlbum is null)
        {
            Osd("This album wasn't opened from the albums, so there are none beside it to go to.");
            return;
        }
        if (_stepAlbum(by) is { } why)
        {
            Osd(why);
            return;
        }
        StopLoading();
        _awaitingAlbum = true;
        _name.Text = by > 0 ? "The next album" : "The album before";
        _where.Text = "Opening it…";
        _where.Visibility = Visibility.Visible;
        _window.Title = "Ferry";
        Note(by > 0 ? "Opening the next album…" : "Opening the album before…", busy: true);
    }

    /// <summary>The browser, in a profile of its own that goes when the window does; videos play as they open.</summary>
    private async Task StartAsync()
    {
        try
        {
            var options = new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required" };
            var environment = await CoreWebView2Environment.CreateWithOptionsAsync("", _profile, options);
            await _view.EnsureCoreWebView2Async(environment);
            var core = _view.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            // the window shows what Ferry gives it, and nothing else opens in it
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationStarting += (_, e) =>
            {
                e.Cancel = e.Uri != _expected && !e.Uri.StartsWith("data:", StringComparison.Ordinal) && e.Uri != "about:blank";
                if (e.Uri == _expected)
                    _pageNavigation = e.NavigationId;
            };
            core.WebMessageReceived += (_, e) => OnMessage(e.Source, e.WebMessageAsJson);
            // the player page didn't open: what waits for it is told, and the next file opens it again. A note the page took
            // the place of before it was there ends as a failure too (ConnectionAborted), which is none of the page's
            core.NavigationCompleted += (_, e) =>
            {
                if (e.IsSuccess || e.NavigationId != _pageNavigation || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled
                    || _pageReady is not { Task.IsCompleted: false } ready)
                    return;
                (_pageRelay, _pageReady) = (null, null);
                ready.TrySetException(new StageException(Stage.Server, $"The viewer's page couldn't open ({e.WebErrorStatus})."));
            };
            // the page's full screen is the window's: the bar goes, and the window fills the screen
            core.ContainsFullScreenElementChanged += (_, _) =>
            {
                var full = core.ContainsFullScreenElement;
                _bar.Visibility = full ? Visibility.Collapsed : Visibility.Visible;
                _window.AppWindow.SetPresenter(full ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped);
            };
            FocusView();
        }
        catch (Exception e) when (e is COMException or FileNotFoundException or InvalidOperationException)
        {
            throw new StageException(Stage.Server, $"The viewer couldn't start: {e.Message} It needs Microsoft Edge WebView2, which comes with Windows 11.", inner: e);
        }
    }

    /// <summary>What the page posts: the file or album to go to, closing, and what to remember.</summary>
    private void OnMessage(string source, string json)
    {
        JsonElement message;
        try
        {
            using var document = JsonDocument.Parse(json);
            message = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return;
        }
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("t", out var type))
            return;
        switch (type.ValueKind == JsonValueKind.String ? type.GetString() : null)
        {
            case "ready" when source == _expected:
                if (s_prefs is { } prefs)
                    _view.CoreWebView2?.PostWebMessageAsJson(prefs);
                _pageReady?.TrySetResult();
                break;
            case "file":
                Go(By(message));
                break;
            case "album":
                StepAlbum(By(message));
                break;
            case "download":
                Download(message);
                break;
            case "close":
                Close();
                break;
            case "prefs" when json.Length < 1024:
                s_prefs = json;
                break;
            case "pos":
                Remember(message);
                break;
        }
    }

    /// <summary>The file open, to Downloads; the page is told when it is there.</summary>
    private async void Download(JsonElement message)
    {
        if (!message.TryGetProperty("key", out var key) || key.ValueKind != JsonValueKind.String
            || _files.FirstOrDefault(file => file.Link.Key == key.GetString()) is not { } file)
            return;
        var there = await _download(file);
        if (_closed)
            return;
        if (there)
            Post(new JsonObject { ["t"] = "taken", ["key"] = file.Link.Key });
        else
            Osd("It couldn't be added. Ferry's window says why.");
    }

    private static int By(JsonElement message) =>
        message.TryGetProperty("by", out var by) && by.ValueKind == JsonValueKind.Number && by.TryGetInt32(out var value) ? Math.Sign(value) : 0;

    /// <summary>Where a video was left: kept unless it was near its start or its end.</summary>
    private static void Remember(JsonElement message)
    {
        if (!message.TryGetProperty("key", out var key) || key.ValueKind != JsonValueKind.String || key.GetString() is not { } link
            || !message.TryGetProperty("at", out var at) || !at.TryGetDouble(out var seconds)
            || !message.TryGetProperty("duration", out var duration) || !duration.TryGetDouble(out var length))
            return;
        if (seconds > 10 && seconds < length - 10)
        {
            if (s_positions.Count > 1000)
                s_positions.Clear();
            s_positions[link] = seconds;
        }
        else
        {
            s_positions.Remove(link);
        }
    }

    private static string? Valid(string? json)
    {
        if (json is null)
            return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object ? json : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// A key while the window's bar, or nothing, has the focus: it goes to the page, which does what it does with keys
    /// typed there. The route's list keeps its own keys while it is open.
    /// </summary>
    private void OnWindowKey(object sender, KeyRoutedEventArgs e)
    {
        if (_route.IsDropDownOpen || KeyName(e.Key) is not { } key || IsDown(VirtualKey.Control) || IsDown(VirtualKey.Menu))
            return;
        e.Handled = true;
        if (_view.CoreWebView2 is null)
        {
            if (key == "Escape")
                Close();
            return;
        }
        Post(new JsonObject { ["t"] = "key", ["key"] = key, ["shift"] = IsDown(VirtualKey.Shift), ["repeat"] = e.KeyStatus.WasKeyDown });
        FocusView();
    }

    /// <summary>The key as the page names it; null for one the page doesn't use (Tab, Enter: the bar's own).</summary>
    private static string? KeyName(VirtualKey key) => key switch
    {
        VirtualKey.Left => "ArrowLeft",
        VirtualKey.Right => "ArrowRight",
        VirtualKey.Up => "ArrowUp",
        VirtualKey.Down => "ArrowDown",
        VirtualKey.PageUp => "PageUp",
        VirtualKey.PageDown => "PageDown",
        VirtualKey.Home => "Home",
        VirtualKey.End => "End",
        VirtualKey.Escape => "Escape",
        VirtualKey.Space => " ",
        >= VirtualKey.A and <= VirtualKey.Z => ((char)('a' + (key - VirtualKey.A))).ToString(),
        >= VirtualKey.Number0 and <= VirtualKey.Number9 => ((char)('0' + (key - VirtualKey.Number0))).ToString(),
        >= VirtualKey.NumberPad0 and <= VirtualKey.NumberPad9 => ((char)('0' + (key - VirtualKey.NumberPad0))).ToString(),
        (VirtualKey)188 => ",",
        (VirtualKey)190 => ".",
        (VirtualKey)191 => "/",
        _ => null,
    };

    // the key as it is held now, not as the window last saw it: after Alt+Tab, Alt's release may have gone elsewhere
    private static bool IsDown(VirtualKey key) => GetAsyncKeyState((int)key) < 0;

    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int key);

    /// <summary>
    /// The page takes the focus, so the keys go to it. When the window only just came back to the front, the browser
    /// may not have it though the window says it does: the focus goes to the bar and back, which hands it on.
    /// </summary>
    private void FocusView()
    {
        if (_closed || _route.IsDropDownOpen || _view.XamlRoot is not { } root)
            return;
        if (ReferenceEquals(FocusManager.GetFocusedElement(root), _view))
        {
            _focusRest.IsTabStop = true;
            (_route.Visibility == Visibility.Visible ? (Control)_route : _focusRest).Focus(FocusState.Programmatic);
        }
        _view.Focus(FocusState.Programmatic);
        _focusRest.IsTabStop = false; // never where Tab goes
    }

    private void StopLoading()
    {
        _loading?.Cancel();
        _loading?.Dispose();
        _loading = null;
    }

    private void ShowBar()
    {
        var file = _index < _files.Count ? _files[_index] : null;
        _window.Title = file?.Name ?? _album ?? "Ferry";
        // the page has the file's name, and which of them it is
        _name.Text = _album ?? file?.Name ?? "";
        _where.Text = file?.Size is { } size ? Units.Size(size) : "";
        _where.Visibility = _where.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _route.Visibility = _albumBefore.Visibility = _albumAfter.Visibility = _server is null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Show the file at <see cref="_index"/>: what is loading stops, and this one is asked for.</summary>
    private async void Load()
    {
        StopLoading();
        var loading = _loading = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        ShowBar();
        try
        {
            await _ready;
            if (_files.Count == 0)
            {
                Note($"{_album ?? "This album"} has no videos or pictures to look at here.", busy: false, hint: "← → go on to the albums beside it.");
                return;
            }
            var file = _files[_index];
            MediaRelay relay;
            Uri address;
            FileKind? kind;
            if (_server is { } server)
            {
                Note("Reading it from the server…", busy: true);
                (relay, kind) = (_straight ??= new MediaRelay(), MediaSource.KindOf(file.Name));
                address = AddressOf(relay, file, server.Read);
            }
            else
            {
                var throughServer = ThroughServer;
                Note($"Asking {_app.Browse.SiteName} for it…", busy: true);
                var source = await SourceAsync(file, loading.Token);
                relay = throughServer ? await ServerRelayAsync(source.Url.Host, loading.Token) : _straight ??= new MediaRelay();
                loading.Token.ThrowIfCancellationRequested();
                (address, kind) = (AddressOf(relay, file, source), source.Kind);
            }
            await PageOnAsync(relay, loading.Token);
            var next = _index + 1 < _files.Count ? _files[_index + 1] : null;
            Post(new JsonObject
            {
                ["t"] = "show",
                ["kind"] = kind == FileKind.Video ? "video" : "picture",
                ["src"] = address.AbsoluteUri,
                ["name"] = file.Name,
                ["key"] = file.Link.Key,
                ["index"] = _index,
                ["count"] = _files.Count,
                ["album"] = _album,
                ["folder"] = _server is not null,
                ["prev"] = _index > 0,
                ["next"] = next is not null,
                ["nextName"] = next?.Name,
                ["resume"] = s_positions.TryGetValue(file.Link.Key, out var at) ? at : null,
            });
            if (_server is { } folder && kind == FileKind.Video)
                _ = OfferQualitiesAsync(relay, file, folder, loading.Token);
            if (next is not null && _server is { } ahead)
                Preload(AddressOf(relay, next, ahead.Read), MediaSource.KindOf(next.Name));
            else if (next is not null)
                _ = AheadAsync(relay, next, loading.Token);
        }
        catch (OperationCanceledException)
        {
            // another file, or the window closed
        }
        catch (Exception e) when (e is StageException or HostKeyChangedException)
        {
            if (loading.IsCancellationRequested)
                return;
            if (_view.CoreWebView2 is null)
                (_where.Text, _where.Visibility) = (e.Message, Visibility.Visible); // the window can't show anything: its bar says why
            Note(e.Message, busy: false, hint: _server is not null ? null : _index + 1 < _files.Count ? "Page Down for the next one, ← → for the albums beside this one." : "← → go on to the albums beside this one.");
        }
    }

    /// <summary>
    /// The next one, asked for while this one shows, so going on to it is quick; a picture is read too. What is asked
    /// for carries on when the window goes on to it.
    /// </summary>
    private async Task AheadAsync(MediaRelay relay, BrowsedFile file, CancellationToken cancel)
    {
        try
        {
            var source = await SourceAsync(file, cancel);
            if (!cancel.IsCancellationRequested)
                Preload(AddressOf(relay, file, source), source.Kind);
        }
        catch (Exception e) when (e is OperationCanceledException or StageException or HostKeyChangedException)
        {
            // asked for again when it is shown
        }
    }

    private void Preload(Uri address, FileKind? kind)
    {
        if (kind != FileKind.Video)
            Post(new JsonObject { ["t"] = "preload", ["src"] = address.AbsoluteUri });
    }

    /// <summary>What the server can make of the video shown, asked for while it plays: the page is told the qualities, or why there are none.</summary>
    private async Task OfferQualitiesAsync(MediaRelay relay, BrowsedFile file, ServerFolder server, CancellationToken cancel)
    {
        var key = file.Link.Key;
        var offer = new JsonObject { ["t"] = "qualities", ["key"] = key };
        try
        {
            if (!_looked.TryGetValue(key, out var video))
                _looked[key] = video = await server.Look(file, cancel);
            offer["src"] = AddressOf(relay, key + "|converted", () => relay.ServeConverted(file.Name, async (lines, from, stop) =>
            {
                try
                {
                    return new SayingStream(await server.Convert(file, video, lines, from, stop), e => SayOf(file, e));
                }
                catch (Exception e) when (e is StageException or HostKeyChangedException)
                {
                    SayOf(file, e);
                    throw;
                }
            })).AbsoluteUri;
            offer["duration"] = video.Duration;
            offer["lines"] = video.Lines;
            offer["smaller"] = new JsonArray([.. video.Smaller.Select(lines => (JsonNode)lines)]);
            offer["playable"] = video.Playable;
            offer["silent"] = video.IsSilentHere;
        }
        catch (OperationCanceledException)
        {
            return; // another file, or the window closed
        }
        catch (Exception e) when (e is StageException or HostKeyChangedException)
        {
            offer["why"] = e.Message;
        }
        if (!cancel.IsCancellationRequested)
            Post(offer);
    }

    /// <summary>The page only hears that a file failed: why is said here, while it is the one shown.</summary>
    private void SayOf(BrowsedFile file, Exception e) => _window.DispatcherQueue.TryEnqueue(() =>
    {
        if (!_closed && _index < _files.Count && _files[_index].Link.Key == file.Link.Key)
            Note(e.Message, busy: false);
    });

    private Uri AddressOf(MediaRelay relay, BrowsedFile file, MediaSource source) =>
        AddressOf(relay, file.Link.Key, () => relay.Serve(source, again: cancel => FreshSourceAsync(file, cancel)));

    private Uri AddressOf(MediaRelay relay, BrowsedFile file, ReadFile read) =>
        AddressOf(relay, file.Link.Key, () => relay.ServeFile(file.Name, file.Size ?? 0, async (offset, length, cancel) =>
        {
            try
            {
                return await read(file, offset, length, cancel);
            }
            catch (Exception e) when (e is StageException or HostKeyChangedException)
            {
                SayOf(file, e);
                throw;
            }
        }));

    /// <summary>The address the relay has the file at: the same one while it serves it, so what the page read is kept.</summary>
    private Uri AddressOf(MediaRelay relay, string key, Func<Uri> serve)
    {
        if (_addresses.TryGetValue((relay, key), out var known) && relay.Serves(known))
            return known;
        return _addresses[(relay, key)] = serve();
    }

    /// <summary>The player page, from <paramref name="relay"/>, open and ready; it is opened when it isn't.</summary>
    private async Task PageOnAsync(MediaRelay relay, CancellationToken cancel)
    {
        if (!ReferenceEquals(_pageRelay, relay) || _pageReady is null)
        {
            _pageRelay = relay;
            _pageReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_view.CoreWebView2 is { } core)
            {
                _expected = relay.ServePage(PlayerPage()).AbsoluteUri;
                _pageNavigation = null; // one still under way is another page's
                core.Navigate(_expected);
            }
        }
        await _pageReady.Task.WaitAsync(cancel);
    }

    /// <summary>Where the file is: as asked for before while that still works, else from the server, once at a time.</summary>
    private async Task<MediaSource> SourceAsync(BrowsedFile file, CancellationToken cancel)
    {
        var key = file.Link.Key;
        if (_sources.TryGetValue(key, out var known) && (known.ExpiresAt is not { } expires || expires - Margin > DateTimeOffset.UtcNow))
            return known;
        if (!_asking.TryGetValue(key, out var asking))
        {
            _asking[key] = asking = FreshSourceAsync(file, _closing.Token);
            _ = asking.ContinueWith(_ => _window.DispatcherQueue.TryEnqueue(() => _asking.Remove(key)), TaskScheduler.Default);
        }
        return await asking.WaitAsync(cancel);
    }

    private async Task<MediaSource> FreshSourceAsync(BrowsedFile file, CancellationToken cancel)
    {
        var source = await _app.Browse.MediaAsync(file, cancel);
        _window.DispatcherQueue.TryEnqueue(() => _sources[file.Link.Key] = source);
        return source;
    }

    /// <summary>The way through the server: its proxy opened once, checked against <paramref name="host"/>, and kept.</summary>
    private async Task<MediaRelay> ServerRelayAsync(string host, CancellationToken cancel)
    {
        var opening = _throughServer ??= OpenServerAsync(host, _closing.Token);
        try
        {
            return (await opening.WaitAsync(cancel)).Relay;
        }
        catch (Exception e) when (e is not OperationCanceledException && opening.IsFaulted)
        {
            _throughServer = null; // tried again for the next file
            throw;
        }
    }

    private async Task<(ServerConnection, ServerTunnel, MediaRelay)> OpenServerAsync(string host, CancellationToken cancel)
    {
        var connection = await ServerConnection.OpenAsync(_app.Settings, _app.Secrets, cancel);
        try
        {
            var tunnel = await connection.OpenTunnelAsync(host, cancel,
                "Videos and pictures can't come through it: choose Straight to this PC above.");
            return (connection, tunnel, new MediaRelay(tunnel.Port));
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private void Post(JsonObject message) => _view.CoreWebView2?.PostWebMessageAsJson(message.ToJsonString());

    private void Osd(string text) => Post(new JsonObject { ["t"] = "osd", ["text"] = text });

    /// <summary>
    /// One of Ferry's notes in the window: loading, or what went wrong. The player page shows it when it is open;
    /// else a page of its own does, with the same keys.
    /// </summary>
    private void Note(string text, bool busy, string? hint = null)
    {
        if (_view.CoreWebView2 is not { } core)
            return;
        var note = new JsonObject { ["t"] = "note", ["text"] = text, ["busy"] = busy, ["hint"] = hint };
        if (_pageReady is { Task.IsCompletedSuccessfully: true })
        {
            Post(note);
            return;
        }
        (_pageRelay, _pageReady, _expected) = (null, null, null);
        core.NavigateToString(PlayerPage().Replace("/*init*/null", note.ToJsonString(), StringComparison.Ordinal));
    }

    private void Close()
    {
        if (!_closed)
            _window.Close();
    }

    private async Task CloseAsync()
    {
        _closed = true;
        if (s_open == this)
            s_open = null;
        _placement.Save();
        if (s_prefs != _prefsAtStart)
            _app.SetState(PrefsState, s_prefs);
        await _closing.CancelAsync();
        _loading?.Dispose();
        _view.Close();
        if (_straight is { } straight)
            await straight.DisposeAsync();
        if (_throughServer is { IsCompletedSuccessfully: true } opened)
        {
            var (connection, tunnel, relay) = opened.Result;
            await relay.DisposeAsync();
            await tunnel.DisposeAsync();
            await connection.DisposeAsync();
        }
        else if (_throughServer is { } opening)
        {
            // still opening: whatever it opens is closed as it comes
            _ = opening.ContinueWith(async done =>
            {
                if (done.IsCompletedSuccessfully)
                {
                    await done.Result.Relay.DisposeAsync();
                    await done.Result.Tunnel.DisposeAsync();
                    await done.Result.Connection.DisposeAsync();
                }
            }, TaskScheduler.Default);
        }
        _closing.Dispose();
        _ = CheckWindow.RemoveAsync(_profile);
    }
}
