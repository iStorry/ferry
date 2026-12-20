using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using Ferry.Core;
using Ferry.Core.Browse;
using Ferry.Core.Files;
using Ferry.Core.Settings;
using Ferry.Core.Text;
using Ferry.Plugins.Server;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace Ferry.App.Services;

/// <summary>
/// A window that plays a video or shows a picture from the Browser without downloading it, and goes to the one before
/// or after among the open page's videos and pictures. The server's plugin says where each one is; the bytes come
/// through the server or straight to this PC (<see cref="SettingKey.MediaRoute"/>, switched here for what is open),
/// through a <see cref="MediaRelay"/> that sends what the site asks for with them. One window at a time: opening
/// another file shows it in the window that is there.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Its window owns it: what it holds goes when the window closes (CloseAsync).")]
internal sealed class MediaViewer
{
    private const string ServerRoute = "server";
    private const string PcRoute = "pc";

    // an address the site gave is used again until this long before it runs out
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(2);

    private static MediaViewer? s_open;

    private readonly AppServices _app;
    private readonly Window _window;
    private readonly WebView2 _view = new();
    private readonly TextBlock _name = new() { FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _where = new() { FontSize = 12, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _previous = BarButton("\uE76B", "The one before (Page Up)");
    private readonly Button _next = BarButton("\uE76C", "The one after (Page Down)");
    private readonly ComboBox _route = new() { MinWidth = 190, VerticalAlignment = VerticalAlignment.Center };
    private readonly CancellationTokenSource _closing = new();
    private readonly string _profile = Directory.CreateTempSubdirectory("ferry_viewer_").FullName;
    private readonly Dictionary<string, MediaSource> _sources = new(StringComparer.Ordinal);
    private readonly Task _ready;

    private IReadOnlyList<BrowsedFile> _files;
    private int _index;
    private CancellationTokenSource? _loading;

    // the one page the window may go to besides Ferry's notes: the one it was last sent to
    private string? _expected;

    // the ways to the sites, made when first used and kept while the window is open
    private MediaRelay? _straight;
    private Task<(ServerConnection Connection, ServerTunnel Tunnel, MediaRelay Relay)>? _throughServer;

    private MediaViewer(AppServices app, IReadOnlyList<BrowsedFile> files, int index)
    {
        (_app, _files, _index) = (app, files, index);
        var server = app.Queue.ServerDisplay ?? "your server";
        _route.Items.Add(new ComboBoxItem { Content = $"Through {server}", Tag = ServerRoute });
        _route.Items.Add(new ComboBoxItem { Content = "Straight to this PC", Tag = PcRoute });
        _route.SelectedIndex = app.Settings.Text(SettingKey.MediaRoute) == PcRoute ? 1 : 0;
        ToolTipService.SetToolTip(_route, "Where the video or picture comes from. Through the server, the site sees the server, as it does for downloads.");
        _route.SelectionChanged += (_, _) => Load();
        _previous.Click += (_, _) => Go(-1);
        _next.Click += (_, _) => Go(+1);

        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        title.Children.Add(_name);
        title.Children.Add(_where);
        var bar = new Grid { Padding = new Thickness(12, 8, 12, 8), ColumnSpacing = 4 };
        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        bar.Children.Add(_previous);
        bar.Children.Add(_next);
        bar.Children.Add(title);
        bar.Children.Add(_route);
        Grid.SetColumn(_next, 1);
        Grid.SetColumn(title, 2);
        Grid.SetColumn(_route, 3);
        var layout = new Grid { RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition() } };
        layout.Children.Add(bar);
        layout.Children.Add(_view);
        Grid.SetRow(_view, 1);

        _window = new Window { Content = layout };
        _window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        _window.AppWindow.Resize(new Windows.Graphics.SizeInt32(1100, 760));
        _window.Closed += (_, _) => _ = CloseAsync();
        _window.Activate();
        _ready = StartAsync();
        Load();
    }

    /// <summary>Show <paramref name="files"/>[<paramref name="index"/>], in the window that is open or a new one.</summary>
    /// <param name="files">the open page's videos and pictures, in the order it shows them</param>
    public static void Show(AppServices app, IReadOnlyList<BrowsedFile> files, int index)
    {
        if (app.IsDecoy || index < 0 || index >= files.Count)
            return;
        if (s_open is { } open)
        {
            (open._files, open._index) = (files, index);
            open.Load();
            open._window.Activate();
            return;
        }
        s_open = new MediaViewer(app, files, index);
    }

    private static Button BarButton(string glyph, string tip)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Width = 36, Height = 32, Padding = new Thickness(0) };
        ToolTipService.SetToolTip(button, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tip);
        return button;
    }

    private bool ThroughServer => (_route.SelectedItem as ComboBoxItem)?.Tag as string != PcRoute;

    private void Go(int by)
    {
        var to = _index + by;
        if (to < 0 || to >= _files.Count)
            return;
        _index = to;
        Load();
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
            // the window shows what Ferry gives it, and nothing else opens in it
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationStarting += (_, e) =>
                e.Cancel = e.Uri != _expected && !e.Uri.StartsWith("data:", StringComparison.Ordinal) && e.Uri != "about:blank";
            core.WebMessageReceived += (_, e) => OnKey(e.TryGetWebMessageAsString());
        }
        catch (Exception e) when (e is COMException or FileNotFoundException or InvalidOperationException)
        {
            throw new StageException(Stage.Server, $"The viewer couldn't start: {e.Message} It needs Microsoft Edge WebView2, which comes with Windows 11.", inner: e);
        }
    }

    private void OnKey(string? key)
    {
        switch (key)
        {
            case "previous":
                Go(-1);
                break;
            case "next":
                Go(+1);
                break;
            case "close":
                _window.Close();
                break;
        }
    }

    /// <summary>Show the file at <see cref="_index"/>: what is loading stops, and this one is asked for.</summary>
    private async void Load()
    {
        _loading?.Cancel();
        _loading?.Dispose();
        var loading = _loading = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        var file = _files[_index];
        var throughServer = ThroughServer;
        _window.Title = file.Name;
        _name.Text = file.Name;
        _where.Text = string.Join(" · ", new[]
        {
            _files.Count > 1 ? string.Create(CultureInfo.CurrentCulture, $"{_index + 1} of {_files.Count}") : null,
            file.Size is { } size ? Units.Size(size) : null,
            throughServer ? $"through {_app.Queue.ServerDisplay ?? "your server"}" : "straight to this PC",
        }.OfType<string>());
        _previous.IsEnabled = _index > 0;
        _next.IsEnabled = _index < _files.Count - 1;
        try
        {
            await _ready;
            Show(Message($"Asking {_app.Browse.SiteName} for it…"));
            var source = await SourceAsync(file, loading.Token);
            var relay = throughServer ? await ServerRelayAsync(source.Url.Host, loading.Token) : _straight ??= new MediaRelay();
            loading.Token.ThrowIfCancellationRequested();
            var address = relay.Serve(source, again: cancel => FreshSourceAsync(file, cancel));
            Open(relay.ServePage(source.Kind == FileKind.Video ? Video(address) : Picture(address, file.Name)));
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
                _where.Text = e.Message; // the window can't show anything: its bar says why
            Show(Message(e.Message));
        }
    }

    /// <summary>Where the file is: as asked for before while that still works, else from the server.</summary>
    private async Task<MediaSource> SourceAsync(BrowsedFile file, CancellationToken cancel)
    {
        if (_sources.TryGetValue(file.Link.Key, out var known) && (known.ExpiresAt is not { } expires || expires - Margin > DateTimeOffset.UtcNow))
            return known;
        return await FreshSourceAsync(file, cancel);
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

    /// <summary>One of Ferry's notes in the window: loading, or what went wrong.</summary>
    private void Show(string html)
    {
        if (_view.CoreWebView2 is { } core)
            core.NavigateToString(html);
    }

    /// <summary>The page with the file on it, from the relay that has the file.</summary>
    private void Open(Uri page)
    {
        if (_view.CoreWebView2 is not { } core)
            return;
        _expected = page.AbsoluteUri;
        core.Navigate(_expected);
    }

    private static string Video(Uri address) => Page(
        $"<video id=\"m\" src=\"{Attribute(address)}\" controls autoplay playsinline></video>",
        "This video can't be played here: its format isn't one this window plays, or the site wouldn't send it. Download it instead.",
        arrowsMove: false);

    private static string Picture(Uri address, string name) => Page(
        $"<img id=\"m\" src=\"{Attribute(address)}\" alt=\"{WebUtility.HtmlEncode(name)}\">",
        "This picture can't be shown here: its format isn't one this window shows, or the site wouldn't send it. Download it instead.",
        arrowsMove: true);

    private static string Message(string text) => Page($"<div class=\"m\">{WebUtility.HtmlEncode(text)}</div>", "", arrowsMove: true);

    private static string Attribute(Uri address) => WebUtility.HtmlEncode(address.AbsoluteUri);

    /// <summary>
    /// The page the window shows. Its keys come to the window: Page Up and Page Down, and the arrows too unless a video
    /// has them for skipping through it, go to the one before or after; Escape closes.
    /// </summary>
    private static string Page(string body, string failed, bool arrowsMove) => $$"""
        <!doctype html>
        <html><head><meta charset="utf-8">
        <style>
        html,body{margin:0;height:100%;background:#0b0d10;color:#c9d1d9;font:14px "Segoe UI",sans-serif;overflow:hidden}
        body{display:flex;align-items:center;justify-content:center}
        video{width:100%;height:100%;background:#000}
        img{max-width:100%;max-height:100%;object-fit:contain}
        .m{max-width:460px;text-align:center;line-height:1.5;padding:24px}
        </style></head>
        <body>{{body}}
        <script>
        const send = m => window.chrome.webview.postMessage(m);
        const media = document.getElementById("m");
        if (media) media.addEventListener("error", () => {
          const note = document.createElement("div");
          note.className = "m";
          note.textContent = "{{System.Text.Encodings.Web.JavaScriptEncoder.Default.Encode(failed)}}";
          media.replaceWith(note);
        });
        document.addEventListener("keydown", e => {
          const arrows = {{(arrowsMove ? "true" : "false")}};
          if (e.key === "PageUp" || (arrows && e.key === "ArrowLeft")) { send("previous"); e.preventDefault(); }
          else if (e.key === "PageDown" || (arrows && e.key === "ArrowRight")) { send("next"); e.preventDefault(); }
          else if (e.key === "Escape") send("close");
        });
        </script></body></html>
        """;

    private async Task CloseAsync()
    {
        if (s_open == this)
            s_open = null;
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
