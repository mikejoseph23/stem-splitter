using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Commands;

/// <summary>Command names, exactly as in the catalog. The CLI spells a dot as a space (<c>stem mute</c>), MCP as an underscore.</summary>
public static class CommandNames
{
    public const string Split = "split";
    public const string Export = "export";
    public const string LibraryList = "library.list";
    public const string LibraryInfo = "library.info";
    public const string LibraryDelete = "library.delete";
    public const string LibraryKeep = "library.keep";
    public const string LibraryShare = "library.share";
    public const string AppsList = "apps.list";
    public const string AppsRemove = "apps.remove";
    public const string ModelsList = "models.list";
    public const string ModelsInstall = "models.install";
    public const string Bench = "bench";
    public const string Doctor = "doctor";

    public const string Status = "status";
    public const string Levels = "levels";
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
    public const string DevicesList = "devices.list";
    public const string SettingsGet = "settings.get";
    public const string SettingsSet = "settings.set";
    public const string ShellReveal = "shell.reveal";
    public const string PermissionsRequest = "permissions.request";

    public const string CaptureSources = "capture.sources";
    public const string CaptureStart = "capture.start";
    public const string CaptureStop = "capture.stop";
    public const string MonitorSet = "monitor.set";
    public const string RecordStart = "record.start";
    public const string RecordStop = "record.stop";
}

/// <summary>
/// The one list of things the app can do. It is plain data, so the CLI can build its verbs and a client can show help
/// before any host exists. Capture, monitor and record commands are added to this list by the milestones that build them.
/// </summary>
public static class CommandCatalog
{
    /// <summary>Every command, batch commands first.</summary>
    public static readonly IReadOnlyList<CommandSpec> All = new CommandSpec[]
    {
        new(CommandNames.Split, "Separate an audio file and write one file per stem.", CommandScope.Batch, typeof(SplitArgs), typeof(SplitResult)),
        new(CommandNames.Export, "Write the stems of a track in the library to files, or some of them mixed in one file.", CommandScope.Batch, typeof(ExportArgs), typeof(SplitResult)),
        new(CommandNames.LibraryList, "List the tracks in the library, most recently used first.", CommandScope.Batch, typeof(NoArgs), typeof(LibraryListResult)),
        new(CommandNames.LibraryInfo, "Show one track in the library.", CommandScope.Batch, typeof(LibraryInfoArgs), typeof(LibraryInfoResult)),
        new(CommandNames.LibraryDelete, "Remove a track from the library.", CommandScope.Batch, typeof(IdArgs), typeof(DeleteResult)),
        new(CommandNames.LibraryKeep, "Keep a song, so that it is never removed to make room, or stop keeping it (--on false). Live sessions are always kept.", CommandScope.Batch, typeof(LibraryKeepArgs), typeof(KeepResult)),
        new(CommandNames.LibraryShare, "Show whether your songs are shared with Play Music Online. In a terminal, --accept turns it on: your split songs and live sessions move to the shared folder at the next start, and that can't be undone.", CommandScope.Batch, typeof(LibraryShareArgs), typeof(LibraryShareResult)),
        new(CommandNames.AppsList, "List the apps that may ask Stem Splitter to split songs.", CommandScope.Batch, typeof(NoArgs), typeof(AppsListResult)),
        new(CommandNames.AppsRemove, "Take away an app's permission to ask for splits. It has to ask again; a split it already asked for goes on.", CommandScope.Batch, typeof(AppsRemoveArgs), typeof(AppsRemoveResult)),
        new(CommandNames.ModelsList, "List the models and whether each is installed.", CommandScope.Batch, typeof(NoArgs), typeof(ModelsListResult)),
        new(CommandNames.ModelsInstall, "Set up a model: download and verify it, or for htdemucs download Meta's weights after you agree (--accept) and build the model on this computer.", CommandScope.Batch, typeof(ModelsInstallArgs), typeof(ModelsInstallResult)),
        new(CommandNames.Bench, "Measure how fast this machine separates and write a JSON report.", CommandScope.Batch, typeof(BenchArgs), typeof(BenchResult)),
        new(CommandNames.Doctor, "Check ffmpeg, the model, the audio output and the control socket, in plain sentences.", CommandScope.Batch, typeof(NoArgs), typeof(DoctorResult)),

        new(CommandNames.Status, "Show what the player is doing.", CommandScope.Remote, typeof(NoArgs), typeof(PlayerSnapshotWire)),
        new(CommandNames.Levels, "Read the latest peak levels of every stem and the master.", CommandScope.Remote, typeof(NoArgs), typeof(LevelsResult)),
        new(CommandNames.Load, "Open an audio file or a track from the library, paused at the start.", CommandScope.Remote, typeof(LoadArgs), typeof(LoadResult)),
        new(CommandNames.Play, "Start playing.", CommandScope.Remote, typeof(NoArgs), typeof(TransportResult)),
        new(CommandNames.Pause, "Pause.", CommandScope.Remote, typeof(NoArgs), typeof(TransportResult)),
        new(CommandNames.Seek, "Move the playhead.", CommandScope.Remote, typeof(SeekArgs), typeof(TransportResult)),
        new(CommandNames.LoopSet, "Set the A/B loop (seconds) and turn it on; give a start, an end or both. Playback that reaches the end goes back to the start. The ends snap to the nearest beat or bar where the beat grid is steady (--snap, else the loop.snap setting).", CommandScope.Remote, typeof(LoopSetArgs), typeof(LoopResult)),
        new(CommandNames.LoopToggle, "Turn the A/B loop on or off (it stays set). Without --on, flips it.", CommandScope.Remote, typeof(LoopToggleArgs), typeof(LoopResult)),
        new(CommandNames.LoopClear, "Remove the A/B loop.", CommandScope.Remote, typeof(NoArgs), typeof(LoopResult)),
        new(CommandNames.LoopBars, "Loop a number of bars of the beat grid, from the bar at or before the playhead (or --from), and turn it on. Needs a steady beat there. Not in a live session.", CommandScope.Remote, typeof(LoopBarsArgs), typeof(LoopResult)),
        new(CommandNames.LoopShift, "Move the A/B loop back or forward by its own length (in beats when it sits on the beat grid).", CommandScope.Remote, typeof(LoopShiftArgs), typeof(LoopResult)),
        new(CommandNames.LoopScale, "Halve or double the A/B loop, keeping its start (it stays on the beat grid when it was on it).", CommandScope.Remote, typeof(LoopScaleArgs), typeof(LoopResult)),
        new(CommandNames.CountInSet, "Set the count-in: on or off, the clicks before the music, a tempo in bpm for the open track (it overrides the tempo detected from the drums), and whether play starts from the loop's start. Not in a live session. The next play counts in.", CommandScope.Remote, typeof(CountInSetArgs), typeof(CountInResult)),
        new(CommandNames.TempoTap, "Tap the tempo when the detected one is wrong: call it on each beat of the music as you hear it; after the second tap the average of the last taps becomes the open track's tempo (it overrides the detected tempo). Tapped along while the song plays, the taps also set where the beats are. A pause of two seconds starts over.", CommandScope.Remote, typeof(NoArgs), typeof(TapTempoResult)),
        new(CommandNames.TempoClear, "Forget every correction of the open track's tempo and beat grid (tapped or typed tempo, half or double, nudge, bar start, beats per bar) and go back to the detected ones.", CommandScope.Remote, typeof(NoArgs), typeof(CountInResult)),
        new(CommandNames.TempoSet, "Correct the open track's tempo and beat grid: a tempo in bpm, half or double, a nudge in milliseconds, where a bar starts, beats per bar. Kept for the track. Not in a live session.", CommandScope.Remote, typeof(TempoSetArgs), typeof(TempoResult)),
        new(CommandNames.TempoGrid, "Show the open track's beat grid in effect: the beats in seconds, where bars start, and where the grid is trusted. Not in a live session.", CommandScope.Remote, typeof(NoArgs), typeof(TempoGridResult)),
        new(CommandNames.StemGain, "Set a stem's fader.", CommandScope.Remote, typeof(StemGainArgs), typeof(MixerResult)),
        new(CommandNames.StemMute, "Mute or unmute a stem.", CommandScope.Remote, typeof(StemSwitchArgs), typeof(MixerResult)),
        new(CommandNames.StemSolo, "Solo or unsolo a stem.", CommandScope.Remote, typeof(StemSwitchArgs), typeof(MixerResult)),
        new(CommandNames.MasterGain, "Set the master fader.", CommandScope.Remote, typeof(MasterGainArgs), typeof(MixerResult)),
        new(CommandNames.MixerReset, "Put every fader at 0 dB and clear every mute and solo.", CommandScope.Remote, typeof(NoArgs), typeof(MixerResult)),
        new(CommandNames.SoloOthers, "Soft solo: while a stem is soloed, play the others this many dB under their fader instead of silencing them (-60 is off, a plain solo). For practising a part with the band as a quiet reference.", CommandScope.Remote, typeof(SoloOthersArgs), typeof(MixerResult)),
        new(CommandNames.PlaybackSpeed, "Play slower or faster without changing the pitch (50 to 125 percent). With no value, shows the speed.", CommandScope.Remote, typeof(PlaybackSpeedArgs), typeof(PlaybackSpeedResult)),
        new(CommandNames.PlaybackTranspose, "Shift the pitch in semitones without changing the tempo (-6 to +6, 0 for none). With no value, shows the transpose.", CommandScope.Remote, typeof(PlaybackTransposeArgs), typeof(PlaybackTransposeResult)),
        new(CommandNames.TrainerSet, "Start the speed trainer on the loop: from --start percent, --step percent closer to --target every --every passes of the loop, then stay at the target (50 to 125 percent in steps of 5; steps of 5 to 15; 1 to 8 passes). Values left out are the last ones used. Needs a loop that is on. --on false saves the values without starting. Not in a live session.", CommandScope.Remote, typeof(TrainerSetArgs), typeof(TrainerResult)),
        new(CommandNames.TrainerStop, "Stop the speed trainer; the speed stays where it is.", CommandScope.Remote, typeof(NoArgs), typeof(TrainerResult)),
        new(CommandNames.DevicesList, "List the audio devices.", CommandScope.Remote, typeof(DevicesArgs), typeof(DevicesResult)),
        new(CommandNames.SettingsGet, "Show the user settings.", CommandScope.Remote, typeof(NoArgs), typeof(SettingsResult)),
        new(CommandNames.SettingsSet, "Change user settings (only the ones given).", CommandScope.Remote, typeof(SettingsSetArgs), typeof(SettingsResult)),
        new(CommandNames.ShellReveal, "Show a file in the file manager.", CommandScope.Remote, typeof(ShellRevealArgs), typeof(EmptyResult)),
        new(CommandNames.PermissionsRequest, "Show the system prompt for system audio or microphone access.", CommandScope.Remote, typeof(PermissionsRequestArgs), typeof(PermissionsResult)),

        new(CommandNames.CaptureSources, "List the apps, the system and the input devices that can be captured, with what works here and the permission states.", CommandScope.Remote, typeof(NoArgs), typeof(CaptureSourcesResult)),
        new(CommandNames.CaptureStart, "Capture an app, the system or an input device: its sound is silenced and plays back separated, a few seconds late, with the mixer working on it. --simulate plays a file as if it were captured.", CommandScope.Remote, typeof(CaptureStartArgs), typeof(CaptureStartResult)),
        new(CommandNames.CaptureStop, "Stop the capture and return to the track that was open before; a session that keeps its stems is added to the library.", CommandScope.Remote, typeof(NoArgs), typeof(CaptureStopResult)),
        new(CommandNames.MonitorSet, "Choose the input device, turn input monitoring on or off, and set its level. With nothing given, shows the state.", CommandScope.Remote, typeof(MonitorSetArgs), typeof(MonitorSetResult)),
        new(CommandNames.RecordStart, "Start recording what you hear (the mix, plus your input when monitoring is on, lined up with the stems) to a WAV file.", CommandScope.Remote, typeof(RecordStartArgs), typeof(RecordResult)),
        new(CommandNames.RecordStop, "Stop recording and return the file's path; optionally make an MP3 copy.", CommandScope.Remote, typeof(RecordStopArgs), typeof(RecordResult)),
    };

    /// <summary>The spec for a command name, or null.</summary>
    public static CommandSpec? Find(string name) => All.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));

    /// <summary>The spec for a command name that must exist.</summary>
    public static CommandSpec Get(string name) =>
        Find(name) ?? throw new KeyNotFoundException($"{name} is not in the command catalog.");

    /// <summary>The sentence a Remote command fails with when no app or host is running.</summary>
    public static string NoHostSentence => CoreText.Get("Command.NoHost");
}
