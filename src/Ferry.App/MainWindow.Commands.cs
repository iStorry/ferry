using System.Diagnostics;
using Ferry.App.Pages;
using Ferry.App.Services;
using Ferry.Core.Queue;
using Ferry.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Ferry.App;

/// <summary>
/// What Ctrl+K opens in the middle of the window: links to add, things to do, places to go. Enter runs the line that is marked. It lists
/// what can be done and found now, and keeps nothing that was typed or opened, so there is no list of recent ones.
/// </summary>
public sealed partial class MainWindow
{
    private const int MostFiles = 4;
    private const int MostSettings = 3;
    private const int MostTabs = 4;

    private const double MostCommandHeight = 580;
    private const double CommandMargin = 48;

    private string _toFix = ""; // links that weren't added, for the next time it opens
    private Control? _beforeCommands; // what had the focus
    private bool _beforeByKeyboard; // and its outline

    /// <summary>It is open, and the keys are its own.</summary>
    public bool IsChoosing => CommandLayer.Visibility == Visibility.Visible;

    private void OnCommandAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (IsChoosing)
            CloseCommands();
        else
            OpenCommands();
    }

    /// <summary>Open, unless there is nothing to do yet or something else has to be answered first.</summary>
    public void OpenCommands()
    {
        if (IsChoosing || Body.Visibility != Visibility.Visible || ClosingOverlay.Visibility == Visibility.Visible
            || VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Any(popup => popup.Child is ContentDialog))
            return;
        _beforeCommands = FocusManager.GetFocusedElement(Root.XamlRoot) as Control;
        _beforeByKeyboard = _beforeCommands?.FocusState == FocusState.Keyboard;
        (CommandBox.Text, _toFix) = (_toFix, "");
        ShowLines();
        PlaceCommands();
        CommandLayer.Visibility = Visibility.Visible;
        CommandBox.Focus(FocusState.Programmatic);
        CommandBox.Select(CommandBox.Text.Length, 0);
    }

    private void CloseCommands()
    {
        if (!IsChoosing)
            return;
        var before = _beforeCommands;
        _beforeCommands = null;
        // before it is gone: the focus would go to the first thing in the window, and after a key, with an outline it didn't have
        var how = _beforeByKeyboard ? FocusState.Keyboard : FocusState.Pointer;
        if (before?.Focus(how) != true)
            (ContentFrame.Content as Control)?.Focus(how);
        CommandLayer.Visibility = Visibility.Collapsed;
        CommandBox.Text = "";
        CommandList.ItemsSource = null;
    }

    /// <summary>In the middle with a full list; with a shorter one its top stays where it is, so the box doesn't move as it is typed in.</summary>
    private void PlaceCommands()
    {
        var high = Math.Clamp(Root.ActualHeight - 2 * CommandMargin, 0, MostCommandHeight);
        CommandCard.MaxHeight = high;
        CommandCard.Margin = new Thickness(24, Math.Max(0, (Root.ActualHeight - high) / 2), 24, 0);
    }

    /// <summary>What Enter will do with the text, under the box as it is typed or pasted.</summary>
    private void OnCommandTextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsChoosing)
            ShowLines();
    }

    private void ShowLines()
    {
        var lines = Lines(CommandBox.Text);
        CommandList.ItemsSource = lines;
        CommandList.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CommandNone.Visibility = lines.Count == 0 && CommandBox.Text.Trim().Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        CommandLine.Visibility = lines.Count > 0 || CommandNone.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        Mark(lines.Find(line => line.Run is not null));
    }

    /// <summary>The line Enter runs, said aloud, as the focus stays in the box.</summary>
    private void Mark(CommandItem? line)
    {
        if (ReferenceEquals(CommandList.SelectedItem, line))
            return;
        CommandList.SelectedItem = line;
        if (line is null)
            return;
        CommandList.ScrollIntoView(line);
        FrameworkElementAutomationPeer.FromElement(CommandBox)?.RaiseNotificationEvent(AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent, line.ToString(), "FerryCommand");
    }

    /// <summary>Its keys, before the box or the page under it sees them.</summary>
    private void OnCommandKey(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Escape:
                CloseCommands();
                break;
            case VirtualKey.Enter:
                Run(CommandList.SelectedItem as CommandItem);
                break;
            case VirtualKey.Down or VirtualKey.Up:
                // round from the last to the first; a line that only says something is passed over
                var lines = CommandList.Items.OfType<CommandItem>().Where(line => line.Run is not null).ToList();
                if (lines.Count > 0)
                    Mark(lines[(lines.FindIndex(line => ReferenceEquals(line, CommandList.SelectedItem)) + (e.Key == VirtualKey.Down ? 1 : lines.Count - 1)) % lines.Count]);
                break;
            case VirtualKey.Tab:
                break; // there is only the box to be in
            default:
                return;
        }
        e.Handled = true;
    }

    private void OnCommandPointed(object sender, PointerRoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is CommandItem { Run: not null } line)
            Mark(line);
    }

    private void OnCommandClick(object sender, ItemClickEventArgs e) => Run(e.ClickedItem as CommandItem);

    /// <summary>A click beside it closes it.</summary>
    private void OnCommandLayerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, CommandLayer))
            CloseCommands();
    }

    /// <summary>A key of the page's took the focus there, as Ctrl+F does: this is done with. Not so for the box's own menu, or another window.</summary>
    private void OnCommandLostFocus(object sender, RoutedEventArgs e)
    {
        if (!IsChoosing || FocusManager.GetFocusedElement(Root.XamlRoot) is not DependencyObject focused)
            return;
        for (DependencyObject? at = focused; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (ReferenceEquals(at, CommandLayer))
                return;
            if (!ReferenceEquals(at, Root))
                continue;
            _beforeCommands = focused as Control;
            _beforeByKeyboard = _beforeCommands?.FocusState == FocusState.Keyboard;
            CloseCommands();
            return;
        }
    }

    private void Run(CommandItem? line)
    {
        if (line?.Run is not { } run)
            return;
        CloseCommands();
        _ = Dialogs.GuardAsync(Root.XamlRoot, DidntWork, run);
    }

    private List<CommandItem> Lines(string text)
    {
        var words = text.Trim();
        var links = LinksIn(words);
        if (links.Length > 0)
            return LinkLines(links);
        var search = words.Length > 0 && _app.Browse.IsOffered;
        if (_app.IsDecoy)
            return [];
        if (words.Length == 0)
            return [.. Actions()];
        var lines = new List<CommandItem>();
        lines.AddRange(Actions().Concat(ByNameOnly()).Where(line => line.Title.Contains(words, StringComparison.OrdinalIgnoreCase)));
        lines.AddRange(OpenTabs(words));
        lines.AddRange(Files(words));
        lines.AddRange(Settings(words));
        if (search)
            lines.Add(new CommandItem("\uE721", $"Search albums for \"{words}\"", Run: () => Done(() => SearchAlbums(words))));
        return lines;
    }

    /// <summary>The text as links to add, when any of it is one; none otherwise.</summary>
    private static string[] LinksIn(string text)
    {
        var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Any(word => Uri.TryCreate(word, UriKind.Absolute, out _)) ? parts : [];
    }

    /// <summary>What Enter does with these links, then what each kind is and what reads it.</summary>
    private List<CommandItem> LinkLines(string[] links)
    {
        var sites = _app.Queue.Sites;
        var albums = links.Where(link => _app.Browse.TryReadPage(link, out var page, out _) && page.Kind == Ferry.Core.Browse.PageKind.Album).ToList();
        var count = links.Length - albums.Count;
        var off = links.Select(link => sites?.OffSiteOf(link)).OfType<Core.Sites.ISite>().FirstOrDefault();
        var lines = new List<CommandItem>
        {
            new(off is null ? "\ue896" : "\uea86",
                off is null ? count == 1 ? "Add this link" : $"Add {count} links" : $"{off.Name} is off",
                off is null ? _app.Settings.Boolean(SettingKey.AskBeforeAdding) ? "Shows each one's name and size first" : "" : $"Turn it on to download {(count == 1 ? "this" : "these")}",
                "Enter",
                () => Done(() => AddLinks(links))),
        };
        if (count == 0)
            lines.Clear(); // only albums: Enter opens them
        if (albums.Count > 0)
        {
            lines.Add(new CommandItem("\uF0E2", albums.Count == 1 ? "Open the album in Search" : $"Open {albums.Count} albums in Search",
                _app.Browse.SiteName, count == 0 ? "Enter" : "", () => Done(() => OpenAlbums(albums))));
        }
        if (sites is not null)
        {
            var kinds = links.Select(link => sites.TryParse(link, out var file, out _) ? sites.NameOf(file.SiteId) : null).OfType<string>()
                .GroupBy(name => name, StringComparer.Ordinal);
            foreach (var kind in kinds)
                lines.Add(new CommandItem("\ue71b", kind.Key, kind.Count() == 1 ? "" : $"{kind.Count()} links"));
        }
        return lines;
    }

    /// <summary>What can be done or gone to from here, the ones that apply now first: the list at rest.</summary>
    private IEnumerable<CommandItem> Actions()
    {
        var queue = _app.Queue.Queue;
        var items = queue?.Items ?? [];
        yield return new CommandItem("\uE77F", "Add links from the clipboard", "", "Ctrl V", AddFromClipboardAsync);
        if (items.Any(item => item.State is QueueState.Waiting or QueueState.Resolving or QueueState.Downloading or QueueState.OnServer or QueueState.Transferring))
            yield return new CommandItem("\uE769", "Pause all", Run: () => queue!.PauseAllAsync());
        if (items.Any(item => item.State == QueueState.Paused))
            yield return new CommandItem("\uE768", "Resume all", Run: () => queue!.ResumeAllAsync());
        if (!SpeedLimits.IsLocked(_app.Settings))
            yield return new CommandItem("\uEC4A", "Set a speed limit", SpeedLimits.Label(_app.Settings), Run: () => SpeedLimits.AskAsync(Root.XamlRoot, _app, SettingKey.SpeedLimit));
        yield return new CommandItem("\uE838", "Open the download folder", "", "Ctrl Shift O", () => Done(OpenDownloadFolder));
        yield return new CommandItem("\uE896", "Go to Downloads", Run: () => Done(ShowDownloads));
        if (BrowserItem.Visibility == Visibility.Visible)
        {
            yield return new CommandItem("\uE774", "Go to Search", Run: () => Done(ShowBrowser));
            yield return new CommandItem("\uE710", "New tab in Search", "", "Ctrl T", () => Done(NewTab));
        }
        if (LibraryItem.Visibility == Visibility.Visible)
            yield return new CommandItem("\uE8F1", "Go to the Library", Run: () => Done(ShowLibrary));
        if (ServerItem.Visibility == Visibility.Visible)
            yield return new CommandItem(Glyphs.Server, "Go to Server", Run: () => Done(() => ServerItem.IsChecked = true));
        if (FilesItem.Visibility == Visibility.Visible)
            yield return new CommandItem("\uE8B7", "Go to Server files", Run: () => Done(() => FilesItem.IsChecked = true));
        yield return new CommandItem("\uEA86", "Go to Plugins", Run: () => Done(ShowPlugins));
        yield return new CommandItem("\uE713", "Go to Settings", Run: () => Done(ShowSettings));
        yield return new CommandItem("\uE946", "About Ferry", Run: () => Done(ShowAbout));
    }

    /// <summary>The list at rest is short; these show once they are asked for by name.</summary>
    private IEnumerable<CommandItem> ByNameOnly()
    {
        yield return new CommandItem(Glyphs.For(_app.Queue.Where), $"Where downloads run: {_app.Queue.WhereDisplay}", Run: () => Done(ShowWhere));
        foreach (var action in Enum.GetValues<WhenDone>())
            yield return new CommandItem("\uE708", $"When the queue finishes: {WhenDoneActions.InSentence(action)}", action == _app.Queue.WhenDone ? "Chosen now" : "",
                Run: () => Done(() => _app.Queue.WhenDone = action));
        yield return new CommandItem(PluginCatalog.BuiltInGlyph, "Links Ferry reads by itself", "Built in", Run: () => Done(() => ShowPlugin(PluginCatalog.BuiltIn)));
        foreach (var plugin in PluginCatalog.All)
            yield return new CommandItem(plugin.Glyph, plugin.Name, "Plugin", Run: () => Done(() => ShowPlugin(plugin.Name)));
    }

    /// <summary>The Search page's tabs, by their names, in every session.</summary>
    private IEnumerable<CommandItem> OpenTabs(string words)
    {
        if (BrowserItem.Visibility != Visibility.Visible)
            return [];
        return _app.Tabs.Sessions.Sessions.SelectMany(session => session.Tabs, (session, tab) => (Session: session, Tab: tab, Name: _app.Tabs.NameOf(tab)))
            .Where(open => !open.Tab.IsBlank && open.Name.Contains(words, StringComparison.CurrentCultureIgnoreCase))
            .Take(MostTabs)
            .Select(open => new CommandItem("\uF0E2", open.Name, $"Open tab in {open.Session.Name}", Run: () => Done(() => ShowTab(open.Tab))));
    }

    private IEnumerable<CommandItem> Files(string words)
    {
        foreach (var item in (_app.Queue.Queue?.Items ?? []).Where(item => item.DisplayName.Contains(words, StringComparison.OrdinalIgnoreCase)).Take(MostFiles))
            yield return new CommandItem(Glyphs.ForFile(item.DisplayName), item.DisplayName, "In your queue", Run: () => Done(() => ShowFile(item.Id)));
    }

    private IEnumerable<CommandItem> Settings(string words)
    {
        foreach (var (key, section) in SettingsPage.Find(words).Take(MostSettings))
            yield return new CommandItem("\uE713", key.Title, "Setting", Run: () => Done(() => ShowSettings(section)));
    }

    /// <summary>Downloads, with this file in view.</summary>
    private void ShowFile(Guid id)
    {
        if (ContentFrame.Content is not DownloadsPage)
            ShowDownloads();
        (ContentFrame.Content as DownloadsPage)?.Reveal(id);
    }

    private async Task AddFromClipboardAsync()
    {
        if (await ClipboardText.ReadAsync() is { } text)
            AddLinks(LinkBatch.LinesOf(text));
        else
            await Dialogs.ShowErrorAsync(Root.XamlRoot, ClipboardText.ReadFailed, ClipboardText.Held);
    }

    private void OpenDownloadFolder()
    {
        try
        {
            var folder = Directory.CreateDirectory(_app.Settings.DownloadFolder).FullName;
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\""))?.Dispose();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _ = Dialogs.ShowErrorAsync(Root.XamlRoot, "Couldn't open the folder", e.Message); // a drive that's gone, say
        }
    }

    private static Task Done(Action action)
    {
        action();
        return Task.CompletedTask;
    }
}
