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

    /// <summary>
    /// A yes only a person can give, by typing it in a terminal or pressing it in the app. The MCP tool doesn't have it, so an
    /// assistant can't say it for them.
    /// </summary>
    public bool PersonOnly { get; init; }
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

    /// <summary>Never removed to make room. Only in what the <c>library</c> commands return.</summary>
    [JsonPropertyName("kept")] public bool? Kept { get; init; }

    /// <summary>As far as known here, the song is in use in Play Music Online too, so deleting it affects both. Only in <c>library.list</c>.</summary>
    [JsonPropertyName("shared")] public bool? Shared { get; init; }

    /// <summary>The song has added parts or saved versions, which deleting it deletes too. Only in <c>library.list</c>.</summary>
    [JsonPropertyName("own_work")] public bool? OwnWork { get; init; }

    /// <summary>What the song uses on disk: the lengths of all its files. Only in <c>library.list</c>.</summary>
    [JsonPropertyName("bytes")] public long? Bytes { get; init; }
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

    /// <summary>Soft solo: the stems that are not soloed play this many dB under their fader; -60 is off (silent).</summary>
    public double SoloOthersDb { get; init; } = Mixer.MixerLogic.SoloOthersOff;

    /// <summary>Playback speed as a ratio (0.75 is 75 %), pitch unchanged; 1 in live mode.</summary>
    public double Speed { get; init; } = 1;

    /// <summary>Transpose in whole semitones (-6 to +6), tempo unchanged; 0 for none and in live mode.</summary>
    public int Transpose { get; init; }

    public HardwareTier Tier { get; init; }
    public Player.PlayerLive? Live { get; init; }
    public Player.PlayerMonitor Monitor { get; init; } = Player.PlayerMonitor.Off;
    public Player.PlayerRecording Recording { get; init; } = Player.PlayerRecording.Idle;

    /// <summary>The A/B loop, or null when none is set.</summary>
    public Player.PlayerLoop? Loop { get; init; }

    /// <summary>The count-in, or null in live mode.</summary>
    public Player.PlayerCountIn? CountIn { get; init; }

    /// <summary>The tempo and beat grid, or null in live mode and with no track (<c>tempo.grid</c> has the beats).</summary>
    public Player.PlayerTempo? Tempo { get; init; }

    /// <summary>The speed trainer, or null until it is started on the open track and in live mode.</summary>
    public Player.PlayerTrainer? Trainer { get; init; }

    public string? Error { get; init; }

    /// <summary>Audio dropouts since the player started (the device ran out of audio).</summary>
    public long Underruns { get; init; }

    /// <summary>The separation engine of this process: loading, ready and where it computes; null before anything loads it (W1).</summary>
    public EngineStatusWire? Engine { get; init; }
}

/// <summary>The separation engine in <c>status</c>.</summary>
/// <param name="Model">The model id.</param>
/// <param name="Kind">The engine kind: <c>coreml</c>, <c>onnx</c>, <c>python</c>.</param>
/// <param name="Stage">The last load step: <c>compiling</c>, <c>loading</c>, <c>warmingUp</c> or <c>ready</c>.</param>
/// <param name="Message">That step as a sentence.</param>
/// <param name="Compute">Once ready, where it computes (<c>cpuAndGPU</c>, <c>directml</c>, <c>cpu</c>), when the engine says.</param>
/// <param name="ComputeNote">Why it computes there when that is not where it normally would, or null.</param>
public sealed record EngineStatusWire(string Model, string Kind, Engine.EngineLoadStage Stage, string Message, string? Compute, string? ComputeNote);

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
/// <param name="Files">The files written: one per stem, or the one mixed file.</param>
public sealed record SplitResult(string TrackId, string Title, string OutputDir, IReadOnlyList<string> Files);

/// <summary><c>export</c>: write the stems of a track already in the library.</summary>
public sealed record ExportArgs
{
    [CommandArg("The track id (see library list).", Position = 0, Required = true)]
    public string? Id { get; init; }

    [CommandArg("Folder for the stems; a folder named after the track is made inside it.", Short = "o", IsPath = true, Default = "output")]
    public string? OutputDir { get; init; }

    [CommandArg("Write MP3 files instead of WAV (the same as --format mp3).")]
    public bool Mp3 { get; init; }

    [CommandArg("Only these stems (repeat for more); all of them when left out.")]
    public string[]? Stem { get; init; }

    [CommandArg("Leave this stem out (repeat for more): --mix --except vocals writes the song without vocals.")]
    public string[]? Except { get; init; }

    [CommandArg("Write one file with the chosen stems mixed together, instead of one file per stem. Faders, speed and key are not applied.")]
    public bool Mix { get; init; }

    [CommandArg("The file format: wav (full quality), m4a (AAC, with the computer's own encoder, macOS and Windows) or mp3 (needs ffmpeg).", Choices = ["wav", "m4a", "mp3"])]
    public string? Format { get; init; }
}

/// <summary><c>library.list</c>.</summary>
/// <param name="Tracks">Every track, most recently used first.</param>
/// <param name="Notice">One sentence when something is wrong with the library as a whole, else null.</param>
/// <param name="Space">What the songs use.</param>
public sealed record LibraryListResult(IReadOnlyList<TrackWire> Tracks, string? Notice = null, Library.LibrarySpace? Space = null);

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

/// <summary><c>library.keep</c>.</summary>
public sealed record LibraryKeepArgs
{
    [CommandArg("The track id.", Position = 0, Required = true)]
    public string? Id { get; init; }

    [CommandArg("on or off; on when left out.")]
    public bool? On { get; init; }
}

/// <summary><c>library.keep</c>: the song and whether it is kept now.</summary>
public sealed record KeepResult(string Id, bool Kept);

/// <summary><c>library.share</c>. Without arguments it only shows where things stand.</summary>
public sealed record LibraryShareArgs
{
    [CommandArg("Turn sharing on. Your split songs and live sessions move to the shared folder, where Play Music Online can use them too. This can't be turned off again. A running app restarts for it.", PersonOnly = true)]
    public bool Accept { get; init; }

    [CommandArg("Also check whether sharing could be turned on now (space, permissions), without changing anything.")]
    public bool Check { get; init; }
}

/// <summary><c>library.share</c>.</summary>
/// <param name="Status">One of <see cref="LibraryShareResult"/>'s words.</param>
/// <param name="Folder">The folder the songs are in, or would be in once sharing is on.</param>
/// <param name="Songs">While off: how many songs would move.</param>
/// <param name="Bytes">While off: their size.</param>
/// <param name="Restarts">With <see cref="TurnedOn"/>: the app restarts by itself when it is quiet. Otherwise somebody has to start it again.</param>
/// <param name="MoveTotal">While on and moving: the songs there were to move.</param>
/// <param name="MoveDone">How many of them have moved.</param>
/// <param name="Moving">The move is going on.</param>
/// <param name="Waiting">Songs that are in use and move later.</param>
public sealed record LibraryShareResult(string Status, string Folder, int Songs = 0, long Bytes = 0, bool Restarts = false,
    int MoveTotal = 0, int MoveDone = 0, bool Moving = false, int Waiting = 0)
{
    /// <summary>There is no Play Music Online on this system.</summary>
    public const string Unsupported = "unsupported";

    /// <summary>A variable named the song folder.</summary>
    public const string FolderNamed = "folder_named";

    /// <summary>Not shared.</summary>
    public const string Off = "off";

    /// <summary>Turned on; the songs move at the next start.</summary>
    public const string TurnedOn = "turned_on";

    /// <summary>Shared.</summary>
    public const string On = "on";
}

/// <summary>One app that may ask for splits.</summary>
/// <param name="Id">Its identifier (Mac) or program file (Windows).</param>
/// <param name="Signer">Who signed it.</param>
/// <param name="Name">Its name.</param>
/// <param name="Allowed">When it was allowed (UTC).</param>
public sealed record AllowedAppWire(string Id, string Signer, string Name, DateTimeOffset Allowed);

/// <summary><c>apps.list</c>.</summary>
public sealed record AppsListResult(IReadOnlyList<AllowedAppWire> Apps);

/// <summary><c>apps.remove</c>.</summary>
public sealed record AppsRemoveArgs
{
    [CommandArg("The app's id (see apps list).", Position = 0, Required = true)]
    public string? Id { get; init; }
}

/// <summary><c>apps.remove</c>.</summary>
public sealed record AppsRemoveResult(string Id);

/// <summary><c>library.delete</c>.</summary>
public sealed record DeleteResult(string Id);

/// <summary>One model in <c>models.list</c>.</summary>
/// <param name="Id">The model id.</param>
/// <param name="Engine">The engine the manifest runs it on.</param>
/// <param name="Sources">Its stems.</param>
/// <param name="Installed">True when it is in place.</param>
/// <param name="IsDefault">True for the model the app uses.</param>
/// <param name="Reason">When not installed, one readable sentence.</param>
/// <param name="PartialBytes">Bytes of an interrupted download waiting to resume.</param>
/// <param name="License">The manifest's licence note.</param>
/// <param name="DownloadBytes">What installing downloads: the files' sizes, or a built model's checkpoint.</param>
/// <param name="BuildsFromCheckpoint">
/// True when installing downloads the publisher's checkpoint and builds the model here, which needs the user's
/// recorded yes first (the Consent contract). Added in D8, as are the members after it.
/// </param>
/// <param name="Source">Where installing downloads from: a built model's checkpoint URL, else its first file's URL; null when it downloads nothing.</param>
/// <param name="ConsentUtc">When the user agreed to the publisher's download (UTC), or null when no yes is recorded.</param>
/// <param name="InstalledUtc">When the installed model was put in place (UTC), or null when it is not installed.</param>
/// <param name="Folder">The model's folder on disk.</param>
public sealed record ModelInfo(
    string Id,
    string Engine,
    IReadOnlyList<string> Sources,
    bool Installed,
    bool IsDefault,
    string? Reason,
    long DownloadBytes,
    long PartialBytes,
    string? License,
    bool BuildsFromCheckpoint = false,
    string? Source = null,
    DateTimeOffset? ConsentUtc = null,
    DateTimeOffset? InstalledUtc = null,
    string? Folder = null);

/// <summary><c>models.list</c>.</summary>
public sealed record ModelsListResult(IReadOnlyList<ModelInfo> Models, string ManifestSource, string? Warning);

/// <summary><c>models.install</c>: download (or build) a model, after an explicit yes when it comes from its publisher.</summary>
public sealed record ModelsInstallArgs
{
    [CommandArg("The model id (see models list).", Position = 0, Default = "htdemucs")]
    public string? Id { get; init; }

    [CommandArg("Agree to download the model's weights from their publisher (Meta) and build the model on this computer. Without it, the command shows what you would agree to.")]
    public bool Accept { get; init; }

    [CommandArg("Build the model again, even if it is installed (downloads the weights again).")]
    public bool Rebuild { get; init; }
}

/// <summary><c>models.install</c>.</summary>
/// <param name="Id">The model.</param>
/// <param name="Installed">True when it is in place.</param>
/// <param name="Message">One or two sentences about the outcome.</param>
/// <param name="Engine">The engine this process now runs the model on, or null when none could load it. Added in D8.</param>
/// <param name="RestartNeeded">
/// True when the process already had the model loaded on another engine (the Python fallback, say) and keeps it until it
/// restarts. Added in D8.
/// </param>
public sealed record ModelsInstallResult(string Id, bool Installed, string Message, string? Engine = null, bool RestartNeeded = false);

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
/// <param name="Optional">True when the check failing is not a problem: the app works without it (ffmpeg, while the built-in decoder reads songs). Left out of the JSON when false.</param>
public sealed record DoctorCheck(
    bool Ok,
    string Summary,
    string? Fix = null,
    string? FixCommand = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Optional = false);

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
/// <param name="Compute">
/// Where the engine computes, such as <c>cpuAndGPU</c> (Core ML), <c>directml</c> or <c>cpu</c> (ONNX): from the model
/// loaded in this process, else from the engine's record of its last load on this machine; null when unknown (W1).
/// </param>
/// <param name="ComputeNote">Why the engine computes there when it is not where it normally would (a failed DirectML check), or null.</param>
/// <param name="Decoder">Which decoder opens songs and what the built-in one reads on this computer; its Ok is false only when the setting is Built-in and there is no built-in decoder.</param>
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
    long Underruns = 0,
    string? Compute = null,
    string? ComputeNote = null,
    DoctorCheck? Decoder = null);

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

/// <summary><c>loop.set</c>: either end may be left out (see <see cref="Player.IPlayer.SetLoop"/>).</summary>
public sealed record LoopSetArgs
{
    [CommandArg("Where the loop starts, in seconds.", Position = 0)]
    public double? Start { get; init; }

    [CommandArg("Where the loop ends, in seconds.", Position = 1)]
    public double? End { get; init; }

    [CommandArg("What the ends snap to where the beat grid is steady: beat, bar or off. Without it the loop.snap setting decides.", Choices = ["beat", "bar", "off"])]
    public string? Snap { get; init; }
}

/// <summary><c>loop.bars</c>.</summary>
public sealed record LoopBarsArgs
{
    [CommandArg("How many bars, 1 to 64 (the app offers 1, 2, 4 and 8).", Position = 0, Required = true)]
    public int? Count { get; init; }

    [CommandArg("Start from the bar at or before this time in seconds, instead of the playhead.")]
    public double? From { get; init; }
}

/// <summary><c>loop.shift</c>.</summary>
public sealed record LoopShiftArgs
{
    [CommandArg("Which way to move the loop.", Position = 0, Required = true, Choices = ["back", "forward"])]
    public string? Direction { get; init; }
}

/// <summary><c>loop.scale</c>.</summary>
public sealed record LoopScaleArgs
{
    [CommandArg("half or double the loop's length.", Position = 0, Required = true, Choices = ["half", "double"])]
    public string? Change { get; init; }
}

/// <summary><c>countin.set</c>: any field may be left out (see <see cref="Player.IPlayer.SetCountIn"/>).</summary>
public sealed record CountInSetArgs
{
    [CommandArg("on or off: whether pressing play counts in first.")]
    public bool? On { get; init; }

    [CommandArg("How many clicks before the music, 1 to 16 (4 is one bar of 4/4).")]
    public int? Beats { get; init; }

    [CommandArg("A tempo for the open track in beats per minute, 30 to 300 (the song's tempo); it overrides the detected tempo until tempo.clear.")]
    public double? Bpm { get; init; }

    [CommandArg("on or off: with a loop on and the playhead inside it, play starts from the loop's start.")]
    public bool? FromLoopStart { get; init; }
}

/// <summary>The count-in after <c>countin.set</c>, <c>tempo.tap</c> or <c>tempo.clear</c>, or null in a live session.</summary>
public sealed record CountInResult(Player.PlayerCountIn? CountIn);

/// <summary><c>tempo.tap</c>: the song's tempo from the taps so far (null until two taps; the taps over the speed), the taps counted, and the count-in.</summary>
public sealed record TapTempoResult(double? Bpm, int Taps, Player.PlayerCountIn? CountIn);

/// <summary><c>tempo.set</c>: one or more corrections of the open track's tempo and grid (see <see cref="Player.IPlayer.SetTempo"/>).</summary>
public sealed record TempoSetArgs
{
    [CommandArg("The song's tempo in beats per minute, 30 to 300. It builds a steady grid from the detected beat nearest the playhead (or the playhead) and resets half or double.")]
    public double? Bpm { get; init; }

    [CommandArg("half or double the tempo (the usual detection error), or normal.", Choices = ["half", "normal", "double"])]
    public string? Factor { get; init; }

    [CommandArg("Move every beat this many milliseconds later (negative: earlier), at most half a beat; 0 for none.")]
    public double? Nudge { get; init; }

    [CommandArg("Where a bar starts: here (the beat nearest the playhead) or a time in seconds (the beat nearest it).")]
    public string? BarStart { get; init; }

    [CommandArg("Beats in a bar, 2 to 12 (4 unless set).")]
    public int? BeatsPerBar { get; init; }
}

/// <summary>The tempo block after <c>tempo.set</c>, or null in a live session.</summary>
public sealed record TempoResult(Player.PlayerTempo? Tempo);

/// <summary>
/// <c>tempo.grid</c>: the open track's grid in effect. Beats are in seconds, ascending; <see cref="Bars"/> are indices
/// into them where bars start, <see cref="BarStartIndex"/> is bar 1's beat, and <see cref="Usable"/> lists where the grid
/// is trusted, as <c>[from, to]</c> pairs in seconds (draw and snap only there). Ask again when the snapshot's
/// <c>tempo.revision</c> moves.
/// </summary>
public sealed record TempoGridResult(
    double? Bpm,
    Player.TempoSource Source,
    double Confidence,
    int BeatsPerBar,
    long Revision,
    IReadOnlyList<double> Beats,
    IReadOnlyList<int> Bars,
    int? BarStartIndex,
    IReadOnlyList<IReadOnlyList<double>> Usable);

/// <summary><c>loop.toggle</c>.</summary>
public sealed record LoopToggleArgs
{
    [CommandArg("on or off; without it the loop flips.")]
    public bool? On { get; init; }
}

/// <summary>The loop after a loop command, or null when none is set.</summary>
public sealed record LoopResult(Player.PlayerLoop? Loop);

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

/// <summary><c>solo.others</c>.</summary>
public sealed record SoloOthersArgs
{
    [CommandArg("dB under their own fader for the stems that are not soloed, -60 (off: silent) to 0; -18 is a quiet reference.", Position = 0, Required = true)]
    public double? Db { get; init; }
}

/// <summary><c>playback.speed</c>.</summary>
public sealed record PlaybackSpeedArgs
{
    [CommandArg("Speed in percent, 50 to 125 in steps of 5 (100 is normal). Leave it out to show the speed.", Position = 0)]
    public int? Percent { get; init; }
}

/// <summary>The speed after <c>playback.speed</c>.</summary>
/// <param name="Percent">The speed in percent (100 is normal).</param>
/// <param name="Speed">The same as a ratio (0.75).</param>
public sealed record PlaybackSpeedResult(int Percent, double Speed);

/// <summary><c>trainer.set</c>: the values given replace the saved ones (see <see cref="Player.IPlayer.SetTrainer"/>).</summary>
public sealed record TrainerSetArgs
{
    [CommandArg("The first speed in percent, 50 to 125 in steps of 5.")]
    public int? Start { get; init; }

    [CommandArg("How much each step changes the speed, in percent: 5, 10 or 15.")]
    public int? Step { get; init; }

    [CommandArg("How many passes of the loop to play at each speed, 1 to 8.")]
    public int? Every { get; init; }

    [CommandArg("The speed to reach, in percent, 50 to 125 in steps of 5 (below the start, it steps down).")]
    public int? Target { get; init; }

    [CommandArg("on (the default) starts the trainer; off only saves the values, and stops a trainer that runs.")]
    public bool? On { get; init; }
}

/// <summary>The speed trainer after <c>trainer.set</c> or <c>trainer.stop</c>, or null when it has not been started on the open track.</summary>
public sealed record TrainerResult(Player.PlayerTrainer? Trainer);

/// <summary><c>playback.transpose</c>.</summary>
public sealed record PlaybackTransposeArgs
{
    [CommandArg("Semitones, -6 to +6 (0 for none). Leave it out to show the transpose.", Position = 0)]
    public int? Semitones { get; init; }
}

/// <summary>The transpose after <c>playback.transpose</c>.</summary>
/// <param name="Semitones">Whole semitones (0 is none).</param>
public sealed record PlaybackTransposeResult(int Semitones);

/// <summary>The mixer after a mixer command.</summary>
/// <param name="Stems">Each stem's fader, mute and solo.</param>
/// <param name="MasterDb">The master fader.</param>
/// <param name="SoloOthersDb">Soft solo: dB under their fader for the stems that are not soloed; -60 is off.</param>
public sealed record MixerResult(IReadOnlyList<Player.PlayerStem> Stems, double MasterDb, double SoloOthersDb = Mixer.MixerLogic.SoloOthersOff);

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
public sealed record SettingsResult(bool KeepLiveStems, string? OutputDevice, string? InputDevice, bool FirstRunDone)
{
    /// <summary>The app's display language code, or null when it follows the system. Added in I1; left out when null.</summary>
    public string? Language { get; init; }

    /// <summary>Which decoder opens songs: <c>auto</c>, <c>builtin</c> or <c>ffmpeg</c>. Added with the built-in decoder.</summary>
    public string? Decoder { get; init; }

    /// <summary>What loop edges snap to when a command does not say: <c>beat</c>, <c>bar</c> or <c>off</c>. Added in 2.1.0.</summary>
    public string? LoopSnap { get; init; }

    /// <summary>The speed trainer's rules as last used (<c>trainer.set</c> changes them). Added in 2.1.0.</summary>
    public Player.SpeedTrainerPlan? Trainer { get; init; }
}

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

    [CommandArg("The app's display language (en, fr, de, es, ja, zh-Hans), or system to follow the computer; used from the next launch.")]
    public string? Language { get; init; }

    [CommandArg("Which decoder opens songs: auto (the built-in one, ffmpeg only for files it cannot open), builtin or ffmpeg.", Choices = ["auto", "builtin", "ffmpeg"])]
    public string? Decoder { get; init; }

    [CommandArg("What loop edges snap to where the beat grid is steady: beat, bar or off.", Choices = ["beat", "bar", "off"])]
    public string? LoopSnap { get; init; }
}

/// <summary><c>shell.reveal</c>.</summary>
public sealed record ShellRevealArgs
{
    [CommandArg("The file to show in the file manager.", Position = 0, IsPath = true)]
    public string? Path { get; init; }

    [CommandArg("Instead of a path, a track in the library (see library list): shows its song file.")]
    public string? Track { get; init; }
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
