using System.Collections.ObjectModel;
using Ferry.App.ViewModels;
using Ferry.Core;
using Ferry.Core.Download;
using Ferry.Core.Files;
using Ferry.Plugins.AfterDownload;
using Ferry.Plugins.Server;
using Microsoft.UI.Dispatching;

namespace Ferry.App.Services;

/// <summary>
/// The server's own files, for the Server files page: looking through its folders, playing from them, and bringing files here.
/// What is brought here has a list of its own and not the queue's, as in server mode the queue is the server's. Used on the UI
/// thread only.
/// </summary>
public sealed class ServerFilesHost
{
    private readonly AppServices _app;
    private readonly DispatcherQueue _ui;
    private readonly SpeedLimit _limit;
    private ServerProfile _profile;
    private bool _on; // Server Support is
    private readonly ServerChecksum _checksums;
    private readonly SealedServerFiles _sealed;
    private readonly Dictionary<SftpEntry, bool> _came = []; // what is here since Ferry started, as it was on the server, and whether its SHA-256 was checked

    public ServerFilesHost(AppServices app, DispatcherQueue ui)
    {
        (_app, _ui) = (app, ui);
        (_profile, _on) = (ServerProfile.From(app.Settings), app.Settings.ServerSupportIsOn);
        _limit = new SpeedLimit(app.Settings.TransferLimit);
        Folders = Open();
        Playing = Open();
        _sealed = new SealedServerFiles(() => ServerSeal.Keys(app.Secrets));
        _checksums = ServerChecksum.For(() => app.Settings, app.Secrets);
        Videos = ServerVideos.For(() => app.Settings, app.Secrets);
        app.SettingsChanged += OnSettingsChanged;
    }

    /// <summary>There is a server to look through: one is set up, and Server Support is on. Where downloads run doesn't matter.</summary>
    public bool IsOffered => !_app.IsDecoy && _on && _profile.IsSet;

    /// <summary>"user@host".</summary>
    public string Server => _profile.Display;

    /// <summary>For looking through folders.</summary>
    public ServerFiles Folders { get; }

    /// <summary>For what plays: on a connection of its own, so a folder opens while a video fills its buffer.</summary>
    public ServerFiles Playing { get; }

    /// <summary>What plays, made smaller by the server as it does.</summary>
    public ServerVideos Videos { get; }

    /// <summary>A part of a file, for the viewer, as it was before the server encrypted it, if it did.</summary>
    public Task<Stream> OpenReadAsync(SftpEntry file, long offset, long length, CancellationToken cancel) => _sealed.OpenReadAsync(Playing, file, offset, length, cancel);

    /// <summary>What a video is and how small the server can make it.</summary>
    /// <exception cref="StageException">it can't be made smaller; the message says why</exception>
    public Task<ServerVideo> LookAsync(SftpEntry file, CancellationToken cancel) =>
        SealedFile.IsSealed(file.Name)
            ? throw new StageException(Stage.Transfer, "This video is encrypted on the server, so the server can't make it smaller.")
            : Videos.LookAsync(file.Path, cancel);

    /// <summary>The folder looked at last, for when the page is opened again; null for the user's own.</summary>
    public string? Folder { get; set; }

    /// <summary>What is coming here, waits to or stopped on the way, in the order it was asked for. What has come is off it.</summary>
    public ObservableCollection<ServerDownloadViewModel> Downloads { get; } = [];

    /// <summary>How many are coming here or wait to, which closing Ferry would interrupt.</summary>
    public int Active => Downloads.Count(download => download.IsActive);

    /// <summary>One was added or removed, or is now in another state.</summary>
    public event Action? Changed;

    /// <summary>It is another server now, and its folders are others; or there is none any more.</summary>
    public event Action? ServerChanged;

    /// <summary>The one that brings this file here.</summary>
    public ServerDownloadViewModel? Find(string path) => Downloads.LastOrDefault(download => download.Path == path);

    /// <summary>This file, as it is on the server now, was brought here since Ferry started: whether it was checked with the server's SHA-256. Null when it wasn't brought.</summary>
    public bool? HasCome(SftpEntry file) => _came.TryGetValue(file, out var isChecked) ? isChecked : null;

    /// <summary>What the page says of how safe the connection is; null when there is nothing to say.</summary>
    public string? Warning => ServerConnection.SafetyOf(_app.Settings, _app.Secrets) switch
    {
        QuantumSafety.ServerTooOld => $"The SSH server of {Server} is too old for a quantum-safe connection: what is brought over is encrypted, but someone who keeps it could " +
                                      "read it once there are quantum computers. OpenSSH 8.9 or newer on the server fixes this.",
        QuantumSafety.ClientTooOld => "This PC's OpenSSH can't make a quantum-safe connection: what is brought over is encrypted, but someone who keeps it could read it once " +
                                      "there are quantum computers. The OpenSSH that comes with Ferry's installer can.",
        _ => null,
    };

    /// <summary>Bring a file here. One already on its way stays as it is; one that stopped carries on.</summary>
    public void Download(SftpEntry file)
    {
        if (Find(file.Path) is { } known)
        {
            Resume(known);
            return;
        }
        Downloads.Add(new ServerDownloadViewModel(file));
        Follow();
    }

    public void Pause(ServerDownloadViewModel download)
    {
        if (!download.IsActive)
            return;
        download.Stop?.Cancel();
        download.Show(ServerDownloadState.Paused);
        Follow();
    }

    public void Resume(ServerDownloadViewModel download)
    {
        if (download.State is not (ServerDownloadState.Paused or ServerDownloadState.Failed))
            return;
        download.Show(ServerDownloadState.Waiting);
        Follow();
    }

    /// <summary>Take it off the list, and delete what came of it, unless it is whole by then.</summary>
    public async Task RemoveAsync(ServerDownloadViewModel download)
    {
        Downloads.Remove(download);
        download.Stop?.Cancel();
        Follow();
        if (download.Run is { } run)
            await run;
        if (!download.IsWhole && download.SavedAs is { } target)
            await Task.Run(() => PartFile.Delete(target));
    }

    /// <summary>Stop all of it and let go of the server, for closing or updating: what came is kept, and downloading a file again carries on from there.</summary>
    public async Task PauseAllAsync()
    {
        foreach (var download in Downloads.ToList())
            Pause(download);
        await Task.WhenAll(Downloads.Select(download => download.Run).OfType<Task>());
        await Folders.DisconnectAsync();
        await Playing.DisconnectAsync();
    }

    private ServerFiles Open() => ServerFiles.For(() => _app.Settings, _app.Secrets);

    private void OnSettingsChanged()
    {
        _limit.BytesPerSecond = _app.Settings.TransferLimit;
        var (profile, on) = (ServerProfile.From(_app.Settings), _app.Settings.ServerSupportIsOn);
        if (profile == _profile && on == _on)
        {
            Follow(); // more may come at once now
            return;
        }
        (_profile, _on) = (profile, on);
        Folder = null;
        // a path on one server says nothing about another: what came of them stays on the disk
        foreach (var download in Downloads)
            download.Stop?.Cancel();
        Downloads.Clear();
        _came.Clear();
        _ = Folders.DisconnectAsync();
        _ = Playing.DisconnectAsync();
        ServerChanged?.Invoke();
        Follow();
    }

    /// <summary>Start what may start now, and tell everyone.</summary>
    private void Follow()
    {
        var running = Downloads.Count(download => download.Run is not null);
        foreach (var next in Downloads.Where(download => download is { State: ServerDownloadState.Waiting, Run: null }).ToList())
        {
            if (running++ >= _app.Settings.TransfersAtOnce)
                break;
            next.Run = RunAsync(next);
        }
        Changed?.Invoke();
    }

    private async Task RunAsync(ServerDownloadViewModel download)
    {
        using var stop = new CancellationTokenSource();
        download.Stop = stop;
        download.Show(ServerDownloadState.Running);
        var settings = _app.Settings;
        var folder = settings.Download.SortByType ? FileKinds.SortedInto(settings.DownloadFolder, download.Name) : settings.DownloadFolder;
        var options = new TransferOptions(settings.Download.Retry, settings.Download.StallTimeout, settings.OnExisting, _limit,
                                          Math.Clamp(settings.Download.Connections, 1, ServerConnection.MaxLanes), Place: AfterDownloadPlugin.PlaceFor(settings));
        var (state, problem) = (ServerDownloadState.Running, (string?)null);
        try
        {
            var transfer = new SftpDownload(Open, Server, options, _checksums.OfAsync, _sealed);
            var result = await Task.Run(() => transfer.RunAsync(download.Path, folder, e => _ui.TryEnqueue(() => download.Take(e)), stop.Token), stop.Token);
            (download.IsWhole, download.IsChecked) = (true, result.Sha256 is not null);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            state = ServerDownloadState.Paused;
        }
        catch (Exception e) when (e is StageException or HostKeyChangedException)
        {
            (state, problem) = (ServerDownloadState.Failed, e.Message);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            (state, problem) = (ServerDownloadState.Failed, $"The file could not be saved: {e.Message}");
        }
#pragma warning disable CA1031 // one download's unexpected failure must not leave it stuck; it is shown on the file
        catch (Exception e)
#pragma warning restore CA1031
        {
            CrashLog.Write("bringing a file from the server", e);
            (state, problem) = (ServerDownloadState.Failed, $"Something went wrong: {e.Message}");
        }
        (download.Stop, download.Run) = (null, null);
        if (download.IsWhole)
        {
            // it is in its folder, and the file's own row says so: the list is for what is still to come
            if (Downloads.Remove(download))
                _came[download.File] = download.IsChecked;
            Follow();
            return;
        }
        // resumed while it was still stopping: it waits for its turn, which is now
        if (!(state == ServerDownloadState.Paused && download.State == ServerDownloadState.Waiting))
            download.Show(state, problem);
        Follow();
    }
}
