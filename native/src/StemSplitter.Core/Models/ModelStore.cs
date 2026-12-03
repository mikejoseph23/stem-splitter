using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Models;

/// <summary>Where the store looks for the manifest.</summary>
/// <param name="ManifestUrl">
/// <c>https://</c> URL, <c>file://</c> URL or an absolute path to a manifest (setting <c>models.manifestUrl</c>, env
/// <c>STEM_MODEL_MANIFEST</c>); null or empty means <c>&lt;data&gt;/models/manifest.json</c>.
/// </param>
public sealed record ModelStoreOptions(string? ManifestUrl = null)
{
    /// <summary>The environment variable the composition root reads for <see cref="ManifestUrl"/>.</summary>
    public const string ManifestEnvironmentVariable = "STEM_MODEL_MANIFEST";

    /// <summary>
    /// The macOS version the store picks manifest entries for (<see cref="ModelManifest.ForSystem"/>): this Mac's own by
    /// default, null on other systems. Tests set it.
    /// </summary>
    public Version? MacOSVersion { get; init; } = OperatingSystem.IsMacOS() ? Environment.OSVersion.Version : null;

    /// <summary>
    /// The system the store picks manifest entries for and writes the first-run manifest for
    /// (<see cref="DefaultManifest.Create(PlatformKind)"/>): this one by default. Tests set it.
    /// </summary>
    public PlatformKind Platform { get; init; } = DefaultManifest.CurrentPlatform;

    /// <summary>
    /// The folder <c>bundle:</c> sources resolve in: the app bundle's resources (<see cref="DefaultBundleRoot"/>, set by
    /// the composition root). Null: this build has no bundled files, and a <c>bundle:</c> source reports that.
    /// </summary>
    public string? BundleRoot { get; init; }

    /// <summary>
    /// Keep a downloaded checkpoint in <c>&lt;data&gt;/model-archives/</c> after a successful build, so a rebuild needs no
    /// download. Off by default: the checkpoint is deleted once the model is built.
    /// </summary>
    public bool KeepCheckpoint { get; init; }

    /// <summary>
    /// Where bundled resources live for a program in <paramref name="baseDirectory"/>: <c>Contents/Resources</c> when the
    /// program sits in a macOS app bundle's <c>Contents/MacOS</c>, else the program's own folder.
    /// </summary>
    public static string DefaultBundleRoot(string baseDirectory)
    {
        var dir = new DirectoryInfo(Path.GetFullPath(baseDirectory));
        if (dir.Name == "MacOS" && dir.Parent is { Name: "Contents" } contents)
            return Path.Combine(contents.FullName, "Resources");
        return dir.FullName;
    }
}

/// <summary>What kind of failure a <see cref="ModelStoreException"/> is, so a UI can word it and offer the right action.</summary>
public enum ModelStoreErrorKind
{
    /// <summary>Anything else; the message says what.</summary>
    Other,

    /// <summary>The model is built from a publisher's checkpoint and the user has not agreed to that download yet (<see cref="ModelConsentStore"/>).</summary>
    ConsentRequired,

    /// <summary>A download failed or stopped (no network, a server error); the partial file stays, to resume.</summary>
    Network,

    /// <summary>The server says the file is not there (404 or 410): the source has gone.</summary>
    SourceGone,

    /// <summary>A file did not match its pinned size or SHA-256, or the built model did not match its tree hash. Nothing was installed.</summary>
    HashMismatch,

    /// <summary>The disk is full.</summary>
    DiskFull,

    /// <summary>A bundled template or mapping is missing from this build.</summary>
    TemplateMissing,

    /// <summary>The template, mapping and checkpoint do not fit together, so the model could not be built.</summary>
    BuildFailed,
}

/// <summary>A manifest and where it came from.</summary>
/// <param name="Manifest">The parsed manifest.</param>
/// <param name="Source">A path or URL, or "built-in default".</param>
/// <param name="Warning">Set when the manifest is a cached copy because the URL could not be read.</param>
public sealed record ModelManifestResult(ModelManifest Manifest, string Source, string? Warning = null);

/// <summary>A model and whether it is ready to use.</summary>
/// <param name="Entry">The manifest entry.</param>
/// <param name="Installed">True when every file is in place at its declared size (a model with no files is always installed).</param>
/// <param name="Reason">When not installed, one readable sentence.</param>
/// <param name="PartialBytes">Bytes of an interrupted download waiting to resume.</param>
/// <param name="BuildsFromCheckpoint">
/// True when installing downloads a publisher's checkpoint and builds the model here (a <c>build</c> entry), which needs
/// the user's recorded consent first.
/// </param>
public sealed record ModelStatus(ModelEntry Entry, bool Installed, string? Reason, long PartialBytes, bool BuildsFromCheckpoint = false);

/// <summary>The step an install is on.</summary>
public enum ModelInstallStage
{
    /// <summary>Downloading a file (for a built model, the checkpoint).</summary>
    Downloading,

    /// <summary>Checking a download's size and SHA-256 (and a built model's template and mapping).</summary>
    Verifying,

    /// <summary>Filling the template from the checkpoint.</summary>
    Building,

    /// <summary>Checking the built model's tree hash and moving it into place.</summary>
    Finishing,
}

/// <summary>Progress of an install, per file and overall.</summary>
/// <param name="ModelId">The model.</param>
/// <param name="FileName">The file in flight.</param>
/// <param name="FileIndex">0-based index of the file.</param>
/// <param name="FileCount">Number of files in the model.</param>
/// <param name="FileBytes">Bytes of this file on disk so far (while building: bytes of the model written).</param>
/// <param name="FileTotal">Size of this file, or 0 when unknown.</param>
/// <param name="Verifying">True while the hash is being checked.</param>
/// <param name="Stage">The step; <see cref="ModelInstallStage.Downloading"/> or <see cref="ModelInstallStage.Verifying"/> for a plain download.</param>
public sealed record ModelInstallProgress(string ModelId, string FileName, int FileIndex, int FileCount, long FileBytes, long FileTotal, bool Verifying,
    ModelInstallStage Stage = ModelInstallStage.Downloading);

/// <summary>The outcome of re-hashing an installed model.</summary>
/// <param name="Ok">True when every file is present and matches.</param>
/// <param name="Problems">One readable sentence per problem.</param>
public sealed record ModelVerifyResult(bool Ok, IReadOnlyList<string> Problems);

/// <summary>A model operation failed. The message is one sentence a user can read.</summary>
public sealed class ModelStoreException : Exception
{
    /// <summary>Builds the exception.</summary>
    public ModelStoreException(string message, Exception? inner = null) : base(message, inner) { }

    /// <summary>Builds the exception with its kind.</summary>
    public ModelStoreException(ModelStoreErrorKind kind, string message, Exception? inner = null) : base(message, inner) => Kind = kind;

    /// <summary>What went wrong, for a UI to word and act on.</summary>
    public ModelStoreErrorKind Kind { get; } = ModelStoreErrorKind.Other;
}

/// <summary>
/// Model files on disk: <c>&lt;data&gt;/models/&lt;id&gt;/</c>, described by a manifest. Downloads go to
/// <c>&lt;name&gt;.part</c>, are hashed, then renamed into place, so a file under its real name has always been
/// verified. An interrupted download resumes from the <c>.part</c> file (HTTP range, or a seek for <c>file://</c>).
/// Nothing here downloads weights unless a caller asks for an install.
/// </summary>
public sealed class ModelStore : IDisposable
{
    /// <summary>Suffix of an unfinished download.</summary>
    public const string PartialSuffix = ".part";

    private const string ManifestFile = "manifest.json";
    private const string RemoteCacheFile = "manifest.remote.json";
    private const int BufferSize = 1 << 20;

    private readonly IAppPaths _paths;
    private readonly ModelStoreOptions _options;
    private readonly ILogger _logger;
    private readonly Lazy<HttpClient> _http;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    /// <summary>
    /// Builds the store. <paramref name="http"/> is optional; a private client is made on first use otherwise.
    /// <paramref name="consent"/> is the consent record a <c>build</c> entry needs before its checkpoint is fetched; when
    /// null, one over the same data root (and the system clock) is used.
    /// </summary>
    public ModelStore(IAppPaths paths, ModelStoreOptions? options = null, HttpClient? http = null, ILogger<ModelStore>? logger = null,
        ModelConsentStore? consent = null)
    {
        _paths = paths;
        _options = options ?? new ModelStoreOptions();
        _logger = logger ?? NullLogger<ModelStore>.Instance;
        Consent = consent ?? new ModelConsentStore(paths, new SystemClock());
        _http = http is not null
            ? new Lazy<HttpClient>(() => http)
            : new Lazy<HttpClient>(() => new HttpClient { Timeout = TimeSpan.FromMinutes(30) });
        OwnsHttp = http is null;
    }

    private bool OwnsHttp { get; }

    /// <summary>The consent record checked before a checkpoint is fetched.</summary>
    public ModelConsentStore Consent { get; }

    /// <summary>The folder holding every model and the manifest.</summary>
    public string ModelsRoot => _paths.ModelsRoot;

    /// <summary>Where downloaded checkpoints go while a model is built (and stay, with <see cref="ModelStoreOptions.KeepCheckpoint"/>).</summary>
    public string ArchivesRoot => Path.Combine(_paths.DataRoot, "model-archives");

    /// <summary>The download path of a built entry's checkpoint.</summary>
    public string CheckpointPath(ModelBuildSpec build) => Path.Combine(ArchivesRoot, build.CheckpointFileName);

    /// <summary>The folder of one model.</summary>
    public string ModelDirectory(string id)
    {
        if (!ModelManifestParser.IsSafeModelId(id)) throw new ModelStoreException($"\"{id}\" is not a valid model id.");
        return Path.Combine(_paths.ModelsRoot, id);
    }

    /// <summary>The full path of an installed file (it may not exist yet).</summary>
    public string FilePath(ModelEntry entry, ModelFileEntry file) => Path.Combine(ModelDirectory(entry.Id), file.Name);

    // ---------------------------------------------------------------- manifest

    /// <summary>
    /// Loads the manifest: the configured URL (with a saved copy to fall back on), else
    /// <c>manifest.json</c> in the models folder, which is written with the default entry if it does not exist. The
    /// result holds one entry per model id, the one for this system and macOS version (<see cref="ModelStoreOptions.Platform"/>,
    /// <see cref="ModelStoreOptions.MacOSVersion"/>), so every caller sees, installs and loads only this machine's model.
    /// </summary>
    public async Task<ModelManifestResult> LoadManifestAsync(CancellationToken ct = default)
    {
        var result = await LoadFullManifestAsync(ct).ConfigureAwait(false);
        return result with { Manifest = result.Manifest.ForSystem(_options.Platform, _options.MacOSVersion) };
    }

    private async Task<ModelManifestResult> LoadFullManifestAsync(CancellationToken ct)
    {
        string? location = _options.ManifestUrl;
        if (string.IsNullOrWhiteSpace(location)) return await LoadLocalManifestAsync(ct).ConfigureAwait(false);

        if (Uri.TryCreate(location, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
        {
            if (uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback)
                throw new ModelStoreException($"The manifest URL must be https: {location}");
            return await LoadRemoteManifestAsync(uri, ct).ConfigureAwait(false);
        }

        string path = uri is { Scheme: "file" } ? uri.LocalPath : location;
        if (!Path.IsPathRooted(path)) throw new ModelStoreException($"The manifest location must be an https URL, a file URL or an absolute path: {location}");
        return await ReadManifestFileAsync(path, path, null, ct).ConfigureAwait(false);
    }

    private async Task<ModelManifestResult> LoadLocalManifestAsync(CancellationToken ct)
    {
        string path = Path.Combine(_paths.ModelsRoot, ManifestFile);
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(_paths.ModelsRoot);
            await WriteAtomicAsync(path, ModelManifestParser.ToJson(DefaultManifest.Create(_options.Platform)), ct).ConfigureAwait(false);
            _logger.LogInformation("Wrote the default model manifest to {Path}.", path);
        }
        var result = await ReadManifestFileAsync(path, path, null, ct).ConfigureAwait(false);
        if (DefaultManifest.IsUntouchedPythonDefault(result.Manifest))
        {
            // Written by a build before option 3 and never changed: replace it, so the model can be set up from here.
            var upgraded = DefaultManifest.Create(_options.Platform);
            await WriteAtomicAsync(path, ModelManifestParser.ToJson(upgraded), ct).ConfigureAwait(false);
            _logger.LogInformation("Replaced the earlier default model manifest at {Path} with the current one.", path);
            result = result with { Manifest = upgraded };
        }
        return result;
    }

    private async Task<ModelManifestResult> LoadRemoteManifestAsync(Uri uri, CancellationToken ct)
    {
        string cache = Path.Combine(_paths.ModelsRoot, RemoteCacheFile);
        string failure;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            string json = await _http.Value.GetStringAsync(uri, timeout.Token).ConfigureAwait(false);
            var manifest = ModelManifestParser.Parse(json);
            Directory.CreateDirectory(_paths.ModelsRoot);
            await WriteAtomicAsync(cache, json, ct).ConfigureAwait(false);
            return new ModelManifestResult(manifest, uri.ToString());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { failure = $"{uri} did not answer in time"; }
        catch (HttpRequestException ex) { failure = $"{uri} could not be read ({ex.Message})"; }
        catch (ModelManifestException ex) { failure = $"the manifest at {uri} is not valid ({ex.Message})"; }

        if (File.Exists(cache))
        {
            var saved = File.GetLastWriteTimeUtc(cache);
            return await ReadManifestFileAsync(cache, $"{uri} (saved copy)",
                $"Using the saved copy of the model manifest from {saved:yyyy-MM-dd}, because {failure}.", ct).ConfigureAwait(false);
        }
        throw new ModelStoreException($"The model manifest is unavailable and there is no saved copy: {failure}.");
    }

    private static async Task<ModelManifestResult> ReadManifestFileAsync(string path, string source, string? warning, CancellationToken ct)
    {
        string json;
        try { json = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new ModelStoreException($"The model manifest could not be read from {path}: {ex.Message}", ex); }
        try { return new ModelManifestResult(ModelManifestParser.Parse(json), source, warning); }
        catch (ModelManifestException ex) { throw new ModelStoreException($"{ex.Message} (in {path})", ex); }
    }

    // ---------------------------------------------------------------- state

    /// <summary>Every model in the manifest with its installed state.</summary>
    public async Task<IReadOnlyList<ModelStatus>> ListAsync(CancellationToken ct = default)
    {
        var result = await LoadManifestAsync(ct).ConfigureAwait(false);
        return result.Manifest.Models.Select(Status).ToList();
    }

    /// <summary>The installed state of one manifest entry. Looks at file names and sizes only; see <see cref="VerifyAsync"/> for hashes.</summary>
    public ModelStatus Status(ModelEntry entry)
    {
        string dir = ModelDirectory(entry.Id);
        long partial = 0;
        bool builds = entry.Files.Any(f => f.IsBuilt);
        foreach (var file in entry.Files)
        {
            string path = Path.Combine(dir, file.Name);
            if (IsComplete(dir, file)) continue;
            string part = (file.Build is { } b ? CheckpointPath(b) : path) + PartialSuffix;
            if (File.Exists(part)) partial += new FileInfo(part).Length;
            bool damaged = file.IsDirectory ? Directory.Exists(path) : File.Exists(path);
            string reason = damaged ? $"{entry.Id}: {file.Name} is incomplete; install it again."
                : file.IsBuilt ? $"{entry.Id} is not set up yet: it is built on this computer from its publisher's download."
                : $"{entry.Id} is not downloaded yet.";
            return new ModelStatus(entry, false, reason, partial, builds);
        }
        return new ModelStatus(entry, true, null, 0, builds);
    }

    /// <summary>
    /// When an installed model was put in place (UTC): the newest of its files, or of a directory model's tree hash file,
    /// which is written last. Null when it is not installed or has no files.
    /// </summary>
    public DateTimeOffset? InstalledUtc(ModelEntry entry)
    {
        string dir = ModelDirectory(entry.Id);
        DateTime? newest = null;
        foreach (var file in entry.Files)
        {
            if (!IsComplete(dir, file)) return null;
            var at = File.GetLastWriteTimeUtc(Path.Combine(dir, file.IsDirectory ? file.TreeHashFileName : file.Name));
            if (newest is null || at > newest) newest = at;
        }
        return newest is { } t ? new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Utc)) : null;
    }

    /// <summary>A plain file is complete when it exists at its declared size; a directory model when the directory and its tree hash file exist.</summary>
    private static bool IsComplete(string modelDir, ModelFileEntry file)
    {
        string path = Path.Combine(modelDir, file.Name);
        if (file.IsDirectory) return Directory.Exists(path) && File.Exists(Path.Combine(modelDir, file.TreeHashFileName));
        var info = new FileInfo(path);
        return info.Exists && (file.Size == 0 || info.Length == file.Size);
    }

    // ---------------------------------------------------------------- install

    /// <summary>
    /// Downloads every missing file of a model, verifying SHA-256 and size, resuming an interrupted download. A
    /// <c>build</c> entry downloads its checkpoint, fills its template and checks the tree hash instead; it needs the
    /// user's recorded consent (<see cref="Consent"/>) first and throws <see cref="ModelStoreErrorKind.ConsentRequired"/>
    /// without it, before a byte is fetched.
    /// </summary>
    public Task InstallAsync(string id, IProgress<ModelInstallProgress>? progress = null, CancellationToken ct = default) =>
        InstallAsync(id, rebuild: false, progress, ct);

    /// <summary>
    /// As <see cref="InstallAsync(string, IProgress{ModelInstallProgress}?, CancellationToken)"/>; with
    /// <paramref name="rebuild"/>, a built model is built again even when it is installed (downloading the checkpoint
    /// again unless it was kept). The installed model stays in place until the new one has passed its tree hash, so a
    /// rebuild that fails leaves the old one working. Files that are downloaded, not built, are not fetched again.
    /// </summary>
    public async Task InstallAsync(string id, bool rebuild, IProgress<ModelInstallProgress>? progress = null, CancellationToken ct = default)
    {
        var entry = await RequireEntryAsync(id, ct).ConfigureAwait(false);
        var gate = _locks.GetOrAdd(entry.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string dir = ModelDirectory(entry.Id);
            if (entry.Files.FirstOrDefault(f => f.Build is not null && (rebuild || !IsComplete(dir, f))) is { Build: { } pending }
                && !await Consent.HasConsentAsync(ct).ConfigureAwait(false))
            {
                string host = Uri.TryCreate(pending.Checkpoint.Url, UriKind.Absolute, out var u) && u.Host.Length > 0 ? u.Host : pending.Checkpoint.Url;
                throw new ModelStoreException(ModelStoreErrorKind.ConsentRequired,
                    $"Setting up {entry.Id} downloads its weights from their publisher ({host}) and builds the model on this computer; that needs your agreement first, and none is recorded.");
            }

            Directory.CreateDirectory(dir);
            for (int i = 0; i < entry.Files.Count; i++)
            {
                var file = entry.Files[i];
                string final = Path.Combine(dir, file.Name);
                bool again = rebuild && file.Build is not null;
                bool complete = IsComplete(dir, file);
                if (complete && !again)
                {
                    progress?.Report(new ModelInstallProgress(entry.Id, file.Name, i, entry.Files.Count, file.Size, file.Size, false));
                    continue;
                }
                // Wrong size, or a directory without its hash file: an install did not finish, so start that file over.
                // A finished model being rebuilt stays until the new one replaces it.
                if (!complete)
                {
                    if (File.Exists(final)) File.Delete(final);
                    if (file.IsDirectory) DeleteDirectoryModel(dir, file);
                }

                if (file.Build is not null)
                    await BuildAsync(entry, file, i, progress, ct).ConfigureAwait(false);
                else
                    await DownloadAsync(entry, file, i, final, progress, ct).ConfigureAwait(false);
            }
        }
        finally { gate.Release(); }
    }

    // ---------------------------------------------------------------- built models (option 3)

    /// <summary>
    /// Builds a directory model on this machine: download the checkpoint (resuming), verify the template and the mapping,
    /// fill into a staging folder, check the tree hash, move the model into place and write its hash file. The checkpoint
    /// is deleted afterwards unless <see cref="ModelStoreOptions.KeepCheckpoint"/> is set.
    /// </summary>
    private async Task BuildAsync(ModelEntry entry, ModelFileEntry file, int index, IProgress<ModelInstallProgress>? progress, CancellationToken ct)
    {
        var build = file.Build!;
        int count = entry.Files.Count;
        string modelDir = ModelDirectory(entry.Id);

        // 1. The checkpoint. A file under its real name has always been verified (it is renamed only after its hash).
        Directory.CreateDirectory(ArchivesRoot);
        string checkpoint = CheckpointPath(build);
        var checkpointFile = new ModelFileEntry(build.CheckpointFileName, build.Checkpoint.Url, build.Checkpoint.Sha256, build.Checkpoint.Size);
        if (!(File.Exists(checkpoint) && new FileInfo(checkpoint).Length == build.Checkpoint.Size))
        {
            if (File.Exists(checkpoint)) File.Delete(checkpoint);
            await DownloadAsync(entry, checkpointFile, index, checkpoint, progress, ct).ConfigureAwait(false);
        }

        string staging = Path.Combine(modelDir, $".build-{Guid.NewGuid():N}");
        string target = Path.Combine(modelDir, file.Name);
        string hashFile = Path.Combine(modelDir, file.TreeHashFileName);
        try
        {
            Directory.CreateDirectory(staging);

            // 2. The template and the mapping, each against its pinned hash.
            progress?.Report(new ModelInstallProgress(entry.Id, file.Name, index, count, 0, 0, true, ModelInstallStage.Verifying));
            string template = await ResolveInputAsync(entry, file, "template", build.Template, staging, ct).ConfigureAwait(false);
            string mappingPath = await ResolveInputAsync(entry, file, "mapping", build.Mapping, staging, ct).ConfigureAwait(false);
            TemplateMapping mapping;
            try { mapping = TemplateMapping.Parse(await File.ReadAllBytesAsync(mappingPath, ct).ConfigureAwait(false)); }
            catch (InvalidDataException ex) { throw new ModelStoreException(ModelStoreErrorKind.BuildFailed, $"{entry.Id} was not set up: {ex.Message}", ex); }
            if (!string.Equals(mapping.Package, file.Name, StringComparison.Ordinal))
                throw new ModelStoreException(ModelStoreErrorKind.BuildFailed, $"{entry.Id} was not set up: its mapping builds \"{mapping.Package}\", not \"{file.Name}\".");

            // 3. The fill, streamed region by region.
            string output = Path.Combine(staging, "out");
            Directory.CreateDirectory(output);
            TemplateFillResult filled;
            try
            {
                filled = await TemplateFiller.FillAsync(template, mapping, checkpoint, output,
                    new InlineProgress<long>(b => progress?.Report(new ModelInstallProgress(entry.Id, file.Name, index, count, b, 0, false, ModelInstallStage.Building))), ct)
                    .ConfigureAwait(false);
            }
            catch (InvalidDataException ex) { throw new ModelStoreException(ModelStoreErrorKind.BuildFailed, $"{entry.Id} was not set up: {ex.Message}", ex); }

            // 4. The tree hash the publisher pinned.
            progress?.Report(new ModelInstallProgress(entry.Id, file.Name, index, count, filled.Bytes, filled.Bytes, true, ModelInstallStage.Finishing));
            string tree = await TreeHash.ComputeAsync(filled.PackageDirectory, ct).ConfigureAwait(false);
            if (!string.Equals(tree, build.TreeSha256, StringComparison.OrdinalIgnoreCase))
                throw new ModelStoreException(ModelStoreErrorKind.HashMismatch,
                    $"{entry.Id} was not set up: the built model does not match its expected hash (expected {build.TreeSha256[..12]}..., got {tree[..12]}...). Nothing was installed.");

            // 5. Into place; the hash file last, so a directory with its hash file is a finished install.
            if (File.Exists(hashFile)) File.Delete(hashFile);
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            Directory.Move(filled.PackageDirectory, target);
            await WriteAtomicAsync(hashFile, tree + "\n", ct).ConfigureAwait(false);
            _logger.LogInformation("Built {File} for {Model} from {Checkpoint}: {Regions} regions in {Seconds:F2} s.",
                file.Name, entry.Id, build.CheckpointFileName, filled.Regions, filled.Elapsed.TotalSeconds);
        }
        catch (Exception ex) when (ex is IOException io && IsDiskFull(io))
        {
            throw new ModelStoreException(ModelStoreErrorKind.DiskFull, $"{entry.Id} was not set up: the disk is full. Free some space and try again.", ex);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }

        // 6. The checkpoint is not needed any more, unless asked to keep it for a rebuild.
        if (!_options.KeepCheckpoint && File.Exists(checkpoint)) File.Delete(checkpoint);
    }

    /// <summary>
    /// A local path to a template or mapping, verified against its pin: a <c>bundle:</c> file inside the bundle root (and
    /// nowhere else), a <c>file://</c> path, or an https download into <paramref name="staging"/>.
    /// </summary>
    private async Task<string> ResolveInputAsync(ModelEntry entry, ModelFileEntry file, string what, ModelBuildInput input, string staging, CancellationToken ct)
    {
        string path;
        if (input.IsBundled)
        {
            path = ResolveBundlePath(input.BundlePath)
                ?? throw new ModelStoreException(ModelStoreErrorKind.TemplateMissing, $"{entry.Id} cannot be set up with this build: it has no bundled files, so the model {what} is missing.");
            if (!File.Exists(path))
                throw new ModelStoreException(ModelStoreErrorKind.TemplateMissing, $"{entry.Id} cannot be set up with this build: the model {what} ({input.BundlePath}) is not in the app.");
        }
        else if (new Uri(input.Url) is { Scheme: "file" } uri)
        {
            path = uri.LocalPath;
            if (!File.Exists(path)) throw new ModelStoreException(ModelStoreErrorKind.TemplateMissing, $"The model {what} for {entry.Id} is not at {path}.");
        }
        else
        {
            path = Path.Combine(staging, what);
            var download = new ModelFileEntry(what, input.Url, input.Sha256, input.Size);
            try { await FetchAsync(download, path, 0, _ => { }, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException)
            {
                throw new ModelStoreException(ModelStoreErrorKind.Network, $"The model {what} for {entry.Id} could not be downloaded: {ex.Message}", ex);
            }
        }

        long length = new FileInfo(path).Length;
        string sha = await HashFileAsync(path, ct).ConfigureAwait(false);
        if ((input.Size > 0 && length != input.Size) || !string.Equals(sha, input.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new ModelStoreException(ModelStoreErrorKind.HashMismatch,
                $"{entry.Id} was not set up: the model {what} for {file.Name} does not match its SHA-256 (expected {input.Sha256[..12]}..., got {sha[..12]}...).");
        return path;
    }

    /// <summary>
    /// The full path of a <c>bundle:</c> file, or null when this build has no bundle root. A path that would leave the
    /// bundle root (it cannot pass the manifest parser, but checked again here) throws.
    /// </summary>
    public string? ResolveBundlePath(string relative)
    {
        if (string.IsNullOrEmpty(_options.BundleRoot)) return null;
        string root = Path.GetFullPath(_options.BundleRoot);
        if (!TemplateMapping.IsSafeRelativePath(relative))
            throw new ModelStoreException(ModelStoreErrorKind.TemplateMissing, $"\"{relative}\" is not a path inside the app bundle.");
        string full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ModelStoreException(ModelStoreErrorKind.TemplateMissing, $"\"{relative}\" is not a path inside the app bundle.");
        return full;
    }

    /// <summary>Reports on the caller's thread, in order (<see cref="Progress{T}"/> posts to the thread pool).</summary>
    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    /// <summary>ENOSPC on macOS and Linux, ERROR_DISK_FULL or ERROR_HANDLE_DISK_FULL on Windows.</summary>
    private static bool IsDiskFull(IOException ex) =>
        ex.HResult == 28
        || ex.HResult == unchecked((int)0x80070070) || ex.HResult == unchecked((int)0x80070027)
        || ex.Message.Contains("No space left on device", StringComparison.OrdinalIgnoreCase);

    private async Task DownloadAsync(ModelEntry entry, ModelFileEntry file, int index, string final, IProgress<ModelInstallProgress>? progress, CancellationToken ct)
    {
        string part = final + PartialSuffix;
        int count = entry.Files.Count;

        for (int attempt = 0; ; attempt++)
        {
            long have = File.Exists(part) ? new FileInfo(part).Length : 0;
            if (file.Size > 0 && have > file.Size) { File.Delete(part); have = 0; }
            bool resumed = have > 0;

            if (file.Size == 0 || have < file.Size)
            {
                try
                {
                    await FetchAsync(file, part, have, bytes => progress?.Report(new ModelInstallProgress(entry.Id, file.Name, index, count, bytes, file.Size, false)), ct)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; } // the .part stays, to resume
                catch (ModelStoreException) { throw; }
                catch (IOException ex) when (IsDiskFull(ex))
                {
                    throw new ModelStoreException(ModelStoreErrorKind.DiskFull, $"Downloading {file.Name} for {entry.Id} stopped: the disk is full. Free some space and run the install again to continue where it left off.", ex);
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TimeoutException)
                {
                    throw new ModelStoreException(ModelStoreErrorKind.Network, $"Downloading {file.Name} for {entry.Id} stopped: {ex.Message} Run the install again to continue where it left off.", ex);
                }
            }

            long length = new FileInfo(part).Length;
            progress?.Report(new ModelInstallProgress(entry.Id, file.Name, index, count, length, file.Size, true, ModelInstallStage.Verifying));
            string? problem = null;
            if (file.Size > 0 && length != file.Size)
                problem = $"{file.Name} is {length} bytes but the manifest says {file.Size}";
            else
            {
                string actual = await HashFileAsync(part, ct).ConfigureAwait(false);
                if (!string.Equals(actual, file.Sha256, StringComparison.OrdinalIgnoreCase))
                    problem = $"{file.Name} does not match its SHA-256 (expected {file.Sha256[..12]}..., got {actual[..12]}...)";
            }

            if (problem is null)
            {
                if (file.IsDirectory)
                {
                    try { await UnpackAsync(part, Path.GetDirectoryName(final)!, file, ct).ConfigureAwait(false); }
                    finally { if (File.Exists(part)) File.Delete(part); }
                    _logger.LogInformation("Installed {File} for {Model}, unpacked from a {Bytes} byte archive.", file.Name, entry.Id, length);
                    return;
                }
                File.Move(part, final, overwrite: true);
                _logger.LogInformation("Installed {File} for {Model} ({Bytes} bytes).", file.Name, entry.Id, length);
                return;
            }

            File.Delete(part);
            if (resumed && attempt == 0)
            {
                _logger.LogWarning("{Problem} after resuming; downloading it again from the start.", problem);
                continue;
            }
            throw new ModelStoreException(ModelStoreErrorKind.HashMismatch, $"{entry.Id} was not installed: {problem}. The download was discarded.");
        }
    }

    /// <summary>Appends <paramref name="file"/> to <paramref name="part"/>, starting at byte <paramref name="have"/>.</summary>
    private async Task FetchAsync(ModelFileEntry file, string part, long have, Action<long> onBytes, CancellationToken ct)
    {
        var uri = new Uri(file.Url);
        if (uri.Scheme == Uri.UriSchemeFile)
        {
            string source = uri.LocalPath;
            if (!File.Exists(source)) throw new ModelStoreException(ModelStoreErrorKind.SourceGone, $"The file for {file.Name} is not at {source}.");
            await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
            if (have > input.Length) { have = 0; }
            input.Seek(have, SeekOrigin.Begin);
            await CopyAsync(input, part, have, onBytes, ct).ConfigureAwait(false);
            return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
        using var response = await _http.Value.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && have > 0)
        {
            return; // we already hold every byte; the hash decides
        }
        // 403 too: Meta's CDN (like S3 and CloudFront generally) answers 403, not 404, for a file it does not have, and a
        // public file that turns forbidden is gone for this purpose. Calling it a network problem would send the user
        // round "check the connection" for ever.
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Forbidden)
            throw new ModelStoreException(ModelStoreErrorKind.SourceGone,
                $"{file.Name} is no longer at {uri.Host} (the server answered {(int)response.StatusCode}), so it cannot be downloaded from there.");
        if (!response.IsSuccessStatusCode)
            throw new ModelStoreException(ModelStoreErrorKind.Network, $"The server answered {(int)response.StatusCode} for {file.Name}.");

        if (response.StatusCode != HttpStatusCode.PartialContent) have = 0; // the server ignored the range: start over
        await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await CopyAsync(body, part, have, onBytes, ct).ConfigureAwait(false);
    }

    private static async Task CopyAsync(Stream input, string part, long have, Action<long> onBytes, CancellationToken ct)
    {
        await using var output = new FileStream(part, have > 0 ? FileMode.Open : FileMode.Create, FileAccess.Write, FileShare.Read, BufferSize, useAsync: true);
        output.SetLength(have);
        output.Seek(have, SeekOrigin.Begin);
        var buffer = new byte[BufferSize];
        long total = have;
        int read;
        while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            total += read;
            onBytes(total);
        }
        await output.FlushAsync(ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- directory models

    private static void DeleteDirectoryModel(string modelDir, ModelFileEntry file)
    {
        string dir = Path.Combine(modelDir, file.Name);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        string hashFile = Path.Combine(modelDir, file.TreeHashFileName);
        if (File.Exists(hashFile)) File.Delete(hashFile);
    }

    /// <summary>
    /// Unpacks a verified archive into <c>&lt;modelDir&gt;/&lt;name&gt;</c>. Every entry is checked first: one that would land
    /// outside the unpack folder (an absolute path, a <c>..</c>, a drive) rejects the whole archive before a byte is
    /// written. The archive may hold the directory as its single top-level folder (named like the entry) or hold the
    /// directory's contents directly. The tree hash is written last, so a directory with its hash file is a finished install.
    /// </summary>
    private async Task UnpackAsync(string archive, string modelDir, ModelFileEntry file, CancellationToken ct)
    {
        string staging = Path.Combine(modelDir, $".unpack-{Guid.NewGuid():N}");
        string target = Path.Combine(modelDir, file.Name);
        try
        {
            Directory.CreateDirectory(staging);
            string root = Path.GetFullPath(staging);
            try
            {
                using var zip = System.IO.Compression.ZipFile.OpenRead(archive);
                var plan = new List<(System.IO.Compression.ZipArchiveEntry Entry, string Destination)>();
                foreach (var e in zip.Entries)
                {
                    string name = e.FullName.Replace('\\', '/');
                    bool unsafeName = name.StartsWith('/') || (name.Length > 1 && name[1] == ':')
                        || name.Split('/').Any(part => part == "..");
                    string dest = unsafeName ? "" : Path.GetFullPath(Path.Combine(root, name));
                    if (unsafeName || !(dest + Path.DirectorySeparatorChar).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                        throw new ModelStoreException($"{file.Name} for the model was not installed: the archive contains \"{e.FullName}\", which would be written outside the model folder.");
                    plan.Add((e, dest));
                }
                foreach (var (e, dest) in plan)
                {
                    ct.ThrowIfCancellationRequested();
                    if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) { Directory.CreateDirectory(dest); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    await using var input = e.Open();
                    await using var output = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);
                    await input.CopyToAsync(output, ct).ConfigureAwait(false);
                }
            }
            catch (InvalidDataException ex)
            {
                throw new ModelStoreException($"{file.Name} was not installed: the downloaded archive is not a valid zip file ({ex.Message}).", ex);
            }

            var top = Directory.GetFileSystemEntries(staging);
            string source = top.Length == 1 && Directory.Exists(top[0]) && string.Equals(Path.GetFileName(top[0]), file.Name, StringComparison.Ordinal)
                ? top[0]
                : staging;
            if (!Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Any())
                throw new ModelStoreException($"{file.Name} was not installed: the archive holds no files.");

            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            Directory.Move(source, target);
            string tree = await TreeHash.ComputeAsync(target, ct).ConfigureAwait(false);
            await WriteAtomicAsync(Path.Combine(modelDir, file.TreeHashFileName), tree + "\n", ct).ConfigureAwait(false);
        }
        catch
        {
            if (Directory.Exists(target) && !File.Exists(Path.Combine(modelDir, file.TreeHashFileName))) Directory.Delete(target, recursive: true);
            throw;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    // ---------------------------------------------------------------- remove, verify

    /// <summary>Deletes a model's folder, including an unfinished download. Returns false when there was nothing to delete.</summary>
    public async Task<bool> RemoveAsync(string id, CancellationToken ct = default)
    {
        string dir = ModelDirectory(id);
        var gate = _locks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!Directory.Exists(dir)) return false;
            Directory.Delete(dir, recursive: true);
            _logger.LogInformation("Removed model {Model}.", id);
            return true;
        }
        finally { gate.Release(); }
    }

    /// <summary>Hashes every file of an installed model against the manifest.</summary>
    public async Task<ModelVerifyResult> VerifyAsync(string id, CancellationToken ct = default)
    {
        var entry = await RequireEntryAsync(id, ct).ConfigureAwait(false);
        var problems = new List<string>();
        foreach (var file in entry.Files)
        {
            string path = FilePath(entry, file);
            if (file.IsDirectory)
            {
                string hashFile = Path.Combine(ModelDirectory(entry.Id), file.TreeHashFileName);
                if (!Directory.Exists(path)) { problems.Add($"{file.Name} is missing."); continue; }
                if (!File.Exists(hashFile)) { problems.Add($"{file.TreeHashFileName} is missing, so {file.Name} cannot be checked."); continue; }
                string expected = (await File.ReadAllTextAsync(hashFile, ct).ConfigureAwait(false)).Trim();
                string tree = await TreeHash.ComputeAsync(path, ct).ConfigureAwait(false);
                if (!string.Equals(tree, expected, StringComparison.OrdinalIgnoreCase)) problems.Add($"{file.Name} has changed since it was installed (its files do not match the saved hash).");
                else if (file.Build is { } build && !string.Equals(tree, build.TreeSha256, StringComparison.OrdinalIgnoreCase))
                    problems.Add($"{file.Name} is not the model the manifest describes (its tree hash differs); set it up again.");
                continue;
            }
            if (!File.Exists(path)) { problems.Add($"{file.Name} is missing."); continue; }
            long length = new FileInfo(path).Length;
            if (file.Size > 0 && length != file.Size) { problems.Add($"{file.Name} is {length} bytes, expected {file.Size}."); continue; }
            string actual = await HashFileAsync(path, ct).ConfigureAwait(false);
            if (!string.Equals(actual, file.Sha256, StringComparison.OrdinalIgnoreCase)) problems.Add($"{file.Name} does not match its SHA-256.");
        }
        return new ModelVerifyResult(problems.Count == 0, problems);
    }

    // ---------------------------------------------------------------- helpers

    private async Task<ModelEntry> RequireEntryAsync(string id, CancellationToken ct)
    {
        if (!ModelManifestParser.IsSafeModelId(id)) throw new ModelStoreException($"\"{id}\" is not a valid model id.");
        var manifest = (await LoadManifestAsync(ct).ConfigureAwait(false)).Manifest;
        return manifest.Find(id) ?? throw new ModelStoreException($"The model manifest has no model called \"{id}\".");
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    private async Task WriteAtomicAsync(string path, string content, CancellationToken ct)
    {
        string temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(temp, content, ct).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    /// <summary>Releases the private HTTP client, if the store made one.</summary>
    public void Dispose()
    {
        if (OwnsHttp && _http.IsValueCreated) _http.Value.Dispose();
        foreach (var gate in _locks.Values) gate.Dispose();
    }
}
