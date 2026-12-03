using StemSplitter.Core.Platform;
using StemSplitter.Core.Updates;
using StemSplitter.Core.Localization;

namespace StemSplitter.Platform.Linux.Updates;

/// <summary>
/// The Linux AppImage's signature check (L2): the feed's <c>edSignature</c> must be a valid Ed25519 signature of the
/// downloaded AppImage's bytes under the public key the running build pins (<see cref="UpdateChannel.Publisher"/>, base64,
/// written into <c>update.json</c> by <c>native/build/linux/build-appimage.sh</c>). The signature is made exactly as
/// Sparkle's <c>sign_update</c> signs a Mac DMG, with the same <c>stem-splitter</c> key, so one key in the owner's
/// keychain signs every platform's update and no new long-lived key exists.
/// </summary>
/// <remarks>
/// The feed's SHA-256 (checked first, by <see cref="FeedUpdates"/>) proves the file is the one the feed named; this
/// proves the key's holder published it, so a changed feed on the download host cannot ship code. Managed code only
/// (<see cref="Ed25519"/>), so it works the same on every OS and is tested in the fast lane on the Mac.
/// </remarks>
public sealed class Ed25519Trust : IInstallerTrust
{
    /// <summary>The sentence for a feed entry with no signature.</summary>
    public static string NoSignatureReason => CoreText.Get("Updates.NoSignature");

    /// <summary>The sentence for a signature that does not verify.</summary>
    public static string BadSignatureReason => CoreText.Get("Updates.BadSignature");

    /// <inheritdoc />
    public Capability Availability => Capability.Yes;

    /// <summary>Without the feed's entry there is no signature to check: the download is refused.</summary>
    public string? Check(string installerPath, string publisher) => NoSignatureReason;

    /// <inheritdoc />
    public string? Check(string installerPath, string publisher, UpdateFeedItem release)
    {
        if (!TryDecode(publisher, Ed25519.PublicKeySize, out byte[] key))
            return CoreText.Get("Updates.BadKey");
        if (release.Signature is null) return NoSignatureReason;
        if (!TryDecode(release.Signature, Ed25519.SignatureSize, out byte[] signature))
            return CoreText.Get("Updates.SignatureFormat");
        try
        {
            using var file = new FileStream(installerPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            return Ed25519.Verify(key, file, signature) ? null : BadSignatureReason;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return CoreText.Format("Updates.SignatureUnreadable", ex.Message);
        }
    }

    private static bool TryDecode(string text, int length, out byte[] bytes)
    {
        bytes = [];
        try { bytes = Convert.FromBase64String(text.Trim()); }
        catch (FormatException) { return false; }
        return bytes.Length == length;
    }
}
