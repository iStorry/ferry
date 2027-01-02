using Ferry.Plugins.Server;

namespace Ferry.Core.Tests;

/// <summary>Which key exchange a server is connected to with: a quantum-safe one where both ends can, and then no other.</summary>
public sealed class KeyExchangeTests : IDisposable
{
    private const string Key = "SHA256:abc";
    private const string Safe = "mlkem768x25519-sha256";
    private readonly string _folder = Directory.CreateTempSubdirectory("ferry_kex_").FullName;
    private int _connected;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Note => Path.Combine(_folder, "key_exchange");

    private Task<string?> ChooseAsync(Exception? failure = null, string? offered = Safe, string key = Key) => KeyExchange.ChooseAsync(offered, key, Note, (only, _) =>
    {
        Assert.Equal(Safe, only);
        _connected++;
        return failure is null ? Task.CompletedTask : Task.FromException(failure);
    }, default);

    private static Exception Ssh(string errors) => SshErrors.ToException(SshErrors.Classify(errors), "al@server", Key);

    private static Exception TooOld => Ssh("Unable to negotiate with 1.2.3.4 port 22: no matching key exchange method found. Their offer: curve25519-sha256,ext-info-s");

    [Fact]
    public void OnlyTheQuantumSafeOnesAreTakenFromWhatSshHas()
    {
        Assert.Equal("mlkem768x25519-sha256,sntrup761x25519-sha512@openssh.com",
                     KeyExchange.Of("curve25519-sha256\r\nsntrup761x25519-sha512@openssh.com\r\nmlkem768x25519-sha256\r\n"));
        Assert.Null(KeyExchange.Of("curve25519-sha256\ndiffie-hellman-group14-sha256\n")); // Windows' own
    }

    [Fact]
    public async Task AServerThatTookOneIsHeldToIt()
    {
        Assert.Equal(Safe, await ChooseAsync());
        Assert.Equal(Safe, await ChooseAsync(TooOld)); // it isn't asked again, and nothing else is offered to it
        Assert.Equal(1, _connected);
        Assert.Equal(Safe, await ChooseAsync(key: "SHA256:other")); // another key is another server
        Assert.Equal(2, _connected);
    }

    [Fact]
    public async Task AnOlderServerIsConnectedToAsBeforeAndAskedAgainAfterADay()
    {
        Assert.Null(await ChooseAsync(TooOld));
        Assert.Null(await ChooseAsync(TooOld));
        Assert.Equal(1, _connected);

        await File.WriteAllTextAsync(Note, $"{Key} ServerTooOld {DateTimeOffset.UtcNow.AddHours(-25).ToUnixTimeSeconds()}\n");
        Assert.Equal(Safe, await ChooseAsync());
    }

    [Fact]
    public async Task AClientThatCantIsSaidAndAnotherOneIsTried()
    {
        Assert.Null(await ChooseAsync(offered: null));
        Assert.Contains(nameof(QuantumSafety.ClientTooOld), await File.ReadAllTextAsync(Note), StringComparison.Ordinal);
        Assert.Equal(0, _connected);
        Assert.Equal(Safe, await ChooseAsync());
    }

    [Fact]
    public async Task OnlyTheKeyExchangeItselfMeansTheServerIsTooOld()
    {
        await Assert.ThrowsAsync<StageException>(() => ChooseAsync(Ssh("ssh: connect to host server port 22: Connection refused")));
        Assert.False(File.Exists(Note)); // nothing was learned
        Assert.Equal(Safe, await ChooseAsync(SshErrors.CommandFailed("al@server", 1, "This service allows sftp connections only.")));
    }

    [Fact]
    public async Task ADamagedNoteIsFoundOutAgain()
    {
        await File.WriteAllTextAsync(Note, $"{Key} Safe\n");
        Assert.Equal(Safe, await ChooseAsync());
        Assert.Equal(1, _connected);
    }

    [Fact]
    public void SshIsGivenOnlyWhatWasChosen()
    {
        var target = new SshTarget("server", 22, "al", "key", "known_hosts", "ssh-ed25519", TimeSpan.FromSeconds(30));
        Assert.DoesNotContain(SshArguments.For(target, SshLogin.Key, "true"), argument => argument.StartsWith("KexAlgorithms", StringComparison.Ordinal));
        Assert.Contains($"KexAlgorithms={Safe}", SshArguments.For(target with { KeyExchanges = Safe }, SshLogin.Key, "true"));
    }
}
