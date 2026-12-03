using System.Numerics;
using StemSplitter.Platform.Linux.Updates;

namespace StemSplitter.Platform.Tests.Linux;

/// <summary>
/// The AppImage updater's Ed25519 check against RFC 8032's test vectors and against a signature made by Sparkle's own
/// <c>sign_update</c> (2.10.1, a throwaway key), so the Linux feed can be signed with the same tool and key as the Mac's.
/// </summary>
public class Ed25519Tests
{
    // RFC 8032, section 7.1, tests 1 to 3: secret key, public key, message, signature.
    public static TheoryData<string, string, string, string> Rfc8032 => new()
    {
        { "9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60", "d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a", "",
          "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b" },
        { "4ccd089b28ff96da9db6c346ec114e0f5b8a319f35aba624da8cf6ed4fb8a6fb", "3d4017c3e843895a92b70aa74d1b7ebc9c982ccf2ec4968cc0cd55f12af4660c", "72",
          "92a009a9f0d4cab8720e820b5f642540a2b27b5416503f8fb3762223ebdb69da085ac1e43e15996e458f3613d0f11d8c387b2eaeb4302aeeb00d291612bb0c00" },
        { "c5aa8df43f9f837bedb7442f31dcb7b166d38535076f094b85ce3a2e0b4458f7", "fc51cd8e6218a1a38da47ed00230f0580816ed13ba3303ac5deb911548908025", "af82",
          "6291d657deec24024827e69c3abe01a30ce548a284743a445e3680d7db5ac3ac18ff9b538d16f290ae67f760984dc6594a7c15e9716ed28dc027beceea1ec40a" },
    };

    /// <summary>The throwaway key (seed 1..32) and the 300,000-byte message <c>sign_update --ed-key-file … -p</c> signed.</summary>
    internal static readonly byte[] SparkleSeed = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
    internal const string SparklePublicKey = "ebVWLo/mVPlAeLES6KmLp5AfhTrmlb7X4OORC60ElmQ=";
    private const string SparkleSignature = "8yArCs8bG2hl/7IzWAl2tDyEHv6vs7a+mxYNJwWBpHi/3N+k4XgFu7W1Tjz8c3b8OypAU7SXmpagUBFEcRPMDQ==";

    internal static byte[] SparkleMessage() => Enumerable.Range(0, 300_000).Select(i => (byte)((i * 7 + 3) % 256)).ToArray();

    [Theory]
    [MemberData(nameof(Rfc8032))]
    public void The_rfc_vectors_verify_and_sign_back_to_themselves(string secret, string publicKey, string message, string signature)
    {
        byte[] pk = Convert.FromHexString(publicKey), msg = Convert.FromHexString(message), sig = Convert.FromHexString(signature);
        Assert.True(Ed25519.Verify(pk, msg, sig));
        Assert.Equal(pk, Ed25519.PublicKeyOf(Convert.FromHexString(secret)));
        Assert.Equal(sig, Ed25519.Sign(Convert.FromHexString(secret), msg));
    }

    [Fact]
    public void A_signature_from_sparkles_sign_update_verifies_over_a_streamed_file()
    {
        Assert.Equal(SparklePublicKey, Convert.ToBase64String(Ed25519.PublicKeyOf(SparkleSeed)));
        using var stream = new MemoryStream(SparkleMessage());
        Assert.True(Ed25519.Verify(Convert.FromBase64String(SparklePublicKey), stream, Convert.FromBase64String(SparkleSignature)));
        Assert.Equal(SparkleSignature, Convert.ToBase64String(Ed25519.Sign(SparkleSeed, SparkleMessage())));
    }

    [Fact]
    public void A_changed_byte_another_key_or_a_changed_signature_fails()
    {
        byte[] key = Convert.FromBase64String(SparklePublicKey), sig = Convert.FromBase64String(SparkleSignature);
        byte[] message = SparkleMessage();
        message[150_000] ^= 1;
        Assert.False(Ed25519.Verify(key, message, sig));

        byte[] other = Ed25519.PublicKeyOf(Enumerable.Repeat((byte)9, 32).ToArray());
        Assert.False(Ed25519.Verify(other, SparkleMessage(), sig));

        byte[] bent = (byte[])sig.Clone();
        bent[3] ^= 0x40;
        Assert.False(Ed25519.Verify(key, SparkleMessage(), bent));
    }

    [Fact]
    public void A_malleated_signature_and_malformed_inputs_are_refused()
    {
        byte[] key = Convert.FromBase64String(SparklePublicKey), sig = Convert.FromBase64String(SparkleSignature);
        // S + L verifies on the curve but is not canonical: RFC 8032 requires S < L.
        var l = BigInteger.Pow(2, 252) + BigInteger.Parse("27742317777372353535851937790883648493", System.Globalization.CultureInfo.InvariantCulture);
        var s = new BigInteger(sig.AsSpan(32), isUnsigned: true) + l;
        byte[] malleated = (byte[])sig.Clone();
        Assert.True(s.TryWriteBytes(malleated.AsSpan(32), out _, isUnsigned: true));
        Assert.False(Ed25519.Verify(key, SparkleMessage(), malleated));

        Assert.False(Ed25519.Verify(key.AsSpan(1), SparkleMessage(), sig));
        Assert.False(Ed25519.Verify(key, SparkleMessage(), sig.AsSpan(1)));
        byte[] notAPoint = Enumerable.Repeat((byte)0xff, 32).ToArray(); // y >= p
        Assert.False(Ed25519.Verify(notAPoint, SparkleMessage(), sig));
    }
}
