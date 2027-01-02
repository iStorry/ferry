using Ferry.Core;
using Ferry.Core.Files;
using Ferry.Core.Settings;

namespace Ferry.Plugins.Server;

/// <summary>
/// The SHA-256 of a file on the server, made there by the server's own sha256sum (or shasum), to hold what came here against: SSH
/// makes sure that what arrives is what was sent, and this that it is what the server has, and that it was put together right.
/// </summary>
/// <param name="open">runs a shell command on the server and returns what it prints</param>
public sealed class ServerChecksum(Func<string, CancellationToken, Task<Stream>> open)
{
    private const int HexLength = 64;

    /// <summary>The server set up in the settings as they are when it is asked, with its saved login.</summary>
    public static ServerChecksum For(Func<FerrySettings> settings, SecretStore secrets) => new(async (command, cancel) =>
    {
        await using var connection = await ServerConnection.OpenAsync(settings(), secrets, cancel);
        return await connection.OpenOutputAsync(command, "The server couldn't make the file's checksum", cancel);
    });

    /// <summary>The file's SHA-256 in lower-case hex; null when the server can't say: it has no program for it, or its login is for SFTP alone.</summary>
    /// <exception cref="StageException">the server can't be reached</exception>
    /// <exception cref="HostKeyChangedException">the server's key is not the confirmed one</exception>
    public async Task<string?> OfAsync(string path, CancellationToken cancel)
    {
        try
        {
            await using var said = await open(Command(path), cancel);
            using var reader = new StreamReader(said);
            var first = (await reader.ReadToEndAsync(cancel)).Split([' ', '\n'], 2)[0];
            return first.Length == HexLength && first.All(char.IsAsciiHexDigit) ? first.ToLowerInvariant() : null;
        }
        catch (StageException e) when (!e.IsRetryable && e.Stage == Stage.Transfer)
        {
            return null; // the command itself failed there
        }
    }

    // from its stdin, so that nothing in a name is taken for an option or escaped in the answer
    internal static string Command(string path) =>
        "if command -v sha256sum >/dev/null; then set -- sha256sum; elif command -v shasum >/dev/null; then set -- shasum -a 256; else echo none; exit 0; fi; " +
        $"exec \"$@\" < {AgentInstaller.Quote(path)}";
}
