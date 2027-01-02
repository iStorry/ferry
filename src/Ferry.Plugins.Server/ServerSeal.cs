using Ferry.Core;
using Ferry.Core.Files;
using Ferry.Core.Settings;

namespace Ferry.Plugins.Server;

/// <summary>
/// Finished files kept encrypted on the server (<see cref="SealedFile"/>): the key that opens them is among this PC's secrets, and the
/// server has only the one that encrypts, which is the setting that turns it on. So whoever reads the server's disk can't open them.
/// </summary>
/// <remarks>
/// There can be several keys: the first is the one in use, and the others, from before a backup was restored here, still open what was
/// encrypted for them.
/// </remarks>
public static class ServerSeal
{
    private const string SecretName = "server-seal";

    // the keys that are in a backup, by their public ones
    private const string BackedUpState = "sealKeysBackedUp";

    /// <summary>From now on the server encrypts what it finishes. The key is made the first time, and is the same after that.</summary>
    /// <exception cref="IOException">the key can't be saved; nothing changed</exception>
    /// <exception cref="SettingsException">the setting can't be saved</exception>
    public static FerrySettings TurnOn(SettingsStore store, SecretStore secrets)
    {
        if (PublicKeys(secrets) is not [var key, ..])
        {
            // one that can't be read may still open files where it came from: it isn't written over
            if (secrets.Has(SecretName))
                throw new IOException($"The key files were encrypted with before can't be read by this Windows user ({secrets.PathOf(SecretName)}). Restore its backup, or move it away to start with a new one.");
            (var made, key) = SealedFile.CreateKey();
            secrets.Save(SecretName, made);
            if (!PublicKeys(secrets).Contains(key))
                throw new IOException("The key was saved but couldn't be read back.");
        }
        return store.Set(ServerKeys.ServerSealKey.Name, key);
    }

    /// <summary>What finishes from now on stays as it is. The key is kept, for what was encrypted until now.</summary>
    /// <exception cref="SettingsException">the setting can't be saved</exception>
    public static FerrySettings TurnOff(SettingsStore store) => store.Unset(ServerKeys.ServerSealKey.Name);

    /// <summary>Whether the server encrypts what it finishes.</summary>
    public static bool IsOn(FerrySettings settings) => settings.Text(ServerKeys.ServerSealKey).Length > 0;

    /// <summary>The keys that open them, one after another (<see cref="SealedFile.Split"/>); null when this PC has none.</summary>
    public static byte[]? Keys(SecretStore secrets) => secrets.Load(SecretName);

    /// <summary>Whether there is a key to back up.</summary>
    public static bool HasKey(SecretStore secrets) => PublicKeys(secrets).Count > 0;

    /// <summary>Every key here is in a backup that was saved or restored on this PC; whether that file is still there isn't known.</summary>
    public static bool IsBackedUp(FerrySettings settings, SecretStore secrets) =>
        PublicKeys(secrets) is { Count: > 0 } keys && keys.All(BackedUp(settings).Contains);

    /// <summary>Save the keys to a file that <paramref name="password"/> opens. Slow on purpose: not for the UI's thread.</summary>
    /// <returns>the keys in it, for <see cref="SetBackedUp"/></returns>
    /// <exception cref="ArgumentException">the password is too short</exception>
    /// <exception cref="IOException">the file can't be written, or there is no key</exception>
    public static byte[] Backup(SecretStore secrets, string path, string password)
    {
        if (!HasKey(secrets) || Keys(secrets) is not { } keys)
            throw new IOException("This PC has no key that can be read.");
        var file = KeyBackup.Make(keys, password);
        AtomicFile.Write(path, file);
        // it is read on the day everything else is gone: what is on the disk has to be it
        if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(file))
            throw new IOException("The file was saved, but something else was read back.");
        return keys;
    }

    /// <summary>Remember that <paramref name="keys"/> are in a backup.</summary>
    /// <exception cref="SettingsException">the settings can't be saved</exception>
    public static FerrySettings SetBackedUp(SettingsStore store, byte[] keys) =>
        store.SetState(BackedUpState, string.Join(' ', BackedUp(store.Load()).Union(PublicKeysOf(keys))));

    /// <summary>The keys in a backup. Slow on purpose: not for the UI's thread.</summary>
    /// <exception cref="InvalidDataException">it isn't one, or the password is wrong; the message says so</exception>
    /// <exception cref="IOException">it can't be read</exception>
    public static byte[] ReadBackup(string path, string password)
    {
        if (new FileInfo(path).Length > KeyBackup.MostBytes)
            throw new InvalidDataException("This isn't a key backup Ferry saved.");
        var keys = KeyBackup.Open(File.ReadAllBytes(path), password);
        return PublicKeysOf(keys).Count > 0 ? keys : throw new InvalidDataException("There is no key in this backup.");
    }

    /// <summary>
    /// Take the keys of a backup. They come before any that are here, which are kept, so the backup is also good for what is encrypted
    /// from now on; if they are all here already, nothing changes. Whether the server encrypts stays as it is.
    /// </summary>
    /// <returns>the settings, and whether there was a key that wasn't here</returns>
    /// <exception cref="IOException">the keys can't be saved; nothing changed</exception>
    /// <exception cref="SettingsException">the keys are here, but the settings can't be saved</exception>
    public static (FerrySettings Settings, bool IsNew) Restore(SettingsStore store, SecretStore secrets, byte[] keys)
    {
        var here = Keys(secrets) is { } saved ? SealedFile.Split(saved) : [];
        var known = PublicKeys(secrets);
        var isNew = PublicKeysOf(keys).Any(key => !known.Contains(key));
        if (isNew)
        {
            if (here.Count == 0 && secrets.Has(SecretName))
                secrets.SetAside(SecretName); // it can't be read here, and might be somewhere else
            byte[][] all = [.. SealedFile.Split(keys).Concat(here).DistinctBy(SealedFile.PublicKeyOf)];
            secrets.Save(SecretName, [.. all.SelectMany(key => key)]);
            if (!PublicKeysOf(keys).All(PublicKeys(secrets).Contains))
                throw new IOException("The key was saved but couldn't be read back.");
        }
        var settings = SetBackedUp(store, keys);
        if (IsOn(settings) && (isNew || !PublicKeys(secrets).Contains(settings.Text(ServerKeys.ServerSealKey))))
            settings = TurnOn(store, secrets);
        return (settings, isNew);
    }

    /// <summary>The server must not encrypt files for a key this PC doesn't have: nobody could open them.</summary>
    /// <exception cref="StageException">the setting has another key than this PC's</exception>
    public static void Check(FerrySettings settings, SecretStore secrets)
    {
        if (IsOn(settings) && !PublicKeys(secrets).Contains(settings.Text(ServerKeys.ServerSealKey)))
            throw new StageException(Stage.Server, "Files on the server are set to be encrypted for a key this PC doesn't have, so they couldn't be opened here. " +
                                                   "Restore that key from its backup on Server Support's page, or turn \"Encrypt finished files\" off and on again there.");
    }

    /// <summary>What opens the encrypted file that begins with <paramref name="head"/>.</summary>
    /// <param name="keys">this PC's (<see cref="Keys"/>); null when it has none</param>
    /// <exception cref="StageException">it isn't one, or was encrypted for another PC</exception>
    public static SealedReader Open(byte[] head, byte[]? keys)
    {
        try
        {
            return (keys is null ? [] : SealedFile.Split(keys)).Select(key => SealedFile.Open(head, key)).FirstOrDefault(reader => reader is not null)
                   ?? throw new StageException(Stage.Transfer, "This file was encrypted for another PC's key, so it can't be opened here. Restore that key from its backup on Server Support's page, or bring the file over with the Ferry that has it.");
        }
        catch (InvalidDataException e)
        {
            throw new StageException(Stage.Transfer, e.Message, inner: e);
        }
    }

    /// <summary>The first bytes of a file on this machine, when it is an encrypted one.</summary>
    /// <exception cref="InvalidOperationException">its name says it is encrypted, and it isn't</exception>
    internal static async Task<(byte[] Head, long Size)> ReadHeadAsync(string path, CancellationToken cancel)
    {
        var head = new byte[SealedFile.HeadBytes];
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, useAsync: true);
        try
        {
            await file.ReadExactlyAsync(head, cancel);
            return (head, SealedFile.SizeOf(head));
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException)
        {
            throw new InvalidOperationException($"The encrypted file is damaged on the server ({path}).", e);
        }
    }

    private static List<string> PublicKeys(SecretStore secrets) => Keys(secrets) is { } keys ? PublicKeysOf(keys) : [];

    private static List<string> PublicKeysOf(byte[] keys) => [.. SealedFile.Split(keys).Select(SealedFile.PublicKeyOf).OfType<string>()];

    private static string[] BackedUp(FerrySettings settings) => settings.State.TryGetValue(BackedUpState, out var keys) ? keys.Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
}

/// <summary>The server's files as they were before they were encrypted there, where they were; a file is read as it comes, and never encrypted on this PC's disk.</summary>
/// <param name="key">this PC's key; null when it has none</param>
internal sealed class UnsealedFiles(IRemoteFiles files, Func<byte[]?> key) : IRemoteFiles
{
    public async Task<Stream> OpenReadAsync(RemoteFile file, long offset, long length, CancellationToken cancel)
    {
        if (file.Seal is not { } head)
            return await files.OpenReadAsync(file, offset, length, cancel);
        var reader = ServerSeal.Open(head, key());
        return await reader.OpenAsync((from, count) => files.OpenReadAsync(file, from, count, cancel), offset, length);
    }
}

/// <summary>Files read over SFTP as they were before the server encrypted them, if it did.</summary>
/// <param name="key">this PC's key; null when it has none</param>
public sealed class SealedServerFiles(Func<byte[]?> key)
{
    private readonly Lock _lock = new();
    private (SftpEntry File, SealedReader Reader)? _last; // the one read last: a video is read in many parts

    /// <summary>A file as it is when opened: without the ending, and with its own size. Any other as it is.</summary>
    public static SftpEntry Shown(SftpEntry file) =>
        file.IsFile && SealedFile.IsSealed(file.Name) && SealedFile.SizeIn(file.Size) is { } size ? file with { Name = SealedFile.NameOf(file.Name), Size = size } : file;

    /// <summary><paramref name="length"/> bytes from <paramref name="offset"/> of the file as it was.</summary>
    /// <param name="file">as the server lists it</param>
    /// <exception cref="StageException">it can't be read, or was encrypted for another PC</exception>
    public async Task<Stream> OpenReadAsync(ServerFiles files, SftpEntry file, long offset, long length, CancellationToken cancel) =>
        await ReaderAsync(files, file, cancel) is { } reader
            ? await reader.OpenAsync((from, count) => files.OpenReadAsync(file.Path, from, count, cancel), offset, length)
            : await files.OpenReadAsync(file.Path, offset, length, cancel);

    /// <summary>What opens it; null for a file that isn't encrypted.</summary>
    /// <exception cref="StageException">it can't be read, or was encrypted for another PC</exception>
    public async Task<SealedReader?> ReaderAsync(ServerFiles files, SftpEntry file, CancellationToken cancel)
    {
        if (!SealedFile.IsSealed(file.Name))
            return null;
        lock (_lock)
        {
            if (_last is { } last && last.File == file)
                return last.Reader;
        }
        var head = new byte[SealedFile.HeadBytes];
        await using (var start = await files.OpenReadAsync(file.Path, 0, head.Length, cancel))
        {
            if (await start.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, cancel) < head.Length)
                throw new StageException(Stage.Transfer, "It isn't a file Ferry encrypted, or it is damaged.");
        }
        var reader = ServerSeal.Open(head, key());
        if (SealedFile.SizeIn(file.Size) != reader.Size)
            throw new StageException(Stage.Transfer, "The encrypted file isn't whole on the server.");
        lock (_lock)
            _last = (file, reader);
        return reader;
    }
}
