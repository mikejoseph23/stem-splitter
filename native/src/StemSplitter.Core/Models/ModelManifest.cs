using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Models;

/// <summary>One pinned input of a <see cref="ModelBuildSpec"/>.</summary>
/// <param name="Url">
/// <c>https://</c> or <c>file://</c> (plain <c>http://</c> only for a loopback address), or for a template or mapping
/// <c>bundle:&lt;relative path&gt;</c>, a file inside the app bundle's resources.
/// </param>
/// <param name="Sha256">64 lowercase hex characters. Mandatory.</param>
/// <param name="Size">Size in bytes; 0 means the manifest does not say (mandatory for the checkpoint).</param>
public sealed record ModelBuildInput(string Url, string Sha256, long Size)
{
    /// <summary>The scheme of a file inside the app bundle.</summary>
    public const string BundleScheme = "bundle:";

    /// <summary>True when the input is a file inside the app bundle.</summary>
    public bool IsBundled => Url.StartsWith(BundleScheme, StringComparison.Ordinal);

    /// <summary>For a bundled input, its path relative to the bundle's resources folder, with <c>/</c> separators.</summary>
    public string BundlePath => IsBundled ? Url[BundleScheme.Length..] : throw new InvalidOperationException($"{Url} is not a bundle: source.");
}

/// <summary>
/// How a directory model is built on the user's machine instead of downloaded ("option 3"): the publisher's checkpoint
/// is downloaded, a weightless template is filled from it by its mapping (<see cref="TemplateFiller"/>), and the result
/// must have the publisher-supplied tree hash.
/// </summary>
/// <param name="Checkpoint">The weights as their publisher ships them (Meta's URL, its SHA-256 and size). Never bundled.</param>
/// <param name="Template">The weightless template zip, normally <c>bundle:templates/&lt;name&gt;.zip</c>.</param>
/// <param name="Mapping">The template's weight mapping, normally <c>bundle:templates/&lt;name&gt;.mapping.json</c>.</param>
/// <param name="TreeSha256">The tree hash (<see cref="TreeHash"/>) the finished model must have.</param>
public sealed record ModelBuildSpec(ModelBuildInput Checkpoint, ModelBuildInput Template, ModelBuildInput Mapping, string TreeSha256)
{
    /// <summary>The checkpoint's file name: the last part of its URL (checked to be a plain file name by the parser).</summary>
    public string CheckpointFileName => FileNameOf(Checkpoint.Url);

    /// <summary>The last path segment of a URL, unescaped; empty when there is none.</summary>
    public static string FileNameOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? Uri.UnescapeDataString(uri.Segments.LastOrDefault() ?? "") : "";
}

/// <summary>One downloadable file of a model.</summary>
/// <param name="Name">File name inside the model's folder. Never a path.</param>
/// <param name="Url"><c>file://</c> or <c>https://</c> (plain <c>http://</c> only for a loopback address). Empty for a <paramref name="Build"/> entry.</param>
/// <param name="Sha256">64 lowercase hex characters. Mandatory. For a <paramref name="Build"/> entry, the finished model's tree hash.</param>
/// <param name="Size">Expected size in bytes; 0 means the manifest does not say (the hash is still checked).</param>
/// <param name="Unpack">
/// Null for a plain file. <c>"zip"</c> for a directory model (a Core ML <c>.mlpackage</c>): the file at the URL is a zip
/// archive whose <paramref name="Sha256"/> and <paramref name="Size"/> are the archive's, and <paramref name="Name"/> is
/// the name of the directory it unpacks to.
/// </param>
/// <param name="Build">
/// Set for a directory model built on the user's machine from a checkpoint and a template (manifest format 2). Such an
/// entry has no URL of its own; <paramref name="Name"/> is the finished directory's name.
/// </param>
public sealed record ModelFileEntry(string Name, string Url, string Sha256, long Size, string? Unpack = null, ModelBuildSpec? Build = null)
{
    /// <summary>The only archive format.</summary>
    public const string Zip = "zip";

    /// <summary>True when the entry ends up as a directory: an archive that unpacks to one, or a built model.</summary>
    public bool IsDirectory => Unpack is not null || Build is not null;

    /// <summary>True when the entry is built on this machine from a checkpoint and a template.</summary>
    public bool IsBuilt => Build is not null;

    /// <summary>Name of the file beside an unpacked directory that holds its tree hash.</summary>
    public string TreeHashFileName => Name + ".tree.sha256";

    /// <summary>A built model's entry: no URL of its own, the finished tree hash as its hash.</summary>
    public static ModelFileEntry Built(string name, ModelBuildSpec build) => new(name, "", build.TreeSha256, 0, null, build);
}

/// <summary>One model in the manifest.</summary>
/// <param name="Id">Model id such as <c>htdemucs</c>; the suffix of library track ids.</param>
/// <param name="Engine">The engine kind that loads it (<c>python</c>, or the route id the engine spike picked).</param>
/// <param name="Sources">Stem names in model order.</param>
/// <param name="SampleRate">44100.</param>
/// <param name="Channels">2.</param>
/// <param name="SegmentSamples">The model's window length, 343980 for Demucs.</param>
/// <param name="Files">The files to download; empty only for the <c>python</c> engine, which needs none.</param>
/// <param name="LicenseNote">Free text shown next to the model.</param>
/// <param name="MacOSMin">
/// Optional (M23): the oldest macOS this entry is for (<c>"macos_min"</c>). With <paramref name="MacOSBelow"/> it lets
/// one model id have an entry per macOS range, such as the Sonoma export for 14 and today's export for 15 and later; each
/// Mac sees (and downloads) only the entry for its own version.
/// </param>
/// <param name="MacOSBelow">Optional: the first macOS this entry is no longer for (<c>"macos_below"</c>), exclusive.</param>
/// <param name="OS">
/// Optional (W2, manifest format 3): the one system this entry is for (<c>"os"</c>: <c>"macos"</c>, <c>"windows"</c> or
/// <c>"linux"</c>), so one model id can have a Core ML entry for the Mac and an ONNX entry for Windows. Null: every
/// system, except that an entry with a macOS range is for macOS only.
/// </param>
public sealed record ModelEntry(
    string Id,
    string Engine,
    IReadOnlyList<string> Sources,
    int SampleRate,
    int Channels,
    int SegmentSamples,
    IReadOnlyList<ModelFileEntry> Files,
    string? LicenseNote,
    Version? MacOSMin = null,
    Version? MacOSBelow = null,
    PlatformKind? OS = null)
{
    /// <summary>True when the entry names a macOS range.</summary>
    public bool HasMacOSRange => MacOSMin is not null || MacOSBelow is not null;

    /// <summary>The systems the entry is for: its <see cref="OS"/>, else macOS when it has a range, else every one.</summary>
    public IReadOnlyList<PlatformKind> Platforms =>
        OS is { } os ? [os] : HasMacOSRange ? [PlatformKind.MacOS] : Enum.GetValues<PlatformKind>();

    /// <summary>Whether the entry is for <paramref name="platform"/> at all (its macOS range is checked by <see cref="IsFor"/>).</summary>
    public bool IsForPlatform(PlatformKind platform) => Platforms.Contains(platform);

    /// <summary>The <c>"os"</c> value of a system in the manifest.</summary>
    public static string OSName(PlatformKind platform) => platform switch
    {
        PlatformKind.MacOS => "macos",
        PlatformKind.Windows => "windows",
        _ => "linux",
    };

    /// <summary>A system from its <c>"os"</c> value; null when the value is not one.</summary>
    public static PlatformKind? ParseOS(string? value) => value switch
    {
        "macos" => PlatformKind.MacOS,
        "windows" => PlatformKind.Windows,
        "linux" => PlatformKind.Linux,
        _ => null,
    };

    /// <summary>Whether the entry is for this macOS version; an entry without a range is for every system.</summary>
    public bool IsFor(Version macOS) =>
        (MacOSMin is null || Compare(macOS, MacOSMin) >= 0) && (MacOSBelow is null || Compare(macOS, MacOSBelow) < 0);

    /// <summary>True when the two entries' macOS ranges share a version (an entry without a range covers them all).</summary>
    public bool OverlapsMacOS(ModelEntry other)
    {
        // [a, b) and [c, d) overlap when a < d and c < b, with a missing bound open-ended.
        bool startsBeforeOtherEnds = MacOSMin is null || other.MacOSBelow is null || Compare(MacOSMin, other.MacOSBelow) < 0;
        bool otherStartsBeforeThisEnds = other.MacOSMin is null || MacOSBelow is null || Compare(other.MacOSMin, MacOSBelow) < 0;
        return startsBeforeOtherEnds && otherStartsBeforeThisEnds;
    }

    /// <summary>"macOS 14.0 to before 15.0", for messages.</summary>
    public string MacOSRangeText => (MacOSMin, MacOSBelow) switch
    {
        (null, null) => "every macOS",
        ({ } min, null) => $"macOS {min} and later",
        (null, { } below) => $"macOS before {below}",
        ({ } min, { } below) => $"macOS {min} up to {below}",
    };

    /// <summary>Compares major, minor and build, treating a missing part as 0 (so 15 equals 15.0.0).</summary>
    private static int Compare(Version a, Version b)
    {
        int c = a.Major.CompareTo(b.Major);
        if (c == 0) c = Math.Max(0, a.Minor).CompareTo(Math.Max(0, b.Minor));
        if (c == 0) c = Math.Max(0, a.Build).CompareTo(Math.Max(0, b.Build));
        return c;
    }
}

/// <summary>The model manifest: <c>&lt;data&gt;/models/manifest.json</c>, or an https URL.</summary>
/// <param name="Format">1, 2 when a file entry carries <c>build</c>, 3 when an entry names its <c>os</c>.</param>
/// <param name="Models">Every model the manifest offers.</param>
public sealed record ModelManifest(int Format, IReadOnlyList<ModelEntry> Models)
{
    /// <summary>The newest format this build reads. Format 2 added the <c>build</c> file entry, format 3 an entry's <c>os</c>.</summary>
    public const int CurrentFormat = 3;

    /// <summary>The first format that may hold a <c>build</c> file entry.</summary>
    public const int BuildFormat = 2;

    /// <summary>The first format whose entries may name their system (<c>"os"</c>).</summary>
    public const int PlatformFormat = 3;

    /// <summary>The engine kind that runs from the user's Python install and needs no downloaded files.</summary>
    public const string PythonEngine = "python";

    /// <summary>Finds a model by id (ordinal, case-sensitive: ids are file names and track-id suffixes).</summary>
    public ModelEntry? Find(string id) => Models.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.Ordinal));

    /// <summary>
    /// The manifest as one system sees it: one entry per id. On macOS with a known version an id's entry is the one for
    /// macOS whose range holds that version, and an id with none that does is left out. Elsewhere an entry for that
    /// system wins (one without a macOS range first), else the id's first entry, so the engine can still explain why
    /// it cannot run.
    /// </summary>
    /// <param name="platform">The system the store runs on.</param>
    /// <param name="macOS">The macOS version, on macOS.</param>
    public ModelManifest ForSystem(PlatformKind platform, Version? macOS)
    {
        var chosen = new List<ModelEntry>();
        foreach (var group in Models.GroupBy(m => m.Id, StringComparer.Ordinal))
        {
            var mine = group.Where(m => m.IsForPlatform(platform)).ToList();
            ModelEntry? pick = platform == PlatformKind.MacOS && macOS is not null
                ? mine.FirstOrDefault(m => m.IsFor(macOS))
                : mine.FirstOrDefault(m => !m.HasMacOSRange) ?? mine.FirstOrDefault() ?? group.First();
            if (pick is not null) chosen.Add(pick);
        }
        return chosen.Count == Models.Count ? this : this with { Models = chosen };
    }
}
