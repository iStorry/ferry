using System.Security.Cryptography;
using Ferry.Core.Files;
using Ferry.Core.Settings;
using Ferry.Plugins.Server;

namespace Ferry.Core.Tests;

/// <summary>Files encrypted on the server for one PC: what opens, what doesn't, and that no part of one can pass for another.</summary>
public sealed class SealedFileTests : IDisposable
{
    private const int Piece = SealedFile.PieceBytes;
    private const int Stride = SealedFile.PieceBytes + SealedFile.TagBytes;
    private static readonly (byte[] PrivateKey, string PublicKey) Key = SealedFile.CreateKey();
    private readonly string _folder = Directory.CreateTempSubdirectory("ferry_seal_").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static byte[] Bytes(int size, int seed = 1)
    {
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        return data;
    }

    private async Task<byte[]> SealAsync(byte[] data)
    {
        var (from, to) = (Path.Combine(_folder, "from"), Path.Combine(_folder, "to"));
        await File.WriteAllBytesAsync(from, data);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(data)), await SealedFile.SealAsync(from, to, Key.PublicKey, default));
        return await File.ReadAllBytesAsync(to);
    }

    private static async Task<byte[]> OpenAsync(byte[] file, long offset = 0, long length = long.MaxValue)
    {
        var reader = Assert.IsType<SealedReader>(SealedFile.Open(file[..SealedFile.HeadBytes], Key.PrivateKey));
        await using var opened = await reader.OpenAsync((from, count) =>
        {
            from = Math.Min(from, file.Length);
            return Task.FromResult<Stream>(new MemoryStream(file, (int)from, (int)Math.Min(count, file.Length - from)));
        }, offset, length);
        using var all = new MemoryStream();
        await opened.CopyToAsync(all);
        return all.ToArray();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(Piece - 1)]
    [InlineData(Piece)]
    [InlineData(Piece + 1)]
    [InlineData((16 * Piece) - 1)]
    [InlineData(16 * Piece)]
    [InlineData((33 * Piece) + 5)]
    public async Task AFileOpensAsItWasAndInAnyPart(int size)
    {
        var data = Bytes(size);
        var file = await SealAsync(data);

        Assert.Equal(data, await OpenAsync(file));
        Assert.Equal(size, SealedFile.SizeIn(file.Length));
        Assert.Equal(size, SealedFile.SizeOf(file.AsSpan(0, SealedFile.HeadBytes)));
        var random = new Random(size);
        foreach (var (from, length) in Enumerable.Range(0, 40).Select(_ => (random.Next(size + 1), random.Next(size + 1))).Append((size, 1)).Append((0, 0)))
            Assert.Equal(data[from..Math.Min(size, from + length)], await OpenAsync(file, from, length));
    }

    [Fact]
    public async Task NothingOfTheFileCanBeSeenAndNoTwoAreAlike()
    {
        var data = new byte[4 * Piece]; // all zeros: what a weak way to encrypt would show
        var (one, two) = (await SealAsync(data), await SealAsync(data));

        Assert.NotEqual(one[SealedFile.HeadBytes..], two[SealedFile.HeadBytes..]);
        Assert.NotEqual(one[SealedFile.HeadBytes..(SealedFile.HeadBytes + Piece)], one[(SealedFile.HeadBytes + Stride)..(SealedFile.HeadBytes + Stride + Piece)]);
        Assert.True(one.AsSpan(SealedFile.HeadBytes).IndexOf(new byte[8]) < 0);
    }

    [Fact]
    public async Task AnythingChangedOnTheServerIsNoticed()
    {
        var data = Bytes((3 * Piece) + 100);
        var file = await SealAsync(data);

        foreach (var at in new[] { 30, 60, SealedFile.HeadBytes, SealedFile.HeadBytes + Piece, SealedFile.HeadBytes + Stride + 9, file.Length - 1 })
        {
            var changed = (byte[])file.Clone();
            changed[at] ^= 1;
            await Assert.ThrowsAnyAsync<Exception>(async () => Assert.NotEqual(data.Length, (await OpenAsync(changed)).Length));
        }
        // two pieces in each other's place, and one of another file
        var swapped = (byte[])file.Clone();
        file.AsSpan(SealedFile.HeadBytes, Stride).CopyTo(swapped.AsSpan(SealedFile.HeadBytes + Stride));
        file.AsSpan(SealedFile.HeadBytes + Stride, Stride).CopyTo(swapped.AsSpan(SealedFile.HeadBytes));
        await Assert.ThrowsAsync<StageException>(() => OpenAsync(swapped));
        var mixed = (byte[])file.Clone();
        (await SealAsync(data)).AsSpan(SealedFile.HeadBytes, Stride).CopyTo(mixed.AsSpan(SealedFile.HeadBytes));
        await Assert.ThrowsAsync<StageException>(() => OpenAsync(mixed));
        // cut short after a whole piece: what came is less than the file says it is
        var cut = file[..(SealedFile.HeadBytes + (2 * Stride))];
        Assert.Equal(2 * Piece, (await OpenAsync(cut)).Length);
        Assert.NotEqual(data.Length, SealedFile.SizeIn(cut.Length));
    }

    [Fact]
    public async Task OnlyItsOwnKeyOpensIt()
    {
        var file = await SealAsync(Bytes(10));
        var head = file[..SealedFile.HeadBytes];

        Assert.Null(SealedFile.Open(head, SealedFile.CreateKey().PrivateKey));
        Assert.Contains("another PC", Assert.Throws<StageException>(() => ServerSeal.Open(head, SealedFile.CreateKey().PrivateKey)).Message, StringComparison.Ordinal);
        Assert.Throws<StageException>(() => ServerSeal.Open(head, null));
        Assert.Throws<StageException>(() => ServerSeal.Open(new byte[SealedFile.HeadBytes], Key.PrivateKey));
        foreach (var bad in new[] { "", "x", Convert.ToBase64String(new byte[65]), Convert.ToBase64String([4, .. new byte[64]]) })
            Assert.Throws<ArgumentException>(() => SealedFile.Check(bad));
    }

    [Fact]
    public void TheKeyIsMadeOnceAndKeptWhenItIsTurnedOff()
    {
        var store = new SettingsStore(new AppPaths(Path.Combine(_folder, "config"), _folder), new Dictionary<string, string>());
        var secrets = new SecretStore(Path.Combine(_folder, "secrets"));
        Assert.False(ServerSeal.IsOn(store.Load()));
        ServerSeal.Check(store.Load(), secrets);

        var first = ServerSeal.TurnOn(store, secrets);
        Assert.True(ServerSeal.IsOn(first));
        ServerSeal.Check(first, secrets);
        Assert.Equal(first.Text(ServerKeys.ServerSealKey), SealedFile.PublicKeyOf(ServerSeal.Keys(secrets)!));
        Assert.DoesNotContain(Convert.ToBase64String(ServerSeal.Keys(secrets)!), string.Join('\n', first.Changed().Values), StringComparison.Ordinal);

        Assert.False(ServerSeal.IsOn(ServerSeal.TurnOff(store)));
        Assert.NotNull(ServerSeal.Keys(secrets));
        Assert.Equal(first.Text(ServerKeys.ServerSealKey), ServerSeal.TurnOn(store, secrets).Text(ServerKeys.ServerSealKey));

        // settings copied from another PC: the server mustn't encrypt for a key that isn't here
        Assert.Throws<StageException>(() => ServerSeal.Check(store.Load(), new SecretStore(Path.Combine(_folder, "other"))));
    }
}
