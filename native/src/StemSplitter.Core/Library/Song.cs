using System.Text.Json.Nodes;

namespace StemSplitter.Core.Library;

/// <summary>Where a song stands: the table in "Reading a song", <c>docs/library-format.md</c>.</summary>
public enum SongState
{
    /// <summary>Deleted, or not in the library at all.</summary>
    Gone,

    /// <summary>Every chunk is ready.</summary>
    Split,

    /// <summary>Some process holds a live <c>writer.lock</c>. The number of chunks may not be known yet.</summary>
    Splitting,

    /// <summary>Split part of the way (or prepared and no chunk ready), and nobody is at it.</summary>
    PartlySplit,

    /// <summary>In the library, not split.</summary>
    Added,

    /// <summary>Nothing readable. Not shown, never removed automatically.</summary>
    Damaged,
}

/// <summary>A recording a person put beside the split parts.</summary>
/// <param name="Id">12 hex characters; its files are <c>parts/&lt;id&gt;.wav</c> and <c>.json</c>.</param>
/// <param name="Name">Name to show.</param>
/// <param name="Start">Song position of its first sample.</param>
/// <param name="Frames">Samples per channel, from the WAV file.</param>
/// <param name="Created">Unix seconds.</param>
public sealed record SongPart(string Id, string Name, long Start, long Frames, double Created);

/// <summary>One part's level in a saved version.</summary>
public sealed record MixLevel(double GainDb, bool Muted)
{
    /// <summary>The factor its samples are multiplied by, in double precision.</summary>
    public double Gain => Muted || GainDb <= PartMixer.SilenceDb ? 0 : Math.Pow(10, Math.Min(GainDb, PartMixer.MaxDb) / 20);
}

/// <summary>A saved version: levels by <c>stem:&lt;name&gt;</c> or <c>part:&lt;id&gt;</c>. A part it does not name plays at 0 dB.</summary>
public sealed record SongMix(string Id, string Name, double Created, IReadOnlyDictionary<string, MixLevel> Levels);

/// <summary>Everything a reader finds in a song's folder.</summary>
/// <param name="Id">The song id.</param>
/// <param name="State">Where it stands.</param>
/// <param name="Title">Title to show.</param>
/// <param name="Artist">Artist, shown separately, or null.</param>
/// <param name="SourceName">What the original was called on the person's disk, or null.</param>
/// <param name="AddedBy">Which app added it, for information, or null.</param>
/// <param name="Created">Unix seconds; 0 when unknown.</param>
/// <param name="Kept">Never cleaned up to save space.</param>
/// <param name="SourceFile">File name of the original in the folder, or null when there is none.</param>
/// <param name="CanSplit">It has an original and a chunk still to do, and this version may change it.</param>
/// <param name="LengthSamples">Song length, or null when the original must be decoded to know.</param>
/// <param name="Decoder">The word in the <c>decoder</c> file; <c>ffmpeg</c> without one.</param>
/// <param name="Split">The split, or null when there is no usable <c>meta.json</c>.</param>
/// <param name="Parts">Usable added parts, in list and mixing order.</param>
/// <param name="IgnoredParts">Ids of part descriptions that were passed over.</param>
/// <param name="Mixes">Saved versions, in list order.</param>
/// <param name="IgnoredMixes">Ids of saved versions that were passed over.</param>
public sealed record Song(
    string Id, SongState State, string Title, string? Artist, string? SourceName, string? AddedBy, double Created, bool Kept,
    string? SourceFile, bool CanSplit, long? LengthSamples, string Decoder, TrackInfo? Split,
    IReadOnlyList<SongPart> Parts, IReadOnlyList<string> IgnoredParts,
    IReadOnlyList<SongMix> Mixes, IReadOnlyList<string> IgnoredMixes)
{
    /// <summary><c>Artist - Title</c>, or the title alone: the one line Stem Splitter shows.</summary>
    public required string Label { get; init; }
}

/// <summary>What <see cref="StemLibrary.AddSong"/> needs.</summary>
/// <param name="Id">The id: <see cref="StemLibrary.TrackIdForFile"/> or <see cref="StemLibrary.NewCaptureTrackId"/>.</param>
/// <param name="SourcePath">The person's file; copied, never changed.</param>
/// <param name="Title">Title to show; not empty.</param>
/// <param name="Artist">Artist, if known.</param>
/// <param name="SourceName">The file's name on the person's disk; <paramref name="SourcePath"/>'s when null.</param>
/// <param name="Keep">True to keep it out of the clean-up.</param>
public sealed record NewSong(string Id, string SourcePath, string Title, string? Artist = null, string? SourceName = null, bool Keep = false);

/// <summary>Reads a song's folder by the rules of <c>docs/library-format.md</c>. Never writes.</summary>
internal static class SongReader
{
    /// <summary>
    /// One line with artist and title. The artist is only added to a title from <c>song.json</c>: the one in
    /// <c>meta.json</c> often has it already.
    /// </summary>
    public static string LabelOf(string id, JsonObject? song, TrackMeta? meta) =>
        JsonFile.Text(song?["title"]) is { } title && JsonFile.Text(song?["artist"]) is { } artist ? $"{artist} - {title}" : TitleOf(id, song, meta);

    /// <summary>The first line of the state table that fits.</summary>
    public static SongState StateOf(string folder, TrackMeta? meta, bool lockIsLive, bool hasSongJson)
    {
        if (!Directory.Exists(folder) || File.Exists(Path.Combine(folder, LibraryFormat.DeletedFile))) return SongState.Gone;
        if (meta is { IsComplete: true }) return SongState.Split;
        if (lockIsLive) return SongState.Splitting;
        if (meta is not null) return SongState.PartlySplit;
        return hasSongJson ? SongState.Added : SongState.Damaged;
    }

    /// <summary>File name of the original, or null.</summary>
    public static string? FindOriginal(string folder, JsonObject? song, TrackMeta? meta)
    {
        if (JsonFile.Text(song?["source"]) is { } named && IsSourceName(named) && File.Exists(Path.Combine(folder, named))) return named;
        if (meta is null) return null;
        string byExtension = "source" + meta.SourceExt;
        return byExtension.IndexOfAny(['/', '\\']) < 0 && File.Exists(Path.Combine(folder, byExtension)) ? byExtension : null;
    }

    /// <summary>True for <c>source.</c> followed by letters and digits only.</summary>
    public static bool IsSourceName(string name) =>
        name.StartsWith("source.", StringComparison.Ordinal) && name.Length > 7 && name.AsSpan(7).IndexOfAnyExcept(Alphanumeric) < 0;

    /// <summary>Where a file name's extension begins (at its dot), or its length when it has none. A dot at the very start or end begins none.</summary>
    private static int ExtensionAt(string name) => name.LastIndexOf('.') is var dot && dot > 0 && dot < name.Length - 1 ? dot : name.Length;

    /// <summary>What an original called <paramref name="name"/> is called in the song's folder: <c>source.bin</c> when its extension is missing or has other characters than letters and digits.</summary>
    public static string SourceNameFor(string name)
    {
        string stored = "source" + name[ExtensionAt(name)..];
        return IsSourceName(stored) ? stored.ToLowerInvariant() : "source.bin";
    }

    private static readonly System.Buffers.SearchValues<char> Alphanumeric =
        System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789");

    public static string TitleOf(string id, JsonObject? song, TrackMeta? meta)
    {
        if (JsonFile.Text(song?["title"]) is { } title) return title;
        if (meta is { Title.Length: > 0 }) return meta.Title;
        if (JsonFile.Text(song?["source_name"]) is { } name) return name[..ExtensionAt(name)];
        return id;
    }

    public static bool IsKept(string folder, TrackMeta? meta) =>
        File.Exists(Path.Combine(folder, LibraryFormat.KeepFile)) || meta is { Pinned: true };

    /// <summary>The <c>format</c> of whatever <c>meta.json</c> says, usable or not; 1 when there is nothing to read.</summary>
    public static long MetaFormat(string folder) =>
        JsonFile.Read(Path.Combine(folder, LibraryFormat.MetaFile), out var raw) == JsonRead.Ok ? JsonFile.Whole(raw!["format"]) ?? 1 : 1;

    /// <summary>True when <c>meta.json</c> describes this folder and <c>stems.i16</c> is all there.</summary>
    public static bool HasUsableMeta(string folder)
    {
        try
        {
            var stems = new FileInfo(Path.Combine(folder, LibraryFormat.StemsFile));
            return stems.Exists && TrackMeta.Parse(LibraryIo.ReadAllBytes(Path.Combine(folder, LibraryFormat.MetaFile)), Path.GetFileName(folder)) is { } meta
                && stems.Length >= meta.StemsBytes;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The word in the <c>decoder</c> file, lower case; <c>ffmpeg</c> when there is no file.</summary>
    public static string DecoderWord(string folder)
    {
        string path = Path.Combine(folder, LibraryFormat.DecoderFile);
        byte[] bytes = [];
        try { LibraryIo.Retry(() => bytes = LibraryIo.ReadAllBytes(path)); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return "ffmpeg"; }
        return System.Text.Encoding.UTF8.GetString(bytes).Trim().ToLowerInvariant();
    }

    public static Song Read(string folder, string id, TrackMeta? meta, bool lockIsLive)
    {
        JsonFile.Read(Path.Combine(folder, LibraryFormat.SongFile), out var song);
        var state = StateOf(folder, meta, lockIsLive, song is not null);
        string? source = FindOriginal(folder, song, meta);
        var (parts, ignoredParts) = Items(Path.Combine(folder, LibraryFormat.PartsFolder), ReadPart);
        var (mixes, ignoredMixes) = Items(Path.Combine(folder, LibraryFormat.MixesFolder), ReadMix);

        long? length = null;
        if (meta is not null || source is null)
            length = parts.Select(p => p.Start + p.Frames).Append(meta?.NumSamples ?? 0).Max();
        bool canSplit = source is not null && state is not (SongState.Split or SongState.Gone) && !id.EndsWith("-none", StringComparison.Ordinal)
            && (meta?.Format ?? MetaFormat(folder)) <= LibraryFormat.FormatVersion;

        return new Song(
            id, state, TitleOf(id, song, meta), JsonFile.Text(song?["artist"]), JsonFile.Text(song?["source_name"]), JsonFile.Text(song?["added_by"]),
            JsonFile.Number(song?["created"]) ?? meta?.Created ?? 0, IsKept(folder, meta), source, canSplit, length, DecoderWord(folder),
            meta?.ToInfo(LabelOf(id, song, meta)), parts, ignoredParts, mixes, ignoredMixes)
        { Label = LabelOf(id, song, meta) };
    }

    private static (IReadOnlyList<T> Good, IReadOnlyList<string> Ignored) Items<T>(string folder, Func<string, string, string, double, JsonObject, T?> read) where T : class
    {
        var good = new List<(double Created, string Id, T Item)>();
        var ignored = new List<string>();
        IEnumerable<string> files;
        try { files = Directory.GetFiles(folder, "*.json"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { files = []; }
        foreach (string path in files)
        {
            string id = Path.GetFileNameWithoutExtension(path);
            if (!SongIds.IsItem(id)) continue;
            T? item = null;
            double created = 0;
            if (JsonFile.Read(path, out var json) == JsonRead.Ok && JsonFile.Text(json!["id"]) == id)
            {
                created = JsonFile.Number(json["created"]) ?? 0;
                item = read(path, id, JsonFile.Text(json["name"]) ?? id, created, json);
            }
            if (item is null) ignored.Add(id);
            else good.Add((created, id, item));
        }
        ignored.Sort(StringComparer.Ordinal);
        return (good.OrderBy(g => g.Created).ThenBy(g => g.Id, StringComparer.Ordinal).Select(g => g.Item).ToList(), ignored);
    }

    private static SongPart? ReadPart(string path, string id, string name, double created, JsonObject json)
    {
        if (JsonFile.Whole(json["start"]) is not { } start || start < 0) return null;
        return PartWav.Find(Path.ChangeExtension(path, ".wav")) is { } audio ? new SongPart(id, name, start, audio.Frames, created) : null;
    }

    private static SongMix ReadMix(string path, string id, string name, double created, JsonObject json)
    {
        var levels = new Dictionary<string, MixLevel>(StringComparer.Ordinal);
        if (json["levels"] is JsonObject entries)
            foreach (var (key, value) in entries)
                levels[key] = value is JsonObject level ? new MixLevel(JsonFile.Number(level["gain_db"]) ?? 0, JsonFile.IsTrue(level["muted"])) : new MixLevel(0, false);
        return new SongMix(id, name, created, levels);
    }
}
