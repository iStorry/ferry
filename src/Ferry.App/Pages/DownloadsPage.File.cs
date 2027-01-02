using Ferry.App.Services;
using Ferry.App.ViewModels;
using Ferry.Core.Queue;
using Ferry.Core.Text;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace Ferry.App.Pages;

/// <summary>A file up close, on a page of its own in place of the list, and the bar for the files that are selected.</summary>
public sealed partial class DownloadsPage
{
    // the big line of a file's page: how far it has come, or what it is doing when that is all there is to say
    private const double PercentSize = 120;
    private const double WordsSize = 56;
    private const double CompactPercentSize = 80;
    private const double CompactWordsSize = 40;
    private const double LineHeightShare = 1.05;
    private const string FolderGlyph = "\uE838";

    private readonly List<FileFact> _fileFacts = [];
    private ItemViewModel? _opened; // the file whose page is in place of the list
    private bool _compactFile;
    private (ItemViewModel? Row, QueueItem? Item, RowContext? Context) _fileShown;

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        foreach (var row in e.AddedItems.OfType<ItemViewModel>())
            row.Selected = true;
        foreach (var row in e.RemovedItems.OfType<ItemViewModel>())
            row.Selected = false;
        ShowSelection();
    }

    /// <summary>More than one file: the bar over the page's bottom edge.</summary>
    private void ShowSelection()
    {
        var selected = List.SelectedItems.OfType<ItemViewModel>().ToList();
        SelectionBar.Visibility = selected.Count > 1 && _opened is null ? Visibility.Visible : Visibility.Collapsed;
        if (selected.Count < 2)
            return;
        SelectionWords.Text = $"{selected.Count} selected";
        var left = selected.Sum(row => Math.Max(0, (row.Item.Total ?? 0) - row.Item.Done));
        SelectionDetail.Text = left > 0 ? $"{Units.Size(left)} left on them"
                             : selected.All(row => row.Item.State is QueueState.Done or QueueState.Skipped) ? "All finished" : "Size not known yet";
        SelectionNext.Visibility = selected.Any(row => row.CanMove) ? Visibility.Visible : Visibility.Collapsed;
        var resume = selected.All(row => row.CanResume);
        SelectionPause.Content = resume ? "Resume" : "Pause";
        ButtonIcon.SetGlyph(SelectionPause, resume ? Glyphs.Resume : Glyphs.Pause);
    }

    /// <summary>A click on a file's words opens it, unless it is to select more than one.</summary>
    private void OnRowTapped(object sender, TappedRoutedEventArgs e)
    {
        if (!IsDown(VirtualKey.Control) && !IsDown(VirtualKey.Shift) && ((FrameworkElement)sender).DataContext is ItemViewModel row)
            OpenFile(row);
    }

    private static bool IsDown(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void OpenFile(ItemViewModel row)
    {
        _opened = row;
        FileView.DataContext = row; // what its buttons act on
        ShowFile(row);
        List.Visibility = Visibility.Collapsed; // it keeps how far it is scrolled
        FileView.Visibility = Visibility.Visible;
        FileScroller.ChangeView(null, 0, null, disableAnimation: true);
        ShowSelection();
        FileView.UpdateLayout(); // the button can take the focus only once it is laid out
        FileBack.Focus(FocusState.Programmatic);
    }

    /// <summary>Back to the list, with the focus on the file it came from.</summary>
    private void CloseFile()
    {
        if (_opened is not { } row)
            return;
        _opened = null;
        FileView.Visibility = Visibility.Collapsed;
        List.Visibility = Visibility.Visible;
        ShowSelection();
        if (_onScreen && _byId.ContainsKey(row.Id))
            KeepFocusOn(row);
    }

    private void OnCloseFile(object sender, RoutedEventArgs e) => CloseFile();

    private void OnCloseFileAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        // a dialog or a menu over the page has Esc first
        if (_opened is null || VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot).Any(popup => popup.Child is not ToolTip))
            return;
        args.Handled = true;
        CloseFile();
    }

    /// <summary>The mouse's back button.</summary>
    private void OnFilePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(FileView).Properties.IsXButton1Pressed)
            return;
        e.Handled = true;
        CloseFile();
    }

    /// <summary>How it stands, and what there is to know about it. Nothing is touched unless the file or the words for it changed.</summary>
    private void ShowFile(ItemViewModel row)
    {
        if (_fileShown == (row, row.Item, _context))
            return;
        _fileShown = (row, row.Item, _context);
        var failed = row.Item.State == QueueState.Failed;
        FileCard.Background = ThemeBrushes.Get(ThemeBrushes.Card, ActualTheme);
        FileFigure.Foreground = ThemeBrushes.Get(failed ? ThemeBrushes.Critical : ThemeBrushes.Primary, ActualTheme);
        FileFill.Fill = FileServerFill.Background = row.FillBrush;
        (FileFill.Of, FileFill.Share) = (row, row.Share);
        FileServerFill.Visibility = row.ServerDone ? Visibility.Visible : Visibility.Collapsed;
        FileFigure.Text = row.ShowPercent ? row.Percent : row.StateText;
        SizeFigure();
        FileName.Text = row.Name;
        // the big line already says it when it is in words
        FileState.Text = row.CanPause && row.Line != row.Detail ? $"{row.Line}, {row.Detail}"
                         : row.ShowPercent ? $"{row.StateText}, {row.Detail}"
                         : row.Detail == row.StateText ? "" : row.Detail;
        FilePause.Content = row.CanResume ? "Resume" : row.CanRetry ? "Retry" : "Pause";
        ButtonIcon.SetGlyph(FilePause, row.CanResume ? Glyphs.Resume : row.CanRetry ? Glyphs.Retry : Glyphs.Pause);
        FilePause.Visibility = row.CanPause || row.CanResume || row.CanRetry ? Visibility.Visible : Visibility.Collapsed;
        FileFolder.Visibility = _context.Where != DownloadPlace.RemoteQueue ? Visibility.Visible : Visibility.Collapsed;
        FileLimit.Visibility = row.CanLimit ? Visibility.Visible : Visibility.Collapsed;
        FileRename.Visibility = row.CanRename ? Visibility.Visible : Visibility.Collapsed;
        ShowFileFacts(FactsOf(row));
    }

    private void SizeFigure()
    {
        FileFigure.FontSize = _opened?.ShowPercent == true ? _compactFile ? CompactPercentSize : PercentSize
                              : _compactFile ? CompactWordsSize : WordsSize;
        FileFigure.LineHeight = FileFigure.FontSize * LineHeightShare;
    }

    private void FitFile(bool compact)
    {
        _compactFile = compact;
        PageEdges.Under(FileBack, FileBody, ActualWidth);
        SizeFigure();
        PlaceFacts();
    }

    /// <summary>What there is to know about the file, each with its whole value when that is more than it shows.</summary>
    private List<Fact> FactsOf(ItemViewModel row)
    {
        var item = row.Item;
        var facts = new List<Fact> { new(Glyphs.For(_context.Where), "Downloads on", _context.WhereDisplay) };
        if (row.Source.Length > 0)
            facts.Add(new("\uEA86", "Read by", row.Source));
        var link = item.Link.Original.ToString();
        facts.Add(new("\uE71B", "Link", item.Link.Original.Host.Length > 0 ? $"{item.Link.Original.Host}{item.Link.Original.AbsolutePath}" : link, link));
        if (item.Unencrypted)
            facts.Add(new("\uE785", "Encryption", "None on the way", "The file came or comes over http or ftp, as its site has no https for it: others on the way can see it and could change it."));
        if (FolderFact(row) is { } folder)
            facts.Add(folder);
        if (item.Total is { } total)
            facts.Add(new("\uEDA2", "Size", Units.Size(total)));
        if (item.Connections > 0)
            facts.Add(new("\uE968", "Connections", item.Connections.ToString(System.Globalization.CultureInfo.CurrentCulture)));
        if (item.Retries > 0)
            facts.Add(new("\uE72C", "Retries", item.Retries.ToString(System.Globalization.CultureInfo.CurrentCulture)));
        facts.Add(new("\uEC4A", "Speed limit", item.SpeedLimit > 0 ? Units.Speed(item.SpeedLimit) : "None"));
        if (item.Sha256 is { } sha)
            facts.Add(new("\uEA18", "SHA-256", item.State == QueueState.Done ? "Checked" : "Checked when it ends", sha));
        return facts;
    }

    /// <summary>
    /// Where the file is or will be. Before it comes here, a file on the server lands in the download folder; on a remote queue
    /// it stays on that machine, as a path of its own; here, as the queue says.
    /// </summary>
    private Fact? FolderFact(ItemViewModel row)
    {
        var item = row.Item;
        if (_context.Where == DownloadPlace.RemoteQueue)
            return (item.Path ?? item.Folder) is { Length: > 0 } there ? new Fact(FolderGlyph, "Saved there", there, there) : null;
        if (item.Path is { } path && (_context.Where == DownloadPlace.ThisPc || ItemViewModel.OnThisPc(item)))
            return new(FolderGlyph, "Saved to", Folders.Shorten(Path.GetDirectoryName(path) ?? item.Folder), path);
        var folder = _context.Where == DownloadPlace.ThisPc ? item.Folder
            : row.HasAlbum ? Path.Combine(_context.DownloadFolder, row.Album)
            : _context.DownloadFolder;
        return new(FolderGlyph, "Saves to", Folders.Shorten(folder), folder);
    }

    /// <summary>The facts on the cards already there, with cards added or taken away only when their number changed.</summary>
    private void ShowFileFacts(List<Fact> facts)
    {
        var had = _fileFacts.Count;
        while (_fileFacts.Count > facts.Count)
        {
            FileFacts.Children.Remove(_fileFacts[^1].Card);
            _fileFacts.RemoveAt(_fileFacts.Count - 1);
        }
        while (_fileFacts.Count < facts.Count)
        {
            var fact = new FileFact();
            FileFacts.Children.Add(fact.Card);
            _fileFacts.Add(fact);
        }
        if (had != facts.Count)
            PlaceFacts();
        foreach (var (at, fact) in facts.Index())
            _fileFacts[at].Show(fact);
    }

    /// <summary>Two to a line, or one when there is no room for more.</summary>
    private void PlaceFacts()
    {
        var columns = _compactFile ? 1 : 2;
        var lines = (_fileFacts.Count + columns - 1) / columns;
        while (FileFacts.RowDefinitions.Count < lines)
            FileFacts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        while (FileFacts.RowDefinitions.Count > lines)
            FileFacts.RowDefinitions.RemoveAt(FileFacts.RowDefinitions.Count - 1);
        foreach (var (at, fact) in _fileFacts.Index())
        {
            Grid.SetRow(fact.Card, at / columns);
            Grid.SetColumn(fact.Card, at % columns);
            Grid.SetColumnSpan(fact.Card, _compactFile ? 2 : 1);
        }
    }

    private async void OnFilePause(object sender, RoutedEventArgs e)
    {
        var row = Row(sender);
        await RunAsync(q => row.CanResume ? q.ResumeAsync(row.Id) : row.CanRetry ? q.RetryAsync(row.Id) : q.PauseAsync(row.Id));
    }

    private async void OnPauseSelected(object sender, RoutedEventArgs e)
    {
        var selected = List.SelectedItems.OfType<ItemViewModel>().ToList();
        var resume = selected.All(row => row.CanResume);
        await RunAllAsync([.. selected.Where(row => resume || row.CanPause)], (q, row) => resume ? q.ResumeAsync(row.Id) : q.PauseAsync(row.Id));
    }

    private async void OnDownloadSelectedNext(object sender, RoutedEventArgs e) =>
        await MoveAsync(List.SelectedItems.OfType<ItemViewModel>(), QueueMove.First);

    private async void OnRemoveSelected(object sender, RoutedEventArgs e) => await RemoveAsync([.. List.SelectedItems.OfType<ItemViewModel>()]);

    private void OnClearSelection(object sender, RoutedEventArgs e) => List.SelectedItems.Clear();

    /// <summary>One thing to know about a file, with its whole value when that is more than it shows.</summary>
    private sealed record Fact(string Glyph, string Name, string Value, string? Whole = null);

    /// <summary>A card with one of them; only what changed is set on it.</summary>
    private sealed class FileFact
    {
        private readonly IconTile _tile = new();
        private readonly TextBlock _label = new() { Style = (Style)Application.Current.Resources["CaptionMutedStyle"] };
        private readonly TextBlock _shown = new() { Style = (Style)Application.Current.Resources["CardTitleStyle"], TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        private Fact? _fact;

        public FileFact()
        {
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(_label);
            words.Children.Add(_shown);
            Card = new Border { Style = (Style)Application.Current.Resources["TileCardStyle"], Child = SettingRows.Beside(_tile, words) };
        }

        public Border Card { get; }

        public void Show(Fact fact)
        {
            if (fact == _fact)
                return;
            if (fact.Whole != _fact?.Whole)
                ToolTipService.SetToolTip(_shown, fact.Whole);
            _fact = fact;
            (_tile.Glyph, _label.Text, _shown.Text) = (fact.Glyph, fact.Name, fact.Value);
        }
    }
}
