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
/// <c>countIn.tempos</c> (a tempo per track id, written by 2.0; read, and moved to <c>tempo.tracks</c> the first time a
/// track's entry is written), <c>tempo.tracks</c> (the user's correction of each track's beat grid by track id:
/// <c>{bpm?, anchorSeconds?, factor?, nudgeMs?, barStartSeconds?, beatsPerBar?, loop?: {start, end}}</c>, see
/// <see cref="Tempo.TrackTempo"/>; <c>loop</c> is the last loop set on the track, in seconds; defaults are left out, and
/// keys this version does not know are kept), <c>loop.snap</c> (what loop edges snap to: <c>off</c>, <c>beat</c> or
/// <c>bar</c>; default <c>beat</c>), <c>trainer.start</c>, <c>trainer.step</c>, <c>trainer.every</c> and
/// <c>trainer.target</c> (the speed trainer's rules in percent and passes, as last started; defaults 70, 5, 2, 100), <c>ui.language</c>, <c>models.manifestUrl</c>, <c>engine.python.path</c>, <c>developer</c> (set by hand), <c>api.apps</c> (which apps
/// may use the local API, <see cref="LocalApi.ApprovedApps"/>), and <c>tierCalibration</c> (written by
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

    /// <summary>An object of beat-grid corrections by track id (<see cref="Tempo.TrackTempo"/>); the library's files are not touched.</summary>
    public const string TempoTracksKey = "tempo.tracks";

    /// <summary>What loop edges snap to when a command does not say: <c>off</c>, <c>beat</c> (the default) or <c>bar</c>.</summary>
    public const string LoopSnapKey = "loop.snap";

    /// <summary>The speed trainer's first speed in percent (default 70); saved when the trainer starts.</summary>
    public const string TrainerStartKey = "trainer.start";

    /// <summary>The speed trainer's step in percent (default 5).</summary>
    public const string TrainerStepKey = "trainer.step";

    /// <summary>How many passes the speed trainer plays at each speed (default 2).</summary>
    public const string TrainerEveryKey = "trainer.every";

    /// <summary>The speed trainer's target speed in percent (default 100).</summary>
    public const string TrainerTargetKey = "trainer.target";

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

    /// <summary>What loop edges snap to when a command does not say. Anything missing or unreadable is <see cref="Player.LoopSnap.Beat"/>.</summary>
    public Player.LoopSnap LoopSnap
    {
        get => Player.LoopSnapNames.TryParse(GetString(LoopSnapKey), out var snap) ? snap : Player.LoopSnap.Beat;
        set => SetNode(LoopSnapKey, value == Player.LoopSnap.Beat ? null : JsonValue.Create(Player.LoopSnapNames.Of(value)));
    }

    /// <summary>
    /// The speed trainer's rules as last started (or saved by <c>trainer.set --on false</c>): <c>trainer.start</c>,
    /// <c>trainer.step</c>, <c>trainer.every</c> and <c>trainer.target</c>. A value that is missing or unreadable is its
    /// default (<see cref="Player.SpeedTrainerPlan.Default"/>); one the trainer would refuse is left for it to refuse.
    /// </summary>
    public Player.SpeedTrainerPlan TrainerPlan
    {
        get
        {
            var d = Player.SpeedTrainerPlan.Default;
            return new Player.SpeedTrainerPlan(GetInt(TrainerStartKey) ?? d.Start, GetInt(TrainerStepKey) ?? d.Step,
                GetInt(TrainerEveryKey) ?? d.Every, GetInt(TrainerTargetKey) ?? d.Target);
        }
        set
        {
            SetNode(TrainerStartKey, JsonValue.Create(value.Start));
            SetNode(TrainerStepKey, JsonValue.Create(value.Step));
            SetNode(TrainerEveryKey, JsonValue.Create(value.Every));
            SetNode(TrainerTargetKey, JsonValue.Create(value.Target));
        }
    }

    /// <summary>The manual tempo saved for a track (beats per minute, before any factor), or null.</summary>
    public double? TrackTempo(string trackId) => TrackTempoOf(trackId).Bpm;

    /// <summary>
    /// The correction saved for a track: its <c>tempo.tracks</c> entry, else a tempo saved by 2.0 in
    /// <c>countIn.tempos</c> (a tempo with no anchor), else <see cref="Tempo.TrackTempo.None"/>. Values out of range read
    /// as their defaults.
    /// </summary>
    public Tempo.TrackTempo TrackTempoOf(string trackId)
    {
        if (GetNode(TempoTracksKey) is JsonObject tracks && tracks[trackId] is JsonObject entry) return ParseTrackTempo(entry);
        if (GetNode(CountInTemposKey) is JsonObject old && old[trackId] is JsonValue v && v.TryGetValue<double>(out double b) && Player.CountInMath.IsValidBpm(b))
            return new Tempo.TrackTempo(Bpm: b);
        return Tempo.TrackTempo.None;
    }

    /// <summary>Saves a track's manual tempo, keeping the rest of its correction (kept in the settings file, not in the library).</summary>
    public void SetTrackTempo(string trackId, double bpm) => SetTrackTempo(trackId, TrackTempoOf(trackId) with { Bpm = bpm });

    /// <summary>
    /// Saves a track's correction in <c>tempo.tracks</c>, leaving out the defaults and keeping the saved loop (written by
    /// <see cref="SetTrackLoop"/>; <see cref="Tempo.TrackTempo.Loop"/> is ignored here) and any key of the entry this
    /// version does not know; moves a 2.0 entry out of <c>countIn.tempos</c>. A correction with nothing set removes the
    /// fields it owns.
    /// </summary>
    public void SetTrackTempo(string trackId, Tempo.TrackTempo tempo)
    {
        var tracks = GetNode(TempoTracksKey) as JsonObject ?? new JsonObject();
        var entry = tracks[trackId] as JsonObject ?? new JsonObject();
        tracks.Remove(trackId);
        Put(entry, "bpm", tempo.Bpm);
        Put(entry, "anchorSeconds", tempo.AnchorSeconds);
        Put(entry, "factor", tempo.Factor == 1 ? null : tempo.Factor);
        Put(entry, "nudgeMs", tempo.NudgeMs == 0 ? null : tempo.NudgeMs);
        Put(entry, "barStartSeconds", tempo.BarStartSeconds);
        Put(entry, "beatsPerBar", tempo.BeatsPerBar == Tempo.TrackTempo.DefaultBeatsPerBar ? null : tempo.BeatsPerBar);
        if (entry.Count > 0) tracks[trackId] = entry;
        SetNode(TempoTracksKey, tracks.Count > 0 ? tracks : null);
        RemoveFrom(CountInTemposKey, trackId);

        static void Put(JsonObject entry, string key, double? value)
        {
            if (value is { } v) entry[key] = JsonValue.Create(v);
            else entry.Remove(key);
        }
    }

    /// <summary>
    /// Saves the last loop set on a track (<see cref="Tempo.TrackTempo.Loop"/>) in its <c>tempo.tracks</c> entry, or
    /// removes it (null); the correction and other keys of the entry are not touched.
    /// </summary>
    public void SetTrackLoop(string trackId, Tempo.SavedLoop? loop)
    {
        var tracks = GetNode(TempoTracksKey) as JsonObject ?? new JsonObject();
        var entry = tracks[trackId] as JsonObject ?? new JsonObject();
        if (loop is null && !entry.ContainsKey("loop")) return;
        tracks.Remove(trackId);
        if (loop is { } l) entry["loop"] = new JsonObject { ["start"] = l.Start, ["end"] = l.End };
        else entry.Remove("loop");
        if (entry.Count > 0) tracks[trackId] = entry;
        SetNode(TempoTracksKey, tracks.Count > 0 ? tracks : null);
    }

    /// <summary>Forgets a track's correction (the grid goes back to the detected one); its saved loop and other keys of its entry stay.</summary>
    public void RemoveTrackTempo(string trackId)
    {
        if (GetNode(TempoTracksKey) is JsonObject tracks && tracks.ContainsKey(trackId)) SetTrackTempo(trackId, Tempo.TrackTempo.None);
        else RemoveFrom(CountInTemposKey, trackId);
    }

    /// <summary>Forgets everything kept for a track's tempo (its whole <c>tempo.tracks</c> entry and any 2.0 entry): the track was deleted.</summary>
    public void ForgetTrackTempo(string trackId)
    {
        RemoveFrom(TempoTracksKey, trackId);
        RemoveFrom(CountInTemposKey, trackId);
    }

    /// <summary>Every track id with a tempo entry, in <c>tempo.tracks</c> or <c>countIn.tempos</c>.</summary>
    public IReadOnlyList<string> TrackTempoIds()
    {
        var ids = new List<string>();
        foreach (string key in new[] { TempoTracksKey, CountInTemposKey })
            if (GetNode(key) is JsonObject entries)
                foreach (var e in entries)
                    if (!ids.Contains(e.Key)) ids.Add(e.Key);
        return ids;
    }

    /// <summary>
    /// Drops the tempo entries of tracks that are no longer in the library (deleted or evicted, perhaps by the other
    /// version): those for which <paramref name="inLibrary"/> is false. The caller skips this when the library is empty,
    /// which more likely means the cache folder moved or is not mounted than that every track went. Returns how many
    /// entries went.
    /// </summary>
    public int PruneTrackTempos(Func<string, bool> inLibrary)
    {
        int removed = 0;
        foreach (string key in new[] { TempoTracksKey, CountInTemposKey })
        {
            if (GetNode(key) is not JsonObject entries) continue;
            var gone = entries.Select(e => e.Key).Where(id => !inLibrary(id)).ToList();
            if (gone.Count == 0) continue;
            foreach (string id in gone) entries.Remove(id);
            SetNode(key, entries.Count > 0 ? entries : null);
            removed += gone.Count;
        }
        return removed;
    }

    private void RemoveFrom(string key, string trackId)
    {
        if (GetNode(key) is not JsonObject entries || !entries.ContainsKey(trackId)) return;
        entries.Remove(trackId);
        SetNode(key, entries.Count > 0 ? entries : null);
    }

    private static Tempo.TrackTempo ParseTrackTempo(JsonObject entry)
    {
        double? bpm = Num(entry, "bpm") is { } b && Player.CountInMath.IsValidBpm(b) ? b : null;
        double? anchor = Num(entry, "anchorSeconds") is { } a && a >= 0 ? a : null;
        double factor = Num(entry, "factor") is { } f && Tempo.TrackTempo.IsValidFactor(f) ? f : 1;
        double nudge = Num(entry, "nudgeMs") is { } n ? Math.Clamp(n, -Tempo.TrackTempo.MaxNudgeMs, Tempo.TrackTempo.MaxNudgeMs) : 0;
        double? barStart = Num(entry, "barStartSeconds") is { } s && s >= 0 ? s : null;
        int beatsPerBar = Num(entry, "beatsPerBar") is { } c && c == Math.Floor(c) && Tempo.TrackTempo.IsValidBeatsPerBar((int)c) ? (int)c : Tempo.TrackTempo.DefaultBeatsPerBar;
        Tempo.SavedLoop? loop = entry["loop"] is JsonObject l && Num(l, "start") is { } ls && Num(l, "end") is { } le && ls >= 0 && le > ls
            ? new Tempo.SavedLoop(ls, le) : null;
        return new Tempo.TrackTempo(bpm, anchor, factor, nudge, barStart, beatsPerBar, loop);

        static double? Num(JsonObject o, string key) =>
            o[key] is JsonValue v && v.TryGetValue<double>(out double d) && double.IsFinite(d) ? d : null;
    }

    /// <summary>The saved mixer (see <see cref="MixerLogic.RestoreMix"/>), or null when nothing was saved.</summary>
    public JsonNode? SavedMixer => GetNode(MixerKey);

    /// <summary>Saves the mixer.</summary>
    public void SaveMixer(JsonNode mixer) => SetNode(MixerKey, mixer);

    private string? GetString(string key) =>
        GetNode(key) is JsonValue v && v.TryGetValue<string>(out string? s) && !string.IsNullOrEmpty(s) ? s : null;

    private int? GetInt(string key) =>
        GetNode(key) is JsonValue v && v.TryGetValue<int>(out int n) ? n : null;

    private bool GetBool(string key) =>
        GetNode(key) is JsonValue v && v.TryGetValue<bool>(out bool b) && b;
}
