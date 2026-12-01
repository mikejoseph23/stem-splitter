namespace StemSplitter.Core.Models;

/// <summary>One downloadable file of a model.</summary>
/// <param name="Name">File name inside the model's folder. Never a path.</param>
/// <param name="Url"><c>file://</c> or <c>https://</c> (plain <c>http://</c> only for a loopback address).</param>
/// <param name="Sha256">64 lowercase hex characters. Mandatory.</param>
/// <param name="Size">Expected size in bytes; 0 means the manifest does not say (the hash is still checked).</param>
/// <param name="Unpack">
/// Null for a plain file. <c>"zip"</c> for a directory model (a Core ML <c>.mlpackage</c>): the file at the URL is a zip
/// archive whose <paramref name="Sha256"/> and <paramref name="Size"/> are the archive's, and <paramref name="Name"/> is
/// the name of the directory it unpacks to.
/// </param>
public sealed record ModelFileEntry(string Name, string Url, string Sha256, long Size, string? Unpack = null)
{
    /// <summary>The only archive format.</summary>
    public const string Zip = "zip";

    /// <summary>True when the entry is an archive that unpacks to a directory.</summary>
    public bool IsDirectory => Unpack is not null;

    /// <summary>Name of the file beside an unpacked directory that holds its tree hash.</summary>
    public string TreeHashFileName => Name + ".tree.sha256";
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
public sealed record ModelEntry(
    string Id,
    string Engine,
    IReadOnlyList<string> Sources,
    int SampleRate,
    int Channels,
    int SegmentSamples,
    IReadOnlyList<ModelFileEntry> Files,
    string? LicenseNote);

/// <summary>The model manifest: <c>&lt;data&gt;/models/manifest.json</c>, or an https URL.</summary>
/// <param name="Format">1.</param>
/// <param name="Models">Every model the manifest offers.</param>
public sealed record ModelManifest(int Format, IReadOnlyList<ModelEntry> Models)
{
    /// <summary>The newest format this build reads.</summary>
    public const int CurrentFormat = 1;

    /// <summary>The engine kind that runs from the user's Python install and needs no downloaded files.</summary>
    public const string PythonEngine = "python";

    /// <summary>Finds a model by id (ordinal, case-sensitive: ids are file names and track-id suffixes).</summary>
    public ModelEntry? Find(string id) => Models.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.Ordinal));
}
