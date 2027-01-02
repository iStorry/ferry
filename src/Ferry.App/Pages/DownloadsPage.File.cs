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
    private const double PercentSize = 168;
    private const double WordsSize = 72;
    private const double CompactPercentSize = 96;
    private const double CompactWordsSize = 48;
    private const double LineHeightShare = 1.05;

    private static readonly Thickness WideFilePadding = new(24, 8, 32, 32);
    private static readonly Thickness NarrowFilePadding = new(12, 8, 16, 16);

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
        SelectionPause.Text = selected.All(row => row.CanResume) ? "Resume" : "Pause";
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
        FileView.ChangeView(null, 0, null, disableAnimation: true);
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
        FileCard.Background = ThemeBrushes.Get(failed ? ThemeBrushes.BadWash : ThemeBrushes.Card, ActualTheme);
        ShowEdge(FileCard);
        FileFill.Background = FileServerFill.Background = row.FillBrush;
        (FileFillColumn.Width, FileRestColumn.Width) = (row.FillWidth, row.RestWidth);
        FileServerFill.Visibility = row.ServerDone ? Visibility.Visible : Visibility.Collapsed;
        FileFigure.Text = row.ShowPercent ? row.Percent : row.StateText;
        SizeFigure();
        FileName.Text = row.Name;
        // the big line already says it when it is in words
        FileState.Text = row.CanPause && row.Line != row.Detail ? $"{row.Line}, {row.Detail}"
                         : row.ShowPercent ? $"{row.StateText}, {row.Detail}"
                         : row.Detail == row.StateText ? "" : row.Detail;
        FilePause.Content = row.CanResume ? "Resume" : row.CanRetry ? "Retry" : "Pause";
        FilePause.Visibility = row.CanPause || row.CanResume || row.CanRetry ? Visibility.Visible : Visibility.Collapsed;
        FileFolder.Visibility = _context.Where != DownloadPlace.RemoteQueue ? Visibility.Visible : Visibility.Collapsed;
        FileLimit.Visibility = row.CanLimit ? Visibility.Visible : Visibility.Collapsed;
        FileRename.Visibility = row.CanRename ? Visibility.Visible : Visibility.Collapsed;
        ShowFileFacts(FactsOf(row));
    }

    /// <summary>In high contrast no fill marks where a card is, so a line does.</summary>
    private void ShowEdge(Grid card)
    {
        card.BorderThickness = new Thickness(ThemeBrushes.HighContrast ? 1 : 0);
        card.BorderBrush = ThemeBrushes.Get(ThemeBrushes.CardStroke, ActualTheme);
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
        FileBody.Padding = compact ? NarrowFilePadding : WideFilePadding;
        SizeFigure();
        PlaceFacts();
    }

    /// <summary>What there is to know about the file, each with its whole value when that is more than it shows.</summary>
    private List<(string Name, string Value, string? Whole)> FactsOf(ItemViewModel row)
    {
        var item = row.Item;
        var facts = new List<(string Name, string Value, string? Whole)> { ("Downloads on", _context.WhereDisplay, null) };
        if (row.Source.Length > 0)
            facts.Add(("Read by", row.Source, null));
        var link = item.Link.Original.ToString();
        facts.Add(("Link", item.Link.Original.Host.Length > 0 ? $"{item.Link.Original.Host}{item.Link.Original.AbsolutePath}" : link, link));
        if (FolderFact(row) is { } folder)
            facts.Add(folder);
        if (item.Total is { } total)
            facts.Add(("Size", Units.Size(total), null));
        if (item.Connections > 0)
            facts.Add(("Connections", item.Connections.ToString(System.Globalization.CultureInfo.CurrentCulture), null));
        if (item.Retries > 0)
            facts.Add(("Retries", item.Retries.ToString(System.Globalization.CultureInfo.CurrentCulture), null));
        facts.Add(("Speed limit", item.SpeedLimit > 0 ? Units.Speed(item.SpeedLimit) : "None", null));
        if (item.Sha256 is { } sha)
            facts.Add(("SHA-256", item.State == QueueState.Done ? "Checked" : "Checked when it ends", sha));
        return facts;
    }

    /// <summary>
    /// Where the file is or will be. Before it comes here, a file on the server lands in the download folder; on a remote queue
    /// it stays on that machine, as a path of its own; here, as the queue says.
    /// </summary>
    private (string Name, string Value, string? Whole)? FolderFact(ItemViewModel row)
    {
        var item = row.Item;
        if (_context.Where == DownloadPlace.RemoteQueue)
            return (item.Path ?? item.Folder) is { Length: > 0 } there ? ("Saved there", there, there) : null;
        if (item.Path is { } path && (_context.Where == DownloadPlace.ThisPc || ItemViewModel.OnThisPc(item)))
            return ("Saved to", Folders.Shorten(Path.GetDirectoryName(path) ?? item.Folder), path);
        var folder = _context.Where == DownloadPlace.ThisPc ? item.Folder
            : row.HasAlbum ? Path.Combine(_context.DownloadFolder, row.Album)
            : _context.DownloadFolder;
        return ("Saves to", Folders.Shorten(folder), folder);
    }

    /// <summary>The facts on the cards already there, with cards added or taken away only when their number changed.</summary>
    private void ShowFileFacts(List<(string Name, string Value, string? Whole)> facts)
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
        var (card, ink) = (ThemeBrushes.Get(ThemeBrushes.Card, ActualTheme), ThemeBrushes.Get(ThemeBrushes.Secondary, ActualTheme));
        foreach (var (at, (name, value, whole)) in facts.Index())
        {
            _fileFacts[at].Show(name, value, whole, card, ink);
            ShowEdge(_fileFacts[at].Card);
        }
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

    /// <summary>A card with one thing to know about the file; only what changed is set on it.</summary>
    private sealed class FileFact
    {
        private const double ValueSize = 16;

        private readonly TextBlock _label = new() { Style = (Style)Application.Current.Resources["CaptionMutedStyle"] };
        private readonly TextBlock _shown = new() { FontSize = ValueSize, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        private string? _whole;

        public FileFact()
        {
            Card = new Grid { CornerRadius = new CornerRadius(20), Padding = new Thickness(24, 14, 24, 14) };
            var words = new StackPanel { Spacing = 2 };
            words.Children.Add(_label);
            words.Children.Add(_shown);
            Card.Children.Add(words);
        }

        public Grid Card { get; }

        public void Show(string name, string value, string? whole, Brush card, Brush ink)
        {
            if (name != _label.Text)
                _label.Text = name;
            if (value != _shown.Text)
                _shown.Text = value;
            if (whole != _whole)
                ToolTipService.SetToolTip(_shown, _whole = whole);
            (Card.Background, _label.Foreground) = (card, ink);
        }
    }
}
