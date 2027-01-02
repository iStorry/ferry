using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Ferry.Core.Files;

/// <summary>
/// A file encrypted so that only one PC can open it, by a machine that can't itself: the server, which keeps finished files that way
/// until they are brought over. It is given the PC's public key only.
/// </summary>
/// <remarks>
/// A head of <see cref="HeadBytes"/>, then the file in pieces of 64 KiB, each followed by its tag. The head has a mark, which key opens the
/// file, the file's size, and a public key made for this file alone. What that one and the PC's agree on (ECDH on P-256, then HKDF-SHA256 over
/// the head too) is the file's AES-256-GCM key, and a piece's number its nonce, which never comes twice under one key. So a piece that
/// was changed, moved or taken from another file doesn't open, a file that was cut short has too few of them, and any part of the file
/// can be read without the rest.
/// </remarks>
public static class SealedFile
{
    /// <summary>What a sealed file's name ends with, after the file's own.</summary>
    public const string Suffix = ".ferry-sealed";

    public const int HeadBytes = 8 + KeyIdBytes + sizeof(long) + PointBytes;

    internal const int PieceBytes = 64 << 10;
    internal const int TagBytes = 16;
    private const int KeyIdBytes = 16;
    private const int CoordinateBytes = 32;
    private const int PointBytes = 1 + (2 * CoordinateBytes);
    private const int PiecesAtOnce = 16;
    private const byte Uncompressed = 4;
    private static ReadOnlySpan<byte> Mark => "FERRYSL1"u8;

    /// <summary>A new pair: the private key, for this PC to keep, and the public one as text, for the server.</summary>
    public static (byte[] PrivateKey, string PublicKey) CreateKey()
    {
        using var pair = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return (pair.ExportPkcs8PrivateKey(), Convert.ToBase64String(PointOf(pair)));
    }

    /// <summary>The public key that goes with a private one; null when that isn't a private key.</summary>
    public static string? PublicKeyOf(byte[] privateKey)
    {
        try
        {
            using var pair = Load(privateKey);
            return Convert.ToBase64String(PointOf(pair));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>The private keys in <paramref name="keys"/>, where they are one after another; those before anything that isn't one.</summary>
    public static IReadOnlyList<byte[]> Split(byte[] keys)
    {
        var found = new List<byte[]>();
        for (var at = 0; at < keys.Length;)
        {
            using var pair = ECDiffieHellman.Create();
            try
            {
                pair.ImportPkcs8PrivateKey(keys.AsSpan(at), out var length);
                found.Add(keys[at..(at + length)]);
                at += length;
            }
            catch (CryptographicException)
            {
                break;
            }
        }
        return found;
    }

    /// <exception cref="ArgumentException">it isn't a public key made by <see cref="CreateKey"/></exception>
    public static void Check(string publicKey)
    {
        using var key = Load(publicKey);
    }

    /// <summary>A name or path without <see cref="Suffix"/>.</summary>
    public static string NameOf(string path) => IsSealed(path) ? path[..^Suffix.Length] : path;

    public static bool IsSealed(string path) => path.EndsWith(Suffix, StringComparison.Ordinal);

    /// <summary>The size of the file in a sealed one of <paramref name="sealedSize"/> bytes; null when none is that large.</summary>
    public static long? SizeIn(long sealedSize)
    {
        var body = sealedSize - HeadBytes;
        if (body < TagBytes)
            return null;
        var pieces = (body + PieceBytes + TagBytes - 1) / (PieceBytes + TagBytes);
        var size = body - (pieces * TagBytes);
        return size >= 0 && PiecesOf(size) == pieces ? size : null;
    }

    /// <summary>Encrypt the file <paramref name="from"/> into <paramref name="to"/>, on the disk when this returns.</summary>
    /// <returns>the SHA-256 of the file itself, in lower-case hex</returns>
    /// <exception cref="ArgumentException">not a public key</exception>
    /// <exception cref="IOException">a file can't be read or written</exception>
    public static async Task<string> SealAsync(string from, string to, string publicKey, CancellationToken cancel)
    {
        using var reader = Load(publicKey);
        using var once = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        await using var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = PrivateFiles.CreatePrivate(to);
        var size = input.Length;
        var head = new byte[HeadBytes];
        var at = head.AsSpan();
        Mark.CopyTo(at);
        KeyId(PointOf(reader)).CopyTo(at[Mark.Length..]);
        BinaryPrimitives.WriteInt64LittleEndian(at[(Mark.Length + KeyIdBytes)..], size);
        PointOf(once).CopyTo(at[^PointBytes..]);
        await output.WriteAsync(head, cancel);

        using var aes = new AesGcm(FileKey(once, reader.PublicKey, PointOf(reader), head), TagBytes);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var plain = new byte[PieceBytes * PiecesAtOnce];
        var encrypted = new byte[(PieceBytes + TagBytes) * PiecesAtOnce];
        var pieces = PiecesOf(size);
        for (long piece = 0, left = size; piece < pieces;)
        {
            var read = (int)Math.Min(left, plain.Length);
            await input.ReadExactlyAsync(plain.AsMemory(0, read), cancel);
            hash.AppendData(plain, 0, read);
            var written = 0;
            for (var offset = 0; piece < pieces && (offset < read || read == 0); piece++)
            {
                var length = Math.Min(PieceBytes, read - offset);
                aes.Encrypt(Nonce(piece), plain.AsSpan(offset, length), encrypted.AsSpan(written, length), encrypted.AsSpan(written + length, TagBytes));
                (offset, written) = (offset + length, written + length + TagBytes);
            }
            await output.WriteAsync(encrypted.AsMemory(0, written), cancel);
            left -= read;
        }
        output.Flush(flushToDisk: true); // the file it is made from goes next
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>The size of the file whose sealed one begins with <paramref name="head"/>.</summary>
    /// <exception cref="InvalidDataException">it isn't a sealed file's</exception>
    public static long SizeOf(ReadOnlySpan<byte> head)
    {
        if (head.Length != HeadBytes || !head.StartsWith(Mark) || BinaryPrimitives.ReadInt64LittleEndian(head[(Mark.Length + KeyIdBytes)..]) is not (>= 0 and var size))
            throw new InvalidDataException("It isn't a file Ferry encrypted, or it is damaged.");
        return size;
    }

    /// <summary>What opens the file whose sealed one begins with <paramref name="head"/>; null when it was encrypted for another key.</summary>
    /// <exception cref="InvalidDataException">it isn't a sealed file's head</exception>
    public static SealedReader? Open(byte[] head, byte[] privateKey)
    {
        var size = SizeOf(head);
        try
        {
            using var own = Load(privateKey);
            var point = PointOf(own);
            if (!head.AsSpan(Mark.Length, KeyIdBytes).SequenceEqual(KeyId(point)))
                return null;
            using var once = Load(head.AsSpan(HeadBytes - PointBytes));
            return new SealedReader(FileKey(own, once.PublicKey, point, head), size);
        }
        catch (CryptographicException e)
        {
            throw new InvalidDataException("The encrypted file's head is damaged.", e);
        }
    }

    /// <summary>An empty file has one piece too, so that it can't be passed off for one.</summary>
    internal static long PiecesOf(long size) => Math.Max(1, (size + PieceBytes - 1) / PieceBytes);

    internal static byte[] Nonce(long piece)
    {
        var nonce = new byte[12];
        BinaryPrimitives.WriteInt64BigEndian(nonce.AsSpan(4), piece);
        return nonce;
    }

    private static byte[] FileKey(ECDiffieHellman own, ECDiffieHellmanPublicKey other, byte[] readersPoint, byte[] head)
    {
        var agreed = own.DeriveRawSecretAgreement(other);
        try
        {
            return HKDF.DeriveKey(HashAlgorithmName.SHA256, agreed, 32, salt: [], info: [.. Encoding.ASCII.GetBytes("ferry sealed file"), .. head, .. readersPoint]);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(agreed);
        }
    }

    private static byte[] KeyId(byte[] point) => SHA256.HashData(point)[..KeyIdBytes];

    private static byte[] PointOf(ECDiffieHellman key)
    {
        var q = key.ExportParameters(includePrivateParameters: false).Q;
        return [Uncompressed, .. q.X!, .. q.Y!];
    }

    private static ECDiffieHellman Load(byte[] privateKey)
    {
        var key = ECDiffieHellman.Create();
        try
        {
            key.ImportPkcs8PrivateKey(privateKey, out _);
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    private static ECDiffieHellman Load(string publicKey)
    {
        try
        {
            return Load(Convert.FromBase64String(publicKey).AsSpan());
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            throw new ArgumentException("The key files are encrypted with isn't one of Ferry's.", nameof(publicKey), e);
        }
    }

    private static ECDiffieHellman Load(ReadOnlySpan<byte> point)
    {
        if (point.Length != PointBytes || point[0] != Uncompressed)
            throw new CryptographicException("Not a public key.");
        try
        {
            return ECDiffieHellman.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = point.Slice(1, CoordinateBytes).ToArray(), Y = point[(1 + CoordinateBytes)..].ToArray() },
            });
        }
        catch (PlatformNotSupportedException e)
        {
            throw new CryptographicException("Not a public key.", e); // how Windows says that a point isn't on the curve
        }
    }
}

/// <summary>Reads any part of one sealed file as the file it was, given its bytes.</summary>
public sealed class SealedReader
{
    private readonly byte[] _key;

    internal SealedReader(byte[] key, long size) => (_key, Size) = (key, size);

    /// <summary>The file's own size.</summary>
    public long Size { get; }

    /// <summary><paramref name="length"/> bytes of the file from <paramref name="offset"/>.</summary>
    /// <param name="open">opens the sealed file at an offset, for so many bytes</param>
    /// <remarks>Reading it throws <see cref="StageException"/> when what came isn't what was encrypted.</remarks>
    public async Task<Stream> OpenAsync(Func<long, long, Task<Stream>> open, long offset, long length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, Size);
        length = Math.Min(length, Size - offset);
        var first = offset / SealedFile.PieceBytes;
        var end = Math.Min(SealedFile.PiecesOf(Size), ((offset + length + SealedFile.PieceBytes - 1) / SealedFile.PieceBytes));
        const long Stride = SealedFile.PieceBytes + SealedFile.TagBytes;
        var to = end == SealedFile.PiecesOf(Size) ? SealedFile.HeadBytes + Size + (end * SealedFile.TagBytes) : SealedFile.HeadBytes + (end * Stride);
        var from = SealedFile.HeadBytes + (first * Stride);
        return new Opened(await open(from, Math.Max(0, to - from)), new AesGcm(_key, SealedFile.TagBytes), first, Size, (int)(offset % SealedFile.PieceBytes), length);
    }

    private sealed class Opened(Stream inner, AesGcm aes, long piece, long size, int skip, long left) : Stream
    {
        private readonly byte[] _encrypted = new byte[SealedFile.PieceBytes + SealedFile.TagBytes];
        private readonly byte[] _plain = new byte[SealedFile.PieceBytes];
        private long _piece = piece, _left = left;
        private int _at, _filled, _skip = skip, _got;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_left == 0 || buffer.Length == 0)
                return 0;
            if (_at == _filled)
            {
                var length = (int)Math.Min(SealedFile.PieceBytes, size - (_piece * SealedFile.PieceBytes));
                // what came of a piece is kept in _got, so a read that was cancelled loses nothing
                while (_got < length + SealedFile.TagBytes)
                {
                    var read = await inner.ReadAsync(_encrypted.AsMemory(_got, length + SealedFile.TagBytes - _got), cancellationToken);
                    if (read == 0)
                        return 0; // it ended early: whoever reads knows how much was to come, and asks again
                    _got += read;
                }
                try
                {
                    aes.Decrypt(SealedFile.Nonce(_piece), _encrypted.AsSpan(0, length), _encrypted.AsSpan(length, SealedFile.TagBytes), _plain.AsSpan(0, length));
                }
                catch (AuthenticationTagMismatchException e)
                {
                    throw new StageException(Stage.Transfer, "The encrypted file was changed or damaged on the server, so it isn't used.", inner: e);
                }
                (_piece, _got, _at, _filled, _skip) = (_piece + 1, 0, _skip, length, 0);
            }
            var give = (int)Math.Min(Math.Min(buffer.Length, _filled - _at), _left);
            _plain.AsSpan(_at, give).CopyTo(buffer.Span);
            (_at, _left) = (_at + give, _left - give);
            return give;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                aes.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync();
            aes.Dispose();
            await base.DisposeAsync();
        }
    }
}
