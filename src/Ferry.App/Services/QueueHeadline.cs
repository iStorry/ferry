using Ferry.Core.Queue;
using Ferry.Core.Settings;
using Ferry.Core.Text;

namespace Ferry.App.Services;

/// <summary>
/// The queue as a whole in a few words, for the sidebar and the top of the Downloads page: how fast it goes, or with nothing
/// moving what it is doing instead, and what is left.
/// </summary>
public sealed class QueueHeadline
{
    private readonly AppServices _app;
    private readonly string? _said; // in place of a speed of nothing

    private QueueHeadline(AppServices app, IReadOnlyList<QueueItem> items)
    {
        _app = app;
        var states = items.CountBy(item => item.State).ToDictionary();
        bool Has(QueueState state) => states.ContainsKey(state);
        CanPause = Has(QueueState.Waiting) || Has(QueueState.Resolving) || Has(QueueState.Downloading) || Has(QueueState.OnServer) || Has(QueueState.Transferring);
        CanResume = !CanPause && Has(QueueState.Paused);
        // the schedule holds what runs on this PC: the downloads here, or in server mode the transfers from the server
        var schedule = app.Settings.Schedule;
        var held = app.Queue.Where != DownloadPlace.RemoteQueue && schedule is { } hours && !hours.IsOpen(TimeOnly.FromDateTime(DateTime.Now)) ? schedule : null;
        var moving = Has(QueueState.Resolving) || Has(QueueState.Downloading) || Has(QueueState.Transferring);
        var until = held is not null && !OnServer && Has(QueueState.Waiting) ? $"until {held.Start:HH:mm}, " : "";
        _said = moving || Has(QueueState.OnServer) ? null
            : Has(QueueState.Waiting) ? "Waiting"
            : Has(QueueState.Paused) || Has(QueueState.Cancelled) ? "Paused"
            : Has(QueueState.Failed) ? "Needs you"
            : items.Count > 0 ? "All done"
            : "Quiet";
        Rest = items.Count > 0 ? until + RestOf(items, states) : "nothing to carry";
        Note = OnServer && CanPause && held is not null ? $"The server keeps downloading. Files come here from {held.Start:HH:mm}." : "";
    }

    /// <summary>There is something to pause; or else, something to resume.</summary>
    public bool CanPause { get; }

    public bool CanResume { get; }

    /// <summary>What is left of it and for how long, or how many wait or are done.</summary>
    public string Rest { get; }

    /// <summary>More to know about what comes from the server, or nothing.</summary>
    public string Note { get; }

    private bool OnServer => _app.Queue.Where == DownloadPlace.Server;

    public static QueueHeadline Of(AppServices app, IReadOnlyList<QueueItem> items) => new(app, items);

    /// <summary>The big line, whether it is a speed, and what follows it: as it is this second.</summary>
    public (string Figure, bool IsSpeed, string Words) Say()
    {
        if (_said is not null)
            return (_said, false, Rest);
        var (figure, unit) = QueueSpeed.Parts(_app.Speed.Downloading.Samples.LastOrDefault());
        // server mode: the speed coming here, beside the speed on the server
        var where = OnServer ? $" on the server, {Units.Speed(_app.Speed.ComingOver.Samples.LastOrDefault())} coming here"
            : _app.Queue.Where == DownloadPlace.RemoteQueue ? $" on {_app.Queue.WhereDisplay}" : "";
        return (figure, true, $"{unit}{where}, {Rest}");
    }

    private static string RestOf(IReadOnlyList<QueueItem> items, Dictionary<QueueState, int> states)
    {
        var active = items.Where(item => item.IsActive).ToList();
        if (active.Count == 0)
        {
            var (waiting, ready) = (states.GetValueOrDefault(QueueState.Waiting), states.GetValueOrDefault(QueueState.OnServer));
            return ready > 0 ? $"{ready} waiting to come here"
                : waiting > 0 ? $"{waiting} waiting"
                : $"{states.GetValueOrDefault(QueueState.Done) + states.GetValueOrDefault(QueueState.Skipped)} of {items.Count} done";
        }
        var remaining = active.Sum(item => Math.Max(0, (item.Total ?? 0) - item.Done));
        if (remaining <= 0)
            return $"{active.Count} of {items.Count} downloading";
        var speed = active.Sum(item => double.IsFinite(item.BytesPerSecond) ? item.BytesPerSecond : 0);
        return Units.TimeLeft(remaining, speed) is { } left ? $"{Units.Size(remaining)} to go, about {Units.Time(left)} left" : $"{Units.Size(remaining)} to go";
    }
}
