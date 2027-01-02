using System.ComponentModel;
using Ferry.App.Services;
using Ferry.Core.Browse;
using Ferry.Core.Text;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI.Text;

namespace Ferry.App.ViewModels;

/// <summary>
/// A Browser tab as the sidebar lists it and the Tabs page shows it on a card (docs/mocks/browser-tabs.html): what it is, how
/// it stands, and what is new in it. Only what moves or is new has the accent.
/// </summary>
public sealed class BrowserTabViewModel(BrowserTab tab, BrowserTabs tabs) : INotifyPropertyChanged
{
    private const string AlbumsGlyph = "\uF0E2";
    private const string SearchGlyph = "\uE721";
    private const int MosaicPlaces = 8;

    // room for the mark, the name and what follows it; in a narrow window the mark alone, in the middle
    private static readonly Thickness WideRow = new(10, 0, 10, 0);
    private static readonly Thickness CompactRow = new(11, 0, 11, 0);

    private bool _pointer;
    private bool _keyboard;
    private bool _compact;

    // the brushes, made again only when what they show changes
    private string? _coverOf;
    private IReadOnlyList<string>? _mosaicOf;

    public event PropertyChangedEventHandler? PropertyChanged;

    public BrowserTab Tab { get; } = tab;

    public string Name { get; private set; } = "";

    public string Initial { get; private set; } = "";

    public Brush? Cover { get; private set; }

    /// <summary>It is the one of its session that shows.</summary>
    public bool IsShowing { get; private set; }

    public string ListGlyph => Tab.Search.Length > 0 ? SearchGlyph : AlbumsGlyph;

    public bool IsReading => Tab.State == TabState.Reading;

    public Visibility ReadingTag => When(IsReading);

    public Visibility FailedTag => When(Tab.State == TabState.Failed);

    public Visibility WaitingTag => When(Tab.State == TabState.Waiting);

    public Visibility CoverTag => When(Tab.Link is not null && HasNoTrouble);

    public Visibility ListTag => When(Tab.Link is null && HasNoTrouble);

    public Visibility ShowingTag => When(IsShowing);

    public Visibility ShowingName => When(IsShowing && !_compact);

    public Visibility OtherName => When(!IsShowing && !_compact);

    public FontWeight Weight => IsShowing ? FontWeights.SemiBold : FontWeights.Normal;

    public Thickness RowPadding => _compact ? CompactRow : WideRow;

    /// <summary>With the pointer or the keyboard's focus on it, its close button is where its dot is else.</summary>
    public Visibility CloseTag => When(IsPointed && !_compact);

    public Visibility NewOnRow => When(Tab.NewFiles > 0 && !IsPointed && !_compact);

    public Visibility NewOnMark => When(Tab.NewFiles > 0 && _compact);

    public string CloseName => $"Close {Name}";

    // on a card

    public Visibility CardCoverTag => When(Tab.Link is not null);

    public Visibility CardListTag => When(Tab.Link is null && Tab.Listed.Count == 0);

    public Visibility MosaicTag => When(Tab.Link is null && Tab.Listed.Count > 0);

    /// <summary>The colours of a list's first albums, for its card; nothing in the places past the last.</summary>
    public IList<Brush?> Mosaic { get; private set; } = new Brush?[MosaicPlaces];

    /// <summary>Its cover is dimmed: there is nothing behind it to go back to yet.</summary>
    public double CoverOpacity => Tab.State is TabState.Failed or TabState.Waiting ? 0.45 : 1;

    public Visibility CardInitialTag => When(!IsReading);

    public Visibility CloseOnCard => When(IsPointed);

    public double HoverOpacity => IsPointed ? 1 : 0;

    public Visibility NewTag => When(Tab.NewFiles > 0);

    public string NewText => $"{Tab.NewFiles:N0} new";

    /// <summary>"212 files · 3.4 GB", or how it stands.</summary>
    public string Facts => Tab.State switch
    {
        TabState.Reading => "Reading…",
        TabState.Failed => "Couldn't read it",
        TabState.Waiting => "Waits for the server",
        TabState.Unread => "Read when you look at it",
        _ when Tab.Link is null => Tab.Search.Length > 0 ? "Albums found" : "Latest albums",
        _ => string.Join(" · ", new[] { Tab.Files is { } files ? Count(files, "file") : null, Tab.Size is { } size ? Units.Size(size) : null }.OfType<string>()),
    };

    public Visibility PlainFacts => When(HasNoTrouble || IsReading);

    private bool HasNoTrouble => Tab.State is TabState.Unread or TabState.Read;

    private bool IsPointed => _pointer || _keyboard;

    /// <summary>"1 tab", "3 tabs".</summary>
    public static string Count(int count, string one) => count == 1 ? $"1 {one}" : $"{count:N0} {one}s";

    /// <summary>The tab as it is now.</summary>
    /// <param name="showing">it is the one of its session that shows</param>
    /// <param name="compact">the sidebar is icons only</param>
    public void Refresh(bool showing, bool compact = false)
    {
        (IsShowing, _compact, Name) = (showing, compact, tabs.NameOf(Tab));
        Initial = AlbumCovers.Initial(Name);
        if (Tab.Link != _coverOf)
        {
            _coverOf = Tab.Link;
            Cover = Tab.Link is null ? null : AlbumCovers.Placeholder(tabs.TryPageOf(Tab, out var page) ? page.Slug : Tab.Link);
        }
        if (!ReferenceEquals(Tab.Listed, _mosaicOf))
        {
            _mosaicOf = Tab.Listed;
            Mosaic = [.. Enumerable.Range(0, MosaicPlaces).Select(place => place < Tab.Listed.Count ? AlbumCovers.Placeholder(Tab.Listed[place]) : null)];
        }
        Tell();
    }

    public void SetPointer(bool over) => Point(over, _keyboard);

    public void SetKeyboard(bool on) => Point(_pointer, on);

    /// <summary>What a screen reader says.</summary>
    public override string ToString() => string.Join(", ", new[]
    {
        Name,
        IsShowing ? "showing" : null,
        Tab.State switch { TabState.Reading => "reading", TabState.Failed => "couldn't be read", TabState.Waiting => "waits for the server", _ => null },
        Tab.NewFiles > 0 ? NewText : null,
    }.OfType<string>());

    private void Point(bool pointer, bool keyboard)
    {
        if ((pointer, keyboard) == (_pointer, _keyboard))
            return;
        (_pointer, _keyboard) = (pointer, keyboard);
        Tell();
    }

    private void Tell() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("")); // all of it: a row is small

    private static Visibility When(bool shows) => shows ? Visibility.Visible : Visibility.Collapsed;
}
