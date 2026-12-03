using System.Globalization;
using System.Text.Json;

namespace StemSplitter.Core.Updates;

/// <summary>A feed or channel file that cannot be used, with the reason in one sentence.</summary>
public sealed class UpdateFeedException(string message) : Exception(message);

/// <summary>
/// Where this build looks for updates and what it is: <c>update.json</c> beside the program, written by the Windows
/// release build (<c>native/build/windows/build-msi.sh</c>) and the Linux one (<c>native/build/linux/build-appimage.sh</c>), the counterpart of <c>SUFeedURL</c> and
/// <c>CFBundleVersion</c> in a Mac bundle's Info.plist. A dev build has no such file and so no feed.
/// </summary>
/// <param name="Feed">The <c>latest-&lt;rid&gt;.json</c> feed: https, or http to a loopback address for tests.</param>
/// <param name="Version">This build's version as users see it, such as <c>1.1.0</c>.</param>
/// <param name="Build">This build's number, which every newer release raises (<c>StemBuildNumber</c>).</param>
/// <param name="Publisher">
/// What the installer's signature must prove, as the platform's <see cref="IInstallerTrust"/> reads it, or null when
/// <paramref name="RequireSignature"/> is false. Windows: the name the MSI's Authenticode certificate carries (its
/// subject's common name). Linux: the base64 Ed25519 public key the feed's <c>edSignature</c> for the AppImage must
/// verify under (the Sparkle key in <c>native/build/sparkle-public-ed-key.txt</c>).
/// </param>
/// <param name="RequireSignature">
/// True for every build that can be shipped. False only in a NOT-SHIPPABLE test build, which then accepts an unsigned
/// installer (the SHA-256 from the feed is still checked).
/// </param>
public sealed record UpdateChannel(Uri Feed, string Version, long Build, string? Publisher, bool RequireSignature)
{
    /// <summary>The file's name beside the program.</summary>
    public const string FileName = "update.json";

    /// <summary>The channel of the program in <paramref name="programFolder"/>, or null when it has no <see cref="FileName"/> (a dev build).</summary>
    /// <exception cref="UpdateFeedException">The file is there but unusable.</exception>
    public static UpdateChannel? FromProgramFolder(string programFolder)
    {
        string path = Path.Combine(programFolder, FileName);
        if (!File.Exists(path)) return null;
        try
        {
            return Parse(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateFeedException($"This build's update settings ({FileName}) could not be read: {ex.Message}");
        }
    }

    /// <summary>Reads <c>{"format":1,"feed":…,"version":…,"build":…,"publisher":…,"requireSignature":…}</c>.</summary>
    /// <exception cref="UpdateFeedException">A field is missing or wrong.</exception>
    public static UpdateChannel Parse(string json)
    {
        using var doc = UpdateJson.Open(json, "This build's update settings");
        var root = doc.RootElement;
        UpdateJson.RequireFormat(root, "This build's update settings");
        var feed = UpdateJson.Url(root, "feed", "This build's update feed");
        string version = UpdateJson.Text(root, "version");
        long build = UpdateJson.Positive(root, "build");
        bool requireSignature = !root.TryGetProperty("requireSignature", out var rs) || rs.ValueKind != JsonValueKind.False;
        string? publisher = root.TryGetProperty("publisher", out var p) && p.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.GetString())
            ? p.GetString()!.Trim()
            : null;
        if (requireSignature && publisher is null)
            throw new UpdateFeedException("This build's update settings require a signed installer but name no publisher.");
        return new UpdateChannel(feed, version, build, publisher, requireSignature);
    }
}

/// <summary>
/// The newest release in a <c>latest-&lt;rid&gt;.json</c> feed (<c>deploy/latest-win-x64.template.json</c> shows one).
/// The installer is offered only when <see cref="Build"/> is higher than the running build's.
/// </summary>
/// <param name="Version">The version users see.</param>
/// <param name="Build">The build number compared with the running build's.</param>
/// <param name="Url">The installer: https, or http to a loopback address for tests. Versioned, never reused.</param>
/// <param name="Sha256">The installer's SHA-256, lowercase hex.</param>
/// <param name="Size">The installer's size in bytes.</param>
/// <param name="Notes">The release notes page, or null.</param>
/// <param name="MinimumOsVersion">The lowest OS version the release runs on (Windows: <c>10.0.19041</c>), or null.</param>
public sealed record UpdateFeedItem(string Version, long Build, Uri Url, string Sha256, long Size, Uri? Notes, Version? MinimumOsVersion)
{
    /// <summary>
    /// The installer's detached signature from the feed's optional <c>edSignature</c> field (base64), or null. The Linux
    /// feed carries an Ed25519 signature over the AppImage's bytes, made exactly as Sparkle's <c>sign_update</c> signs a
    /// DMG; the Windows feed has none (the MSI carries its Authenticode signature inside).
    /// </summary>
    public string? Signature { get; init; }

    /// <summary>Reads <c>{"format":1,"version":…,"build":…,"url":…,"sha256":…,"size":…,"notes":…,"minimumOsVersion":…,"edSignature":…}</c>.</summary>
    /// <exception cref="UpdateFeedException">A field is missing or wrong.</exception>
    public static UpdateFeedItem Parse(string json)
    {
        using var doc = UpdateJson.Open(json, "The update feed");
        var root = doc.RootElement;
        UpdateJson.RequireFormat(root, "The update feed");
        string version = UpdateJson.Text(root, "version");
        long build = UpdateJson.Positive(root, "build");
        var url = UpdateJson.Url(root, "url", "The update's download");
        string sha = UpdateJson.Text(root, "sha256").ToLowerInvariant();
        if (sha.Length != 64 || !sha.All(Uri.IsHexDigit))
            throw new UpdateFeedException("The update feed's sha256 is not 64 hexadecimal digits.");
        long size = UpdateJson.Positive(root, "size");
        Uri? notes = root.TryGetProperty("notes", out var n) && n.ValueKind == JsonValueKind.String
            && Uri.TryCreate(n.GetString(), UriKind.Absolute, out var notesUri) ? notesUri : null;
        Version? minimum = null;
        if (root.TryGetProperty("minimumOsVersion", out var m) && m.ValueKind == JsonValueKind.String)
        {
            if (!System.Version.TryParse(m.GetString(), out minimum))
                throw new UpdateFeedException($"The update feed's minimumOsVersion \"{m.GetString()}\" is not a version.");
        }
        string? signature = root.TryGetProperty("edSignature", out var e) && e.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(e.GetString()) ? e.GetString()!.Trim() : null;
        return new UpdateFeedItem(version, build, url, sha, size, notes, minimum) { Signature = signature };
    }

    /// <summary>An https URL, or http to this computer (test feeds).</summary>
    public static bool IsAllowedUrl(Uri uri) =>
        uri.IsAbsoluteUri && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));
}

/// <summary>The small JSON readers both files share.</summary>
internal static class UpdateJson
{
    public static JsonDocument Open(string json, string what)
    {
        try
        {
            var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                doc.Dispose();
                throw new UpdateFeedException($"{what} is not a JSON object.");
            }
            return doc;
        }
        catch (JsonException ex)
        {
            throw new UpdateFeedException($"{what} is not valid JSON ({ex.Message}).");
        }
    }

    public static void RequireFormat(JsonElement root, string what)
    {
        if (!root.TryGetProperty("format", out var f) || f.ValueKind != JsonValueKind.Number || !f.TryGetInt32(out int format))
            throw new UpdateFeedException($"{what} has no format number.");
        if (format != 1)
            throw new UpdateFeedException($"{what} has format {format}, which this version does not read; download the newest version by hand.");
    }

    public static string Text(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(v.GetString()))
            throw new UpdateFeedException($"The \"{name}\" field is missing.");
        return v.GetString()!.Trim();
    }

    public static long Positive(JsonElement root, string name)
    {
        long value;
        if (!root.TryGetProperty(name, out var v)) throw new UpdateFeedException($"The \"{name}\" field is missing.");
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out value) && value > 0) return value;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0) return value;
        throw new UpdateFeedException($"The \"{name}\" field is not a whole number above zero.");
    }

    public static Uri Url(JsonElement root, string name, string what)
    {
        string text = Text(root, name);
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) throw new UpdateFeedException($"{what} ({text}) is not a URL.");
        if (!UpdateFeedItem.IsAllowedUrl(uri)) throw new UpdateFeedException($"{what} ({text}) is not https.");
        return uri;
    }
}
