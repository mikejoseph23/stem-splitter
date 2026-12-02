using System.Text.Json.Serialization;
using StemSplitter.Core.Hardware;

namespace StemSplitter.Core.Commands.Shapes;

// Argument and result records for every command (their own namespace: the view models define same-named shapes of their own, and a file that imports both must not clash), as plain records with JSON names (camelCase on the wire, the web
// contract's snake_case inside a track, as the UI reads it: UiCommandShapes.cs in ViewModels). The CLI builds its verbs
// from the CommandArg attributes on the argument properties, so a new command needs no CLI code.

/// <summary>
/// Describes how an argument property appears on the command line. A property with a <see cref="Position"/> is a
/// positional argument, any other is an option named after the property in kebab-case (<c>--output-dir</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class CommandArgAttribute : Attribute
{
    /// <summary>Builds the attribute with the help text shown for the argument.</summary>
    public CommandArgAttribute(string help) => Help = help;

    /// <summary>One short sentence for <c>--help</c>.</summary>
    public string Help { get; }

    /// <summary>Position of a positional argument (0, 1, ...), or -1 for an option.</summary>
    public int Position { get; init; } = -1;

    /// <summary>One-letter alias of an option (<c>o</c> for <c>-o</c>).</summary>
    public string? Short { get; init; }

    /// <summary>True when the command line must supply it.</summary>
    public bool Required { get; init; }

    /// <summary>True for a file or folder: the CLI sends an absolute path, relative to where the user typed it.</summary>
    public bool IsPath { get; init; }

    /// <summary>A value the CLI sends when the user gave none (shown in help).</summary>
    public string? Default { get; init; }

    /// <summary>The only values accepted, or null for any.</summary>
    public string[]? Choices { get; init; }
}

/// <summary>A command that takes no arguments.</summary>
public sealed record NoArgs;

/// <summary>A command with nothing to report beyond success.</summary>
public sealed record EmptyResult;

/// <summary>A track as the web contract's <c>TrackInfo</c> names it (what the UI reads), plus the library's kind and last-used time.</summary>
public sealed record TrackWire
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("title")] public string Title { get; init; } = "";
    [JsonPropertyName("model")] public string Model { get; init; } = "";
    [JsonPropertyName("sources")] public IReadOnlyList<string> Sources { get; init; } = [];
    [JsonPropertyName("samplerate")] public int SampleRate { get; init; }
    [JsonPropertyName("num_samples")] public long NumSamples { get; init; }
    [JsonPropertyName("duration")] public double Duration { get; init; }
    [JsonPropertyName("chunk_samples")] public int ChunkSamples { get; init; }
    [JsonPropertyName("num_chunks")] public int NumChunks { get; init; }
    [JsonPropertyName("chunks_ready")] public IReadOnlyList<bool> ChunksReady { get; init; } = [];
    [JsonPropertyName("complete")] public bool Complete { get; init; }

    /// <summary>Channels of the stems, as the web contract's <c>TrackInfo</c> sends it (2).</summary>
    [JsonPropertyName("channels")] public int Channels { get; init; } = 2;

    /// <summary><c>"file"</c> or <c>"capture"</c>.</summary>
    [JsonPropertyName("kind")] public string Kind { get; init; } = "file";

    /// <summary>When the track was last used (UTC), or null when unknown.</summary>
    [JsonPropertyName("used")] public DateTimeOffset? Used { get; init; }
}

/// <summary>The player state as <c>status</c> returns it: the core snapshot with the track in the web contract's shape.</summary>
public sealed record PlayerSnapshotWire
{
    public Player.PlayerMode Mode { get; init; }
    public Player.PlayerStatus Status { get; init; }
    public double Position { get; init; }
    public long PositionSamples { get; init; }
    public double Duration { get; init; }
    public TrackWire? Track { get; init; }
    public IReadOnlyList<bool> ChunksReady { get; init; } = [];
    public IReadOnlyList<Player.PlayerStem> Stems { get; init; } = [];
    public double MasterDb { get; init; }
    public HardwareTier Tier { get; init; }
    public Player.PlayerLive? Live { get; init; }
    public Player.PlayerMonitor Monitor { get; init; } = Player.PlayerMonitor.Off;
    public Player.PlayerRecording Recording { get; init; } = Player.PlayerRecording.Idle;
    public string? Error { get; init; }

    /// <summary>Audio dropouts since the player started (the device ran out of audio).</summary>
    public long Underruns { get; init; }
}

// ---------------------------------------------------------------------------------------------------- batch

/// <summary><c>split</c>: separate a file and write one file per stem.</summary>
public sealed record SplitArgs
{
    [CommandArg("The audio file to split (anything ffmpeg can read).", Position = 0, Required = true, IsPath = true)]
    public string? Input { get; init; }

    [CommandArg("Folder for the stems; a folder named after the file is made inside it.", Short = "o", IsPath = true, Default = "output")]
    public string? OutputDir { get; init; }

    [CommandArg("The model to use. Only the installed default is available today.", Short = "m")]
    public string? Model { get; init; }

    [CommandArg("Write MP3 files instead of WAV.")]
    public bool Mp3 { get; init; }
}

/// <summary><c>split</c> and <c>export</c>: what was written.</summary>
/// <param name="TrackId">The library track.</param>
/// <param name="Title">Its title.</param>
/// <param name="OutputDir">The folder the files are in.</param>
/// <param name="Files">The files written, one per stem.</param>
public sealed record SplitResult(string TrackId, string Title, string OutputDir, IReadOnlyList<string> Files);

/// <summary><c>export</c>: write the stems of a track already in the library.</summary>
public sealed record ExportArgs
{
    [CommandArg("The track id (see library list).", Position = 0, Required = true)]
    public string? Id { get; init; }

    [CommandArg("Folder for the stems; a folder named after the track is made inside it.", Short = "o", IsPath = true, Default = "output")]
    public string? OutputDir { get; init; }

    [CommandArg("Write MP3 files instead of WAV.")]
    public bool Mp3 { get; init; }

    [CommandArg("Only these stems (repeat for more); all of them when left out.")]
    public string[]? Stem { get; init; }
}

/// <summary><c>library.list</c>.</summary>
public sealed record LibraryListResult(IReadOnlyList<TrackWire> Tracks);

/// <summary><c>library.info</c>.</summary>
public sealed record LibraryInfoArgs
{
    [CommandArg("The track id.", Position = 0, Required = true)]
    public string? Id { get; init; }

    [CommandArg("Include the waveform overview.")]
    public bool Peaks { get; init; }
}

/// <summary>The waveform overview of a track's mix (as <c>peaks.json</c>).</summary>
public sealed record PeaksResult(int Buckets, IReadOnlyList<double> Min, IReadOnlyList<double> Max);

/// <summary><c>library.info</c>.</summary>
public sealed record LibraryInfoResult(TrackWire Track, PeaksResult? Peaks);

/// <summary>A command whose only argument is a track or model id.</summary>
public sealed record IdArgs
{
    [CommandArg("The id.", Position = 0, Required = true)]
    public string? Id { get; init; }
}

/// <summary><c>library.delete</c>.</summary>
public sealed record DeleteResult(string Id);

/// <summary>One model in <c>models.list</c>.</summary>
public sealed record ModelInfo(
    string Id,
    string Engine,
    IReadOnlyList<string> Sources,
    bool Installed,
    bool IsDefault,
    string? Reason,
    long DownloadBytes,
    long PartialBytes,
    string? License);

/// <summary><c>models.list</c>.</summary>
public sealed record ModelsListResult(IReadOnlyList<ModelInfo> Models, string ManifestSource, string? Warning);

/// <summary><c>models.install</c>.</summary>
public sealed record ModelsInstallResult(string Id, bool Installed, string Message);

/// <summary><c>bench</c>: measure the engine on this machine.</summary>
public sealed record BenchArgs
{
    [CommandArg("The model to measure (the default one when left out).", Short = "m")]
    public string? Model { get; init; }

    [CommandArg("Where to write the JSON report: a .json file, or a folder. Default: the bench folder in the data folder.", Short = "o", IsPath = true)]
    public string? Output { get; init; }

    [CommandArg("Length of the synthetic clip, in seconds.")]
    public double? Seconds { get; init; }

    [CommandArg("How many warm chunks to time.")]
    public int? Runs { get; init; }

    [CommandArg("Also write the short report a tester sends back (hardware and timing only) to this file.", IsPath = true)]
    public string? Report { get; init; }
}

/// <summary><c>bench</c>.</summary>
/// <param name="Report">The measurements.</param>
/// <param name="Path">The file the report was written to.</param>
/// <param name="Share">
/// The short report a tester sends (hardware and timing only), its plain words and the mail message; the app's Run
/// Benchmark window shows it. Added in M23.
/// </param>
/// <param name="SharePath">Where <c>--report</c> wrote the short report, or null.</param>
public sealed record BenchResult(BenchmarkReport Report, string Path, BenchmarkShareMessage? Share = null, string? SharePath = null);

/// <summary>One check in <c>doctor</c>.</summary>
/// <param name="Ok">True when nothing needs doing.</param>
/// <param name="Summary">One sentence: what was found.</param>
/// <param name="Fix">When not ok, one sentence saying what to do, or null.</param>
/// <param name="FixCommand">A command the user can copy (a shell line), or null.</param>
public sealed record DoctorCheck(bool Ok, string Summary, string? Fix = null, string? FixCommand = null);

/// <summary><c>doctor</c>: what the first-run and settings sheets show, plus the library and the control socket.</summary>
/// <param name="Tier">The measured tier (cpu until the machine has been measured).</param>
/// <param name="TierSentence">The tier result in one sentence a user can read.</param>
/// <param name="Engine">Engine kind, such as "python" or "coreml".</param>
/// <param name="Model">The model check.</param>
/// <param name="ModelId">The model the app uses.</param>
/// <param name="FFmpeg">The ffmpeg check.</param>
/// <param name="Audio">The audio output check.</param>
/// <param name="Library">The library folder.</param>
/// <param name="Socket">The control socket.</param>
/// <param name="Underruns">Audio dropouts since the running player started; 0 when this process has no player.</param>
public sealed record DoctorResult(
    HardwareTier Tier,
    string TierSentence,
    string Engine,
    DoctorCheck Model,
    string ModelId,
    [property: JsonPropertyName("ffmpeg")] DoctorCheck FFmpeg,
    DoctorCheck Audio,
    DoctorCheck Library,
    DoctorCheck Socket,
    long Underruns = 0);

// --------------------------------------------------------------------------------------------------- remote

/// <summary><c>levels</c>: the latest peaks, linear (1.0 is full scale).</summary>
public sealed record LevelsResult(IReadOnlyList<StemLevel> Stems, float Monitor, float Master);

/// <summary>One stem's peak in <c>levels</c>.</summary>
public sealed record StemLevel(string Name, float Peak);

/// <summary><c>load</c>: open a file, or a track already in the library.</summary>
public sealed record LoadArgs
{
    [CommandArg("An audio file to open.", Position = 0, IsPath = true)]
    public string? Path { get; init; }

    [CommandArg("Or the id of a track already in the library.")]
    public string? Id { get; init; }
}

/// <summary><c>load</c>.</summary>
public sealed record LoadResult(TrackWire Track);

/// <summary>What transport commands report.</summary>
/// <param name="Status">The player status after the command.</param>
/// <param name="Position">The playhead in seconds.</param>
public sealed record TransportResult(Player.PlayerStatus Status, double Position);

/// <summary><c>seek</c>.</summary>
public sealed record SeekArgs
{
    [CommandArg("Where to go, in seconds.", Position = 0, Required = true)]
    public double? Seconds { get; init; }
}

/// <summary><c>stem.gain</c>.</summary>
public sealed record StemGainArgs
{
    [CommandArg("The stem name (see status).", Position = 0, Required = true)]
    public string? Stem { get; init; }

    [CommandArg("Fader position in dB, +6 to -60 (-60 is silence).", Position = 1, Required = true)]
    public double? Db { get; init; }
}

/// <summary><c>stem.mute</c> and <c>stem.solo</c>.</summary>
public sealed record StemSwitchArgs
{
    [CommandArg("The stem name (see status).", Position = 0, Required = true)]
    public string? Stem { get; init; }

    [CommandArg("on or off.", Position = 1, Required = true)]
    public bool? On { get; init; }
}

/// <summary><c>master.gain</c>.</summary>
public sealed record MasterGainArgs
{
    [CommandArg("Master fader in dB, +6 to -60.", Position = 0, Required = true)]
    public double? Db { get; init; }
}

/// <summary>The mixer after a mixer command.</summary>
public sealed record MixerResult(IReadOnlyList<Player.PlayerStem> Stems, double MasterDb);

/// <summary><c>devices.list</c>.</summary>
public sealed record DevicesArgs
{
    [CommandArg("Which devices to list.", Choices = ["output", "input"], Default = "output")]
    public string? Kind { get; init; }
}

/// <summary>One audio device.</summary>
public sealed record DeviceInfo(string Id, string Name, bool IsDefault);

/// <summary><c>devices.list</c>.</summary>
public sealed record DevicesResult(IReadOnlyList<DeviceInfo> Devices);

/// <summary><c>settings.get</c> result and the shape <c>settings.set</c> returns.</summary>
public sealed record SettingsResult(bool KeepLiveStems, string? OutputDevice, string? InputDevice, bool FirstRunDone);

/// <summary><c>settings.set</c>: only the fields given are changed.</summary>
public sealed record SettingsSetArgs
{
    [CommandArg("Keep a live session's stems in the library (true or false).")]
    public bool? KeepLiveStems { get; init; }

    [CommandArg("The output device id (see devices list); an empty value means the system default.")]
    public string? OutputDevice { get; init; }

    [CommandArg("The input device id; an empty value means none.")]
    public string? InputDevice { get; init; }

    [CommandArg("Whether the first-run sheet has been dismissed (true or false).")]
    public bool? FirstRunDone { get; init; }
}

/// <summary><c>shell.reveal</c>.</summary>
public sealed record ShellRevealArgs
{
    [CommandArg("The file to show in the file manager.", Position = 0, Required = true, IsPath = true)]
    public string? Path { get; init; }
}

/// <summary><c>permissions.request</c>.</summary>
public sealed record PermissionsRequestArgs
{
    [CommandArg("Which permission to ask for.", Position = 0, Required = true, Choices = ["systemAudio", "microphone"])]
    public string? Kind { get; init; }
}

/// <summary><c>permissions.request</c>.</summary>
/// <param name="State"><c>granted</c>, <c>denied</c>, <c>notDetermined</c>, <c>unknown</c> or <c>unsupported</c>.</param>
public sealed record PermissionsResult(string State);
