using System.Net;
using Ferry.Core;
using Ferry.Core.Files;
using Ferry.Core.Http;
using Ferry.Core.Queue;
using Ferry.Core.Sites;
using Ferry.Core.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Ferry.App.Services;

/// <summary>
/// Reads what a link leads to, where the download will happen (this PC, or the server in server mode), so that the site
/// hears from that machine alone: the file's name and size as its site gives them.
/// </summary>
/// <exception cref="StageException">it couldn't be read</exception>
public delegate Task<(string Name, long? Size, bool Unencrypted)> LinkReader(FileLink link, RequestDetails details, CancellationToken cancel);

/// <summary>
/// What is about to be added, before it is: each link's name and size as its server gives them, which plugin
/// reads it, where the files go, and for a file behind a login what to send with the requests. Reading the links goes on while the
/// dialog is open, where the download will happen (<see cref="LinkReader"/>).
/// </summary>
public sealed class AddLinksDialog : IDisposable
{
    private const int LinksAtOnce = 4;
    private const double ListHeight = 232;

    private sealed record Row(FileLink Link, IconTile Tile, TextBlock Name, TextBlock Facts, ProgressRing Reading);

    private readonly SiteCatalog _sites;
    private readonly IReadOnlyList<FileLink> _links;
    private readonly ElementTheme _theme;
    private readonly List<Row> _rows = [];
    private readonly TextBox _name = new() { Header = "Save as" };
    private readonly CardGroup _more = new(); // where they go, made again for another folder, and what else they need
    private readonly TextBox _referer = new() { Header = "Referer", PlaceholderText = "The page the link came from" };
    private readonly TextBox _cookies = new() { Header = "Cookies", PlaceholderText = "name=value; name2=value2" };
    private readonly TextBox _headers = new() { Header = "More headers", PlaceholderText = "Name: value, one a line", AcceptsReturn = true, MinHeight = 72 };
    private readonly TextBox _checksum = new() { Header = "SHA-256 the finished file should have", PlaceholderText = "From the page you got the link from" };
    private readonly TextBlock _problem = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private CancellationTokenSource _reading = new();
    private RequestDetails _details = RequestDetails.None;
    private string? _sha256;
    private string _chosenFolder;
    private readonly LinkReader _read;
    private readonly bool _onServer;

    private AddLinksDialog(SiteCatalog sites, IReadOnlyList<FileLink> links, string folder, ElementTheme theme, LinkReader read, bool onServer)
    {
        (_sites, _links, _chosenFolder, _theme, _read, _onServer) = (sites, links, folder, theme, read, onServer);
    }

    /// <summary>Ask; the options to add the links with, or null when cancelled.</summary>
    /// <param name="sites">which plugin each link is read by, for the row</param>
    /// <param name="read">reads each link for its name and size, where the download will happen</param>
    /// <param name="onServer">a server downloads the files: it reads the links and gets the login, and the folder here isn't chosen</param>
    public static async Task<AddOptions?> ShowAsync(XamlRoot? root, SiteCatalog sites, IReadOnlyList<FileLink> links, string folder, ElementTheme theme,
                                                    LinkReader read, bool onServer)
    {
        using var dialog = new AddLinksDialog(sites, links, folder, theme, read, onServer);
        var content = dialog.Build();
        _ = dialog.ReadLinksAsync();
        var title = links.Count == 1 ? "Add this download?" : $"Add {links.Count} downloads?";
        var choice = await Dialogs.ChooseAsync(root, title, content, "Start", "Add paused", dialog.ReadDetails);
        await dialog._reading.CancelAsync();
        return choice == ContentDialogResult.None ? null : dialog.Options(folder, paused: choice == ContentDialogResult.Secondary);
    }

    public void Dispose() => _reading.Dispose();

    private AddOptions Options(string defaultFolder, bool paused) => new(
        _links.Count == 1 && _name.Text.Trim() is { Length: > 0 } name ? name : null,
        _chosenFolder == defaultFolder ? null : _chosenFolder,
        _details,
        paused,
        _sha256);

    private StackPanel Build()
    {
        var content = new StackPanel { Spacing = 8, MinWidth = 440 };
        content.Children.Add(BuildLinks());
        if (_links.Count == 1)
            content.Children.Add(_name);
        _more.Children.Add(BuildDetails());
        if (!_onServer)
        {
            _more.Children.Insert(0, FolderCard());
            _more.Margin = new Thickness(0, _links.Count == 1 ? 8 : 0, 0, 0);
        }
        content.Children.Add(_more);
        _problem.Foreground = ThemeBrushes.Get(ThemeBrushes.Critical, _theme);
        content.Children.Add(_problem);
        return content;
    }

    /// <summary>The links, as the rows of a card; many scroll.</summary>
    private ScrollViewer BuildLinks()
    {
        var resources = Application.Current.Resources;
        var list = new CardGroup();
        foreach (var link in _links)
        {
            var name = new TextBlock { Text = link.Label, Style = (Style)resources["CardTitleStyle"], TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
            var facts = new TextBlock { Text = "Reading…", Style = (Style)resources["CaptionMutedStyle"], MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTipService.SetToolTip(name, link.Original.ToString());
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(name);
            words.Children.Add(facts);
            var reading = new ProgressRing { Width = 16, Height = 16, MinWidth = 16, MinHeight = 16, VerticalAlignment = VerticalAlignment.Center, IsActive = true };
            Grid.SetColumn(reading, 1);
            var row = new Grid { ColumnSpacing = 16 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(words);
            row.Children.Add(reading);
            var tile = new IconTile { Glyph = Glyphs.ForFile(link.Label) };
            list.Children.Add(new Border { Child = SettingRows.Beside(tile, row) });
            _rows.Add(new Row(link, tile, name, facts, reading));
        }
        return new ScrollViewer { Content = list, MaxHeight = ListHeight, CornerRadius = new CornerRadius(20) };
    }

    private Border FolderCard()
    {
        var change = new Button { Content = "Change…", Style = (Style)Application.Current.Resources["SoftRowPillStyle"] };
        change.Click += async (_, _) => await PickFolderAsync();
        var card = SettingRows.Card("\uE838", $"Save to {Folders.Shorten(_chosenFolder)}", Free(), change);
        ToolTipService.SetToolTip(card, _chosenFolder);
        return card;
    }

    /// <summary>The room left where they would go, if the drive says.</summary>
    private string Free()
    {
        try
        {
            return $"{Units.Size(new DriveInfo(_chosenFolder).AvailableFreeSpace)} free";
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return ""; // a drive that's gone, or a share that won't say: choosing it still says why when it is used
        }
    }

    /// <summary>What a file behind a login needs, and what to check it against, on a card that opens for them.</summary>
    private Border BuildDetails()
    {
        var fields = new StackPanel { Spacing = 12, Margin = new Thickness(0, 12, 8, 8), Visibility = Visibility.Collapsed };
        if (_links.Count == 1)
            fields.Children.Add(_checksum);
        foreach (var box in new[] { _referer, _cookies, _headers })
        {
            box.LostFocus += (_, _) => OnDetailsEdited();
            fields.Children.Add(box);
        }
        fields.Children.Add(new TextBlock
        {
            Text = _onServer
                ? "Cookies and headers are for a file behind a login. They go to your server with the link, stay in its memory until the file is done, and go only to the link's site."
                : "Cookies and headers are for a file behind a login. They stay encrypted on this PC until the file is done, and go only to the link's site.",
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["CaptionMutedStyle"],
        });
        var (title, what) = _links.Count == 1
            ? ("Login and checksum", "Cookies, headers or a SHA-256, for a file behind a login")
            : ("Login", "Cookies or headers, for files behind a login");
        var open = new Button { Content = "Add", Style = (Style)Application.Current.Resources["SoftRowPillStyle"] };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open, $"{title}: add");
        open.Click += (_, _) =>
        {
            var show = fields.Visibility == Visibility.Collapsed;
            fields.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            open.Content = show ? "Hide" : "Add";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open, $"{title}: {(show ? "hide" : "add")}");
        };
        var card = SettingRows.Card("\uE8D7", title, what, open);
        var row = card.Child;
        card.Child = null;
        var all = new StackPanel();
        all.Children.Add(row);
        all.Children.Add(fields);
        card.Child = all;
        return card;
    }

    private async Task PickFolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.Window!.Handle);
        if (await picker.PickSingleFolderAsync() is not { } folder)
            return;
        _chosenFolder = folder.Path;
        _more.Children[0] = FolderCard();
    }

    /// <summary>What was typed, as details; false, and it says why, while it can't be used.</summary>
    private bool ReadDetails()
    {
        var lines = _headers.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (!RequestDetails.TryCreate(_referer.Text, _cookies.Text, lines, out var details, out var reason))
        {
            (_problem.Text, _problem.Visibility) = (reason, Visibility.Visible);
            return false;
        }
        if (!FileChecksum.TryRead(_checksum.Text, out var sha256))
        {
            (_problem.Text, _problem.Visibility) = ("That is not a SHA-256, which is 64 letters and digits.", Visibility.Visible);
            return false;
        }
        _problem.Visibility = Visibility.Collapsed;
        (_details, _sha256) = (details, sha256);
        return true;
    }

    /// <summary>A login may be what a link needed: read them again with what was typed, if it changed anything.</summary>
    private void OnDetailsEdited()
    {
        var before = _details;
        if (ReadDetails() && _details != before)
            _ = ReadLinksAsync();
    }

    /// <summary>Each link's name and size, as they come; one that can't be read says so, and can still be added.</summary>
    private async Task ReadLinksAsync()
    {
        var previous = _reading;
        _reading = new CancellationTokenSource();
        var cancel = _reading.Token;
        await previous.CancelAsync();
        previous.Dispose();
        using var slots = new SemaphoreSlim(LinksAtOnce);
        await Task.WhenAll(_rows.Select(row => ReadAsync(row, _details, slots, cancel)));
    }

    private async Task ReadAsync(Row row, RequestDetails details, SemaphoreSlim slots, CancellationToken cancel)
    {
        try
        {
            await slots.WaitAsync(cancel);
            try
            {
                var (name, size, unencrypted) = await _read(row.Link, details, cancel);
                row.Name.Text = name;
                row.Tile.Glyph = Glyphs.ForFile(name);
                (row.Tile.Ground, row.Tile.Tone) = (null, null);
                if (_links.Count == 1)
                    _name.PlaceholderText = name;
                var facts = size is { } bytes ? Units.Size(bytes) : "Size not known yet";
                if (_sites.NameOf(row.Link.SiteId) is { } plugin)
                    facts = $"{facts}, read by {plugin}";
                row.Facts.Text = unencrypted ? $"{facts}. Not encrypted: others on the way can see or change it" : facts;
                row.Facts.ClearValue(TextBlock.ForegroundProperty);
                if (unencrypted)
                    row.Facts.Foreground = ThemeBrushes.Get(ThemeBrushes.Caution, row.Facts.ActualTheme);
                row.Reading.IsActive = false;
                row.Reading.Visibility = Visibility.Collapsed;
            }
            finally
            {
                slots.Release();
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // the dialog closed, or the links are being read again
        }
        catch (StageException e)
        {
            ShowNotRead(row, Words(e), e.Message);
        }
#pragma warning disable CA1031 // whatever stopped this read, its row must stop saying it is reading, and the others go on
        catch (Exception e)
#pragma warning restore CA1031
        {
            CrashLog.Write("reading a link", e);
            ShowNotRead(row, e.Message, e.Message);
        }
    }

    /// <summary>What a site's answer means for the link, where that is known; else what the site said.</summary>
    private static string Words(StageException e) => e.Status switch
    {
        HttpStatusCode.NotFound or HttpStatusCode.Gone => "The file isn't there any more, or the link has a mistake in it",
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "The site won't give this file without a login. Add one below",
        HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable => "The site is busy. Add it anyway, and Ferry tries again",
        _ => e.Message,
    };

    /// <param name="all">what the site said in full, which can be long</param>
    private void ShowNotRead(Row row, string words, string all)
    {
        row.Tile.ShowProblem(_theme);
        row.Facts.Text = words;
        ToolTipService.SetToolTip(row.Facts, all);
        row.Facts.Foreground = ThemeBrushes.Get(ThemeBrushes.Critical, _theme);
        row.Reading.IsActive = false;
        row.Reading.Visibility = Visibility.Collapsed;
    }
}
