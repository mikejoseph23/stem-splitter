using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Mixer;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Settings;

/// <summary>Tuning for <see cref="SettingsStore"/>.</summary>
public sealed record SettingsStoreOptions
{
    /// <summary>
    /// How long after a change the file is written. Fader drags change the mixer many times a second, so changes made
    /// through <see cref="SettingsStore.SetNode"/> are gathered and written once. <see cref="TimeSpan.Zero"/> writes at
    /// once. <see cref="SettingsStore.Flush"/> and <see cref="SettingsStore.Dispose"/> always write what is waiting.
    /// </summary>
    public TimeSpan FlushDelay { get; init; } = TimeSpan.FromMilliseconds(250);
}

/// <summary>
/// <c>settings.json</c> under the data root: the one place the app keeps what the user chose. Keys are dotted paths into
/// one JSON object (<c>live.keepStems</c> is <c>{"live": {"keepStems": …}}</c>). Every key this class does not know is
/// kept exactly as it was, so a newer or older version of the app, or another process, does not lose its settings.
/// </summary>
/// <remarks>
/// <para>Reading looks at the file each time (it is small), so a change another process wrote shows up. Writing changes
/// only the keys that were set, applied to a fresh read of the file, then replaces the file atomically (a temp file in
/// the same folder, then a rename). A file that is not valid JSON, or not an object, is never overwritten: reads see
/// nothing and a write fails with a <see cref="SettingsFileException"/> (changes made through <see cref="SetNode"/>
/// stay waiting and are logged).</para>
/// <para>Keys: <c>mixer</c> (saved fader state by stem name, global and last used), <c>outputDevice</c>,
/// <c>inputDevice</c> (an id; missing means the system default), <c>live.keepStems</c> (default false),
/// <c>firstRunDone</c>, <c>soloOthersDb</c> (soft solo, default -60, off), <c>decoder</c> (<c>auto</c>, <c>builtin</c> or <c>ffmpeg</c>), <c>countIn.on</c>, <c>countIn.beats</c>, <c>countIn.bpm</c>, <c>countIn.fromLoopStart</c> and
/// <c>countIn.tempos</c> (a tempo per track id), <c>ui.language</c>, <c>models.manifestUrl</c>, <c>engine.python.path</c>, <c>developer</c> (set by hand), and <c>tierCalibration</c> (written by
/// <see cref="TierCalibrationStore"/>).</para>
/// </remarks>
public sealed class SettingsStore : IDisposable
{
    /// <summary>The mixer key.</summary>
    public const string MixerKey = "mixer";

    /// <summary>The output device key.</summary>
    public const string OutputDeviceKey = "outputDevice";

    /// <summary>The input device key.</summary>
    public const string InputDeviceKey = "inputDevice";

    /// <summary>Whether a live session's stems are kept in the library.</summary>
    public const string KeepLiveStemsKey = "live.keepStems";

    /// <summary>Whether the first-run sheet has been dismissed once.</summary>
    public const string FirstRunDoneKey = "firstRunDone";

    /// <summary>A model manifest URL, overriding the default.</summary>
    public const string ManifestUrlKey = "models.manifestUrl";

    /// <summary>The Python interpreter for the sidecar engine.</summary>
    public const string PythonPathKey = "engine.python.path";

    /// <summary>The app's display language (a code from <see cref="Localization.UiLanguages"/>); missing means the system's.</summary>
    public const string LanguageKey = "ui.language";

    /// <summary>Which decoder opens songs: <c>auto</c> (the default), <c>builtin</c> or <c>ffmpeg</c> (<see cref="Audio.DecoderMode"/>).</summary>
    public const string DecoderKey = "decoder";

    /// <summary>Soft solo: dB under their fader for the stems that are not soloed (-60, the default, is off).</summary>
    public const string SoloOthersKey = "soloOthersDb";

    /// <summary>Whether pressing play counts in first.</summary>
    public const string CountInOnKey = "countIn.on";

    /// <summary>How many clicks the count-in has.</summary>
    public const string CountInBeatsKey = "countIn.beats";

    /// <summary>The tempo for a track that has none of its own (beats per minute).</summary>
    public const string CountInBpmKey = "countIn.bpm";

    /// <summary>Whether play starts from the loop's start when the playhead is inside a loop that is on.</summary>
    public const string CountInFromLoopStartKey = "countIn.fromLoopStart";

    /// <summary>An object of tapped or typed tempos by track id (beats per minute), each overriding the detected tempo; the library's files are not touched.</summary>
    public const string CountInTemposKey = "countIn.tempos";

    private readonly string _path;
    private readonly SettingsStoreOptions _options;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private readonly List<(string Path, JsonNode? Value)> _pending = new();
    private Timer? _timer;
    private bool _disposed;

    /// <summary>Builds the store for <see cref="IAppPaths.SettingsFile"/>. Nothing is read until it is asked.</summary>
    public SettingsStore(IAppPaths paths, SettingsStoreOptions? options = null, ILogger<SettingsStore>? logger = null)
    {
        _path = paths.SettingsFile;
        _options = options ?? new SettingsStoreOptions();
        _log = logger ?? NullLogger<SettingsStore>.Instance;
    }

    /// <summary>The file this store reads and writes.</summary>
    public string FilePath => _path;

    /// <summary>Raised (on the thread that made the change) with the key after it was set, before it is written.</summary>
    public event Action<string>? Changed;

    // ----------------------------------------------------------------------------------- generic access

    /// <summary>
    /// The value at a dotted <paramref name="path"/> (a copy), including changes still waiting to be written; null when
    /// there is none or the file cannot be read.
    /// </summary>
    public JsonNode? GetNode(string path)
    {
        lock (_gate)
        {
            JsonObject root;
            try { root = LoadRoot() ?? new JsonObject(); }
            catch (SettingsFileException ex)
            {
                _log.LogWarning(ex, "settings could not be read");
                root = new JsonObject();
            }
            foreach (var (p, v) in _pending) Apply(root, p, v);
            return Navigate(root, path)?.DeepClone();
        }
    }

    /// <summary>
    /// Sets the value at a dotted <paramref name="path"/>; null removes the key. The file is written after
    /// <see cref="SettingsStoreOptions.FlushDelay"/>. Other keys are not touched.
    /// </summary>
    public void SetNode(string path, JsonNode? value)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // A later value for the same key replaces the earlier one: a fader drag must not pile up changes while the
            // file cannot be written.
            _pending.RemoveAll(p => p.Path == path);
            _pending.Add((path, value?.DeepClone()));
            if (_options.FlushDelay <= TimeSpan.Zero) TryFlushLocked();
            else _timer ??= new Timer(_ => TimerFlush(), null, _options.FlushDelay, Timeout.InfiniteTimeSpan);
        }
        Changed?.Invoke(path);
    }

    /// <summary>
    /// Sets the value and writes the file now, with anything else that was waiting.
    /// </summary>
    /// <exception cref="SettingsFileException">The file cannot be read as JSON or written; nothing is changed on disk.</exception>
    public void WriteNow(string path, JsonNode? value)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _pending.Add((path, value?.DeepClone()));
            try { FlushLocked(); }
            catch (SettingsFileException)
            {
                _pending.RemoveAt(_pending.Count - 1); // the caller was told it failed; do not retry it behind their back
                throw;
            }
        }
        Changed?.Invoke(path);
    }

    /// <summary>Writes whatever is waiting.</summary>
    /// <exception cref="SettingsFileException">The file cannot be read as JSON or written.</exception>
    public void Flush()
    {
        lock (_gate) FlushLocked();
    }

    /// <summary>Writes what is waiting. A failure is logged, not thrown.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            TryFlushLocked();
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }
    }

    private void TimerFlush()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            if (!_disposed) TryFlushLocked();
        }
    }

    private void TryFlushLocked()
    {
        try { FlushLocked(); }
        catch (SettingsFileException ex) { _log.LogWarning(ex, "settings could not be saved; the changes stay in memory"); }
    }

    private void FlushLocked()
    {
        if (_pending.Count == 0) return;
        var root = LoadRoot() ?? new JsonObject();
        foreach (var (p, v) in _pending) Apply(root, p, v);

        string dir = Path.GetDirectoryName(_path)!;
        string temp = Path.Combine(dir, $"{Path.GetFileName(_path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SettingsFileException(CoreText.Format("Settings.SaveFailed", _path, ex.Message), ex);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
        _pending.Clear();
    }

    private JsonObject? LoadRoot()
    {
        if (!File.Exists(_path)) return null;
        try
        {
            string text = File.ReadAllText(_path);
            if (string.IsNullOrWhiteSpace(text)) return new JsonObject();
            return JsonNode.Parse(text) as JsonObject
                ?? throw new SettingsFileException(CoreText.Format("Settings.NotObject", _path));
        }
        catch (JsonException ex) { throw new SettingsFileException(CoreText.Format("Settings.NotJson", _path, ex.Message), ex); }
        catch (IOException ex) { throw new SettingsFileException(CoreText.Format("Settings.ReadFailed", _path, ex.Message), ex); }
    }

    private static JsonNode? Navigate(JsonObject root, string path)
    {
        JsonNode? node = root;
        foreach (string part in path.Split('.'))
        {
            if (node is not JsonObject obj || !obj.TryGetPropertyValue(part, out node)) return null;
        }
        return node;
    }

    private static void Apply(JsonObject root, string path, JsonNode? value)
    {
        string[] parts = path.Split('.');
        var obj = root;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (obj[parts[i]] is not JsonObject next)
            {
                if (value is null) return; // removing a key under a parent that is not there
                next = new JsonObject();
                obj[parts[i]] = next;
            }
            obj = next;
        }
        string leaf = parts[^1];
        if (value is null) obj.Remove(leaf);
        else obj[leaf] = value.DeepClone();
    }

    // ------------------------------------------------------------------------------------- typed access

    /// <summary>The output device id, or null for the system default.</summary>
    public string? OutputDevice
    {
        get => GetString(OutputDeviceKey);
        set => SetNode(OutputDeviceKey, string.IsNullOrEmpty(value) ? null : JsonValue.Create(value));
    }

    /// <summary>The input device id, or null for none.</summary>
    public string? InputDevice
    {
        get => GetString(InputDeviceKey);
        set => SetNode(InputDeviceKey, string.IsNullOrEmpty(value) ? null : JsonValue.Create(value));
    }

    /// <summary>
    /// The developer switch, read only (<c>"developer": true</c>, set by hand; <c>STEM_DEVELOPER=1</c> does the same for
    /// one launch): shows the Debug menu on macOS.
    /// </summary>
    public bool Developer => GetBool(DeveloperKey);

    /// <summary>The key of <see cref="Developer"/>.</summary>
    public const string DeveloperKey = "developer";

    /// <summary>True when <see cref="Developer"/> is set or <paramref name="env"/> has <c>STEM_DEVELOPER=1</c>.</summary>
    public bool DeveloperMode(Func<string, string?> env) => env("STEM_DEVELOPER") == "1" || Developer;

    /// <summary>Whether a live session's stems are kept in the library after it ends. Default false.</summary>
    public bool KeepLiveStems
    {
        get => GetBool(KeepLiveStemsKey);
        set => SetNode(KeepLiveStemsKey, JsonValue.Create(value));
    }

    /// <summary>False until the first-run sheet has been dismissed once.</summary>
    public bool FirstRunDone
    {
        get => GetBool(FirstRunDoneKey);
        set => SetNode(FirstRunDoneKey, JsonValue.Create(value));
    }

    /// <summary>The display language's code, or null to follow the system (the app reads it once, at launch).</summary>
    public string? Language
    {
        get => GetString(LanguageKey);
        set => SetNode(LanguageKey, string.IsNullOrEmpty(value) || string.Equals(value, Localization.UiLanguages.System, StringComparison.OrdinalIgnoreCase)
            ? null : JsonValue.Create(value));
    }

    /// <summary>Which decoder opens songs. Anything missing or unreadable is <see cref="Audio.DecoderMode.Auto"/>.</summary>
    public Audio.DecoderMode Decoder
    {
        get => Audio.DecoderNames.TryParse(GetString(DecoderKey), out var mode) ? mode : Audio.DecoderMode.Auto;
        set => SetNode(DecoderKey, value == Audio.DecoderMode.Auto ? null : JsonValue.Create(Audio.DecoderNames.Of(value)));
    }

    /// <summary>A model manifest URL (<c>https</c> or <c>file</c>), or null for the default.</summary>
    public string? ManifestUrl
    {
        get => GetString(ManifestUrlKey);
        set => SetNode(ManifestUrlKey, string.IsNullOrWhiteSpace(value) ? null : JsonValue.Create(value));
    }

    /// <summary>The Python interpreter the sidecar engine runs, or null to look for one.</summary>
    public string? PythonPath
    {
        get => GetString(PythonPathKey);
        set => SetNode(PythonPathKey, string.IsNullOrWhiteSpace(value) ? null : JsonValue.Create(value));
    }

    /// <summary>Soft solo: dB under their fader for the stems that are not soloed, -60 to 0. Default -60 (off).</summary>
    public double SoloOthersDb
    {
        get => GetNode(SoloOthersKey) is { } node ? MixerLogic.ClampSoloOthersDb(node) : MixerLogic.SoloOthersOff;
        set => SetNode(SoloOthersKey, JsonValue.Create(MixerLogic.ClampSoloOthersDb(value)));
    }

    /// <summary>Whether pressing play counts in first. Default false.</summary>
    public bool CountInOn
    {
        get => GetBool(CountInOnKey);
        set => SetNode(CountInOnKey, JsonValue.Create(value));
    }

    /// <summary>How many clicks the count-in has. Default 4.</summary>
    public int CountInBeats
    {
        get => GetNode(CountInBeatsKey) is JsonValue v && v.TryGetValue<int>(out int n) && n is >= Player.CountInMath.MinBeats and <= Player.CountInMath.MaxBeats
            ? n : Player.CountInMath.DefaultBeats;
        set => SetNode(CountInBeatsKey, JsonValue.Create(value));
    }

    /// <summary>The tempo of a track that has none of its own. Default 120.</summary>
    public double CountInBpm
    {
        get => GetNode(CountInBpmKey) is JsonValue v && v.TryGetValue<double>(out double b) && Player.CountInMath.IsValidBpm(b) ? b : Player.CountInMath.DefaultBpm;
        set => SetNode(CountInBpmKey, JsonValue.Create(value));
    }

    /// <summary>Whether play starts from the loop's start when the playhead is inside a loop that is on. Default true.</summary>
    public bool CountInFromLoopStart
    {
        get => GetNode(CountInFromLoopStartKey) is not JsonValue v || !v.TryGetValue<bool>(out bool b) || b;
        set => SetNode(CountInFromLoopStartKey, JsonValue.Create(value));
    }

    /// <summary>The tempo saved for a track, or null.</summary>
    public double? TrackTempo(string trackId) =>
        GetNode(CountInTemposKey) is JsonObject tempos && tempos[trackId] is JsonValue v && v.TryGetValue<double>(out double b) && Player.CountInMath.IsValidBpm(b) ? b : null;

    /// <summary>Saves a track's tempo (kept in the settings file, not in the library).</summary>
    public void SetTrackTempo(string trackId, double bpm)
    {
        var tempos = GetNode(CountInTemposKey) as JsonObject ?? new JsonObject();
        tempos[trackId] = JsonValue.Create(bpm);
        SetNode(CountInTemposKey, tempos);
    }

    /// <summary>Forgets a track's saved tempo (the count-in goes back to the detected one).</summary>
    public void RemoveTrackTempo(string trackId)
    {
        if (GetNode(CountInTemposKey) is not JsonObject tempos || !tempos.ContainsKey(trackId)) return;
        var copy = (JsonObject)tempos.DeepClone();
        copy.Remove(trackId);
        SetNode(CountInTemposKey, copy);
    }

    /// <summary>The saved mixer (see <see cref="MixerLogic.RestoreMix"/>), or null when nothing was saved.</summary>
    public JsonNode? SavedMixer => GetNode(MixerKey);

    /// <summary>Saves the mixer.</summary>
    public void SaveMixer(JsonNode mixer) => SetNode(MixerKey, mixer);

    private string? GetString(string key) =>
        GetNode(key) is JsonValue v && v.TryGetValue<string>(out string? s) && !string.IsNullOrEmpty(s) ? s : null;

    private bool GetBool(string key) =>
        GetNode(key) is JsonValue v && v.TryGetValue<bool>(out bool b) && b;
}
