using System.Buffers.Binary;
using System.Text;
using Ferry.Core.Files;
using Ferry.Core.Settings;
using Ferry.Plugins.Server;

namespace Ferry.Core.Tests;

/// <summary>The key of encrypted files in a file under a password, and back on this PC or another.</summary>
public sealed class KeyBackupTests : IDisposable
{
    private const string Password = "correct horse é";
    private readonly string _folder = Directory.CreateTempSubdirectory("ferry_backup_").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private sealed record Pc(SettingsStore Store, SecretStore Secrets)
    {
        public string KeyInUse => Store.Load().Text(ServerKeys.ServerSealKey);

        public bool IsBackedUp => ServerSeal.IsBackedUp(Store.Load(), Secrets);
    }

    private Pc NewPc(string name) => new(new SettingsStore(new AppPaths(Path.Combine(_folder, name), _folder), new Dictionary<string, string>()), new SecretStore(Path.Combine(_folder, name, "secrets")));

    private string FileOf(string name) => Path.Combine(_folder, name + KeyBackup.Suffix);

    private string Save(Pc pc, string name)
    {
        ServerSeal.SetBackedUp(pc.Store, ServerSeal.Backup(pc.Secrets, FileOf(name), Password));
        return FileOf(name);
    }

    private static bool Restore(Pc pc, string path) => ServerSeal.Restore(pc.Store, pc.Secrets, ServerSeal.ReadBackup(path, Password)).IsNew;

    /// <summary>The head of a file encrypted with the key in use on <paramref name="pc"/>.</summary>
    private async Task<byte[]> HeadAsync(Pc pc)
    {
        var (from, to) = (Path.Combine(_folder, "from"), Path.Combine(_folder, "to"));
        await File.WriteAllTextAsync(from, "file");
        await SealedFile.SealAsync(from, to, pc.KeyInUse, default);
        return (await File.ReadAllBytesAsync(to))[..SealedFile.HeadBytes];
    }

    [Fact]
    public void OnlyThePasswordOpensIt()
    {
        var secret = Encoding.UTF8.GetBytes("the secret itself");
        var file = KeyBackup.Make(secret, Password);

        Assert.Equal(secret, KeyBackup.Open(file, Password));
        Assert.Equal(secret, KeyBackup.Open(file, Password.Normalize(NormalizationForm.FormD))); // another keyboard's é
        Assert.True(file.AsSpan().IndexOf(secret.AsSpan(0, 6)) < 0);
        Assert.NotEqual(file, KeyBackup.Make(secret, Password));
        Assert.Contains("password is wrong", Assert.Throws<InvalidDataException>(() => KeyBackup.Open(file, Password + " ")).Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => KeyBackup.Make(secret, "elevenchars"));
    }

    [Fact]
    public void AFileThatIsDamagedOrIsntOneIsRefused()
    {
        var file = KeyBackup.Make([1, 2, 3], Password);
        foreach (var at in new[] { 13, 30, 41, file.Length - 1 }) // the salt, the nonce, the secret and the tag
        {
            var changed = (byte[])file.Clone();
            changed[at] ^= 1;
            Assert.Throws<InvalidDataException>(() => KeyBackup.Open(changed, Password));
        }
        var busy = (byte[])file.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(busy.AsSpan(8), int.MaxValue); // would take this PC an hour
        foreach (var other in new[] { [], file[..20], file[..^4], Encoding.UTF8.GetBytes(new string('x', 200)), busy })
            Assert.Throws<InvalidDataException>(() => KeyBackup.Open(other, Password));

        File.WriteAllBytes(FileOf("large"), new byte[KeyBackup.MostBytes + 1]);
        Assert.Throws<InvalidDataException>(() => ServerSeal.ReadBackup(FileOf("large"), Password));
        File.WriteAllBytes(FileOf("empty"), KeyBackup.Make([1, 2, 3], Password));
        Assert.Throws<InvalidDataException>(() => ServerSeal.ReadBackup(FileOf("empty"), Password));
    }

    [Fact]
    public async Task ANewPcOpensWhatTheLostOneHadEncrypted()
    {
        var (lost, pc) = (NewPc("lost"), NewPc("new"));
        ServerSeal.TurnOn(lost.Store, lost.Secrets);
        Assert.False(lost.IsBackedUp);
        var backup = Save(lost, "one");
        Assert.True(lost.IsBackedUp);
        var head = await HeadAsync(lost);
        Assert.Throws<StageException>(() => ServerSeal.Open(head, ServerSeal.Keys(pc.Secrets)));

        Assert.True(Restore(pc, backup));

        Assert.Equal(4, ServerSeal.Open(head, ServerSeal.Keys(pc.Secrets)).Size);
        Assert.False(ServerSeal.IsOn(pc.Store.Load())); // what it was
        Assert.True(pc.IsBackedUp);
        ServerSeal.TurnOn(pc.Store, pc.Secrets);
        Assert.Equal(lost.KeyInUse, pc.KeyInUse); // so the backup is good for new files too
        Assert.False(Restore(pc, backup)); // again: nothing new
    }

    [Fact]
    public async Task APcWithAKeyOfItsOwnKeepsIt()
    {
        var (lost, pc) = (NewPc("lost"), NewPc("new"));
        ServerSeal.TurnOn(lost.Store, lost.Secrets);
        ServerSeal.TurnOn(pc.Store, pc.Secrets);
        var (theirs, own) = (await HeadAsync(lost), await HeadAsync(pc));

        Assert.True(Restore(pc, Save(lost, "one")));

        foreach (var head in new[] { theirs, own })
            ServerSeal.Open(head, ServerSeal.Keys(pc.Secrets));
        Assert.Equal(lost.KeyInUse, pc.KeyInUse); // the server is told of it, as encryption is on
        ServerSeal.Check(pc.Store.Load(), pc.Secrets);
        Assert.False(pc.IsBackedUp); // its own isn't in that backup

        // a backup made now has both, for a third
        var third = NewPc("third");
        Restore(third, Save(pc, "two"));
        Assert.True(pc.IsBackedUp);
        foreach (var head in new[] { theirs, own })
            ServerSeal.Open(head, ServerSeal.Keys(third.Secrets));
    }

    [Fact]
    public void AKeyThatCantBeReadHereIsMovedAsideAndNotWrittenOver()
    {
        var (old, pc) = (NewPc("old"), NewPc("new"));
        ServerSeal.TurnOn(old.Store, old.Secrets);
        var backup = Save(old, "one");
        ServerSeal.TurnOn(pc.Store, pc.Secrets);
        var path = pc.Secrets.PathOf("server-seal");
        File.WriteAllBytes(path, [1, 2, 3]); // as after Windows was installed again

        Assert.Contains("backup", Assert.Throws<IOException>(() => ServerSeal.TurnOn(pc.Store, pc.Secrets)).Message, StringComparison.Ordinal);
        Assert.Throws<IOException>(() => ServerSeal.Backup(pc.Secrets, FileOf("none"), Password));
        Assert.False(File.Exists(FileOf("none")));
        Assert.True(Restore(pc, backup));

        Assert.Equal([1, 2, 3], File.ReadAllBytes(path + ".unreadable-1"));
        Assert.Equal(old.KeyInUse, pc.KeyInUse);
        ServerSeal.Check(pc.Store.Load(), pc.Secrets);
    }

    [Fact]
    public void TheBackupHasNothingToReadInIt()
    {
        var pc = NewPc("pc");
        ServerSeal.TurnOn(pc.Store, pc.Secrets);
        var (file, key) = (File.ReadAllBytes(Save(pc, "one")), ServerSeal.Keys(pc.Secrets)!);

        for (var at = 0; at + 16 <= key.Length; at += 8)
            Assert.True(file.AsSpan().IndexOf(key.AsSpan(at, 16)) < 0);
        Assert.DoesNotContain("sealKeysBackedUp", pc.Store.Load().Changed().Keys); // the server isn't told
    }
}
