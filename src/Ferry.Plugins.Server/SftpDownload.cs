using Ferry.Core;
using Ferry.Core.Download;
using Ferry.Core.Files;

namespace Ferry.Plugins.Server;

/// <summary>
/// Brings any file of the server's over SFTP into "{name}.ferry-part", in parts over several connections, and gives it its
/// name once it is whole. A download that was stopped carries on from what is on disk, as long as the file on the server is
/// still the one it began with, by its size and when it was changed. Where the server can say the file's SHA-256, it gets its
/// name only if what came has the same; otherwise it comes over once more, and then fails.
/// </summary>
/// <param name="open">a connection of its own for each part being read, as one over a long route is slower than the line</param>
/// <param name="server">"user@host", so the same path on another server is another file</param>
/// <param name="checksum">asks the server for a file's SHA-256, null when it can't say (<see cref="ServerChecksum.OfAsync"/>); null not to ask</param>
/// <param name="opener">opens files the server keeps encrypted; null to bring those as they are</param>
public sealed class SftpDownload(Func<ServerFiles> open, string server, TransferOptions options, Func<string, CancellationToken, Task<string?>>? checksum = null,
                                 SealedServerFiles? opener = null)
{
    // marks a part as this kind of download's
    private const string SftpFileId = "sftp";

    /// <returns>where it is, with its SHA-256 when it was held against the server's</returns>
    /// <exception cref="StageException">the download failed</exception>
    /// <exception cref="HostKeyChangedException">the server's key is not the confirmed one</exception>
    /// <exception cref="IOException">the file could not be written</exception>
    public async Task<DownloadResult> RunAsync(string path, string folder, Action<DownloadEvent> onEvent, CancellationToken cancel)
    {
        await using var files = open();
        var file = await files.StatAsync(path, cancel);
        if (!file.IsFile)
            throw new StageException(Stage.Transfer, $"{path} isn't a file.");
        var there = file; // as the server has it
        var reader = opener is null ? null : await opener.ReaderAsync(files, file, cancel);
        if (reader is not null)
            file = SealedServerFiles.Shown(file);
        var name = FileNames.Sanitize(file.Name);
        if (options.Place is { } place)
            (folder, name) = place(folder, name);
        Directory.CreateDirectory(folder);
        var target = DownloadTarget.Choose(Path.Combine(folder, name), $"{server}:{path}", options.OnExisting);
        if (target.Skip)
        {
            onEvent(new DownloadSkipped(target.Path));
            return new DownloadResult(target.Path, Skipped: true);
        }
        try
        {
            string? matched = null;
            if (file.Size == 0)
            {
                await File.WriteAllBytesAsync(PartFile.PartPath(target.Path), [], cancel);
            }
            else
            {
                for (var round = 1; ; round++)
                {
                    var (here, said) = await BringCheckedAsync(files, target, file, reader, onEvent, cancel);
                    var now = await files.StatAsync(path, cancel);
                    if ((now.Size, now.Modified) != (there.Size, there.Modified))
                    {
                        PartFile.Delete(target.Path);
                        throw new StageException(Stage.Transfer, "The file changed on the server while it came over. Download it again once nothing writes to it.");
                    }
                    if (said is null)
                        break; // the server can't say
                    if (string.Equals(here, said, StringComparison.OrdinalIgnoreCase))
                    {
                        matched = said;
                        break;
                    }
                    PartFile.Delete(target.Path);
                    if (round == 2)
                        throw new StageException(Stage.Transfer, "The file that arrived doesn't match the one on the server (SHA-256), twice.");
                    onEvent(new DownloadRestarted("The file that arrived doesn't match the one on the server; bringing it over again."));
                    target = target with { Saved = null };
                }
            }
            var final = target.Complete();
            onEvent(new DownloadFinished(final, file.Size));
            return new DownloadResult(final, Skipped: false, matched);
        }
        finally
        {
            DownloadTarget.Release(target.Path);
        }
    }

    /// <summary>Bring it over while the server reads it for its SHA-256, which is done long before over most lines; the one here and the one there.</summary>
    private async Task<(string? Here, string? There)> BringCheckedAsync(ServerFiles first, DownloadTarget target, SftpEntry file, SealedReader? reader, Action<DownloadEvent> onEvent, CancellationToken cancel)
    {
        if (reader is not null)
        {
            // the server can't say what it was; that every piece opened says it is what was encrypted
            var opened = await BringAsync(first, target, file, reader, onEvent, cancel);
            return (opened, opened);
        }
        if (checksum is null)
            return (await BringAsync(first, target, file, null, onEvent, cancel), null);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var asking = checksum(file.Path, stop.Token);
        try
        {
            var here = await BringAsync(first, target, file, null, onEvent, cancel);
            try
            {
                return (here, await asking);
            }
            catch (StageException e) when (e.IsRetryable)
            {
                return (here, await checksum(file.Path, cancel)); // the connection it was asked over was lost
            }
        }
        catch
        {
            await stop.CancelAsync();
            _ = asking.ContinueWith(asked => _ = asked.Exception, TaskScheduler.Default);
            throw;
        }
    }

    private async Task<string?> BringAsync(ServerFiles first, DownloadTarget target, SftpEntry file, SealedReader? reader, Action<DownloadEvent> onEvent, CancellationToken cancel)
    {
        var connections = Math.Max(1, options.Connections);
        var state = new PartState($"{server}:{file.Path}", SftpFileId, file.Size, ETag: null, file.Modified, Segments: []);
        var writer = new PartWriter(target.Path, Plan(target, file, onEvent), state, new Throttle(options.Limit, null), Stage.Transfer, options.StallTimeout, onEvent, hash: checksum is not null || reader is not null);
        // the connection the file was looked up over reads a part too; the others log in when there is a part for them
        var free = new System.Collections.Concurrent.ConcurrentBag<ServerFiles> { first };
        var opened = new System.Collections.Concurrent.ConcurrentBag<ServerFiles>();
        try
        {
            return await writer.RunAsync(connections, stop => writer.RunConnectionsAsync(connections, options.Retry, async (segment, tryCancel) =>
            {
                if (!free.TryTake(out var files))
                    opened.Add(files = open());
                try
                {
                    await writer.FetchAsync(segment, (from, end, watch) => reader is null
                        ? files.OpenReadAsync(file.Path, from, end - from, watch.Token)
                        : reader.OpenAsync((at, count) => files.OpenReadAsync(file.Path, at, count, watch.Token), from, end - from), tryCancel);
                }
                catch (Exception e) when (e is StageException { IsRetryable: true })
                {
                    await files.DisconnectAsync(); // it stalled or broke: the next try gets a new one
                    throw;
                }
                finally
                {
                    free.Add(files);
                }
            }, stop), cancel);
        }
        finally
        {
            foreach (var files in opened)
                await files.DisposeAsync();
        }
    }

    /// <summary>The parts a stopped download of this very file left, or new ones.</summary>
    private SegmentPlan Plan(DownloadTarget target, SftpEntry file, Action<DownloadEvent> onEvent)
    {
        if (target.Saved is { FileId: SftpFileId } saved && saved.Total == file.Size && saved.LastModified == file.Modified)
        {
            try
            {
                return SegmentPlan.Resume(target.Path, saved, file.Size, options.MinSegmentBytes);
            }
            catch (InvalidDataException e)
            {
                onEvent(new DownloadRestarted(e.Message));
            }
        }
        else if (target.Saved is not null)
        {
            onEvent(new DownloadRestarted("The file changed on the server; starting from the beginning."));
        }
        PartFile.Delete(target.Path);
        return SegmentPlan.Split(file.Size, Math.Max(1, options.Connections), options.MinSegmentBytes);
    }
}
