using System.Globalization;
using Ferry.Core;
using Ferry.Core.Files;
using Ferry.Core.Settings;

namespace Ferry.Plugins.Server;

/// <summary>Whether what goes between this PC and the server stays secret from someone who keeps it until there are quantum computers.</summary>
public enum QuantumSafety
{
    /// <summary>Nobody has connected to this server yet.</summary>
    Unknown,

    /// <summary>It does, and Ferry won't connect to this server any other way.</summary>
    Safe,

    /// <summary>The server's SSH is too old for it (OpenSSH before 8.9).</summary>
    ServerTooOld,

    /// <summary>The OpenSSH client on this PC can't, as Windows' own can't; the one that comes with Ferry can.</summary>
    ClientTooOld,
}

/// <summary>
/// How ssh and the server agree on the keys of a connection. The quantum-safe ways are combined with the usual one, so they are
/// never weaker than it. Ferry first connects with only those; a server that took one is held to it from then on, and one that
/// can't is connected to as before, and asked again after a day. What was found is kept beside known_hosts, with the
/// server's key, as another key is another server.
/// </summary>
internal static class KeyExchange
{
    private static readonly string[] QuantumSafe = ["mlkem768x25519-sha256", "sntrup761x25519-sha512", "sntrup761x25519-sha512@openssh.com"];

    private static readonly TimeSpan AskAgainAfter = TimeSpan.FromDays(1);

    // several connections are opened as Ferry starts: the first finds out for all of them
    private static readonly SemaphoreSlim Finding = new(1, 1);

    /// <summary>The quantum-safe ones of what <c>ssh -Q kex</c> lists, as ssh's option takes them; null when there are none.</summary>
    public static string? Of(string listed)
    {
        var has = listed.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return QuantumSafe.Where(has.Contains).ToList() is { Count: > 0 } found ? string.Join(',', found) : null;
    }

    /// <summary>What to connect to a server with: <paramref name="offered"/> alone, or null for whatever ssh and the server agree on.</summary>
    /// <param name="offered">the client's quantum-safe ones; null when it has none</param>
    /// <param name="hostKey">the server's confirmed key</param>
    /// <param name="file">where it is kept what was found before</param>
    /// <param name="connect">connects with only those; what it throws says whether that is why it failed</param>
    public static async Task<string?> ChooseAsync(string? offered, string hostKey, string file, Func<string, CancellationToken, Task> connect, CancellationToken cancel)
    {
        await Finding.WaitAsync(cancel);
        try
        {
            var (known, at) = Read(file, hostKey);
            if (offered is null)
            {
                if (known != QuantumSafety.ClientTooOld)
                    Save(file, hostKey, QuantumSafety.ClientTooOld);
                return null;
            }
            if (known == QuantumSafety.Safe)
                return offered;
            if (known == QuantumSafety.ServerTooOld && DateTimeOffset.UtcNow - at is var age && age >= TimeSpan.Zero && age < AskAgainAfter)
                return null;
            try
            {
                await connect(offered, cancel);
            }
            catch (StageException e) when (SshErrors.IsNoKeyExchange(e))
            {
                Save(file, hostKey, QuantumSafety.ServerTooOld);
                return null;
            }
            catch (StageException e) when (SshErrors.IsCommandFailure(e))
            {
                // logged in, and not let run anything (a login for SFTP alone): the keys were agreed on all the same
            }
            Save(file, hostKey, QuantumSafety.Safe);
            return offered;
        }
        finally
        {
            Finding.Release();
        }
    }

    /// <summary>What is known of the server set up in <paramref name="settings"/>.</summary>
    public static QuantumSafety Known(FerrySettings settings, SecretStore secrets) =>
        ServerProfile.From(settings).HostKey is { } key ? Read(OpenSshPaths.For(secrets).KeyExchange, key).Safety : QuantumSafety.Unknown;

    /// <summary>Keep what was found for the server with this key; nothing of any other.</summary>
    public static void Save(string file, string hostKey, QuantumSafety safety)
    {
        try
        {
            PrivateFiles.WriteText(file, string.Create(CultureInfo.InvariantCulture, $"{hostKey} {safety} {DateTimeOffset.UtcNow.ToUnixTimeSeconds()}\n"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // found out again at the next connection
        }
    }

    private static (QuantumSafety Safety, DateTimeOffset At) Read(string file, string hostKey)
    {
        try
        {
            if (File.Exists(file) && File.ReadAllText(file).Trim().Split(' ') is [var key, var said, var time] && ServerProfile.SameKey(key, hostKey)
                && Enum.TryParse<QuantumSafety>(said, out var safety) && long.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
                return (safety, DateTimeOffset.FromUnixTimeSeconds(seconds));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            // found out again
        }
        return (QuantumSafety.Unknown, default);
    }
}
