using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Core;
using Ferry.Core.Browse;
using Ferry.Core.Sites;
using Ferry.Plugins.Server;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Ferry.App.Pages;

/// <summary>
/// The server's own files, a folder at a time over SFTP: open a folder, play a video or look at a picture where it is, or bring a
/// file to this PC. Nothing on the server is changed from here.
/// </summary>
public sealed partial class FilesPage : Page
{
    private readonly AppServices _app = App.Services;
    private readonly ServerFilesHost _host = App.Services.ServerFiles;

    private string? _folder; // the one shown, or being read; null until the user's own is known
    private List<ServerFileViewModel> _files = []; // all that is in it
    private CancellationTokenSource? _reading;

    public FilesPage()
    {
        InitializeComponent();
        ComingList.ItemsSource = _host.Downloads;
        Loaded += (_, _) =>
        {
            _host.Changed += FollowComing;
            _host.ServerChanged += OnServerChanged;
            FollowComing();
            _ = OpenAsync(_host.Folder);
        };
        Unloaded += (_, _) =>
        {
            _host.Changed -= FollowComing;
            _host.ServerChanged -= OnServerChanged;
            _reading?.Cancel();
        };
    }

    /// <summary>A part of the path, which leads to its folder.</summary>
    private sealed record Crumb(string Name, string Path)
    {
        public override string ToString() => Name;
    }

    private static string? Above(string folder) =>
        folder == "/" ? null : folder.LastIndexOf('/') is > 0 and var at ? folder[..at] : "/";

    /// <summary>Show a folder; null for the user's own. One asked for meanwhile takes over.</summary>
    private async Task OpenAsync(string? folder)
    {
        _reading?.Cancel();
        using var reading = new CancellationTokenSource();
        _reading = reading;
        var again = folder is not null && folder == _folder;
        if (!again)
        {
            FindBox.Text = "";
            _files = [];
            List.ItemsSource = null;
        }
        ShowWhere(folder);
        ShowEmpty(null);
        (Reading.IsActive, Reading.Visibility) = (true, Visibility.Visible);
        if (!again)
            CountLine.Text = folder is null ? $"Connecting to {_host.Server}…" : "Opening it…";
        try
        {
            if (folder is null)
                ShowWhere(folder = await _host.Folders.HomeAsync(reading.Token));
            var found = await _host.Folders.ListAsync(folder, reading.Token);
            reading.Token.ThrowIfCancellationRequested();
            _host.Folder = folder;
            ShowSafety();
            _files = InOrder(found).Select(entry => new ServerFileViewModel(entry, IsComing(entry.Path), _host.HasCome(entry))).ToList();
            ShowFiles();
        }
        catch (OperationCanceledException) when (reading.IsCancellationRequested)
        {
            return; // another folder, or the page closed
        }
        catch (Exception e) when (e is StageException or HostKeyChangedException)
        {
            _files = [];
            List.ItemsSource = null;
            CountLine.Text = "";
            ShowEmpty(e.Message, failed: true);
        }
        finally
        {
            if (ReferenceEquals(_reading, reading))
            {
                _reading = null; // it is disposed next, and can't be cancelled after
                (Reading.IsActive, Reading.Visibility) = (false, Visibility.Collapsed);
            }
        }
    }

    // closed by the user: not again while Ferry runs, unless it is for another reason
    private static string? s_safetyRead;

    /// <summary>What there is to say of how safe the connection is, which is known once there was one.</summary>
    private void ShowSafety()
    {
        SafetyBar.Message = _host.Warning ?? "";
        SafetyBar.IsOpen = _host.Warning is { } warning && warning != s_safetyRead;
    }

    private void OnSafetyBarClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton)
            s_safetyRead = SafetyBar.Message;
    }

    /// <summary>Folders, then files, each by name as people count ("Part 2" before "Part 10"), and what starts with a dot after the others.</summary>
    private static IEnumerable<SftpEntry> InOrder(IEnumerable<SftpEntry> entries) =>
        entries.OrderBy(entry => !entry.IsFolder).ThenBy(entry => entry.Name.StartsWith('.')).ThenBy(entry => entry.Name, ByName);

    private static readonly StringComparer ByName =
        StringComparer.Create(System.Globalization.CultureInfo.CurrentCulture, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.NumericOrdering);

    private void ShowWhere(string? folder)
    {
        _folder = folder;
        UpButton.IsEnabled = folder is not null && Above(folder) is not null;
        var crumbs = new List<Crumb> { new(_host.Server, "/") };
        foreach (var part in (folder ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries))
            crumbs.Add(new Crumb(part, SftpPath(crumbs[^1].Path, part)));
        Crumbs.ItemsSource = crumbs;
    }

    private static string SftpPath(string folder, string name) => folder == "/" ? $"/{name}" : $"{folder}/{name}";

    /// <summary>What is in the folder, as far as its name has what is looked for.</summary>
    private void ShowFiles()
    {
        var words = FindBox.Text.Trim();
        var shown = words.Length == 0 ? _files : _files.Where(file => file.Name.Contains(words, StringComparison.CurrentCultureIgnoreCase)).ToList();
        List.ItemsSource = shown;
        var folders = shown.Count(file => file.Entry.IsFolder);
        var others = shown.Count - folders;
        CountLine.Text = string.Join(", ", new[] { Count(folders, "folder"), Count(others, "file") }.OfType<string>());
        ShowEmpty(shown.Count > 0 ? null : _files.Count == 0 ? "This folder is empty." : $"Nothing in this folder has “{words}” in its name.");
    }

    private static string? Count(int count, string what) => count == 0 ? null : $"{count:N0} {what}{(count == 1 ? "" : "s")}";

    private void ShowEmpty(string? words, bool failed = false)
    {
        EmptyPanel.Visibility = words is null ? Visibility.Collapsed : Visibility.Visible;
        Empty.Text = words ?? "";
        EmptyGlyph.Glyph = failed ? "\uE7BA" : "\uE8B7";
        AgainButton.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool IsComing(string path) => _host.Find(path) is { State: not (ServerDownloadState.Paused or ServerDownloadState.Failed) };

    private void FollowComing()
    {
        Coming.Visibility = _host.Downloads.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var coming = _host.Downloads.Select(download => download.Path).Distinct().Where(IsComing).ToHashSet(StringComparer.Ordinal);
        foreach (var file in _files)
            file.SetComing(coming.Contains(file.Entry.Path), _host.HasCome(file.Entry));
    }

    private void OnServerChanged()
    {
        if (_host.IsOffered)
            _ = OpenAsync(null);
    }

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not ServerFileViewModel file)
            return;
        if (file.Entry.IsFolder)
            _ = OpenAsync(file.Entry.Path);
        else if (file.IsViewable)
            View(file);
    }

    private void OnView(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ServerFileViewModel file })
            View(file);
    }

    /// <summary>It in the viewer, with the folder's other videos and pictures before and after it.</summary>
    private void View(ServerFileViewModel file)
    {
        var host = _host;
        var viewable = _files.Where(other => other.IsViewable).ToList();
        // the size and time are part of what it is: one that has changed is another file to the viewer
        var entries = viewable.ToDictionary(other => $"{host.Server}:{other.Entry.Path}|{other.Entry.Size}|{other.Entry.Modified?.ToUnixTimeSeconds()}", other => other.Entry, StringComparer.Ordinal);
        var files = entries.Select(pair => new BrowsedFile(
            new FileLink("server", new Uri("sftp://server" + string.Join('/', pair.Value.Path.Split('/').Select(Uri.EscapeDataString))), pair.Key),
            SealedServerFiles.Shown(pair.Value).Name, SealedServerFiles.Shown(pair.Value).Size, pair.Value.Modified)).ToList();
        var name = _folder is null or "/" ? host.Server : _folder[(_folder.LastIndexOf('/') + 1)..];
        MediaViewer.ShowFolder(_app, files, viewable.IndexOf(file), name,
            new MediaViewer.ServerFolder(
                (one, offset, length, cancel) => host.OpenReadAsync(entries[one.Link.Key], offset, length, cancel),
                (one, cancel) => host.LookAsync(entries[one.Link.Key], cancel),
                (one, video, lines, from, cancel) => host.Videos.OpenAsync(entries[one.Link.Key].Path, video, lines, from, cancel)),
            one =>
            {
                host.Download(entries[one.Link.Key]);
                return Task.FromResult(true);
            });
    }

    private void OnDownload(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ServerFileViewModel file })
            _host.Download(file.Entry);
    }

    /// <summary>The one whose button it is: an ItemsRepeater doesn't make it the row's DataContext, as a list does.</summary>
    private static ServerDownloadViewModel? Download(object sender) => (sender as FrameworkElement)?.Tag as ServerDownloadViewModel;

    private void OnPause(object sender, RoutedEventArgs e)
    {
        if (Download(sender) is { } download)
            _host.Pause(download);
    }

    private void OnResume(object sender, RoutedEventArgs e)
    {
        if (Download(sender) is { } download)
            _host.Resume(download);
    }

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        if (Download(sender) is { } download)
            _ = Dialogs.GuardAsync(XamlRoot, "It couldn't be removed", () => _host.RemoveAsync(download));
    }

    private void OnCrumb(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Item is Crumb crumb)
            _ = OpenAsync(crumb.Path);
    }

    private void OnHome(object sender, RoutedEventArgs e) => _ = OpenAsync(null);

    private void OnUp(object sender, RoutedEventArgs e) => Up();

    private void OnUpKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        Up();
    }

    private void Up()
    {
        if (_folder is { } folder && Above(folder) is { } above)
            _ = OpenAsync(above);
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => _ = OpenAsync(_folder);

    private void OnRefreshKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        _ = OpenAsync(_folder);
    }

    private void OnFindChanged(object sender, TextChangedEventArgs e)
    {
        if (_reading is null && AgainButton.Visibility == Visibility.Collapsed)
            ShowFiles();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => List.Padding = PageEdges.For(e.NewSize.Width);
}
