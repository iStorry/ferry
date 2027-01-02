using System.ComponentModel;
using Ferry.App.Services;
using Ferry.Core;
using Ferry.Core.Queue;
using Ferry.Core.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Ferry.App.ViewModels;

/// <summary>
/// One row of the Downloads page: a <see cref="QueueItem"/> put into words, and filled as far as it has come. One that
/// waits or is done is a quiet line (<see cref="IsQuiet"/>).
/// </summary>
public sealed partial class ItemViewModel(QueueItem item) : INotifyPropertyChanged
{
    // how far a row goes towards the text when it is pointed at
    private const double PointedAtLift = 0.05;

    private const string SizeUnknown = "Size not known yet";

    private const double RowGap = 8;
    private const double Corner = 20;
    private const string TickGlyph = "\uE73E";

    private static readonly PropertyChangedEventArgs AllChanged = new(string.Empty);

    // what changes with every tick of a download; the rest changes with its state, or when it is said again
    private static readonly PropertyChangedEventArgs[] ProgressChanged = Changes(nameof(Percent), nameof(Share), nameof(LineShare), nameof(Line), nameof(Detail));
    private static readonly PropertyChangedEventArgs[] MarkChanged = Changes(nameof(RowBackground), nameof(RingBrush), nameof(MoreOpacity));

    private static readonly PropertyChangedEventArgs[] DoneChanged = Changes(nameof(Glyph), nameof(QuietGlyphBrush));
    private static readonly PropertyChangedEventArgs[] PlaceChanged = Changes(nameof(Corners), nameof(Edge), nameof(ShowDivider));

    // shared by every row: a tick of a download makes no brushes
    private static readonly Dictionary<(bool Dark, bool HighContrast), Brush> Lifts = [];
    private static readonly SolidColorBrush Clear = new(Microsoft.UI.Colors.Transparent);

    public event PropertyChangedEventHandler? PropertyChanged;

    public QueueItem Item { get; private set; } = item;

    public Guid Id => Item.Id;

    public string Name { get; private set; } = item.DisplayName;

    /// <summary>The album it is downloaded for (its folder in the download folder), or "" for none.</summary>
    public string Album { get; private set; } = "";
    public bool HasAlbum => Album.Length > 0;

    /// <summary>Where on the Downloads page it shows.</summary>
    public QueueSection Section => QueueSections.Of(Item);

    /// <summary>It waits or is done, so it is only a line, without a row of its own to fill.</summary>
    public bool IsQuiet => Section is QueueSection.UpNext or QueueSection.Done;

    /// <summary>What kind of file it is.</summary>
    public string Glyph => JustDone ? TickGlyph : Glyphs.ForFile(Name);

    /// <summary>What needs the user has its icon and its words in coral, on a card like any other.</summary>
    public Brush? GlyphBrush => Item.State == QueueState.Failed ? ThemeBrushes.Get(ThemeBrushes.Critical, _theme) : null;
    public Brush? GlyphGround => Item.State == QueueState.Failed ? ThemeBrushes.Get(ThemeBrushes.BadWash, _theme) : null;
    public Brush? LineBrush => ThemeBrushes.Get(Item.State == QueueState.Failed ? ThemeBrushes.Critical : ThemeBrushes.Secondary, _theme);

    /// <summary>In the list of what is done, its icon.</summary>
    public Brush? QuietGlyphBrush => ThemeBrushes.Get(JustDone ? ThemeBrushes.Accent : ThemeBrushes.Tertiary, _theme);

    /// <summary>It was done a moment ago: a tick is where its icon is.</summary>
    public bool JustDone
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            Raise(DoneChanged);
        }
    }

    /// <summary>How much of the row is filled: as far as the file has come, from 0 to 1.</summary>
    public double Share => ShowPercent ? Progress / 100 : 0;
    public Brush? FillBrush { get; private set; }

    /// <summary>In its album's card, the line under it is what fills: a fill in each of its rows would be stripes.</summary>
    public double LineShare => Share;
    public Brush? LineFill => ThemeBrushes.Get(Item.State == QueueState.Paused ? ThemeBrushes.Tertiary : ThemeBrushes.Accent, _theme);

    /// <summary>In server mode, the server has all of it: a fainter fill, which what comes here covers.</summary>
    public bool ServerDone { get; private set; }

    public double Progress { get; private set; }
    public string Percent => $"{Math.Floor(Progress):0}%";
    public bool ShowPercent { get; private set; }

    /// <summary>Selected is a ring, as the fill is taken; pointed at is a little darker.</summary>
    public Brush? RowBackground =>
        IsQuiet ? Hovered ? ThemeBrushes.Get(ThemeBrushes.Subtle, _theme) : Clear
        : Hovered ? Lifted() : ThemeBrushes.Get(ThemeBrushes.Card, _theme);

    public Brush? RingBrush =>
        Selected ? ThemeBrushes.Get(ThemeBrushes.Primary, _theme) : Clear;

    private ElementTheme _theme;

    /// <summary>It is in its album's card, under the head.</summary>
    public bool UnderAlbum { get; set; }

    /// <summary>It ends its album's card.</summary>
    public bool EndsAlbum
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            Raise(PlaceChanged);
        }
    }

    public CornerRadius Corners => !UnderAlbum ? new(Corner) : EndsAlbum ? new(0, 0, Corner, Corner) : default;

    /// <summary>The card's edge, as much of it as is this row's.</summary>
    public Thickness Edge => !UnderAlbum ? new(1) : new(1, 0, 1, EndsAlbum ? 1 : 0);
    public bool ShowDivider => !EndsAlbum;

    /// <summary>Around it in the list.</summary>
    public Thickness Margin => new(0, IsQuiet || UnderAlbum ? 0 : RowGap, 0, 0);

    /// <summary>Which plugin read it; "" until it is known.</summary>
    public string Source { get; set; } = "";

    public bool Selected
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            Raise(MarkChanged);
        }
    }

    /// <summary>The pointer is over it.</summary>
    public bool Hovered
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            Raise(MarkChanged);
        }
    }

    /// <summary>The rest of what can be done shows when it is wanted: on hover, when selected, and always for what needs the user.</summary>
    public double MoreOpacity => Hovered || Selected || Item.State == QueueState.Failed ? 1 : 0;

    public string StateText { get; private set; } = "";

    /// <summary>What the row says of it, in short.</summary>
    public string Line { get; private set; } = "";

    /// <summary>The same with all there is to say, for a tooltip and the file's own page.</summary>
    public string Detail { get; private set; } = "";

    /// <summary>Lines its words may take: all of an error (0, no limit), one otherwise.</summary>
    public int LineCount => Item.State == QueueState.Failed ? 0 : 1;

    /// <summary>What a screen reader says for the row.</summary>
    public override string ToString() =>
        string.Join(", ", new[] { Name, Line.StartsWith(StateText, StringComparison.Ordinal) ? "" : StateText, Line }.Where(s => s.Length > 0));

    public bool CanPause { get; private set; }
    public bool CanResume { get; private set; }
    public bool CanCancel { get; private set; }
    public bool CanRetry { get; private set; }
    public bool CanOpenFolder { get; private set; }
    public bool CanRename { get; private set; }

    /// <summary>It waits in a line whose order is Ferry's to change.</summary>
    public bool CanMove { get; private set; }

    /// <summary>The limit is the download's: there is none once the file is downloaded (on the server, coming here, done).</summary>
    public bool CanLimit => Item.State is not (QueueState.Done or QueueState.Skipped or QueueState.OnServer or QueueState.Transferring);


    /// <summary>What the row's looks follow, apart from the figures of a download going on.</summary>
    private (QueueState State, string Name, string Album, bool ShowPercent, bool CanOpenFolder) Shape => (Item.State, Name, Album, ShowPercent, CanOpenFolder);

    /// <summary>The system's high contrast colours changed: the brushes made from them are out of date.</summary>
    public static void ForgetBrushes() => Lifts.Clear();

    private Brush Lifted()
    {
        var key = (_theme == ElementTheme.Dark, ThemeBrushes.HighContrast);
        if (Lifts.TryGetValue(key, out var known))
            return known;
        var (card, ink) = (((SolidColorBrush)ThemeBrushes.Get(ThemeBrushes.Card, _theme)).Color, ((SolidColorBrush)ThemeBrushes.Get(ThemeBrushes.Primary, _theme)).Color);
        return Lifts[key] = new SolidColorBrush(ThemeBrushes.Mix(card, ink, PointedAtLift));
    }

    /// <summary>Put <paramref name="item"/> into words; ignored unless it is newer than what is shown.</summary>
    public void Update(QueueItem item, RowContext context)
    {
        if (item.Revision <= Item.Revision)
            return;
        var was = Shape;
        Item = item;
        Describe(context);
        if (Shape == was)
            Raise(ProgressChanged);
        else
            PropertyChanged?.Invoke(this, AllChanged);
    }

    /// <summary>Say the same item again: what it depends on besides itself changed.</summary>
    public void Refresh(RowContext context)
    {
        Describe(context);
        PropertyChanged?.Invoke(this, AllChanged);
    }

    private static PropertyChangedEventArgs[] Changes(params string[] names) => [.. names.Select(name => new PropertyChangedEventArgs(name))];

    private void Raise(PropertyChangedEventArgs[] changes)
    {
        foreach (var change in changes)
            PropertyChanged?.Invoke(this, change);
    }

    private void Describe(RowContext context)
    {
        var item = Item;
        _theme = context.Theme;
        var (server, machine) = (context.Where == DownloadPlace.Server, context.WhereDisplay);
        var there = server ? "the server" : machine;
        Name = item.DisplayName;
        Album = QueueSections.AlbumOf(item.Folder, context.AlbumRoot) ?? "";
        Progress = PercentOf(item);
        FillBrush = context.Wash;
        (ShowPercent, ServerDone) = (false, false);
        var measured = item.Total is > 0;
        // under an album's head, the head says it
        var ofAlbum = HasAlbum && Section == QueueSection.UpNext ? $"{Album}, " : "";
        var size = Sizes(item);
        string? said = null; // the detail, unless there is a shorter way to say it

        CanPause = item.State is QueueState.Waiting or QueueState.Resolving or QueueState.Downloading or QueueState.OnServer or QueueState.Transferring;
        CanResume = item.State == QueueState.Paused;
        CanCancel = item.State is QueueState.Waiting or QueueState.Resolving or QueueState.Downloading or QueueState.Paused
                                  or QueueState.OnServer or QueueState.Transferring;
        CanRetry = item.State is QueueState.Failed or QueueState.Cancelled;
        CanOpenFolder = context.Where != DownloadPlace.RemoteQueue && item.State is QueueState.Done or QueueState.Skipped && item.Path is not null;
        CanRename = item.State == QueueState.Waiting && item.Path is null;
        CanMove = item.State == QueueState.Waiting && context.Where != DownloadPlace.RemoteQueue;

        switch (item.State)
        {
            case QueueState.Waiting:
                StateText = "Waiting";
                Detail = ofAlbum + (context.Where != DownloadPlace.ThisPc ? $"Waiting on {there}"
                    : context.Schedule is { } schedule && !schedule.IsOpen(TimeOnly.FromDateTime(DateTime.Now))
                    ? $"Starts at {schedule.Start:HH:mm}, on the schedule"
                    : item.Total is { } known ? Units.Size(known) : SizeUnknown);
                said = Detail == SizeUnknown ? "" : null; // it is so for most that wait: a tooltip will do
                break;
            case QueueState.Resolving:
                StateText = "Reading the link";
                Detail = context.Where == DownloadPlace.ThisPc ? StateText : $"{(server ? "The server" : machine)} is reading the link";
                break;
            case QueueState.Downloading:
                StateText = server ? "On the server" : "Downloading";
                ShowPercent = measured;
                said = server ? $"On the server, {Going(item)}" : Going(item);
                Detail = $"{size}{(item.Connections > 0 ? $", {item.Connections} connection{(item.Connections == 1 ? "" : "s")}" : "")}"
                         + item.Retries switch { 0 => "", 1 => ", 1 retry", var n => $", {n} retries" };
                break;
            case QueueState.OnServer:
                StateText = "Waiting to come here";
                ServerDone = true;
                (said, Detail) = ("On the server, waiting to come here", size);
                break;
            case QueueState.Transferring:
                StateText = "Coming here";
                (ShowPercent, ServerDone) = (measured, true);
                (said, Detail) = ($"Coming here, {Going(item)}", size);
                break;
            case QueueState.Paused:
                StateText = "Paused";
                FillBrush = ThemeBrushes.Get(ThemeBrushes.StillWash, context.Theme);
                ShowPercent = measured && item.Done > 0;
                said = item.Done > 0 ? $"Paused, {size}" : "Paused";
                Detail = server && OnThisPc(item) ? $"{size} here, and the rest comes here when resumed"
                         : server && item.Total is { } whole && item.Done >= whole ? "Downloaded on the server, and comes here when resumed"
                         : item.Done <= 0 ? "Resume puts it back in line"
                         : context.Where == DownloadPlace.ThisPc ? $"{size} kept, and resumes where it stopped"
                         : $"{size} on {there}, and resumes there";
                break;
            case QueueState.Cancelled:
                StateText = "Cancelled";
                FillBrush = ThemeBrushes.Get(ThemeBrushes.Subtle, context.Theme);
                ShowPercent = measured && item.Done > 0;
                said = item.Done > 0 ? $"Cancelled, {Units.Size(item.Done)} kept" : "Cancelled";
                Detail = item.Done <= 0 ? "Retry puts it back in line"
                         : context.Where == DownloadPlace.ThisPc || (server && OnThisPc(item)) ? $"{Units.Size(item.Done)} kept, and Retry carries on from there"
                         : $"{Units.Size(item.Done)} kept on {there}, and Retry carries on from there";
                break;
            case QueueState.Failed:
                StateText = "Failed";
                Detail = $"{FailedStep(item.FailedAt)}{item.Error}";
                break;
            case QueueState.Done:
                StateText = "Done";
                said = Units.Size(item.Total ?? item.Done);
                var hashed = item.Sha256 is not null ? ", SHA-256 checked" : "";
                Detail = context.Where switch
                {
                    DownloadPlace.Server => $"{said} from {machine}{hashed}, in {FolderOf(item, context)}",
                    DownloadPlace.RemoteQueue => $"{said} on {machine}",
                    _ => $"{said}{hashed}, in {FolderOf(item, context)}",
                };
                break;
            case QueueState.Skipped:
                StateText = "Skipped";
                // the file was already here and nothing was fetched, so nothing about it was checked
                said = "Already there";
                Detail = context.Where switch
                {
                    DownloadPlace.Server => $"{Units.Size(item.Total ?? item.Done)} from {machine}, already in {FolderOf(item, context)}",
                    DownloadPlace.RemoteQueue => $"Already on {machine}",
                    _ => $"Already in {FolderOf(item, context)}",
                };
                break;
        }
        if (item.Unencrypted && item.State is not (QueueState.Failed or QueueState.Skipped))
        {
            said = $"{said ?? Detail}, not encrypted";
            Detail = Detail.Length > 0 ? $"{Detail}, over a link that isn't encrypted" : "Over a link that isn't encrypted";
        }
        // nothing has been heard for a while: this is how it stood then, and a speed from then would be a false one
        if (context.Stale && CanPause)
            said = Detail = Detail.Length > 0 ? $"{Detail}, last known" : "Last known";
        Line = said ?? Detail;
    }

    /// <summary>"9m 20s left at 254 KB/s"; without a speed or a size to go by, what there is.</summary>
    private static string Going(QueueItem item) =>
        !(item.BytesPerSecond > 0) ? Sizes(item)
        : item.TimeLeft is { } left ? $"{Units.Time(left)} left at {Units.Speed(item.BytesPerSecond)}"
        : $"{Sizes(item)} at {Units.Speed(item.BytesPerSecond)}";

    private static string FailedStep(Stage? stage) => stage switch
    {
        Stage.Link => "The link: ",
        Stage.Resolve => "Reading the link: ",
        Stage.Download => "Downloading: ",
        Stage.Server => "Reaching the server: ",
        Stage.Transfer => "Bringing it here: ",
        Stage.Verify => "Checking the file: ",
        _ => "",
    };

    private static string FolderOf(QueueItem item, RowContext context) =>
        Folders.Shorten(Path.GetDirectoryName(item.Path) is { Length: > 0 } folder ? folder : context.DownloadFolder);

    /// <summary>
    /// In server mode, whether the file's bytes so far are on this PC (a transfer) rather than on the server. The agents
    /// run on Linux, and their paths aren't fully qualified on Windows, where a drive's or a network share's is.
    /// </summary>
    internal static bool OnThisPc(QueueItem item) => item.Path is { } path && Path.IsPathFullyQualified(path);

    private static double PercentOf(QueueItem item) =>
        item.Total is > 0 ? Math.Min(100, item.Done * 100.0 / item.Total.Value) : 0;

    private static string Sizes(QueueItem item) =>
        item.Total is { } total ? $"{Units.Size(item.Done)} of {Units.Size(total)}" : Units.Size(item.Done);
}

/// <summary>What a row says and how it looks depends on, besides its file. One is made for all the rows, when any of this changes.</summary>
/// <param name="Where">where downloads run</param>
/// <param name="WhereDisplay">what to call that place</param>
/// <param name="Stale">the server hasn't been heard from for a while, so what a row says may be long out of date</param>
/// <param name="DownloadFolder">where files land on this PC</param>
/// <param name="AlbumRoot">the folder an album's folder is in, on the machine that downloads</param>
/// <param name="Schedule">the hours downloads here may run, or null when they always may</param>
/// <param name="Wash">what fills a row, for the accent and the theme: changing either makes it another brush</param>
public sealed record RowContext(DownloadPlace Where, string WhereDisplay, bool Stale, string DownloadFolder, string AlbumRoot, DownloadSchedule? Schedule, Brush Wash,
                                ElementTheme Theme);
