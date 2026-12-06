using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Library;
using StemSplitter.Core.Localization;
using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Settings;

namespace StemSplitter.Core.Commands.Handlers;

// The player commands. Each takes the player lazily, so a process that only runs batch commands never builds it.

/// <summary><c>status</c>.</summary>
public sealed class StatusHandler : CommandHandler<NoArgs, PlayerSnapshotWire>
{
    private readonly Lazy<IPlayer> _player;
    private readonly EngineLoadMonitor? _engine;

    public StatusHandler(Lazy<IPlayer> player, EngineLoadMonitor? engine = null) : base(CommandNames.Status)
    {
        _player = player;
        _engine = engine;
    }

    protected override Task<PlayerSnapshotWire> RunAsync(NoArgs args, CommandContext context)
    {
        var snapshot = CommandWire.Snapshot(_player.Value.Current);
        if (_engine?.Latest is { } e)
            snapshot = snapshot with { Engine = new EngineStatusWire(e.ModelId, e.EngineKind, e.Stage, e.Message, e.Compute?.Units, e.Compute?.Note) };
        return Task.FromResult(snapshot);
    }
}

/// <summary><c>levels</c>. Each reading resets the peaks, so one reader at a time makes sense.</summary>
public sealed class LevelsHandler : CommandHandler<NoArgs, LevelsResult>
{
    private readonly Lazy<IPlayer> _player;

    public LevelsHandler(Lazy<IPlayer> player) : base(CommandNames.Levels) => _player = player;

    protected override Task<LevelsResult> RunAsync(NoArgs args, CommandContext context)
    {
        var player = _player.Value;
        var stems = player.Current.Stems;
        var peaks = new float[stems.Count];
        player.ReadLevels(peaks, out float monitor, out float master);
        var levels = stems.Select((s, i) => new StemLevel(s.Name, peaks[i])).ToList();
        return Task.FromResult(new LevelsResult(levels, monitor, master));
    }
}

/// <summary><c>load</c>.</summary>
public sealed class LoadHandler : CommandHandler<LoadArgs, LoadResult>
{
    private readonly Lazy<IPlayer> _player;

    public LoadHandler(Lazy<IPlayer> player) : base(CommandNames.Load) => _player = player;

    /// <summary>The error <c>code</c> of a file that needs ffmpeg and there is none (<c>load</c> with a path).</summary>
    public const string NeedsFfmpegCode = "decoder.needsFfmpeg";

    protected override async Task<LoadResult> RunAsync(LoadArgs args, CommandContext context)
    {
        PlayerTrack? track;
        if (!string.IsNullOrWhiteSpace(args.Path))
        {
            if (!File.Exists(args.Path)) throw new CommandException(CoreText.Format("Command.NoFile", args.Path));
            try { track = await _player.Value.LoadFileAsync(args.Path, ct: context.Ct).ConfigureAwait(false); }
            catch (AudioDecodeException ex) { throw new CommandException(Readable(ex), ex); }
            // The built-in decoder cannot open this format and ffmpeg is not installed: the code lets the app show its ffmpeg guide.
            catch (FfmpegNotFoundException ex) { throw new CommandException(ex.Message, ex) { Code = NeedsFfmpegCode }; }
        }
        else if (!string.IsNullOrWhiteSpace(args.Id))
        {
            track = await _player.Value.LoadTrackAsync(args.Id, context.Ct).ConfigureAwait(false);
        }
        else throw new CommandException(CoreText.Get("Load.NeedFileOrId"));
        return new LoadResult(CommandWire.Track(track ?? throw new CommandException(CoreText.Get("Load.Superseded"))));
    }

    /// <summary>
    /// "could not decode notes.txt: Invalid data found when processing input" as a sentence for a dropped file, the way the
    /// web version words it: "The file notes.txt is not a readable audio file (Invalid data found when processing input)."
    /// </summary>
    public static string Readable(AudioDecodeException ex)
    {
        const string prefix = "could not decode ";
        string text = ex.Message;
        if (!text.StartsWith(prefix, StringComparison.Ordinal)) return text;
        int colon = text.IndexOf(": ", prefix.Length, StringComparison.Ordinal);
        if (colon < 0) return text;
        string name = text[prefix.Length..colon];
        string reason = text[(colon + 2)..].TrimEnd('.');
        // ffmpeg repeats the path in front of its own message ("/etc/hosts: Invalid data ..."); the person knows which file.
        int inner = reason.IndexOf(": ", StringComparison.Ordinal);
        if (inner > 0 && reason[..inner].EndsWith(name, StringComparison.Ordinal)) reason = reason[(inner + 2)..];
        return CoreText.Format("Load.NotAudio", name, reason);
    }
}

/// <summary><c>play</c>.</summary>
public sealed class PlayHandler : CommandHandler<NoArgs, TransportResult>
{
    private readonly Lazy<IPlayer> _player;

    public PlayHandler(Lazy<IPlayer> player) : base(CommandNames.Play) => _player = player;

    protected override Task<TransportResult> RunAsync(NoArgs args, CommandContext context)
    {
        _player.Value.Play();
        return Task.FromResult(Transport(_player.Value));
    }

    internal static TransportResult Transport(IPlayer player) => new(player.Current.Status, player.Current.Position);
}

/// <summary><c>pause</c>.</summary>
public sealed class PauseHandler : CommandHandler<NoArgs, TransportResult>
{
    private readonly Lazy<IPlayer> _player;

    public PauseHandler(Lazy<IPlayer> player) : base(CommandNames.Pause) => _player = player;

    protected override Task<TransportResult> RunAsync(NoArgs args, CommandContext context)
    {
        _player.Value.Pause();
        return Task.FromResult(PlayHandler.Transport(_player.Value));
    }
}

/// <summary><c>seek</c>.</summary>
public sealed class SeekHandler : CommandHandler<SeekArgs, TransportResult>
{
    private readonly Lazy<IPlayer> _player;

    public SeekHandler(Lazy<IPlayer> player) : base(CommandNames.Seek) => _player = player;

    protected override Task<TransportResult> RunAsync(SeekArgs args, CommandContext context)
    {
        double seconds = Need(args.Seconds, "A position in seconds");
        // A live session has no track, but it has a timeline: a kept one can be rewound, and seeking to its edge follows it again.
        var current = _player.Value.Current;
        if (current.Track is null && current.Live is null) throw new PlayerRefusedException(CoreText.Get("Player.OpenTrackFirst"));
        _player.Value.Seek(seconds);
        return Task.FromResult(PlayHandler.Transport(_player.Value));
    }
}

/// <summary><c>loop.set</c>.</summary>
public sealed class LoopSetHandler : CommandHandler<LoopSetArgs, LoopResult>
{
    private readonly Lazy<IPlayer> _player;

    public LoopSetHandler(Lazy<IPlayer> player) : base(CommandNames.LoopSet) => _player = player;

    protected override Task<LoopResult> RunAsync(LoopSetArgs args, CommandContext context)
    {
        LoopSnap? snap = null;
        if (args.Snap is { } text)
        {
            if (!LoopSnapNames.TryParse(text, out var parsed)) throw new CommandException(CoreText.Format("Player.LoopSnapUnknown", text));
            snap = parsed;
        }
        _player.Value.SetLoop(args.Start, args.End, snap);
        return Task.FromResult(new LoopResult(_player.Value.Current.Loop));
    }
}

/// <summary><c>loop.bars</c>.</summary>
public sealed class LoopBarsHandler : CommandHandler<LoopBarsArgs, LoopResult>
{
    private readonly Lazy<IPlayer> _player;

    public LoopBarsHandler(Lazy<IPlayer> player) : base(CommandNames.LoopBars) => _player = player;

    protected override Task<LoopResult> RunAsync(LoopBarsArgs args, CommandContext context)
    {
        int count = Need(args.Count, "A number of bars");
        _player.Value.SetLoopBars(count, args.From);
        return Task.FromResult(new LoopResult(_player.Value.Current.Loop));
    }
}

/// <summary><c>loop.shift</c>.</summary>
public sealed class LoopShiftHandler : CommandHandler<LoopShiftArgs, LoopResult>
{
    private readonly Lazy<IPlayer> _player;

    public LoopShiftHandler(Lazy<IPlayer> player) : base(CommandNames.LoopShift) => _player = player;

    protected override Task<LoopResult> RunAsync(LoopShiftArgs args, CommandContext context)
    {
        bool forward = Need(args.Direction, "back or forward").Trim().ToLowerInvariant() switch
        {
            "back" => false,
            "forward" => true,
            _ => throw new CommandException(CoreText.Get("Player.LoopShiftDirection")),
        };
        _player.Value.ShiftLoop(forward);
        return Task.FromResult(new LoopResult(_player.Value.Current.Loop));
    }
}

/// <summary><c>loop.scale</c>.</summary>
public sealed class LoopScaleHandler : CommandHandler<LoopScaleArgs, LoopResult>
{
    private readonly Lazy<IPlayer> _player;

    public LoopScaleHandler(Lazy<IPlayer> player) : base(CommandNames.LoopScale) => _player = player;

    protected override Task<LoopResult> RunAsync(LoopScaleArgs args, CommandContext context)
    {
        bool doubled = Need(args.Change, "half or double").Trim().ToLowerInvariant() switch
        {
            "half" => false,
            "double" => true,
            _ => throw new CommandException(CoreText.Get("Player.LoopScaleChange")),
        };
        _player.Value.ScaleLoop(doubled);
        return Task.FromResult(new LoopResult(_player.Value.Current.Loop));
    }
}

/// <summary><c>loop.toggle</c>.</summary>
public sealed class LoopToggleHandler : CommandHandler<LoopToggleArgs, LoopResult>
{
    private readonly Lazy<IPlayer> _player;

    public LoopToggleHandler(Lazy<IPlayer> player) : base(CommandNames.LoopToggle) => _player = player;

    protected override Task<LoopResult> RunAsync(LoopToggleArgs args, CommandContext context)
    {
        var player = _player.Value;
        player.SetLoopOn(args.On ?? player.Current.Loop is not { On: true });
        return Task.FromResult(new LoopResult(player.Current.Loop));
    }
}

/// <summary><c>loop.clear</c>.</summary>
public sealed class LoopClearHandler : CommandHandler<NoArgs, LoopResult>
{
    private readonly Lazy<IPlayer> _player;

    public LoopClearHandler(Lazy<IPlayer> player) : base(CommandNames.LoopClear) => _player = player;

    protected override Task<LoopResult> RunAsync(NoArgs args, CommandContext context)
    {
        _player.Value.ClearLoop();
        return Task.FromResult(new LoopResult(_player.Value.Current.Loop));
    }
}

/// <summary><c>countin.set</c>.</summary>
public sealed class CountInSetHandler : CommandHandler<CountInSetArgs, CountInResult>
{
    private readonly Lazy<IPlayer> _player;

    public CountInSetHandler(Lazy<IPlayer> player) : base(CommandNames.CountInSet) => _player = player;

    protected override Task<CountInResult> RunAsync(CountInSetArgs args, CommandContext context)
    {
        _player.Value.SetCountIn(args.On, args.Beats, args.Bpm, args.FromLoopStart);
        return Task.FromResult(new CountInResult(_player.Value.Current.CountIn));
    }
}

/// <summary><c>tempo.tap</c>: each call is one tap, timed when the handler runs.</summary>
public sealed class TempoTapHandler : CommandHandler<NoArgs, TapTempoResult>
{
    private readonly Lazy<IPlayer> _player;
    private readonly TapTempo _tap;
    private readonly IClock _clock;

    public TempoTapHandler(Lazy<IPlayer> player, TapTempo tap, IClock clock) : base(CommandNames.TempoTap)
    {
        _player = player;
        _tap = tap;
        _clock = clock;
    }

    protected override Task<TapTempoResult> RunAsync(NoArgs args, CommandContext context)
    {
        var player = _player.Value;
        var now = player.Current;
        if (now.CountIn is null) throw new PlayerRefusedException(StemPlayer.CountInNotLive);
        // Tapped along while the song plays, each tap also says where the song was heard (the player's playhead), which
        // gives the beats' phase; paused (or counting in), only the tempo.
        double? heard = now.Status == PlayerStatus.Playing && now.CountIn.Beat == 0 ? now.Position : null;
        var (tapped, taps) = _tap.Tap(_clock.UtcNow, heard);
        double? bpm = null;
        if (tapped is { } tempo)
        {
            // The taps follow the music as it is heard; at a speed other than 1 the song's own tempo is that over the speed.
            double speed = now.Speed > 0 ? now.Speed : 1;
            bpm = Math.Round(Math.Clamp(tempo / speed, CountInMath.MinBpm, CountInMath.MaxBpm), 1);
            if (now.Track is null) player.SetCountIn(null, null, bpm, null);
            else player.SetTempo(new TempoChange { Bpm = bpm, AnchorSeconds = _tap.Anchor(bpm.Value, speed) });
        }
        return Task.FromResult(new TapTempoResult(bpm, taps, player.Current.CountIn));
    }
}

/// <summary><c>tempo.clear</c>: every correction gone, back to the detected tempo and grid.</summary>
public sealed class TempoClearHandler : CommandHandler<NoArgs, CountInResult>
{
    private readonly Lazy<IPlayer> _player;

    public TempoClearHandler(Lazy<IPlayer> player) : base(CommandNames.TempoClear) => _player = player;

    protected override Task<CountInResult> RunAsync(NoArgs args, CommandContext context)
    {
        _player.Value.ClearTempo();
        return Task.FromResult(new CountInResult(_player.Value.Current.CountIn));
    }
}

/// <summary><c>tempo.set</c>.</summary>
public sealed class TempoSetHandler : CommandHandler<TempoSetArgs, TempoResult>
{
    private readonly Lazy<IPlayer> _player;

    public TempoSetHandler(Lazy<IPlayer> player) : base(CommandNames.TempoSet) => _player = player;

    protected override Task<TempoResult> RunAsync(TempoSetArgs args, CommandContext context)
    {
        double? factor = args.Factor switch
        {
            null => null,
            "half" => 0.5,
            "normal" => 1,
            "double" => 2,
            _ => throw new CommandException(CoreText.Get("Player.TempoFactor")),
        };
        double? barStart = null;
        bool here = false;
        if (args.BarStart is { } text)
        {
            if (string.Equals(text.Trim(), "here", StringComparison.OrdinalIgnoreCase)) here = true;
            else if (double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double s) && double.IsFinite(s) && s >= 0) barStart = s;
            else throw new CommandException(CoreText.Get("Player.TempoBarStartValue"));
        }
        var player = _player.Value;
        player.SetTempo(new TempoChange
        {
            Bpm = args.Bpm,
            Factor = factor,
            NudgeMs = args.Nudge,
            BarStartSeconds = barStart,
            BarStartHere = here,
            BeatsPerBar = args.BeatsPerBar,
        });
        return Task.FromResult(new TempoResult(player.Current.Tempo));
    }
}

/// <summary><c>tempo.grid</c>: the beats in seconds, the bars, and where the grid is trusted.</summary>
public sealed class TempoGridHandler : CommandHandler<NoArgs, TempoGridResult>
{
    private readonly Lazy<IPlayer> _player;

    public TempoGridHandler(Lazy<IPlayer> player) : base(CommandNames.TempoGrid) => _player = player;

    protected override Task<TempoGridResult> RunAsync(NoArgs args, CommandContext context)
    {
        var (tempo, grid) = _player.Value.ReadTempoGrid();
        double sr = grid.SampleRate;
        var beats = grid.Beats.Select(b => Math.Round(b / sr, 5)).ToArray();
        var usable = grid.Usable.Select(u => (IReadOnlyList<double>)[Math.Round(u.From / sr, 5), Math.Round(u.To / sr, 5)]).ToArray();
        return Task.FromResult(new TempoGridResult(tempo.Bpm, tempo.Source, tempo.Confidence, tempo.BeatsPerBar, tempo.Revision, beats, grid.Bars.ToArray(),
            grid.BarStartIndex >= 0 ? grid.BarStartIndex : null, usable));
    }
}

/// <summary><c>playback.speed</c>: sets the speed in percent, or with none given shows it.</summary>
public sealed class PlaybackSpeedHandler : CommandHandler<PlaybackSpeedArgs, PlaybackSpeedResult>
{
    private readonly Lazy<IPlayer> _player;

    public PlaybackSpeedHandler(Lazy<IPlayer> player) : base(CommandNames.PlaybackSpeed) => _player = player;

    protected override Task<PlaybackSpeedResult> RunAsync(PlaybackSpeedArgs args, CommandContext context)
    {
        var player = _player.Value;
        if (args.Percent is { } percent) player.SetSpeed(percent / 100.0);
        double speed = player.Current.Speed;
        return Task.FromResult(new PlaybackSpeedResult(PlaybackSpeed.ToPercent(speed), speed));
    }
}

/// <summary><c>trainer.set</c>.</summary>
public sealed class TrainerSetHandler : CommandHandler<TrainerSetArgs, TrainerResult>
{
    private readonly Lazy<IPlayer> _player;

    public TrainerSetHandler(Lazy<IPlayer> player) : base(CommandNames.TrainerSet) => _player = player;

    protected override Task<TrainerResult> RunAsync(TrainerSetArgs args, CommandContext context)
    {
        _player.Value.SetTrainer(new TrainerChange { Start = args.Start, Step = args.Step, Every = args.Every, Target = args.Target, On = args.On ?? true });
        return Task.FromResult(new TrainerResult(_player.Value.Current.Trainer));
    }
}

/// <summary><c>trainer.stop</c>.</summary>
public sealed class TrainerStopHandler : CommandHandler<NoArgs, TrainerResult>
{
    private readonly Lazy<IPlayer> _player;

    public TrainerStopHandler(Lazy<IPlayer> player) : base(CommandNames.TrainerStop) => _player = player;

    protected override Task<TrainerResult> RunAsync(NoArgs args, CommandContext context)
    {
        _player.Value.StopTrainer();
        return Task.FromResult(new TrainerResult(_player.Value.Current.Trainer));
    }
}

/// <summary><c>playback.transpose</c>: sets the transpose in semitones, or with none given shows it.</summary>
public sealed class PlaybackTransposeHandler : CommandHandler<PlaybackTransposeArgs, PlaybackTransposeResult>
{
    private readonly Lazy<IPlayer> _player;

    public PlaybackTransposeHandler(Lazy<IPlayer> player) : base(CommandNames.PlaybackTranspose) => _player = player;

    protected override Task<PlaybackTransposeResult> RunAsync(PlaybackTransposeArgs args, CommandContext context)
    {
        var player = _player.Value;
        if (args.Semitones is { } semitones) player.SetTranspose(semitones);
        return Task.FromResult(new PlaybackTransposeResult(player.Current.Transpose));
    }
}

/// <summary>The mixer commands share one shape of result.</summary>
internal static class MixerResults
{
    public static MixerResult Of(IPlayer player) => new(player.Current.Stems, player.Current.MasterDb, player.Current.SoloOthersDb);

    /// <summary>Stems are looked up by name case-insensitively; a typo gets the list of real names.</summary>
    public static string Stem(IPlayer player, string name)
    {
        var stems = player.Current.Stems;
        if (stems.Count == 0) throw new PlayerRefusedException(CoreText.Get("Player.OpenTrackFirst"));
        var match = stems.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        return match?.Name ?? throw new PlayerRefusedException(CoreText.Format("Command.NoSuchStem", name, string.Join(", ", stems.Select(s => s.Name))));
    }
}

/// <summary><c>stem.gain</c>.</summary>
public sealed class StemGainHandler : CommandHandler<StemGainArgs, MixerResult>
{
    private readonly Lazy<IPlayer> _player;

    public StemGainHandler(Lazy<IPlayer> player) : base(CommandNames.StemGain) => _player = player;

    protected override Task<MixerResult> RunAsync(StemGainArgs args, CommandContext context)
    {
        var player = _player.Value;
        string stem = MixerResults.Stem(player, Need(args.Stem, "A stem name"));
        player.SetStemGain(stem, Need(args.Db, "A level in dB"));
        return Task.FromResult(MixerResults.Of(player));
    }
}

/// <summary><c>stem.mute</c>.</summary>
public sealed class StemMuteHandler : CommandHandler<StemSwitchArgs, MixerResult>
{
    private readonly Lazy<IPlayer> _player;

    public StemMuteHandler(Lazy<IPlayer> player) : base(CommandNames.StemMute) => _player = player;

    protected override Task<MixerResult> RunAsync(StemSwitchArgs args, CommandContext context)
    {
        var player = _player.Value;
        string stem = MixerResults.Stem(player, Need(args.Stem, "A stem name"));
        player.SetStemMute(stem, Need(args.On, "on or off"));
        return Task.FromResult(MixerResults.Of(player));
    }
}

/// <summary><c>stem.solo</c>.</summary>
public sealed class StemSoloHandler : CommandHandler<StemSwitchArgs, MixerResult>
{
    private readonly Lazy<IPlayer> _player;

    public StemSoloHandler(Lazy<IPlayer> player) : base(CommandNames.StemSolo) => _player = player;

    protected override Task<MixerResult> RunAsync(StemSwitchArgs args, CommandContext context)
    {
        var player = _player.Value;
        string stem = MixerResults.Stem(player, Need(args.Stem, "A stem name"));
        player.SetStemSolo(stem, Need(args.On, "on or off"));
        return Task.FromResult(MixerResults.Of(player));
    }
}

/// <summary><c>master.gain</c>.</summary>
public sealed class MasterGainHandler : CommandHandler<MasterGainArgs, MixerResult>
{
    private readonly Lazy<IPlayer> _player;

    public MasterGainHandler(Lazy<IPlayer> player) : base(CommandNames.MasterGain) => _player = player;

    protected override Task<MixerResult> RunAsync(MasterGainArgs args, CommandContext context)
    {
        _player.Value.SetMasterGain(Need(args.Db, "A level in dB"));
        return Task.FromResult(MixerResults.Of(_player.Value));
    }
}

/// <summary><c>solo.others</c>.</summary>
public sealed class SoloOthersHandler : CommandHandler<SoloOthersArgs, MixerResult>
{
    private readonly Lazy<IPlayer> _player;

    public SoloOthersHandler(Lazy<IPlayer> player) : base(CommandNames.SoloOthers) => _player = player;

    protected override Task<MixerResult> RunAsync(SoloOthersArgs args, CommandContext context)
    {
        _player.Value.SetSoloOthers(Need(args.Db, "A level in dB"));
        return Task.FromResult(MixerResults.Of(_player.Value));
    }
}

/// <summary><c>mixer.reset</c>.</summary>
public sealed class MixerResetHandler : CommandHandler<NoArgs, MixerResult>
{
    private readonly Lazy<IPlayer> _player;

    public MixerResetHandler(Lazy<IPlayer> player) : base(CommandNames.MixerReset) => _player = player;

    protected override Task<MixerResult> RunAsync(NoArgs args, CommandContext context)
    {
        _player.Value.ResetMixer();
        return Task.FromResult(MixerResults.Of(_player.Value));
    }
}

/// <summary><c>devices.list</c>.</summary>
public sealed class DevicesListHandler : CommandHandler<DevicesArgs, DevicesResult>
{
    private readonly Lazy<IAudioEngine> _audio;

    public DevicesListHandler(Lazy<IAudioEngine> audio) : base(CommandNames.DevicesList) => _audio = audio;

    protected override Task<DevicesResult> RunAsync(DevicesArgs args, CommandContext context)
    {
        var kind = (args.Kind ?? "output").ToLowerInvariant() switch
        {
            "output" => DeviceKind.Output,
            "input" => DeviceKind.Input,
            var other => throw new CommandException(CoreText.Format("Devices.UnknownKind", other)),
        };
        var audio = _audio.Value;
        var support = kind == DeviceKind.Output ? audio.Output : audio.Monitoring;
        if (!support.Supported) throw new CommandException(support.Reason ?? CoreText.Get("Devices.Unavailable"));
        var devices = audio.Devices(kind).Select(d => new DeviceInfo(d.Id, d.Name, d.IsDefault)).ToList();
        return Task.FromResult(new DevicesResult(devices));
    }
}

/// <summary><c>settings.get</c>.</summary>
public sealed class SettingsGetHandler : CommandHandler<NoArgs, SettingsResult>
{
    private readonly SettingsStore _settings;

    public SettingsGetHandler(SettingsStore settings) : base(CommandNames.SettingsGet) => _settings = settings;

    protected override Task<SettingsResult> RunAsync(NoArgs args, CommandContext context) =>
        Task.FromResult(Read(_settings));

    internal static SettingsResult Read(SettingsStore s) =>
        new(s.KeepLiveStems, s.OutputDevice, s.InputDevice, s.FirstRunDone) { Language = s.Language, Decoder = DecoderNames.Of(s.Decoder), LoopSnap = LoopSnapNames.Of(s.LoopSnap), Trainer = s.TrainerPlan };
}

/// <summary>
/// <c>settings.set</c>. The output device goes through the player, which checks that it can be opened and saves it;
/// the rest are saved directly. A device given as an empty string clears the choice.
/// </summary>
public sealed class SettingsSetHandler : CommandHandler<SettingsSetArgs, SettingsResult>
{
    private readonly SettingsStore _settings;
    private readonly Lazy<IPlayer> _player;

    public SettingsSetHandler(SettingsStore settings, Lazy<IPlayer> player) : base(CommandNames.SettingsSet)
    {
        _settings = settings;
        _player = player;
    }

    protected override Task<SettingsResult> RunAsync(SettingsSetArgs args, CommandContext context)
    {
        if (args.OutputDevice is not null) _player.Value.SetOutputDevice(args.OutputDevice.Length == 0 ? null : args.OutputDevice);
        if (args.InputDevice is not null) _settings.InputDevice = args.InputDevice;
        if (args.KeepLiveStems is { } keep) _settings.KeepLiveStems = keep;
        if (args.FirstRunDone is { } done) _settings.FirstRunDone = done;
        if (args.Language is { } language)
        {
            if (!UiLanguages.IsValid(language))
                throw new CommandException(CoreText.Format("Settings.LanguageUnknown", language, string.Join(", ", UiLanguages.All.Select(l => l.Code))));
            _settings.Language = language;
        }
        if (args.Decoder is { } decoder)
        {
            if (!DecoderNames.TryParse(decoder, out var mode))
                throw new CommandException(CoreText.Format("Settings.DecoderUnknown", decoder, string.Join(", ", DecoderNames.Modes)));
            _settings.Decoder = mode;
        }
        if (args.LoopSnap is { } snap)
        {
            if (!LoopSnapNames.TryParse(snap, out var unit)) throw new CommandException(CoreText.Format("Player.LoopSnapUnknown", snap));
            _settings.LoopSnap = unit;
        }
        return Task.FromResult(SettingsGetHandler.Read(_settings));
    }
}

/// <summary><c>shell.reveal</c>.</summary>
public sealed class ShellRevealHandler : CommandHandler<ShellRevealArgs, EmptyResult>
{
    private readonly IShellIntegration _shell;
    private readonly StemLibrary? _library;

    /// <summary>Reveals paths; with a <paramref name="library"/>, also a track's song file by its id.</summary>
    public ShellRevealHandler(IShellIntegration shell, StemLibrary? library = null) : base(CommandNames.ShellReveal)
    {
        _shell = shell;
        _library = library;
    }

    protected override async Task<EmptyResult> RunAsync(ShellRevealArgs args, CommandContext context)
    {
        string path = args.Track is { Length: > 0 } track ? TrackPath(track) : Need(args.Path, "A file");
        if (!_shell.Availability.Supported) throw new CommandException(_shell.Availability.Reason ?? CoreText.Get("Shell.Unavailable"));
        if (!File.Exists(path) && !Directory.Exists(path)) throw new CommandException(CoreText.Format("Shell.NothingAt", path));
        await _shell.RevealFileAsync(path, context.Ct).ConfigureAwait(false);
        return new EmptyResult();
    }

    /// <summary>A track's song file in the library, or its folder when there is no song file (a kept live session).</summary>
    private string TrackPath(string id)
    {
        if (_library?.TryInfo(id) is null) throw new CommandException(CoreText.Format("Command.NoSuchTrack", id));
        var source = _library.SourcePath(id);
        return File.Exists(source) ? source : Path.GetDirectoryName(source)!;
    }
}

/// <summary><c>permissions.request</c>. Where the OS cannot be asked, the reason is the error.</summary>
public sealed class PermissionsRequestHandler : CommandHandler<PermissionsRequestArgs, PermissionsResult>
{
    private readonly IPermissions _permissions;

    public PermissionsRequestHandler(IPermissions permissions) : base(CommandNames.PermissionsRequest) => _permissions = permissions;

    protected override async Task<PermissionsResult> RunAsync(PermissionsRequestArgs args, CommandContext context)
    {
        var kind = Need(args.Kind, "A permission").ToLowerInvariant() switch
        {
            "systemaudio" => PermissionKind.SystemAudio,
            "microphone" => PermissionKind.Microphone,
            var other => throw new CommandException(CoreText.Format("Permissions.UnknownKind", other)),
        };
        var support = _permissions.Supports(kind);
        if (!support.Supported) throw new CommandException(support.Reason ?? CoreText.Get("Permissions.CannotRequest"));
        var state = await _permissions.RequestAsync(kind).ConfigureAwait(false);
        return new PermissionsResult(state switch
        {
            PermissionState.Granted => "granted",
            PermissionState.Denied => "denied",
            PermissionState.NotDetermined => "notDetermined",
            PermissionState.Unsupported => "unsupported",
            _ => "unknown",
        });
    }
}
