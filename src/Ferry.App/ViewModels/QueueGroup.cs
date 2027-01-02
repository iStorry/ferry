using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Ferry.App.Services;
using Ferry.Core.Queue;
using Ferry.Core.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Ferry.App.ViewModels;

/// <summary>
/// A section of the Downloads page: its files, under a title where how they look doesn't say what they are. In Now and
/// Paused, an album's files show together under its head; in Done, a line over them sums them up, and can hide them.
/// </summary>
public sealed class QueueGroup(QueueSection section) : ObservableCollection<object>
{
    private readonly List<ItemViewModel> _rows = [];
    private readonly HashSet<ItemViewModel> _leaving = [];
    private readonly Dictionary<string, AlbumGroupViewModel> _albums = new(StringComparer.Ordinal);
    private bool _unsettled;
    private bool _stripStale = true;

    public QueueSection Section { get; } = section;

    public string Title { get; } = section switch
    {
        QueueSection.NeedsYou => "Needs you",
        QueueSection.Now => "Now",
        QueueSection.UpNext => "Up next",
        QueueSection.Stopped => "Paused",
        _ => "Done",
    };

    /// <summary>What needs the user and what is downloading say so themselves, and Done has its own line.</summary>
    public bool ShowTitle => Section is QueueSection.UpNext or QueueSection.Stopped;

    public string CountText => _rows.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>Only files with this in their name show; "" for all.</summary>
    public string Filter
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            Arrange();
        }
    } = "";

    public IReadOnlyList<ItemViewModel> Rows => _rows;

    /// <summary>The Done section's summary; null in the others.</summary>
    public DoneStripViewModel? Strip { get; } = section == QueueSection.Done ? new DoneStripViewModel() : null;

    /// <summary>A file comes: it shows at <see cref="Settle"/>, so that any number of them cost one arrangement.</summary>
    public void Enter(ItemViewModel row)
    {
        _rows.Add(row);
        _unsettled = true;
    }

    /// <summary>A file goes: it leaves at <see cref="Settle"/>.</summary>
    public void Leave(ItemViewModel row)
    {
        _leaving.Add(row);
        _unsettled = true;
    }

    /// <summary>Files came or went, or were put in another order, since the last <see cref="Settle"/>.</summary>
    public bool IsUnsettled => _unsettled;

    /// <summary>The files in the queue's own order, which shows at <see cref="Settle"/>; one the queue no longer has stays last until it leaves.</summary>
    public void Order(IEnumerable<Guid> line)
    {
        var places = new Dictionary<Guid, int>();
        foreach (var id in line)
            places.TryAdd(id, places.Count);
        List<ItemViewModel> ordered = [.. _rows.OrderBy(row => places.GetValueOrDefault(row.Id, int.MaxValue))];
        if (ordered.SequenceEqual(_rows))
            return;
        _rows.Clear();
        _rows.AddRange(ordered);
        _unsettled = true;
    }

    /// <summary>The files that came and went since last time, shown.</summary>
    public void Settle()
    {
        if (!_unsettled)
            return;
        _unsettled = false;
        _rows.RemoveAll(_leaving.Contains);
        _leaving.Clear();
        Arrange();
    }

    /// <summary>Show or hide the files under the Done section's strip.</summary>
    public void ToggleFiles()
    {
        if (Strip is not { } strip)
            return;
        strip.ShowingFiles = !strip.ShowingFiles;
        Arrange();
    }

    /// <summary>The figures on the heads and the strip, as the files now are.</summary>
    /// <param name="byAlbum">every album's files in the queue, as an album's count of files isn't only those in this section</param>
    /// <param name="place">where the files are, in words: "In Downloads\Ferry"</param>
    public void RefreshSummaries(ILookup<string, ItemViewModel> byAlbum, string place, ElementTheme theme)
    {
        foreach (var album in _albums.Values)
            album.Refresh(byAlbum[album.Name], theme);
        if (Strip is { } strip)
        {
            strip.Refresh(_stripStale ? _rows : null, place);
            _stripStale = false;
        }
    }

    protected override void ClearItems()
    {
        _rows.Clear();
        _leaving.Clear();
        _albums.Clear();
        _unsettled = false;
        base.ClearItems();
    }

    /// <summary>The list as it should be now, reached with as few changes as can be, so rows keep their place and selection.</summary>
    private void Arrange()
    {
        _stripStale = true;
        this.MatchTo(Wanted());
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(CountText)));
    }

    private List<object> Wanted()
    {
        var rows = _rows.Where(row => Filter.Length == 0 || row.Name.Contains(Filter, StringComparison.OrdinalIgnoreCase)).ToList();
        if (Strip is { } strip)
        {
            if (rows.Count == 0)
                return [];
            foreach (var row in rows)
                row.UnderAlbum = false;
            return strip.ShowingFiles || Filter.Length > 0 ? [strip, .. rows] : [strip];
        }
        var byHead = Section is QueueSection.Now or QueueSection.Stopped;
        var ofAlbum = byHead ? rows.Where(row => row.HasAlbum).ToLookup(row => row.Album, StringComparer.Ordinal) : null;
        var wanted = new List<object>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (!byHead || !row.HasAlbum)
            {
                row.UnderAlbum = false;
                wanted.Add(row);
            }
            else if (seen.Add(row.Album))
            {
                var album = _albums.TryGetValue(row.Album, out var known) ? known : _albums[row.Album] = new AlbumGroupViewModel(row.Album, Section == QueueSection.Stopped);
                List<ItemViewModel> files = [.. ofAlbum![row.Album]];
                album.Rows = files;
                wanted.Add(album);
                foreach (var file in files)
                {
                    file.UnderAlbum = true;
                    wanted.Add(file);
                }
            }
        }
        foreach (var gone in _albums.Keys.Except(seen).ToList())
            _albums.Remove(gone);
        return wanted;
    }
}

/// <summary>What sums up a section: its figures change with every tick of a download, so each is only announced when it did.</summary>
public abstract partial class SummaryViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string property = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}

/// <summary>The head of an album's files in Now or Paused: filled as far as the album has come, and what it is doing.</summary>
public sealed partial class AlbumGroupViewModel(string name, bool isStopped) : SummaryViewModel
{
    public static Thickness Margin { get; } = new(0, 8, 0, 0);

    public string Name { get; } = name;

    /// <summary>Its files here are paused, so the head offers to carry on rather than to pause.</summary>
    public bool IsStopped { get; } = isStopped;
    public string ActionText => IsStopped ? "Resume the album" : "Pause the album";
    public string ActionGlyph => IsStopped ? "\uE768" : "\uE769";

    /// <summary>Its files in this section.</summary>
    public IReadOnlyList<ItemViewModel> Rows { get; set; } = [];

    public string Line { get; private set => Set(ref field, value); } = "";
    public string Percent { get; private set => Set(ref field, value); } = "0%";
    public GridLength FillWidth { get; private set => Set(ref field, value); } = new(0, GridUnitType.Star);
    public GridLength RestWidth { get; private set => Set(ref field, value); } = new(100, GridUnitType.Star);
    public Brush? FillBrush { get; private set => Set(ref field, value); }
    public Brush? Background { get; private set => Set(ref field, value); }

    public override string ToString() => $"{Name}, {Line}";

    /// <param name="rows">its files in the queue, in whichever section</param>
    public void Refresh(IEnumerable<ItemViewModel> rows, ElementTheme theme)
    {
        var (done, total, got, speed, count) = (0, 0L, 0L, 0.0, 0);
        foreach (var row in rows)
        {
            var item = row.Item;
            count++;
            done += item.State is QueueState.Done or QueueState.Skipped ? 1 : 0;
            total += item.Total ?? 0;
            got += item.Done;
            speed += double.IsFinite(item.BytesPerSecond) ? item.BytesPerSecond : 0;
        }
        var progress = total > 0 ? Math.Min(100, got * 100.0 / total) : 0;
        Line = $"{(IsStopped ? "Paused, " : "")}{done} of {count} {(count == 1 ? "file" : "files")}{(speed > 0 ? $" at {Units.Speed(speed)}" : "")}";
        Percent = $"{Math.Floor(progress):0}%";
        (FillWidth, RestWidth) = (new GridLength(progress, GridUnitType.Star), new GridLength(100 - progress, GridUnitType.Star));
        FillBrush = ThemeBrushes.Get(IsStopped ? ThemeBrushes.HoldWash : ThemeBrushes.Wash, theme);
        Background = ThemeBrushes.Get(ThemeBrushes.Card, theme);
    }
}

/// <summary>The Done section at a glance: how much, where, and the way to the files.</summary>
public sealed partial class DoneStripViewModel : SummaryViewModel
{
    private string _files = "";

    public static Thickness Margin { get; } = new(0, 16, 0, 0);

    public string Summary { get; private set => Set(ref field, value); } = "";
    public string Detail { get; private set => Set(ref field, value); } = "";

    public bool ShowingFiles
    {
        get;
        set
        {
            field = value;
            ToggleText = value ? "Hide" : "Show";
        }
    } = true;

    public string ToggleText { get; private set => Set(ref field, value); } = "Hide";

    public override string ToString() => $"Done, {Summary}, {Detail}";

    /// <param name="rows">the section's files, when they changed since last time</param>
    /// <param name="place">where they are, in words</param>
    public void Refresh(IReadOnlyList<ItemViewModel>? rows, string place)
    {
        if (rows is not null)
        {
            var albums = rows.Where(row => row.HasAlbum).Select(row => row.Album).Distinct(StringComparer.Ordinal).Count();
            var single = rows.Count(row => !row.HasAlbum);
            Summary = $"{rows.Count} file{(rows.Count == 1 ? "" : "s")}, {Units.Size(rows.Sum(row => row.Item.Total ?? row.Item.Done))}";
            var parts = new List<string>();
            if (albums > 0)
                parts.Add($"{albums} album folder{(albums == 1 ? "" : "s")}");
            if (single > 0)
                parts.Add($"{single} single file{(single == 1 ? "" : "s")}");
            _files = string.Join(" and ", parts);
        }
        Detail = $"{place}, {_files}";
    }
}

/// <summary>Which look an entry of the Downloads list has: a file, one that is only a line, an album's head, or the line over what is done.</summary>
public sealed partial class QueueEntryTemplates : DataTemplateSelector
{
    public DataTemplate? File { get; set; }
    public DataTemplate? Quiet { get; set; }
    public DataTemplate? Album { get; set; }
    public DataTemplate? Strip { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item switch
    {
        AlbumGroupViewModel => Album,
        DoneStripViewModel => Strip,
        ItemViewModel { IsQuiet: true } => Quiet,
        _ => File,
    };

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
