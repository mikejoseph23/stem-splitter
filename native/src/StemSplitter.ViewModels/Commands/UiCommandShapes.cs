using System.Text.Json.Serialization;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels.Commands;

// The argument and result shapes the view models send and read over ICommandBus. M11 owns the catalog and the real
// records; these are the UI's expectation of them, written down so M11 can match them (or M14 can map). Every name is
// camelCase on the wire. Commands marked "addition" are not in the plan's catalog yet; see the M13 summary.

/// <summary>Command names, exactly as in the catalog.</summary>
public static class UiCommandNames
{
    public const string Load = "load";
    public const string Play = "play";
    public const string Pause = "pause";
    public const string Seek = "seek";
    public const string LoopSet = "loop.set";
    public const string LoopToggle = "loop.toggle";
    public const string LoopClear = "loop.clear";
    public const string LoopBars = "loop.bars";
    public const string LoopShift = "loop.shift";
    public const string LoopScale = "loop.scale";
    public const string CountInSet = "countin.set";
    public const string TempoTap = "tempo.tap";
    public const string TempoClear = "tempo.clear";
    public const string TempoSet = "tempo.set";
    public const string TempoGrid = "tempo.grid";
    public const string StemGain = "stem.gain";
    public const string StemMute = "stem.mute";
    public const string StemSolo = "stem.solo";
    public const string MasterGain = "master.gain";
    public const string MixerReset = "mixer.reset";
    public const string SoloOthers = "solo.others";
    public const string PlaybackSpeed = "playback.speed";
    public const string PlaybackTranspose = "playback.transpose";
    public const string TrainerSet = "trainer.set";
    public const string TrainerStop = "trainer.stop";
    public const string LibraryList = "library.list";
    public const string LibraryInfo = "library.info";
    public const string LibraryDelete = "library.delete";
    public const string LibraryKeep = "library.keep";
    public const string LibraryShare = "library.share";
    public const string AppsList = "apps.list";
    public const string AppsRemove = "apps.remove";
    public const string ModelsInstall = "models.install";
    public const string ModelsList = "models.list";
    public const string Doctor = "doctor";
    public const string DevicesList = "devices.list";
    public const string CaptureSources = "capture.sources";
    public const string CaptureStart = "capture.start";
    public const string CaptureStop = "capture.stop";
    public const string MonitorSet = "monitor.set";
    public const string RecordStart = "record.start";
    public const string RecordStop = "record.stop";

    /// <summary>Addition: read the user settings the settings sheet shows.</summary>
    public const string SettingsGet = "settings.get";

    /// <summary>Addition: change user settings (only the fields given).</summary>
    public const string SettingsSet = "settings.set";

    /// <summary>Addition: show a file in Finder (or the OS file manager) through <c>IShellIntegration</c>.</summary>
    public const string ShellReveal = "shell.reveal";

    /// <summary>Addition: show the OS permission prompt for system audio or the microphone.</summary>
    public const string PermissionsRequest = "permissions.request";

    /// <summary>Measure this machine (Help > Run Benchmark; the same command as <c>stem-splitter bench</c>).</summary>
    public const string Bench = "bench";

    /// <summary>Write a finished track's stems to files (File > Export Stems…; the same command as <c>stem-splitter export</c>).</summary>
    public const string Export = "export";
}

/// <summary><c>export</c>: the folder written and its files, in stem order.</summary>
public sealed record ExportFilesResult(string TrackId, string Title, string OutputDir, IReadOnlyList<string> Files);

/// <summary><c>bench</c>, as the benchmark window reads it: only the short report and its message (M23).</summary>
public sealed record BenchShareResult(StemSplitter.Core.Hardware.BenchmarkShareMessage? Share);

// ---- results ----

/// <summary><c>library.list</c>: every track, most recently used first, and one sentence when something is wrong with the library.</summary>
public sealed record LibraryListResult(IReadOnlyList<TrackInfo> Tracks, string? Notice = null, LibrarySpaceInfo? Space = null);

/// <summary>What the songs use on disk, in bytes; only the songs that are not kept count towards the limit.</summary>
public sealed record LibrarySpaceInfo(long KeptBytes, long OtherBytes, long MaxBytes);

/// <summary><c>library.share</c>: whether the songs are shared with Play Music Online, and how far the move is. The words are <c>LibraryShareResult</c>'s.</summary>
public sealed record SharingInfo(string Status, string Folder, int Songs = 0, long Bytes = 0, bool Restarts = false,
    int MoveTotal = 0, int MoveDone = 0, bool Moving = false, int Waiting = 0);

/// <summary>One app that may ask for splits.</summary>
public sealed record AllowedAppInfo(string Id, string Name, DateTimeOffset Allowed);

/// <summary><c>apps.list</c>.</summary>
public sealed record AppsListResult(IReadOnlyList<AllowedAppInfo> Apps);

/// <summary>The waveform overview of a track's mix (as <c>peaks.json</c>).</summary>
public sealed record PeaksData(int Buckets, IReadOnlyList<float> Min, IReadOnlyList<float> Max);

/// <summary><c>library.info</c>: the track and, when asked for, its peaks.</summary>
public sealed record LibraryInfoResult(TrackInfo Track, PeaksData? Peaks);

/// <summary>One check in <c>doctor</c>.</summary>
/// <param name="Ok">True when nothing needs doing.</param>
/// <param name="Summary">One sentence: what was found.</param>
/// <param name="Fix">When not ok, one sentence saying what to do, or null.</param>
/// <param name="FixCommand">A command the user can copy (a shell line), or null.</param>
/// <param name="Optional">True when the check failing is not a problem (ffmpeg, while the built-in decoder reads songs).</param>
public sealed record DoctorCheck(bool Ok, string Summary, string? Fix = null, string? FixCommand = null, bool Optional = false);

/// <summary><c>doctor</c>: what the first-run and settings sheets show.</summary>
/// <param name="Tier">The measured tier.</param>
/// <param name="TierSentence">The tier result in one sentence a user can read.</param>
/// <param name="Engine">Engine kind, such as "python" or the native route id.</param>
/// <param name="Model">The model check.</param>
/// <param name="ModelId">The model the app uses.</param>
/// <param name="FFmpeg">The ffmpeg check.</param>
/// <param name="Audio">The audio output check.</param>
/// <param name="Decoder">Which decoder opens songs and what the built-in one reads here, or null from an older host.</param>
public sealed record DoctorResult(
    HardwareTier Tier,
    string TierSentence,
    string Engine,
    DoctorCheck Model,
    string ModelId,
    DoctorCheck FFmpeg,
    DoctorCheck Audio,
    DoctorCheck? Decoder = null);

/// <summary>One audio device.</summary>
public sealed record DeviceInfo(string Id, string Name, bool IsDefault);

/// <summary><c>devices.list</c>.</summary>
public sealed record DevicesResult(IReadOnlyList<DeviceInfo> Devices);

/// <summary>A seam's capability, as the core's <c>Capability</c>.</summary>
public sealed record CapabilityInfo(bool Supported, string? Reason = null);

/// <summary>Something that can be captured.</summary>
/// <param name="Kind"><c>"app"</c>, <c>"system"</c> or <c>"input"</c>.</param>
/// <param name="Id">Stable id for <c>capture.start</c>.</param>
/// <param name="Name">What the user sees.</param>
/// <param name="Idle">True for an app that is open but not playing: capturing it waits for it to play.</param>
public sealed record CaptureSourceInfo(string Kind, string Id, string Name, bool Idle = false);

/// <summary><c>capture.sources</c>: targets, what is supported here, and the permission states.</summary>
/// <param name="Sources">Audible apps, System and input devices.</param>
/// <param name="App">Whether one-app capture works here.</param>
/// <param name="System">Whether whole-system capture works here.</param>
/// <param name="Input">Whether capture from an input device works here.</param>
/// <param name="SystemAudioPermission"><c>granted</c>, <c>denied</c>, <c>notDetermined</c>, <c>unknown</c> or <c>unsupported</c>.</param>
/// <param name="MicrophonePermission">As <paramref name="SystemAudioPermission"/>.</param>
/// <param name="TierRefusal">When the tier refuses live capture, the tier's sentence; otherwise null.</param>
public sealed record CaptureSourcesResult(
    IReadOnlyList<CaptureSourceInfo> Sources,
    CapabilityInfo App,
    CapabilityInfo System,
    CapabilityInfo Input,
    string SystemAudioPermission,
    string MicrophonePermission,
    string? TierRefusal = null);

/// <summary><c>capture.stop</c>.</summary>
/// <param name="Source">What was captured.</param>
/// <param name="SecondsCaptured">How much was captured.</param>
/// <param name="LateWindows">Model windows that were not separated in time.</param>
/// <param name="Kept">The library track the session became (it kept its stems), or null.</param>
/// <param name="RestoredTrack">The id of the file track that is open again, or null.</param>
public sealed record CaptureStopInfo(string Source, double SecondsCaptured, long LateWindows, TrackInfo? Kept, string? RestoredTrack);

/// <summary><c>record.start</c> and <c>record.stop</c>.</summary>
public sealed record RecordResult(string? Path);

/// <summary><c>settings.get</c> and <c>settings.set</c> (addition).</summary>
public sealed record UiSettings
{
    [JsonPropertyName("keepLiveStems")] public bool KeepLiveStems { get; init; }
    [JsonPropertyName("outputDevice")] public string? OutputDevice { get; init; }
    [JsonPropertyName("inputDevice")] public string? InputDevice { get; init; }

    /// <summary>False until the first-run sheet has been dismissed once.</summary>
    [JsonPropertyName("firstRunDone")] public bool FirstRunDone { get; init; }

    /// <summary>The display language code, or null when the app follows the system.</summary>
    [JsonPropertyName("language")] public string? Language { get; init; }

    /// <summary>Which decoder opens songs: <c>auto</c>, <c>builtin</c> or <c>ffmpeg</c>.</summary>
    [JsonPropertyName("decoder")] public string? Decoder { get; init; }

    /// <summary>What loop edges snap to: <c>beat</c>, <c>bar</c> or <c>off</c>; null from an older host.</summary>
    [JsonPropertyName("loopSnap")] public string? LoopSnap { get; init; }

    /// <summary>The speed trainer's rules as last used (the sheet opens on them); null from an older host.</summary>
    [JsonPropertyName("trainer")] public UiTrainerPlan? Trainer { get; init; }
}

/// <summary>The speed trainer's rules (the core's <c>SpeedTrainerPlan</c>): percentages, and passes at each speed.</summary>
public sealed record UiTrainerPlan(
    [property: JsonPropertyName("start")] int Start,
    [property: JsonPropertyName("step")] int Step,
    [property: JsonPropertyName("every")] int Every,
    [property: JsonPropertyName("target")] int Target);

/// <summary>
/// <c>tempo.grid</c>: the open track's grid in effect. Beats in seconds, ascending; <see cref="Bars"/> are indices into
/// them where bars start; <see cref="Usable"/> lists where the grid is trusted as <c>[from, to]</c> pairs in seconds.
/// </summary>
public sealed record UiTempoGrid(
    double? Bpm,
    double Confidence,
    int BeatsPerBar,
    long Revision,
    IReadOnlyList<double> Beats,
    IReadOnlyList<int> Bars,
    int? BarStartIndex,
    IReadOnlyList<IReadOnlyList<double>> Usable);
