using System.ComponentModel;
using Ferry.App.Services;
using Ferry.Core.Download;
using Ferry.Core.Text;
using Ferry.Plugins.Server;
using Microsoft.UI.Xaml;

namespace Ferry.App.ViewModels;

public enum ServerDownloadState
{
    Waiting,
    Running,
    Paused,
    Failed,
}

/// <summary>A file on its way from the server to this PC (<see cref="ServerFilesHost"/>), put into words.</summary>
public sealed class ServerDownloadViewModel(SftpEntry file) : INotifyPropertyChanged
{
    // every property of it, to whoever shows one
    private static readonly PropertyChangedEventArgs All = new("");

    private long _done;
    private double _speed;
    private string? _problem;

    /// <summary>It as it was on the server when it was asked for.</summary>
    public SftpEntry File { get; } = file;

    /// <summary>Where it is on the server.</summary>
    public string Path { get; } = file.Path;

    public string Name { get; } = SealedServerFiles.Shown(file).Name;

    /// <summary>Its own size, also when it is encrypted on the server.</summary>
    public long Size { get; } = SealedServerFiles.Shown(file).Size;

    public string Glyph { get; } = Glyphs.ForFile(SealedServerFiles.Shown(file).Name);

    public ServerDownloadState State { get; private set; }

    public bool IsActive => State is ServerDownloadState.Waiting or ServerDownloadState.Running;

    /// <summary>Where it will be saved; null until that is known.</summary>
    public string? SavedAs { get; private set; }

    /// <summary>All of it is here.</summary>
    public bool IsWhole { get; set; }

    /// <summary>And its SHA-256 is the one the server says.</summary>
    public bool IsChecked { get; set; }

    /// <summary>Stops it while it runs.</summary>
    public CancellationTokenSource? Stop { get; set; }

    /// <summary>Ends once nothing of it runs any more; null when nothing does.</summary>
    public Task? Run { get; set; }

    public double Share => Size == 0 ? 0 : (double)_done / Size;

    public string Line => State switch
    {
        ServerDownloadState.Waiting => "Waiting for its turn",
        ServerDownloadState.Running when _done >= Size => $"{Units.Size(Size)} · Checking it against the server's copy",
        ServerDownloadState.Running when _speed <= 0 => Sizes,
        ServerDownloadState.Running when Units.TimeLeft(Size - _done, _speed) is { } left => $"{Sizes} · {Units.Time(left)} left at {Units.Speed(_speed)}",
        ServerDownloadState.Running => $"{Sizes} at {Units.Speed(_speed)}",
        ServerDownloadState.Paused => $"Paused · {Sizes}",
        _ => _problem ?? "It didn't come.",
    };

    private string Sizes => $"{Units.Size(_done)} of {Units.Size(Size)}";

    public Visibility PauseButton => If(IsActive);

    public Visibility ResumeButton => If(State is ServerDownloadState.Paused or ServerDownloadState.Failed);

    public string ResumeGlyph => State == ServerDownloadState.Failed ? Glyphs.Retry : Glyphs.Resume;

    public string ResumeTip => State == ServerDownloadState.Failed ? "Try again" : "Resume";

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Show(ServerDownloadState state, string? problem = null)
    {
        (State, _problem, _speed) = (state, problem, 0);
        PropertyChanged?.Invoke(this, All);
    }

    /// <summary>What the transfer says as it goes.</summary>
    public void Take(DownloadEvent said)
    {
        if (said is DownloadStarted { Path: var path })
            SavedAs = path; // also when it was stopped meanwhile: removing it then finds what came
        if (State != ServerDownloadState.Running)
            return; // it says what it is now already
        switch (said)
        {
            case DownloadStarted started:
                _done = started.Done;
                break;
            case DownloadProgressed progress:
                (_done, _speed) = (progress.Done, progress.BytesPerSecond);
                break;
            default:
                return;
        }
        PropertyChanged?.Invoke(this, All);
    }

    private static Visibility If(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>What a screen reader says for its row.</summary>
    public override string ToString() => $"{Name}, {Line}";
}
