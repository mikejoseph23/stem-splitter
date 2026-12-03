using System.Numerics;
using System.Security.Cryptography;

namespace StemSplitter.Platform.Linux.Updates;

/// <summary>
/// Ed25519 signature verification (RFC 8032, section 5.1.7), ported from the RFC's section 6 reference code, the same
/// code <c>native/build/appcast.py</c> checks every Sparkle appcast with. The .NET base library has no Ed25519, and a
/// check of public data needs no constant-time arithmetic, so plain <see cref="BigInteger"/> is enough: one check costs a
/// few milliseconds plus the SHA-512 of the file, which is streamed and never held in memory.
/// </summary>
/// <remarks>
/// Strict where it matters: the signature's S must be below the group order (no malleable signatures), R and the
/// public key must decode to curve points, and the check is the cofactorless [S]B = R + [k]A, as in the reference code,
/// Sparkle and libsodium. <see cref="Sign"/> and <see cref="PublicKeyOf"/> exist for tests and throwaway keys only.
/// </remarks>
public static class Ed25519
{
    /// <summary>A public key's length in bytes.</summary>
    public const int PublicKeySize = 32;

    /// <summary>A signature's length in bytes.</summary>
    public const int SignatureSize = 64;

    private static readonly BigInteger P = BigInteger.Pow(2, 255) - 19;
    private static readonly BigInteger Q = BigInteger.Pow(2, 252) + BigInteger.Parse("27742317777372353535851937790883648493", System.Globalization.CultureInfo.InvariantCulture);
    private static readonly BigInteger D = Mod(-121665 * Inverse(121666));
    private static readonly BigInteger SqrtM1 = BigInteger.ModPow(2, (P - 1) / 4, P);
    private static readonly Point Base = MakeBase();
    private static readonly Point Identity = new(0, 1, 1, 0);

    /// <summary>A point in extended coordinates (X:Y:Z:T), x = X/Z, y = Y/Z, x·y = T/Z.</summary>
    private readonly record struct Point(BigInteger X, BigInteger Y, BigInteger Z, BigInteger T);

    /// <summary>Whether <paramref name="signature"/> is a valid signature of <paramref name="message"/> under <paramref name="publicKey"/>.</summary>
    public static bool Verify(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature)
    {
        using var stream = new MemoryStream(message.ToArray(), writable: false);
        return Verify(publicKey, stream, signature);
    }

    /// <summary>
    /// Whether <paramref name="signature"/> is a valid signature of everything <paramref name="message"/> holds from its
    /// current position on, under <paramref name="publicKey"/>. Wrong lengths are simply invalid.
    /// </summary>
    public static bool Verify(ReadOnlySpan<byte> publicKey, Stream message, ReadOnlySpan<byte> signature)
    {
        if (publicKey.Length != PublicKeySize || signature.Length != SignatureSize) return false;
        if (Decompress(publicKey) is not { } a) return false;
        var rBytes = signature[..32];
        if (Decompress(rBytes) is not { } r) return false;
        var s = FromLittleEndian(signature[32..]);
        if (s >= Q) return false;

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        sha.AppendData(rBytes);
        sha.AppendData(publicKey);
        var buffer = new byte[1 << 20];
        int read;
        while ((read = message.Read(buffer, 0, buffer.Length)) > 0) sha.AppendData(buffer, 0, read);
        var k = FromLittleEndian(sha.GetHashAndReset()) % Q;

        return Equal(Multiply(s, Base), Add(r, Multiply(k, a)));
    }

    /// <summary>The 32-byte public key of a 32-byte private key (seed). Tests and throwaway keys only.</summary>
    internal static byte[] PublicKeyOf(ReadOnlySpan<byte> seed)
    {
        var (a, _) = Expand(seed);
        return Compress(Multiply(a, Base));
    }

    /// <summary>A 64-byte signature of <paramref name="message"/> with a 32-byte seed. Tests and throwaway keys only.</summary>
    internal static byte[] Sign(ReadOnlySpan<byte> seed, ReadOnlySpan<byte> message)
    {
        var (a, prefix) = Expand(seed);
        byte[] publicKey = Compress(Multiply(a, Base));
        var r = FromLittleEndian(SHA512.HashData([.. prefix, .. message])) % Q;
        byte[] rBytes = Compress(Multiply(r, Base));
        var k = FromLittleEndian(SHA512.HashData([.. rBytes, .. publicKey, .. message])) % Q;
        var s = Mod(r + k * a, Q);
        return [.. rBytes, .. ToLittleEndian(s)];
    }

    private static (BigInteger A, byte[] Prefix) Expand(ReadOnlySpan<byte> seed)
    {
        if (seed.Length != 32) throw new ArgumentException("An Ed25519 private key (seed) is 32 bytes.", nameof(seed));
        byte[] h = SHA512.HashData(seed);
        var a = FromLittleEndian(h.AsSpan(0, 32));
        a &= (BigInteger.One << 254) - 8;
        a |= BigInteger.One << 254;
        return (a, h[32..]);
    }

    private static Point Add(Point p, Point q)
    {
        var a = Mod((p.Y - p.X) * (q.Y - q.X));
        var b = Mod((p.Y + p.X) * (q.Y + q.X));
        var c = Mod(2 * p.T * q.T * D);
        var d = Mod(2 * p.Z * q.Z);
        BigInteger e = b - a, f = d - c, g = d + c, h = b + a;
        return new Point(Mod(e * f), Mod(g * h), Mod(f * g), Mod(e * h));
    }

    private static Point Multiply(BigInteger s, Point p)
    {
        var acc = Identity;
        while (s > 0)
        {
            if (!s.IsEven) acc = Add(acc, p);
            p = Add(p, p);
            s >>= 1;
        }
        return acc;
    }

    private static bool Equal(Point p, Point q) =>
        Mod(p.X * q.Z - q.X * p.Z) == 0 && Mod(p.Y * q.Z - q.Y * p.Z) == 0;

    private static BigInteger? RecoverX(BigInteger y, int sign)
    {
        if (y >= P) return null;
        var x2 = Mod((y * y - 1) * Inverse(D * y * y + 1));
        if (x2.IsZero) return sign != 0 ? null : BigInteger.Zero;
        var x = BigInteger.ModPow(x2, (P + 3) / 8, P);
        if (Mod(x * x - x2) != 0) x = Mod(x * SqrtM1);
        if (Mod(x * x - x2) != 0) return null;
        if ((int)(x & 1) != sign) x = P - x;
        return x;
    }

    private static Point? Decompress(ReadOnlySpan<byte> raw)
    {
        if (raw.Length != 32) return null;
        var y = FromLittleEndian(raw);
        int sign = (int)(y >> 255);
        y &= (BigInteger.One << 255) - 1;
        return RecoverX(y, sign) is { } x ? new Point(x, y, 1, Mod(x * y)) : null;
    }

    private static byte[] Compress(Point p)
    {
        var zInverse = Inverse(p.Z);
        var x = Mod(p.X * zInverse);
        var y = Mod(p.Y * zInverse);
        return ToLittleEndian(y | ((x & 1) << 255));
    }

    private static Point MakeBase()
    {
        var y = Mod(4 * Inverse(5));
        var x = RecoverX(y, 0)!.Value;
        return new Point(x, y, 1, Mod(x * y));
    }

    private static BigInteger Inverse(BigInteger v) => BigInteger.ModPow(Mod(v), P - 2, P);

    private static BigInteger Mod(BigInteger v) => Mod(v, P);

    private static BigInteger Mod(BigInteger v, BigInteger m)
    {
        var r = BigInteger.Remainder(v, m);
        return r.Sign < 0 ? r + m : r;
    }

    private static BigInteger FromLittleEndian(ReadOnlySpan<byte> bytes) => new(bytes, isUnsigned: true, isBigEndian: false);

    private static byte[] ToLittleEndian(BigInteger v)
    {
        var bytes = new byte[32];
        if (!v.TryWriteBytes(bytes, out _, isUnsigned: true, isBigEndian: false))
            throw new InvalidOperationException("An Ed25519 value does not fit in 32 bytes.");
        return bytes;
    }
}
