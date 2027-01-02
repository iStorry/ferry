using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Ferry.Core.Files;

/// <summary>A secret in a file that only its password opens, to keep away from this PC.</summary>
/// <remarks>
/// A mark, how many rounds, a salt and a nonce, then the secret encrypted with AES-256-GCM and its tag, which covers what is before it too.
/// The key is PBKDF2-SHA512 of the password, so trying passwords is slow; how safe the file is still depends on the password.
/// </remarks>
public static class KeyBackup
{
    /// <summary>What the file's name ends with.</summary>
    public const string Suffix = ".ferry-key";

    /// <summary>The fewest characters a password can have: whoever finds the file can try as many as they like.</summary>
    public const int ShortestPassword = 12;

    /// <summary>No backup is larger, so that the wrong file isn't read whole.</summary>
    public const int MostBytes = 64 << 10;

    private const int Rounds = 600_000;
    private const int MostRounds = 10_000_000; // one made to keep this PC busy isn't worked on
    private const int SaltBytes = 16;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private const int HeadBytes = 8 + sizeof(int) + SaltBytes + NonceBytes;
    private static ReadOnlySpan<byte> Mark => "FERRYKB1"u8;

    /// <summary>The file's bytes. Slow on purpose: not for the UI's thread.</summary>
    /// <exception cref="ArgumentException">the password is too short</exception>
    public static byte[] Make(byte[] secret, string password)
    {
        if (password.Length < ShortestPassword)
            throw new ArgumentException($"The password needs at least {ShortestPassword} characters.", nameof(password));
        var file = new byte[HeadBytes + secret.Length + TagBytes];
        var head = file.AsSpan(0, HeadBytes);
        Mark.CopyTo(head);
        BinaryPrimitives.WriteInt32LittleEndian(head[Mark.Length..], Rounds);
        RandomNumberGenerator.Fill(head[(Mark.Length + sizeof(int))..]);
        using var aes = Cipher(head, password, Rounds);
        aes.Encrypt(head[^NonceBytes..], secret, file.AsSpan(HeadBytes, secret.Length), file.AsSpan(HeadBytes + secret.Length), head);
        return file;
    }

    /// <summary>The secret in a file made by <see cref="Make"/>. Slow on purpose: not for the UI's thread.</summary>
    /// <exception cref="InvalidDataException">it isn't one, the password is another, or it is damaged; the message says so</exception>
    public static byte[] Open(byte[] file, string password)
    {
        if (file.Length is <= HeadBytes + TagBytes or > MostBytes || !file.AsSpan().StartsWith(Mark)
            || BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(Mark.Length)) is not (> 0 and <= MostRounds and var rounds))
            throw new InvalidDataException("This isn't a key backup Ferry saved.");
        var head = file.AsSpan(0, HeadBytes);
        var secret = new byte[file.Length - HeadBytes - TagBytes];
        using var aes = Cipher(head, password, rounds);
        try
        {
            aes.Decrypt(head[^NonceBytes..], file.AsSpan(HeadBytes, secret.Length), file.AsSpan(HeadBytes + secret.Length), secret, head);
            return secret;
        }
        catch (AuthenticationTagMismatchException e)
        {
            throw new InvalidDataException("The password is wrong, or the file is damaged.", e);
        }
    }

    private static AesGcm Cipher(ReadOnlySpan<byte> head, string password, int rounds)
    {
        // the same letters are the same password, however a keyboard puts an accent together
        var bytes = Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormC));
        var key = Rfc2898DeriveBytes.Pbkdf2(bytes, head.Slice(Mark.Length + sizeof(int), SaltBytes), rounds, HashAlgorithmName.SHA512, 32);
        try
        {
            return new AesGcm(key, TagBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
