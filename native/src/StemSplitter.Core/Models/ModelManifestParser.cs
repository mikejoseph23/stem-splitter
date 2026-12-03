using System.Text.Json;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Models;

/// <summary>The manifest is not valid. The message is one sentence naming the model, the file and the rule.</summary>
public sealed class ModelManifestException : Exception
{
    /// <summary>Builds the exception with a readable message.</summary>
    public ModelManifestException(string message) : base(message) { }

    /// <summary>Builds the exception with a readable message and the cause.</summary>
    public ModelManifestException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// Reads and writes the model manifest (see "Model Manifest" in the native plan's Contracts). Every rule is checked
/// here, before the store fetches a single byte: a file entry without a 64 character SHA-256, a name that is a path
/// or contains <c>..</c>, a URL that is not <c>file</c> or <c>https</c>, and so on.
/// </summary>
public static class ModelManifestParser
{
    private const string ReservedId = "manifest.json";

    /// <summary>Parses and validates a manifest. Throws <see cref="ModelManifestException"/>.</summary>
    public static ModelManifest Parse(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException ex) { throw new ModelManifestException($"The model manifest is not valid JSON: {ex.Message}", ex); }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new ModelManifestException("The model manifest must be a JSON object.");

            int format = RequiredInt(root, "format", "the manifest");
            if (format < 1) throw new ModelManifestException($"The model manifest has format {format}; the first format is 1.");
            if (format > ModelManifest.CurrentFormat)
                throw new ModelManifestException($"The model manifest uses format {format}, which is newer than this app reads ({ModelManifest.CurrentFormat}). Update the app.");

            if (!root.TryGetProperty("models", out var modelsEl) || modelsEl.ValueKind != JsonValueKind.Array)
                throw new ModelManifestException("The model manifest has no \"models\" list.");

            var models = new List<ModelEntry>();
            int position = 0;
            foreach (var m in modelsEl.EnumerateArray())
            {
                position++;
                var entry = ParseModel(m, position);
                if (format < ModelManifest.BuildFormat && entry.Files.FirstOrDefault(f => f.IsBuilt) is { } built)
                    throw new ModelManifestException($"The file \"{built.Name}\" of model \"{entry.Id}\" has a \"build\" entry, which needs manifest format {ModelManifest.BuildFormat}.");
                if (format < ModelManifest.PlatformFormat && entry.OS is not null)
                    throw new ModelManifestException($"The model \"{entry.Id}\" names its \"os\", which needs manifest format {ModelManifest.PlatformFormat}.");
                // One entry per id and system, or one per macOS range: a second entry for an id is for other systems
                // (its own "os"), or has a macOS range of its own that shares no version with the first.
                foreach (var other in models.Where(o => string.Equals(o.Id, entry.Id, StringComparison.Ordinal)))
                {
                    var shared = entry.Platforms.Intersect(other.Platforms).ToList();
                    if (shared.Count == 0) continue;
                    if (shared is [PlatformKind.MacOS] && entry.HasMacOSRange && other.HasMacOSRange)
                    {
                        if (entry.OverlapsMacOS(other))
                            throw new ModelManifestException($"The model id \"{entry.Id}\" has two entries for the same macOS ({entry.MacOSRangeText} and {other.MacOSRangeText}).");
                        continue;
                    }
                    if (entry.OS is null && other.OS is null)
                        throw new ModelManifestException($"The model id \"{entry.Id}\" appears twice in the manifest; a second entry needs \"macos_min\" or \"macos_below\" on both, or an \"os\" of its own.");
                    throw new ModelManifestException($"The model id \"{entry.Id}\" has two entries for {ModelEntry.OSName(shared[0])}; give each entry an \"os\" of its own.");
                }
                models.Add(entry);
            }
            return new ModelManifest(format, models);
        }
    }

    /// <summary>Parses a manifest, returning false and a readable error instead of throwing.</summary>
    public static bool TryParse(string json, out ModelManifest? manifest, out string? error)
    {
        try { manifest = Parse(json); error = null; return true; }
        catch (ModelManifestException ex) { manifest = null; error = ex.Message; return false; }
    }

    /// <summary>Writes a manifest in the contract's layout (snake_case keys, indented).</summary>
    public static string ToJson(ModelManifest manifest)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteNumber("format", manifest.Format);
            w.WriteStartArray("models");
            foreach (var m in manifest.Models)
            {
                w.WriteStartObject();
                w.WriteString("id", m.Id);
                w.WriteString("engine", m.Engine);
                w.WriteStartArray("sources");
                foreach (var s in m.Sources) w.WriteStringValue(s);
                w.WriteEndArray();
                w.WriteNumber("samplerate", m.SampleRate);
                w.WriteNumber("channels", m.Channels);
                w.WriteNumber("segment_samples", m.SegmentSamples);
                w.WriteStartArray("files");
                foreach (var f in m.Files)
                {
                    w.WriteStartObject();
                    w.WriteString("name", f.Name);
                    if (f.Build is { } b)
                    {
                        w.WriteStartObject("build");
                        WriteInput(w, "checkpoint", b.Checkpoint);
                        WriteInput(w, "template", b.Template);
                        WriteInput(w, "mapping", b.Mapping);
                        w.WriteString("tree_sha256", b.TreeSha256);
                        w.WriteEndObject();
                        w.WriteEndObject();
                        continue;
                    }
                    w.WriteString("url", f.Url);
                    w.WriteString("sha256", f.Sha256);
                    w.WriteNumber("size", f.Size);
                    if (f.Unpack is not null) w.WriteString("unpack", f.Unpack);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                if (m.LicenseNote is not null) w.WriteString("license_note", m.LicenseNote);
                if (m.MacOSMin is not null) w.WriteString("macos_min", m.MacOSMin.ToString());
                if (m.MacOSBelow is not null) w.WriteString("macos_below", m.MacOSBelow.ToString());
                if (m.OS is { } os) w.WriteString("os", ModelEntry.OSName(os));
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    private static void WriteInput(Utf8JsonWriter w, string key, ModelBuildInput input)
    {
        w.WriteStartObject(key);
        w.WriteString("url", input.Url);
        w.WriteString("sha256", input.Sha256);
        if (input.Size > 0) w.WriteNumber("size", input.Size);
        w.WriteEndObject();
    }

    /// <summary>True when <paramref name="sha"/> is exactly 64 hex characters.</summary>
    public static bool IsSha256(string? sha) => sha is { Length: 64 } && sha.All(Uri.IsHexDigit);

    /// <summary>
    /// True when <paramref name="name"/> is a plain file name: no separator of either kind, no <c>..</c>, no drive
    /// colon, no control characters, and not a name the store uses for its own temp files.
    /// </summary>
    public static bool IsSafeFileName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name == name.Trim()
        && name != "." && !name.Contains("..", StringComparison.Ordinal)
        && name.IndexOfAny(new[] { '/', '\\', ':' }) < 0
        && !name.Any(char.IsControl)
        && !name.EndsWith(ModelStore.PartialSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when <paramref name="id"/> is usable as a folder name and a track-id suffix.</summary>
    public static bool IsSafeModelId(string? id) =>
        !string.IsNullOrEmpty(id)
        && IsSafeFileName(id)
        && !id.StartsWith('.')
        && !string.Equals(id, ReservedId, StringComparison.OrdinalIgnoreCase)
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    private static ModelEntry ParseModel(JsonElement m, int position)
    {
        if (m.ValueKind != JsonValueKind.Object) throw new ModelManifestException($"Model number {position} in the manifest is not an object.");

        string id = RequiredString(m, "id", $"model number {position}");
        if (!IsSafeModelId(id))
            throw new ModelManifestException($"The model id \"{id}\" is not allowed: use letters, digits, dots, dashes and underscores only.");
        string where = $"model \"{id}\"";

        string engine = RequiredString(m, "engine", where);
        var sources = new List<string>();
        if (!m.TryGetProperty("sources", out var srcEl) || srcEl.ValueKind != JsonValueKind.Array || srcEl.GetArrayLength() == 0)
            throw new ModelManifestException($"The {where} has no \"sources\" list.");
        foreach (var s in srcEl.EnumerateArray())
        {
            if (s.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(s.GetString()))
                throw new ModelManifestException($"The {where} has an empty or non-text stem name.");
            sources.Add(s.GetString()!);
        }
        if (sources.Distinct(StringComparer.Ordinal).Count() != sources.Count)
            throw new ModelManifestException($"The {where} lists a stem name twice.");

        int rate = RequiredInt(m, "samplerate", where);
        int channels = RequiredInt(m, "channels", where);
        int segment = RequiredInt(m, "segment_samples", where);
        if (rate <= 0 || channels <= 0 || segment <= 0)
            throw new ModelManifestException($"The {where} needs a positive samplerate, channels and segment_samples.");

        var files = new List<ModelFileEntry>();
        if (m.TryGetProperty("files", out var filesEl))
        {
            if (filesEl.ValueKind != JsonValueKind.Array) throw new ModelManifestException($"The \"files\" of {where} must be a list.");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in filesEl.EnumerateArray())
            {
                var file = ParseFile(f, where);
                if (!names.Add(file.Name)) throw new ModelManifestException($"The {where} lists the file \"{file.Name}\" twice.");
                if (file.IsDirectory && !names.Add(file.TreeHashFileName)) throw new ModelManifestException($"The {where} lists the file \"{file.TreeHashFileName}\", which is reserved for the hash of \"{file.Name}\".");
                files.Add(file);
            }
        }
        if (files.Count == 0 && !string.Equals(engine, ModelManifest.PythonEngine, StringComparison.Ordinal))
            throw new ModelManifestException($"The {where} uses the \"{engine}\" engine but lists no files; only the python engine runs without downloaded files.");

        string? note = m.TryGetProperty("license_note", out var noteEl) && noteEl.ValueKind == JsonValueKind.String ? noteEl.GetString() : null;
        var min = OptionalVersion(m, "macos_min", where);
        var below = OptionalVersion(m, "macos_below", where);
        if (min is not null && below is not null && min >= below)
            throw new ModelManifestException($"The {where} has \"macos_min\" {min} at or after \"macos_below\" {below}, so it is for no macOS at all.");
        PlatformKind? os = null;
        if (m.TryGetProperty("os", out var osEl) && osEl.ValueKind != JsonValueKind.Null)
        {
            os = (osEl.ValueKind == JsonValueKind.String ? ModelEntry.ParseOS(osEl.GetString()) : null)
                ?? throw new ModelManifestException($"The {where} has an \"os\" this app does not know; use \"macos\", \"windows\" or \"linux\".");
            if (os != PlatformKind.MacOS && (min is not null || below is not null))
                throw new ModelManifestException($"The {where} is for {ModelEntry.OSName(os.Value)} but has a macOS range.");
        }
        return new ModelEntry(id, engine, sources, rate, channels, segment, files, note, min, below, os);
    }

    /// <summary>A version such as "14" or "14.2" (written back as "14.0" or "14.2"), or null when the key is absent.</summary>
    private static Version? OptionalVersion(JsonElement o, string key, string where)
    {
        if (!o.TryGetProperty(key, out var el) || el.ValueKind == JsonValueKind.Null) return null;
        string? text = el.ValueKind == JsonValueKind.String ? el.GetString()?.Trim() : null;
        if (text is not null && !text.Contains('.', StringComparison.Ordinal)) text += ".0";
        if (text is null || !Version.TryParse(text, out var v) || v.Major < 1)
            throw new ModelManifestException($"The {where} has a \"{key}\" that is not a macOS version such as \"14.0\".");
        return v;
    }

    private static ModelFileEntry ParseFile(JsonElement f, string where)
    {
        if (f.ValueKind != JsonValueKind.Object) throw new ModelManifestException($"A file entry of {where} is not an object.");

        string name = RequiredString(f, "name", $"a file of {where}");
        if (!IsSafeFileName(name))
            throw new ModelManifestException($"The file name \"{name}\" in {where} is not allowed: it must be a plain file name, not a path, and must not contain \"..\".");
        string label = $"the file \"{name}\" of {where}";

        if (f.TryGetProperty("build", out var buildEl) && buildEl.ValueKind != JsonValueKind.Null)
        {
            foreach (string key in new[] { "url", "sha256", "size", "unpack" })
                if (f.TryGetProperty(key, out _))
                    throw new ModelManifestException($"{Capitalize(label)} has both \"build\" and \"{key}\"; a built model has no download of its own.");
            return ModelFileEntry.Built(name, ParseBuild(buildEl, label));
        }

        string sha = RequiredString(f, "sha256", label);
        if (!IsSha256(sha))
            throw new ModelManifestException($"{Capitalize(label)} needs a SHA-256 of exactly 64 hex characters.");

        string url = RequiredString(f, "url", label);
        CheckDownloadUrl(url, label);

        long size = 0;
        if (f.TryGetProperty("size", out var sizeEl))
        {
            if (sizeEl.ValueKind != JsonValueKind.Number || !sizeEl.TryGetInt64(out size) || size < 0)
                throw new ModelManifestException($"{Capitalize(label)} has a size that is not a whole number of bytes.");
        }

        string? unpack = null;
        if (f.TryGetProperty("unpack", out var unpackEl) && unpackEl.ValueKind != JsonValueKind.Null)
        {
            if (unpackEl.ValueKind != JsonValueKind.String || unpackEl.GetString() != ModelFileEntry.Zip)
                throw new ModelManifestException($"{Capitalize(label)} has an \"unpack\" value this app does not know; only \"zip\" is supported.");
            unpack = ModelFileEntry.Zip;
        }
        return new ModelFileEntry(name, url, sha.ToLowerInvariant(), size, unpack);
    }

    /// <summary>A URL the store may download from: https, file, or http to a loopback address.</summary>
    private static void CheckDownloadUrl(string url, string label)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            throw new ModelManifestException($"{Capitalize(label)} has a URL that is not absolute: {url}");
        bool ok = uri.Scheme == Uri.UriSchemeHttps
            || uri.Scheme == Uri.UriSchemeFile
            || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback);
        if (!ok)
            throw new ModelManifestException($"{Capitalize(label)} has a URL that is not file:// or https://: {url}");
    }

    /// <summary>
    /// The <c>build</c> entry (format 2): <c>checkpoint</c>, <c>template</c> and <c>mapping</c>, each with a URL and a
    /// 64-hex SHA-256, and the finished model's <c>tree_sha256</c>. The checkpoint (the weights) is always downloaded and
    /// needs its size; only the template and the mapping may be <c>bundle:</c> files, and a bundle path must stay
    /// inside the bundle (relative, <c>/</c> separators, no <c>..</c>).
    /// </summary>
    private static ModelBuildSpec ParseBuild(JsonElement b, string label)
    {
        if (b.ValueKind != JsonValueKind.Object) throw new ModelManifestException($"The \"build\" of {label} is not an object.");
        var checkpoint = ParseInput(b, "checkpoint", label, allowBundle: false);
        if (checkpoint.Size <= 0)
            throw new ModelManifestException($"The checkpoint of {label} needs its size in bytes.");
        string checkpointName = ModelBuildSpec.FileNameOf(checkpoint.Url);
        if (!IsSafeFileName(checkpointName))
            throw new ModelManifestException($"The checkpoint URL of {label} does not end in a plain file name: {checkpoint.Url}");
        var template = ParseInput(b, "template", label, allowBundle: true);
        var mapping = ParseInput(b, "mapping", label, allowBundle: true);
        string tree = RequiredString(b, "tree_sha256", $"the \"build\" of {label}");
        if (!IsSha256(tree))
            throw new ModelManifestException($"The \"build\" of {label} needs a tree_sha256 of exactly 64 hex characters.");
        return new ModelBuildSpec(checkpoint, template, mapping, tree.ToLowerInvariant());
    }

    private static ModelBuildInput ParseInput(JsonElement b, string key, string label, bool allowBundle)
    {
        string what = $"the {key} of {label}";
        if (!b.TryGetProperty(key, out var el) || el.ValueKind != JsonValueKind.Object)
            throw new ModelManifestException($"The \"build\" of {label} has no \"{key}\".");
        string sha = RequiredString(el, "sha256", what);
        if (!IsSha256(sha))
            throw new ModelManifestException($"{Capitalize(what)} needs a SHA-256 of exactly 64 hex characters.");
        string url = RequiredString(el, "url", what);
        if (url.StartsWith(ModelBuildInput.BundleScheme, StringComparison.Ordinal))
        {
            if (!allowBundle)
                throw new ModelManifestException($"{Capitalize(what)} cannot be a bundle: file; the weights are never shipped in the app.");
            if (!TemplateMapping.IsSafeRelativePath(url[ModelBuildInput.BundleScheme.Length..]))
                throw new ModelManifestException($"{Capitalize(what)} has a bundle: path that is not a plain path inside the app bundle: {url}");
        }
        else CheckDownloadUrl(url, what);

        long size = 0;
        if (el.TryGetProperty("size", out var sizeEl) && (sizeEl.ValueKind != JsonValueKind.Number || !sizeEl.TryGetInt64(out size) || size < 0))
            throw new ModelManifestException($"{Capitalize(what)} has a size that is not a whole number of bytes.");
        return new ModelBuildInput(url, sha.ToLowerInvariant(), size);
    }

    private static string RequiredString(JsonElement o, string key, string where)
    {
        if (!o.TryGetProperty(key, out var el) || el.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(el.GetString()))
            throw new ModelManifestException($"{Capitalize(where)} has no \"{key}\".");
        return el.GetString()!;
    }

    private static int RequiredInt(JsonElement o, string key, string where)
    {
        if (!o.TryGetProperty(key, out var el) || el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out int v))
            throw new ModelManifestException($"{Capitalize(where)} has no whole number \"{key}\".");
        return v;
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
