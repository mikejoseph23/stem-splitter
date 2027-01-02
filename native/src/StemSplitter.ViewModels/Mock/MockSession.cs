using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Jobs;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.State;

namespace StemSplitter.ViewModels.Mock;

/// <summary>
/// A pretend player for <c>--mock</c> and the view-model tests: an <see cref="ICommandBus"/> and an
/// <see cref="IPlayerStateFeed"/> over a small simulation with separation progress, a moving position, fake levels,
/// a library, devices, permissions and a fake live session. No audio, no files, no model.
/// Time moves only through <see cref="Advance"/>; <see cref="StartTicking"/> calls it from a timer for the app.
/// </summary>
public sealed class MockSession : ICommandBus, IPlayerStateFeed, IDisposable
{
    private static readonly string[] DefaultSources = ["drums", "bass", "other", "vocals"];

    private readonly object _gate = new();
    private readonly List<TrackInfo> _library = [];
    private readonly Dictionary<string, (double Db, bool Mute, bool Solo)> _mixer = new(StringComparer.Ordinal);
    private readonly Func<DateTimeOffset> _now;
    private Timer? _timer;
    private Stopwatch? _tickWatch;
    private double _lastTick;

    // simulation state, guarded by _gate
    private TrackInfo? _track;

    /// <summary>The last <c>export</c> asked of the mock: track, format, stems, folder, one mixed file (for tests).</summary>
    public (string Id, string Format, IReadOnlyList<string> Stems, string Folder, bool Mix)? LastExport { get; private set; }

    /// <summary>The last path or track id <c>shell.reveal</c> was asked to show (for tests).</summary>
    public string? LastReveal { get; private set; }
    private bool[] _ready = [];
    private int _priority;
    private double _sepCredit;
    private double _openLeft;
    private double _position;
    private PlayerStatus _status = PlayerStatus.Empty;
    private bool _wantPlay;
    private string? _error;
    private double _masterDb;
    private double _soloOthersDb = StemSplitter.Core.Mixer.MixerLogic.SoloOthersOff;
    private double _speed = 1;
    private int _transpose;
    private LiveSnapshot? _live;
    private double _liveElapsed;
    private bool _liveAtEdge = true;
    private bool _livePaused;
    private string? _liveNotice;
    private LiveNoticeKind? _liveNoticeKind;
    private TrackInfo? _trackBeforeLive;
    private MonitorSnapshot _monitor = MonitorSnapshot.Off;
    private RecordingSnapshot _recording = RecordingSnapshot.Idle;
    private LoopSnapshot? _loop;

    // The count-in (settings, and the seconds of clicks left in the run that is counting in).
    private bool _ciOn;
    private int _ciBeats = 4;
    private double _ciBpm = 120;          // the default (no track)
    private double? _ciTapped;            // the open track's tapped tempo
    private const double MockDetectedBpm = 120; // the mock "detects" this from any track
    private bool _ciFromLoop = true;

    // The open track's tempo correction (the mock's grid is a steady one at the tempo in effect from 0.5 s in).
    private double _tempoFactor = 1;
    private double _tempoNudgeMs;
    private int _tempoBeatsPerBar = 4;
    private double? _tempoBarStart;
    private long _tempoRevision;

    // The speed trainer (as the player: a pass begins each time the loop's start is reached; the plan is kept in the settings).
    private StemSplitter.Core.Player.SpeedTrainerPlan? _trPlan;
    private bool _trOn;
    private int _trBoundaries;
    private double _countLeft;
    private readonly StemSplitter.Core.Player.TapTempo _tap = new();
    private UiSettings _settings = new() { Trainer = new UiTrainerPlan(70, 5, 2, 100) };
    private PlayerSnapshot _current = PlayerSnapshot.Empty;

    public MockSession(MockScenario? scenario = null, Func<DateTimeOffset>? now = null)
    {
        Scenario = scenario ?? new MockScenario();
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _settings = _settings with { FirstRunDone = !Scenario.FirstRun };
        SeedLibrary();
        Publish(raise: false);
    }

    /// <summary>The knobs of the mock world.</summary>
    public MockScenario Scenario { get; }

    /// <summary>Every command <see cref="ExecuteAsync"/> answers, for <see cref="Catalog"/> and the tests.</summary>
    public IReadOnlyList<CommandSpec> Catalog { get; } = BuildCatalog();

    /// <summary>The library as it is now (tests).</summary>
    public IReadOnlyList<TrackInfo> Library
    {
        get { lock (_gate) return _library.ToList(); }
    }

    private readonly List<string> _log = [];

    /// <summary>
    /// Every command name run so far, in order (tests). A snapshot copy taken under the lock: the view model sends some
    /// commands off the UI thread (the beat grid fetch), so a live list could change while a test enumerates it.
    /// </summary>
    public IReadOnlyList<string> Log
    {
        get { lock (_gate) return _log.ToArray(); }
    }

    /// <inheritdoc />
    public PlayerSnapshot Current => Volatile.Read(ref _current);

    /// <inheritdoc />
    public event Action<PlayerSnapshot>? Changed;

    /// <inheritdoc />
    public event Action<SplitNews>? SplitChanged;

    /// <summary>Tells of a song other than the open one, as when another app asked for it (tests).</summary>
    public void Tell(SplitNews news) => SplitChanged?.Invoke(news);

    // ------------------------------------------------------------------ time

    /// <summary>Moves the simulation forward.</summary>
    public void Advance(double seconds)
    {
        if (seconds <= 0) return;
        bool changed;
        lock (_gate) changed = Step(seconds);
        Publish(raise: changed);
    }

    /// <summary>Runs the simulation in real time from a timer (about 60 steps a second) until disposed.</summary>
    public void StartTicking()
    {
        if (_timer is not null) return;
        _tickWatch = Stopwatch.StartNew();
        _lastTick = 0;
        _timer = new Timer(_ =>
        {
            var t = _tickWatch!.Elapsed.TotalSeconds;
            var dt = Math.Min(0.1, t - _lastTick);
            _lastTick = t;
            Advance(dt);
        }, null, 16, 16);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private bool Step(double dt)
    {
        var changed = false;

        if (_live is not null)
        {
            // As the real player: playing from the first second (silence while the delay fills), the playhead on the
            // session's timeline, the live edge a delay behind what has been captured.
            _liveElapsed += dt;
            var edge = LiveEdge;
            if (!_livePaused)
            {
                if (_liveAtEdge) _position = edge;
                else
                {
                    _position += dt;
                    if (_position >= edge) { _position = edge; _liveAtEdge = true; }
                }
            }
            var next = _livePaused ? PlayerStatus.Paused : PlayerStatus.Playing;
            if (next != _status) { _status = next; changed = true; }
        }
        else if (_track is not null && _status != PlayerStatus.Error)
        {
            if (_openLeft > 0)
            {
                _openLeft -= dt;
                if (_openLeft > 0) return changed;
            }

            // Separation: whole chunks at the scenario's speed, from the priority chunk onward, wrapping round.
            var speed = Scenario.Tier == HardwareTier.Cpu ? Math.Min(Scenario.SeparationSpeed, 6) : Scenario.SeparationSpeed;
            _sepCredit += dt * speed / _track.ChunkSeconds;
            while (_sepCredit >= 1 && Array.IndexOf(_ready, false) >= 0)
            {
                _sepCredit -= 1;
                var i = NextToSeparate();
                _ready[i] = true;
                changed = true;
            }
            if (Array.IndexOf(_ready, false) < 0) _sepCredit = 0;
            var complete = _ready.All(r => r);

            var before = _status;
            if (Scenario.Tier == HardwareTier.Cpu && !complete)
            {
                _status = PlayerStatus.Splitting;
            }
            else if (_status is PlayerStatus.Loading or PlayerStatus.Splitting)
            {
                if (ChunkReadyAt(_position)) _status = _wantPlay ? PlayerStatus.Playing : PlayerStatus.Ready;
            }
            else if (_status == PlayerStatus.Buffering && ChunkReadyAt(_position))
            {
                _status = PlayerStatus.Playing;
            }

            if (_status == PlayerStatus.Playing && _countLeft > 0)
            {
                _countLeft = Math.Max(0, _countLeft - dt); // the clicks play; the music starts on the beat after them
                changed = true;
            }
            else if (_status == PlayerStatus.Playing)
            {
                var from = _position;
                _position += dt * _speed;
                // The loop wraps playback that crosses its end (a run that starts past the end plays on).
                if (_loop is { On: true } loop && from <= loop.End && _position >= loop.End)
                {
                    _position = loop.Start + (_position - loop.End) % (loop.End - loop.Start);
                    changed |= TrainerPassBegins();
                }
                else if (_loop is { On: true } entered && from < entered.Start && _position >= entered.Start)
                {
                    changed |= TrainerPassBegins(); // played into the loop from before it: the first pass
                }
                if (_position >= _track.Duration)
                {
                    _position = _track.Duration;
                    _status = PlayerStatus.Ended;
                    _wantPlay = false;
                }
                else if (!ChunkReadyAt(_position))
                {
                    _status = PlayerStatus.Buffering;
                    _priority = ChunkAt(_position);
                }
            }
            changed |= before != _status;

            if (complete && !_track.Complete)
            {
                _track = _track with { Complete = true, ChunksReady = _ready.ToArray() };
                ReplaceInLibrary(_track);
            }
        }

        if (_recording.Active)
        {
            _recording = _recording with { Seconds = _recording.Seconds + dt };
        }
        return changed;
    }

    /// <summary>The trainer counts a pass and, when it completes a step, changes the speed (true). Lock held.</summary>
    private bool TrainerPassBegins()
    {
        if (!_trOn || _trPlan is not { } plan) return false;
        _trBoundaries++;
        var next = StemSplitter.Core.Player.SpeedTrainer.SpeedAtPass(plan, Math.Max(1, _trBoundaries)) / 100.0;
        if (Math.Abs(next - _speed) < 1e-9) return false;
        _speed = next;
        return true;
    }

    /// <summary>Forgets the trainer (a load, a live session). Lock held.</summary>
    private void ResetTrainer()
    {
        _trOn = false;
        _trPlan = null;
        _trBoundaries = 0;
    }

    private TrainerSnapshot? TrainerNow()
    {
        if (_trPlan is not { } plan || _live is not null) return null;
        int pass = Math.Max(1, _trBoundaries);
        return new TrainerSnapshot(_trOn, plan.Start, plan.Step, plan.Every, plan.Target, StemSplitter.Core.Player.SpeedTrainer.PassInStep(plan, pass),
            StemSplitter.Core.Player.SpeedTrainer.PassesLeft(plan, pass), StemSplitter.Core.Player.SpeedTrainer.IsDone(plan, pass));
    }

    private double LiveEdge => _live is null ? 0 : Math.Max(0, _liveElapsed - _live.DelaySeconds);

    /// <summary>Tests and the mock menu: the capture reports something (the app quit, only silence arrives, the device changed).</summary>
    public void RaiseLiveNotice(string message, LiveNoticeKind kind)
    {
        lock (_gate)
        {
            if (_live is null) return;
            _liveNotice = message;
            _liveNoticeKind = kind;
        }
        Publish(raise: true);
    }

    private int NextToSeparate()
    {
        for (var k = 0; k < _ready.Length; k++)
        {
            var i = (_priority + k) % _ready.Length;
            if (!_ready[i]) return i;
        }
        return 0;
    }

    private int ChunkAt(double seconds) =>
        _track is null || _ready.Length == 0 ? 0 : Math.Clamp((int)(seconds / _track.ChunkSeconds), 0, _ready.Length - 1);

    private bool ChunkReadyAt(double seconds) => _ready.Length > 0 && _ready[ChunkAt(seconds)];

    // ------------------------------------------------------------------ levels

    /// <inheritdoc />
    public void ReadLevels(Span<float> stemPeaks, out float monitorPeak, out float masterPeak)
    {
        stemPeaks.Clear();
        monitorPeak = 0;
        masterPeak = 0;
        var s = Current;
        if (s.Monitor.On) monitorPeak = (float)(Envelope("monitor", _liveElapsed + s.Position * 1.37 + Environment.TickCount64 / 1000.0) * DbToLinear(s.Monitor.GainDb));
        if (s.Status != PlayerStatus.Playing) return;

        var anySolo = s.Stems.Any(x => x.Solo);
        double sum = 0;
        for (var i = 0; i < s.Stems.Count && i < stemPeaks.Length; i++)
        {
            var st = s.Stems[i];
            var audible = !st.Mute && (!anySolo || st.Solo);
            var soft = !st.Mute && anySolo && !st.Solo ? DbToLinear(s.SoloOthersDb) : 0;
            if (!audible && soft == 0) continue;
            var level = Envelope(st.Name, s.Position) * DbToLinear(st.GainDb) * (audible ? 1 : soft);
            stemPeaks[i] = (float)level;
            sum += level * level;
        }
        masterPeak = (float)(Math.Sqrt(sum) * 0.82 * DbToLinear(s.MasterDb));
    }

    private static double DbToLinear(double db) => db <= -60 ? 0 : Math.Pow(10, db / 20);

    /// <summary>A plausible peak envelope per stem: a kick-and-snare pulse, a moving bass line, sung phrases.</summary>
    private static double Envelope(string stem, double t)
    {
        var jitter = Noise(stem, Math.Floor(t * 24)) * 0.12;
        double v = stem switch
        {
            "drums" => 0.28 + 0.62 * Math.Exp(-(t * 2 % 1) * 7) + 0.18 * Math.Exp(-((t * 2 + 0.5) % 1) * 12),
            "bass" => 0.42 + 0.18 * Math.Sin(t * 3.1) + 0.12 * Math.Exp(-(t * 2 % 1) * 4),
            "other" => 0.3 + 0.14 * Math.Sin(t * 0.9 + 1.2),
            "vocals" => Math.Sin(t * 0.45) > -0.35 ? 0.5 + 0.22 * Math.Sin(t * 5.3) : 0.04,
            "monitor" => 0.35 + 0.3 * Math.Abs(Math.Sin(t * 1.7)),
            _ => 0.3 + 0.12 * Math.Sin(t * 1.4 + stem.Length),
        };
        return Math.Clamp(v + jitter, 0, 1.2);
    }

    private static double Noise(string key, double n)
    {
        var h = (uint)(StableHash(key) ^ (int)n * 374761393);
        h = (h ^ (h >> 13)) * 1274126177;
        return ((h ^ (h >> 16)) & 0xffff) / 65535.0 - 0.5;
    }

    // ------------------------------------------------------------------ commands

    /// <inheritdoc />
    public Task<JsonElement> ExecuteAsync(string name, JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (name == UiCommandNames.ModelsInstall)
        {
            lock (_gate) _log.Add(name);
            return MockModelInstallAsync(args, progress, ct);
        }
        object? result;
        bool changed;
        lock (_gate)
        {
            _log.Add(name);
            try
            {
                (result, changed) = Handle(name, args);
            }
            catch (MockCommandException ex)
            {
                result = ex.Code is null ? new { error = new { message = ex.Message } } : (object)new { error = new { message = ex.Message, code = ex.Code } };
                changed = false;
            }
        }
        if (changed) Publish(raise: true);
        return Task.FromResult(JsonSerializer.SerializeToElement(result ?? new { }, BusClient.Json));
    }

    private sealed class MockCommandException(string message, string? code = null) : Exception(message)
    {
        public string? Code { get; } = code;
    }

    private (object? Result, bool Changed) Handle(string name, JsonElement a)
    {
        switch (name)
        {
            case UiCommandNames.Load:
                return (Load(Str(a, "path"), Str(a, "id")), true);

            case UiCommandNames.Play:
                RequireTrack();
                if (_live is not null) { _livePaused = false; _status = PlayerStatus.Playing; return (null, true); }
                if (Scenario.Tier == HardwareTier.Cpu && _status == PlayerStatus.Splitting)
                    throw new MockCommandException("This Mac splits the whole song before it plays. Playback starts when splitting finishes.");
                if (_status == PlayerStatus.Error) throw new MockCommandException(_error ?? "The player stopped because of an error.");
                if (_status == PlayerStatus.Ended) _position = 0;
                var startsNow = !_wantPlay;
                _wantPlay = true;
                if (_status is PlayerStatus.Ready or PlayerStatus.Paused or PlayerStatus.Ended)
                    _status = ChunkReadyAt(_position) ? PlayerStatus.Playing : PlayerStatus.Buffering;
                if (startsNow && _ciOn)
                {
                    if (_ciFromLoop && _loop is { On: true } l && _position >= l.Start && _position <= l.End) _position = l.Start;
                    _countLeft = _ciBeats * 60.0 / CountInNow().Bpm;
                }
                return (null, true);

            case UiCommandNames.Pause:
                RequireTrack();
                if (_live is not null) { _livePaused = _live.KeepingStems; if (_livePaused) _status = PlayerStatus.Paused; return (null, true); }
                _wantPlay = false;
                _countLeft = 0;
                if (_status is PlayerStatus.Playing or PlayerStatus.Buffering) _status = PlayerStatus.Paused;
                return (null, true);

            case UiCommandNames.Seek:
            {
                RequireTrack();
                if (_live is not null)
                {
                    var target = Num(a, "seconds") ?? 0;
                    if (target >= LiveEdge) { _liveAtEdge = true; _position = LiveEdge; }
                    else if (!_live.KeepingStems) throw new MockCommandException(StemSplitter.Core.Player.StemPlayer.RewindNeedsKeptStems);
                    else { _liveAtEdge = false; _position = Math.Max(0, target); }
                    return (null, true);
                }
                _position = Math.Clamp(Num(a, "seconds") ?? 0, 0, _track!.Duration);
                _priority = ChunkAt(_position);
                if (_status == PlayerStatus.Ended) _status = PlayerStatus.Paused;
                if (_status == PlayerStatus.Playing && !ChunkReadyAt(_position)) _status = PlayerStatus.Buffering;
                return (null, true);
            }

            case UiCommandNames.LoopSet:
            {
                RequireTrack();
                if (_live is not null) throw new MockCommandException(StemSplitter.Core.Player.StemPlayer.LoopNotLive);
                var d = _track!.Duration;
                double? start = Num(a, "start"), end = Num(a, "end");
                if (start is null && end is null) throw new MockCommandException("Give the loop a start, an end or both, in seconds.");
                double s = start ?? (_loop is { } c1 && end!.Value - c1.Start >= 0.1 ? c1.Start : 0);
                double e = end ?? (_loop is { } c2 && c2.End - start!.Value >= 0.1 ? c2.End : d);
                (s, e) = (Math.Clamp(Math.Min(s, e), 0, d), Math.Clamp(Math.Max(s, e), 0, d));
                if (e - s < 0.1) throw new MockCommandException("A loop must be at least 0.1 seconds long.");
                // As the player: the ends given snap where the grid is trusted (the snap asked for, else the setting).
                var unit = SnapOf(Str(a, "snap") ?? _settings.LoopSnap);
                bool both = start is not null && end is not null;
                var (gs, ge) = StemSplitter.Core.Tempo.BeatSnap.SnapRegion(ToSample(s), ToSample(e), both || start is not null, both || end is not null,
                    MockGrid(), unit, ToSample(0.1));
                SetLoopRegion(gs, ge, on: true);
                return (new { loop = _loop }, true);
            }

            case UiCommandNames.LoopBars:
            {
                RequireTrack();
                if (_live is not null) throw new MockCommandException(StemSplitter.Core.Player.StemPlayer.LoopNotLive);
                int count = (int)(Num(a, "count") ?? 0);
                if (count is < 1 or > StemSplitter.Core.Tempo.BeatSnap.MaxBars) throw new MockCommandException("Give a number of bars from 1 to 64.");
                var unit = SnapOf(_settings.LoopSnap) == StemSplitter.Core.Player.LoopSnap.Beat ? StemSplitter.Core.Player.LoopSnap.Beat : StemSplitter.Core.Player.LoopSnap.Bar;
                var region = StemSplitter.Core.Tempo.BeatSnap.Bars(MockGrid(), ToSample(Num(a, "from") ?? _position), count, unit, out bool noGrid)
                    ?? throw new MockCommandException(noGrid ? "There is no steady beat here to count bars on. Set the loop with I and O instead."
                        : $"There are not {count} bars left after the playhead.");
                SetLoopRegion(region.Start, region.End, on: true);
                return (new { loop = _loop }, true);
            }

            case UiCommandNames.LoopShift:
            case UiCommandNames.LoopScale:
            {
                RequireTrack();
                if (_live is not null) throw new MockCommandException(StemSplitter.Core.Player.StemPlayer.LoopNotLive);
                if (_loop is null) throw new MockCommandException("There is no loop to change. Set one first.");
                var grid = MockGrid();
                long n = ToSample(_track!.Duration);
                var region = name == UiCommandNames.LoopShift
                    ? StemSplitter.Core.Tempo.BeatSnap.Shift(ToSample(_loop.Start), ToSample(_loop.End), grid, Str(a, "direction") == "forward", n)
                    : StemSplitter.Core.Tempo.BeatSnap.Scale(ToSample(_loop.Start), ToSample(_loop.End), grid, Str(a, "change") == "double", n);
                if (region.End - region.Start < ToSample(0.1)) throw new MockCommandException("A loop must be at least 0.1 seconds long.");
                SetLoopRegion(region.Start, region.End, on: _loop.On);
                return (new { loop = _loop }, true);
            }

            case UiCommandNames.CountInSet:
            {
                if (_live is not null) throw new MockCommandException(StemSplitter.Core.Player.StemPlayer.CountInNotLive);
                if (Num(a, "beats") is { } nb)
                {
                    if (nb is < StemSplitter.Core.Player.CountInMath.MinBeats or > StemSplitter.Core.Player.CountInMath.MaxBeats) throw new MockCommandException("The count-in needs between 1 and 16 clicks.");
                    _ciBeats = (int)nb;
                }
                if (Num(a, "bpm") is { } bpm)
                {
                    if (!StemSplitter.Core.Player.CountInMath.IsValidBpm(bpm)) throw new MockCommandException("The tempo must be between 30 and 300 beats per minute.");
                    if (_track is not null) { _ciTapped = Math.Round(bpm, 1); _tempoRevision++; }
                    else _ciBpm = Math.Round(bpm, 1);
                }
                if (Bool(a, "on") is { } on) _ciOn = on;
                if (Bool(a, "fromLoopStart") is { } fl) _ciFromLoop = fl;
                return (new { countIn = CountInNow() }, true);
            }

            case UiCommandNames.TempoTap:
            {
                if (_live is not null) throw new MockCommandException(StemSplitter.Core.Player.StemPlayer.CountInNotLive);
                var (bpm, taps) = _tap.Tap(DateTimeOffset.UtcNow);
                if (bpm is { } tempo && _track is not null) { _ciTapped = tempo; _tempoRevision++; }
                return (new { bpm, taps, countIn = CountInNow() }, true);
            }

            case UiCommandNames.TempoClear:
            {
                if (_live is not null) throw new MockCommandException(StemSplitter.Core.Player.StemPlayer.CountInNotLive);
                RequireTrack();
                _ciTapped = null;
                _tempoFactor = 1;
                _tempoNudgeMs = 0;
                _tempoBeatsPerBar = 4;
                _tempoBarStart = null;
                _tempoRevision++;
                return (new { countIn = CountInNow() }, true);
            }

            case UiCommandNames.TempoSet:
            {
                if (_live is not null) throw new MockCommandException(StemSplitter.Core.Player.StemPlayer.TempoNotLive);
                RequireTrack();
                if (Num(a, "bpm") is { } bpm)
                {
                    if (!StemSplitter.Core.Player.CountInMath.IsValidBpm(bpm)) throw new MockCommandException("The tempo must be between 30 and 300 beats per minute.");
                    _ciTapped = Math.Round(bpm, 1);
                    _tempoFactor = 1;
                }
                if (Str(a, "factor") is { } factor) _tempoFactor = factor switch { "half" => 0.5, "double" => 2, _ => 1 };
                if (Num(a, "nudge") is { } nudge) _tempoNudgeMs = Math.Clamp(Math.Round(nudge, 1), -250, 250);
                if (Num(a, "beatsPerBar") is { } beats) _tempoBeatsPerBar = Math.Clamp((int)beats, 2, 12);
                if (Str(a, "barStart") is { } barStart) _tempoBarStart = barStart == "here" ? _position : double.TryParse(barStart, System.Globalization.CultureInfo.InvariantCulture, out double at) ? at : _tempoBarStart;
                _tempoRevision++;
                return (new { tempo = TempoNow() }, true);
            }

            case UiCommandNames.TempoGrid:
            {
                if (_live is not null) throw new MockCommandException(StemSplitter.Core.Player.StemPlayer.TempoNotLive);
                RequireTrack();
                var tempo = TempoNow()!;
                var grid = MockGrid();
                double sr = grid.SampleRate;
                return (new
                {
                    bpm = tempo.Bpm, source = tempo.Source, confidence = tempo.Confidence, beatsPerBar = tempo.BeatsPerBar, revision = tempo.Revision,
                    beats = grid.Beats.Select(b => Math.Round(b / sr, 5)).ToArray(), bars = grid.Bars.ToArray(),
                    barStartIndex = grid.BarStartIndex >= 0 ? grid.BarStartIndex : (int?)null,
                    usable = grid.Usable.Select(u => new[] { Math.Round(u.From / sr, 5), Math.Round(u.To / sr, 5) }).ToArray(),
                }, false);
            }

            case UiCommandNames.LoopToggle:
                RequireTrack();
                if (_live is not null) throw new MockCommandException(StemSplitter.Core.Player.StemPlayer.LoopNotLive);
                if (_loop is null) throw new MockCommandException("There is no loop to turn on. Set one first.");
                _loop = _loop with { On = Bool(a, "on") ?? !_loop.On };
                if (!_loop.On) _trOn = false;
                return (new { loop = _loop }, true);

            case UiCommandNames.LoopClear:
                RequireTrack();
                if (_live is not null) throw new MockCommandException(StemSplitter.Core.Player.StemPlayer.LoopNotLive);
                _loop = null;
                _trOn = false;
                return (new { loop = _loop }, true);

            case UiCommandNames.StemGain:
                SetMixer(Str(a, "stem"), m => m with { Db = Math.Clamp(Num(a, "db") ?? 0, -60, 6) });
                return (null, true);
            case UiCommandNames.StemMute:
                SetMixer(Str(a, "stem"), m => m with { Mute = Bool(a, "on") ?? !m.Mute });
                return (null, true);
            case UiCommandNames.StemSolo:
                SetMixer(Str(a, "stem"), m => m with { Solo = Bool(a, "on") ?? !m.Solo });
                return (null, true);
            case UiCommandNames.MasterGain:
                _masterDb = Math.Clamp(Num(a, "db") ?? 0, -60, 6);
                return (null, true);
            case UiCommandNames.MixerReset:
                foreach (var key in _mixer.Keys.ToList()) _mixer[key] = default;
                _masterDb = 0;
                return (null, true);
            case UiCommandNames.SoloOthers:
                _soloOthersDb = StemSplitter.Core.Mixer.MixerLogic.ClampSoloOthersDb(Num(a, "db") ?? StemSplitter.Core.Mixer.MixerLogic.SoloOthersOff);
                return (null, true);
            case UiCommandNames.PlaybackSpeed:
                if (Num(a, "percent") is { } percent && _live is null)
                {
                    _speed = Math.Clamp(Math.Round(percent / 5) * 0.05, 0.5, 1.25);
                    _trOn = false; // a speed set by hand stops the trainer
                }
                return (null, true);

            case UiCommandNames.TrainerSet:
            {
                if (_live is not null) throw new MockCommandException(StemSplitter.Core.Player.StemPlayer.TrainerNotLive);
                RequireTrack();
                var saved = TrainerPlanSaved();
                var plan = new StemSplitter.Core.Player.SpeedTrainerPlan((int)(Num(a, "start") ?? saved.Start), (int)(Num(a, "step") ?? saved.Step),
                    (int)(Num(a, "every") ?? saved.Every), (int)(Num(a, "target") ?? saved.Target));
                if (StemSplitter.Core.Player.SpeedTrainer.Problem(plan) is { } problem) throw new MockCommandException(problem);
                if (Bool(a, "on") == false)
                {
                    _trOn = false;
                }
                else
                {
                    if (_loop is not { On: true }) throw new MockCommandException(StemSplitter.Core.Localization.CoreText.Get("Player.TrainerNeedsLoop"));
                    if (Scenario.NoTimeStretch) throw new MockCommandException(StemSplitter.Core.Localization.CoreText.Get("Player.SpeedUnavailable"));
                    _trPlan = plan;
                    _trOn = true;
                    _trBoundaries = 0;
                    _speed = plan.Start / 100.0;
                }
                _settings = _settings with { Trainer = new UiTrainerPlan(plan.Start, plan.Step, plan.Every, plan.Target) };
                return (new { trainer = TrainerNow() }, true);
            }

            case UiCommandNames.TrainerStop:
                if (_live is not null) throw new MockCommandException(StemSplitter.Core.Player.StemPlayer.TrainerNotLive);
                _trOn = false;
                return (new { trainer = TrainerNow() }, true);
            case UiCommandNames.PlaybackTranspose:
                if (Num(a, "semitones") is { } semitones && _live is null) _transpose = (int)Math.Clamp(Math.Round(semitones), -6, 6);
                return (null, true);

            case UiCommandNames.LibraryList:
                return (new LibraryListResult(_library.OrderByDescending(t => t.LastUsed).Select(t => t with { Bytes = MockBytes(t) }).ToList(), Space: new LibrarySpaceInfo(
                    _library.Where(t => t.Kept).Sum(MockBytes), _library.Where(t => !t.Kept).Sum(MockBytes), 20L << 30)), false);

            case UiCommandNames.LibraryKeep:
            {
                var at = _library.FindIndex(t => t.Id == Str(a, "id"));
                if (at < 0) throw new MockCommandException("That track is no longer in the library.");
                _library[at] = _library[at] with { Kept = Bool(a, "on") ?? true };
                return (null, false);
            }

            case UiCommandNames.LibraryShare:
            {
                bool accept = Bool(a, "accept") == true;
                if (Scenario.Sharing.Status == "off" && (accept || Bool(a, "check") == true) && Scenario.SharingProblem is { } problem)
                    throw new MockCommandException(problem);
                if (accept && Scenario.Sharing.Status == "off") Scenario.Sharing = new SharingInfo("on", Scenario.Sharing.Folder);
                return (Scenario.Sharing, false);
            }

            case UiCommandNames.AppsList:
                return (new AppsListResult(Scenario.AllowedApps.ToList()), false);

            case UiCommandNames.AppsRemove:
                Scenario.AllowedApps.RemoveAll(x => x.Id == Str(a, "id"));
                return (null, false);

            case UiCommandNames.LibraryInfo:
            {
                var id = Str(a, "id") ?? throw new MockCommandException("Say which track.");
                var t = _track?.Id == id ? _track : _library.FirstOrDefault(x => x.Id == id)
                    ?? throw new MockCommandException("That track is no longer in the library.");
                return (new LibraryInfoResult(t, Bool(a, "peaks") == false ? null : MakePeaks(t)), false);
            }

            case UiCommandNames.LibraryDelete:
            {
                var id = Str(a, "id") ?? throw new MockCommandException("Say which track.");
                if (_track?.Id == id) throw new MockCommandException("That track is open. Open another one first, then delete it.");
                _library.RemoveAll(t => t.Id == id);
                return (null, false);
            }

            case UiCommandNames.ModelsList:
                return (new ModelsListInfo([MockModel()]), false);

            case UiCommandNames.Doctor:
                return (Doctor(), false);

            case UiCommandNames.Bench:
                return (new BenchShareResult(MockBenchShare()), false);

            case UiCommandNames.DevicesList:
                return (new DevicesResult(Str(a, "kind") == "input" ? Inputs : Outputs), false);

            case UiCommandNames.CaptureSources:
                return (CaptureSources(), false);

            case UiCommandNames.CaptureStart:
                if (Str(a, "simulate") is { } file) return (BeginLive(Path.GetFileNameWithoutExtension(file)), true);
                return (StartCapture(Str(a, "kind") ?? "system", Str(a, "id") ?? "system"), true);

            case UiCommandNames.CaptureStop:
                return (StopCapture(), true);

            case UiCommandNames.MonitorSet:
                _monitor = _monitor with
                {
                    Device = Str(a, "device") ?? _monitor.Device,
                    On = Bool(a, "on") ?? _monitor.On,
                    GainDb = Num(a, "gainDb") is { } g ? Math.Clamp(g, -60, 6) : _monitor.GainDb,
                };
                if (_monitor.On && _monitor.Device is null) _monitor = _monitor with { Device = Inputs[0].Name };
                if (_monitor.On && Scenario.MicrophonePermission != "granted")
                {
                    _monitor = _monitor with { On = false };
                    throw new MockCommandException(MicrophoneSentence());
                }
                return (null, true);

            case UiCommandNames.RecordStart:
            {
                if (_recording.Active) return (new RecordResult(_recording.Path), false);
                var label = _live?.Source ?? _track?.Title ?? "Input";
                var stamp = _now().ToLocalTime().ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture);
                var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Music", "Stem Splitter", $"{stamp} {label}.wav");
                _recording = new RecordingSnapshot(true, path, 0);
                return (new RecordResult(path), true);
            }

            case UiCommandNames.RecordStop:
                _recording = _recording with { Active = false };
                return (new RecordResult(_recording.Path), true);

            case UiCommandNames.SettingsGet:
                return (_settings, false);

            case UiCommandNames.SettingsSet:
                _settings = _settings with
                {
                    KeepLiveStems = Bool(a, "keepLiveStems") ?? _settings.KeepLiveStems,
                    OutputDevice = Str(a, "outputDevice") ?? _settings.OutputDevice,
                    InputDevice = Str(a, "inputDevice") ?? _settings.InputDevice,
                    FirstRunDone = Bool(a, "firstRunDone") ?? _settings.FirstRunDone,
                    Decoder = Str(a, "decoder") ?? _settings.Decoder,
                    LoopSnap = Str(a, "loopSnap") is { } snap ? (snap == "beat" ? null : snap) : _settings.LoopSnap,
                };
                return (_settings, true);

            case UiCommandNames.ShellReveal:
                LastReveal = Str(a, "path") ?? Str(a, "track");
                return (null, false);

            case UiCommandNames.Export:
            {
                var id = Str(a, "id");
                var track = (_track?.Id == id ? _track : null) ?? _library.FirstOrDefault(t => t.Id == id)
                    ?? throw new MockCommandException("No track with that id. See library list.");
                var format = Str(a, "format") ?? "wav";
                var stems = a.TryGetProperty("stem", out var s) && s.ValueKind == JsonValueKind.Array
                    ? s.EnumerateArray().Select(e => e.GetString()!).ToList()
                    : track.Sources.ToList();
                var folder = Path.Combine(Str(a, "outputDir") ?? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), track.Title);
                var mix = a.TryGetProperty("mix", out var m) && m.ValueKind == JsonValueKind.True;
                LastExport = (id!, format, stems, folder, mix);
                var names = mix
                    ? [StemSplitter.Core.Commands.MixFileName.For(track.Title, track.Sources, stems, StemSplitter.Core.Commands.ExportFormats.Parse(format))]
                    : stems.Select(n => n + "." + format).ToList();
                return (new ExportFilesResult(track.Id, track.Title, folder, names.Select(n => Path.Combine(folder, n)).ToList()), false);
            }

            case UiCommandNames.PermissionsRequest:
                if (Str(a, "kind") == "microphone")
                {
                    if (Scenario.MicrophonePermission == "notDetermined") Scenario.MicrophonePermission = "granted";
                }
                else if (Scenario.SystemAudioPermission == "notDetermined")
                {
                    Scenario.SystemAudioPermission = "granted";
                }
                return (null, false);

            default:
                throw new MockCommandException($"The mock does not know the command \"{name}\".");
        }
    }

    /// <summary>A benchmark result in the mock: the MacBook Air's measured numbers (M23), no address built in.</summary>
    private StemSplitter.Core.Hardware.BenchmarkShareMessage MockBenchShare()
    {
        bool gpu = Scenario.Tier == HardwareTier.Gpu;
        var report = new StemSplitter.Core.Hardware.BenchmarkShareReport(1, "0.3.0", "macOS 27.2.1", "arm64", "Apple M4", 10, 24,
            "Apple M4 (10 cores)", "coreml", "cpuAndGPU", "htdemucs", gpu ? 10.3 : 2.1, 0.59, 0.71, gpu ? 0.69 : 4.6,
            gpu ? 0.340 : 2.2, gpu ? 0.348 : 2.3, 713, gpu ? 8.99 : 12.9, gpu ? "gpu" : "cpu", gpu, 60,
            _now().UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        return StemSplitter.Core.Hardware.BenchmarkShare.Build(report, null);
    }

    private StemSplitter.Core.Player.SpeedTrainerPlan TrainerPlanSaved() =>
        _settings.Trainer is { } t ? new(t.Start, t.Step, t.Every, t.Target) : StemSplitter.Core.Player.SpeedTrainerPlan.Default;

    private void RequireTrack()
    {
        if (_track is null && _live is null) throw new MockCommandException("Open a song first.");
    }

    private object? Load(string? path, string? id)
    {
        if (_live is not null) StopCapture();
        _loop = null;
        ResetTrainer();
        _ciTapped = null;
        _tempoFactor = 1;
        _tempoNudgeMs = 0;
        _tempoBeatsPerBar = 4;
        _tempoBarStart = null;
        _tempoRevision++;
        TrackInfo track;
        if (id is not null)
        {
            track = _library.FirstOrDefault(t => t.Id == id) ?? throw new MockCommandException("That track is no longer in the library.");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(path)) throw new MockCommandException("Say which file to open.");
            var file = Path.GetFileName(path);
            // The built-in decoder reads these; anything else needs ffmpeg.
            var kind = Path.GetExtension(path).ToLowerInvariant();
            if (Scenario.FFmpegMissing && kind is ".ogg" or ".opus" or ".wma" or ".ape" or ".mka")
                throw new MockCommandException($"Opening {kind.TrimStart('.').ToUpperInvariant()} files needs ffmpeg, and ffmpeg is not installed.", "decoder.needsFfmpeg");
            if (Scenario.ModelMissing)
                throw new MockCommandException(EngineException.ModelNotSetUpSentence, EngineException.ModelNotSetUpCode);
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (Scenario.FailNextLoad || ext is ".txt" or ".pdf" or ".png" or ".jpg" or ".zip" or ".doc" or ".docx")
            {
                Scenario.FailNextLoad = false;
                _track = null;
                _ready = [];
                _status = PlayerStatus.Error;
                _error = $"“{file}” is not an audio file Stem Splitter can read. Try an MP3, WAV, FLAC, M4A, AIFF or OGG file.";
                return null;
            }
            var hash = (uint)StableHash(path);
            var duration = 150 + hash % 150 + (hash % 10) / 10.0;
            track = NewTrack($"{hash:x8}{hash:x8}-htdemucs", Path.GetFileNameWithoutExtension(path), duration, readyFraction: 0);
            _library.RemoveAll(t => t.Id == track.Id);
            _library.Insert(0, track);
        }

        track = track with { LastUsed = _now() };
        ReplaceInLibrary(track);
        _track = track;
        _ready = track.ChunksReady.Count == track.NumChunks ? track.ChunksReady.ToArray() : new bool[track.NumChunks];
        _priority = 0;
        _sepCredit = 0;
        _position = 0;
        _wantPlay = false;
        _error = null;
        _openLeft = track.Complete ? 0.15 : 0.9;
        _status = Scenario.Tier == HardwareTier.Cpu && !track.Complete ? PlayerStatus.Splitting : PlayerStatus.Loading;
        if (track.Complete) _status = PlayerStatus.Ready;
        else if (Scenario.ModelMissing)
        {
            // As the real player: the song opens, and its split fails on its own.
            _status = PlayerStatus.Error;
            _error = EngineException.ModelNotSetUpSentence;
        }
        return track;
    }

    private void SetMixer(string? stem, Func<(double Db, bool Mute, bool Solo), (double Db, bool Mute, bool Solo)> change)
    {
        if (stem is null) throw new MockCommandException("Say which stem.");
        var sources = CurrentSources();
        if (!sources.Contains(stem)) throw new MockCommandException($"There is no stem called \"{stem}\".");
        _mixer[stem] = change(_mixer.GetValueOrDefault(stem));
    }

    private IReadOnlyList<string> CurrentSources() => _track?.Sources ?? (_live is not null ? DefaultSources : []);

    // ------------------------------------------------------------------ the model setup (D8)

    private DateTimeOffset? _modelInstalledUtc;

    private const string MockCheckpointUrl = "https://dl.fbaipublicfiles.com/demucs/hybrid_transformer/955717e8-8726e21a.th";
    private const long MockCheckpointBytes = 84_141_911;

    private ModelSetupInfo MockModel() => new(
        "htdemucs", "coreml", !Scenario.ModelMissing, true,
        Scenario.ModelMissing ? "htdemucs is not set up yet: it is built on this computer from its publisher's download." : null,
        MockCheckpointBytes, Scenario.ModelMissing ? Scenario.ModelPartialBytes : 0, true, MockCheckpointUrl,
        Scenario.ModelConsentUtc, Scenario.ModelMissing ? null : _modelInstalledUtc ?? _now().AddDays(-3));

    /// <summary>
    /// <c>models.install</c> as the real command behaves, without a download: the consent rule, the four steps with
    /// their sentences, a hold part way for screenshots and cancel, and the failures by code.
    /// </summary>
    private async Task<JsonElement> MockModelInstallAsync(JsonElement args, IProgress<CommandProgress>? progress, CancellationToken ct)
    {
        static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, BusClient.Json);
        bool accept = args.TryGetProperty("accept", out var a) && a.ValueKind == JsonValueKind.True;
        bool rebuild = args.TryGetProperty("rebuild", out var r) && r.ValueKind == JsonValueKind.True;
        if (!Scenario.ModelMissing && !rebuild) return Json(new ModelInstallInfo("htdemucs", true, "htdemucs is installed.", "coreml"));
        if (Scenario.ModelConsentUtc is null)
        {
            if (!accept)
                return Json(new { error = new { message = "Setting up htdemucs needs your agreement first.", code = "consentRequired" } });
            Scenario.ModelConsentUtc = _now();
        }

        const double mb = 1e6;
        long have = Scenario.ModelPartialBytes;
        for (long bytes = have; ; bytes = Math.Min(MockCheckpointBytes, bytes + 8_400_000))
        {
            ct.ThrowIfCancellationRequested();
            double got = (double)bytes / MockCheckpointBytes;
            progress?.Report(new CommandProgress($"Downloading from Meta's server: {(bytes / mb).ToString("0.0", CultureInfo.InvariantCulture)} of 84.1 MB", got * 0.80, "download"));
            if (Scenario.ModelSetupHoldAt is { } hold && got >= hold)
            {
                Scenario.ModelPartialBytes = bytes;
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false); // until cancelled
            }
            if (Scenario.ModelSetupFailure is "network" or "sourceGone" or "diskFull" && got >= 0.4)
            {
                Scenario.ModelPartialBytes = Scenario.ModelSetupFailure == "sourceGone" ? 0 : bytes;
                return Failure(Scenario.ModelSetupFailure);
            }
            if (bytes >= MockCheckpointBytes) break;
        }
        Scenario.ModelPartialBytes = 0;
        progress?.Report(new CommandProgress("Checking the download's fingerprint (SHA-256)", 0.80, "check"));
        if (Scenario.ModelSetupFailure is { } code) return Failure(code);
        progress?.Report(new CommandProgress("Building the model on this computer: 209.2 MB written", 0.84, "build"));
        progress?.Report(new CommandProgress("Checking the built model", 0.88, "build"));
        progress?.Report(new CommandProgress("Compiling the model for this computer and measuring its speed", 0.93, "compile"));
        Scenario.ModelMissing = false;
        _modelInstalledUtc = _now();
        return Json(new ModelInstallInfo("htdemucs", true, "htdemucs is set up: built on this computer from the weights downloaded from Meta's server.", "coreml"));

        JsonElement Failure(string failure)
        {
            Scenario.ModelSetupFailure = null; // the next try goes through
            var kind = StemSplitter.Core.Models.ModelSetupNotice.KindOf(failure);
            string message = StemSplitter.Core.Models.ModelSetupNotice.Plain(kind) ?? "Setup stopped.";
            string detail = kind switch
            {
                StemSplitter.Core.Models.ModelStoreErrorKind.Network => "Downloading 955717e8-8726e21a.th for htdemucs stopped: The network connection was lost.",
                StemSplitter.Core.Models.ModelStoreErrorKind.SourceGone => "955717e8-8726e21a.th is no longer at dl.fbaipublicfiles.com (the server answered 404).",
                StemSplitter.Core.Models.ModelStoreErrorKind.HashMismatch => "htdemucs was not installed: 955717e8-8726e21a.th does not match its SHA-256 (expected 8726e21a9939..., got 3f0c92ab17d4...).",
                StemSplitter.Core.Models.ModelStoreErrorKind.DiskFull => "No space left on device.",
                _ => failure,
            };
            return Json(new { error = new { message, code = failure, detail } });
        }
    }

    private DoctorResult Doctor() => new(
        Scenario.Tier,
        Scenario.Tier == HardwareTier.Gpu
            ? "This Mac separates about 24 times faster than it plays, so songs start in a few seconds and live capture is available."
            : "This Mac separates slower than a song plays, so each song splits first and then plays, and live capture is not available.",
        "coreml",
        Scenario.ModelMissing
            ? new DoctorCheck(false, "htdemucs is not set up yet: it is built on this computer from its publisher's download.", "Install the model, then try again.", "stem-splitter models install htdemucs")
            : new DoctorCheck(true, "The htdemucs model is ready and runs on the coreml engine."),
        "htdemucs",
        FFmpegCheck(),
        new DoctorCheck(true, "Playing through " + (_settings.OutputDevice ?? Outputs[0].Name) + "."),
        DecoderCheck());

    private bool DecoderIs(string code) => string.Equals(_settings.Decoder ?? "auto", code, StringComparison.Ordinal);

    private DoctorCheck FFmpegCheck()
    {
        bool required = DecoderIs("ffmpeg");
        if (!Scenario.FFmpegMissing) return new DoctorCheck(true, "ffmpeg 8.1 is installed at /usr/local/bin/ffmpeg.", Optional: !required);
        return required
            ? new DoctorCheck(false, "ffmpeg was not found.", "Install ffmpeg: it reads your music files and writes MP3s.", "brew install ffmpeg")
            : new DoctorCheck(false, "ffmpeg is not installed. That is fine: songs open without it.", "Only needed to open formats other than MP3, AAC and M4A, ALAC, WAV, AIFF and FLAC, and to export MP3. Install it to add those.", "brew install ffmpeg", Optional: true);
    }

    private DoctorCheck DecoderCheck() =>
        DecoderIs("ffmpeg") ? new DoctorCheck(true, "Songs are opened with ffmpeg only.")
        : DecoderIs("builtin") ? new DoctorCheck(true, "Songs are opened by the built-in decoder, which reads MP3, AAC and M4A, ALAC, WAV, AIFF and FLAC.")
        : Scenario.FFmpegMissing ? new DoctorCheck(true, "The built-in decoder reads MP3, AAC and M4A, ALAC, WAV, AIFF and FLAC. Other formats need ffmpeg, which is not installed.")
        : new DoctorCheck(true, "The built-in decoder reads MP3, AAC and M4A, ALAC, WAV, AIFF and FLAC; ffmpeg opens anything else.");

    private static readonly DeviceInfo[] Outputs =
    [
        new("builtin-out", "Mac Studio Speakers", true),
        new("usb-iface-out", "USB Audio Interface", false),
        new("headphones", "External Headphones", false),
    ];

    private static readonly DeviceInfo[] Inputs =
    [
        new("usb-iface-in", "USB Audio Interface", true),
        new("ext-mic", "External Microphone", false),
    ];

    private CaptureSourcesResult CaptureSources()
    {
        var unsupported = Scenario.CaptureUnsupportedReason;
        var sources = new List<CaptureSourceInfo>
        {
            new("system", "system", "System"),
            new("app", "com.apple.Safari", "Safari"),
            new("app", "com.apple.QuickTimePlayerX", "QuickTime Player"),
            new("app", "org.videolan.vlc", "VLC"),
            new("app", "org.mozilla.firefox", "Firefox", Idle: true),
            new("app", "com.apple.Music", "Music", Idle: true),
        };
        sources.AddRange(Inputs.Select(d => new CaptureSourceInfo("input", d.Id, d.Name)));
        return new CaptureSourcesResult(
            sources,
            unsupported is null ? new CapabilityInfo(true) : new CapabilityInfo(false, unsupported),
            unsupported is null ? new CapabilityInfo(true) : new CapabilityInfo(false, unsupported),
            new CapabilityInfo(true),
            Scenario.SystemAudioPermission,
            Scenario.MicrophonePermission,
            Scenario.ModelMissing ? EngineException.ModelNotSetUpSentence
                : Scenario.Tier == HardwareTier.Cpu
                ? "This Mac separates slower than realtime, so it cannot keep up with live audio. Songs from files still work."
                : null);
    }

    private object? StartCapture(string kind, string id)
    {
        var sources = CaptureSources();
        if (sources.TierRefusal is { } refusal) throw new MockCommandException(refusal);
        var target = sources.Sources.FirstOrDefault(s => s.Id == id && s.Kind == kind)
            ?? throw new MockCommandException("That source is not available any more.");
        if (kind != "input" && Scenario.CaptureUnsupportedReason is { } reason) throw new MockCommandException(reason);
        if (kind != "input" && Scenario.SystemAudioPermission != "granted") throw new MockCommandException(SystemAudioSentence());
        if (kind == "input" && Scenario.MicrophonePermission != "granted") throw new MockCommandException(MicrophoneSentence());

        return BeginLive(target.Name);
    }

    private object? BeginLive(string name)
    {
        if (_live is null) _trackBeforeLive = _track;
        ResetTrainer();
        _live = new LiveSnapshot(name, Scenario.LiveDelaySeconds, _settings.KeepLiveStems);
        _liveElapsed = 0;
        _liveAtEdge = true;
        _livePaused = false;
        _liveNotice = null;
        _liveNoticeKind = null;
        _track = null;
        _ready = [];
        _position = 0;
        _status = PlayerStatus.Playing;
        _error = null;
        return null;
    }

    private CaptureStopInfo? StopCapture()
    {
        if (_live is null) return null;
        var source = _live.Source;
        var captured = _liveElapsed;
        TrackInfo? kept = null;
        if (_live.KeepingStems)
        {
            kept = NewTrack("live" + ((uint)StableHash(_live.Source + _liveElapsed)).ToString("x8", CultureInfo.InvariantCulture) + "0000-htdemucs",
                $"Live: {_live.Source}", Math.Max(1, _liveElapsed - _live.DelaySeconds), readyFraction: 1) with { Kind = "capture", LastUsed = _now() };
            _library.Insert(0, kept);
        }
        _live = null;
        _liveElapsed = 0;
        _liveNotice = null;
        _liveNoticeKind = null;
        _track = null;
        _status = PlayerStatus.Empty;
        _position = 0;
        if (_trackBeforeLive is { } back)
        {
            Load(null, back.Id);
            if (_library.All(t => t.Id != back.Id)) { _track = null; _status = PlayerStatus.Empty; }
        }
        var restored = _track?.Id;
        _trackBeforeLive = null;
        return new CaptureStopInfo(source, captured, 0, kept, restored);
    }

    private static string SystemAudioSentence() =>
        "Stem Splitter is not allowed to capture audio. Turn it on in System Settings, Privacy & Security, Screen & System Audio Recording.";

    private static string MicrophoneSentence() =>
        "Stem Splitter is not allowed to use the microphone. Turn it on in System Settings, Privacy & Security, Microphone.";

    // ------------------------------------------------------------------ snapshot

    private void Publish(bool raise)
    {
        PlayerSnapshot snap;
        lock (_gate)
        {
            var sources = CurrentSources();
            snap = new PlayerSnapshot
            {
                Mode = _live is null ? PlayerMode.File : PlayerMode.Live,
                Status = _status,
                Position = _position,
                Duration = _live is not null ? LiveEdge : _track?.Duration ?? 0,
                Track = _track,
                ChunksReady = _ready.ToArray(),
                Stems = sources.Select(n =>
                {
                    var m = _mixer.GetValueOrDefault(n);
                    return new StemSnapshot(n, m.Db, m.Mute, m.Solo);
                }).ToList(),
                MasterDb = _masterDb,
                SoloOthersDb = _soloOthersDb,
                Speed = _live is null ? _speed : 1,
                Transpose = _live is null ? _transpose : 0,
                Tier = Scenario.Tier,
                Live = _live is null ? null : _live with
                {
                    SecondsCaptured = _liveElapsed,
                    AtLiveEdge = _liveAtEdge,
                    Notice = _liveNotice,
                    NoticeKind = _liveNoticeKind,
                },
                Monitor = _monitor,
                Recording = _recording,
                Loop = _live is null ? LoopNow() : null,
                CountIn = _live is null ? CountInNow() : null,
                Tempo = _live is null ? TempoNow() : null,
                Trainer = TrainerNow(),
                Error = _status == PlayerStatus.Error ? _error : null,
            };
            Volatile.Write(ref _current, snap);
        }
        if (!raise) return;
        Changed?.Invoke(snap);
        if (snap is { Mode: PlayerMode.File, Track: { } track })
        {
            int ready = snap.ChunksReady.Count(r => r), total = snap.ChunksReady.Count;
            var state = snap.Error is not null ? SplitState.Failed : ready == total ? SplitState.Done : SplitState.Splitting;
            SplitChanged?.Invoke(new SplitNews(track.Id, track.Title, state, ready, total, Error: snap.Error));
        }
    }

    private TempoSnapshot? TempoNow()
    {
        if (_track is null) return null;
        bool corrected = _ciTapped is not null || _tempoFactor != 1 || _tempoNudgeMs != 0 || _tempoBeatsPerBar != 4 || _tempoBarStart is not null;
        bool detected = !Scenario.NoSteadyBeat;
        if (!detected && _ciTapped is null)
            return new TempoSnapshot(null, TempoSource.None, null, 0, _tempoBeatsPerBar, null, 0, _tempoRevision, FactorNow());
        double bpm = Math.Round((_ciTapped ?? MockDetectedBpm) * _tempoFactor, 1);
        var origin = detected ? Scenario.TempoFromOthers ? TempoOrigin.Others : TempoOrigin.Drums : (TempoOrigin?)null;
        return new TempoSnapshot(bpm, corrected ? TempoSource.Tapped : TempoSource.Detected, origin, detected ? Scenario.TempoFromOthers ? 0.71 : 0.92 : 0,
            _tempoBeatsPerBar, _tempoBarStart ?? 0.5, _tempoNudgeMs, _tempoRevision, FactorNow());
    }

    private TempoFactor FactorNow() => _tempoFactor switch { 0.5 => TempoFactor.Half, 2 => TempoFactor.Double, _ => TempoFactor.Normal };

    // The mock's grid in effect: a steady one at the tempo in effect from 0.5 s in (as a typed tempo would be), with the
    // corrections applied by the core's own grid code; none with no steady beat; a drumless break with a patchy one.
    private StemSplitter.Core.Tempo.TempoGrid? _grid;
    private long _gridRevision = -1;
    private (string?, double?, bool, bool) _gridKey;

    private StemSplitter.Core.Tempo.TempoGrid MockGrid()
    {
        int sr = _track?.SampleRate ?? 44100;
        var key = (_track?.Id, _ciTapped, Scenario.NoSteadyBeat, Scenario.PatchyGrid);
        if (_grid is not null && _gridRevision == _tempoRevision && _gridKey == key) return _grid;
        _gridRevision = _tempoRevision;
        _gridKey = key;
        if (_track is null || (Scenario.NoSteadyBeat && _ciTapped is null)) return _grid = StemSplitter.Core.Tempo.TempoGrid.None(sr);
        var correction = new StemSplitter.Core.Tempo.TrackTempo(_ciTapped ?? MockDetectedBpm, 0.5, _tempoFactor, _tempoNudgeMs, _tempoBarStart, _tempoBeatsPerBar);
        var grid = correction.Apply(null, ToSample(_track.Duration), sr);
        if (Scenario.PatchyGrid && _ciTapped is null && grid.Usable.Count > 0)
        {
            // Nothing trusted in a drumless break from 45 % to 55 % of the song.
            var span = grid.Usable[0];
            double cutFrom = _track.Duration * 0.45 * sr, cutTo = _track.Duration * 0.55 * sr;
            grid = StemSplitter.Core.Tempo.TempoGrid.FromParts(sr, grid.Bpm, 0.9, grid.BeatsPerBar, grid.Beats, grid.Bars, grid.BarStartIndex,
                [new(span.From, cutFrom), new(cutTo, span.To)]);
        }
        return _grid = grid;
    }

    private long ToSample(double seconds) => (long)Math.Round(seconds * (_track?.SampleRate ?? 44100));

    private static StemSplitter.Core.Player.LoopSnap SnapOf(string? name) => name switch
    {
        "off" => StemSplitter.Core.Player.LoopSnap.Off,
        "bar" => StemSplitter.Core.Player.LoopSnap.Bar,
        _ => StemSplitter.Core.Player.LoopSnap.Beat,
    };

    private void SetLoopRegion(long start, long end, bool on)
    {
        double sr = _track?.SampleRate ?? 44100;
        _loop = new LoopSnapshot(Math.Round(start / sr, 6), Math.Round(end / sr, 6), on);
    }

    /// <summary>The loop with what its edges sit on, worked out from the grid each time (as the player does).</summary>
    private LoopSnapshot? LoopNow()
    {
        if (_loop is null || _track is null) return _loop;
        var on = StemSplitter.Core.Tempo.BeatSnap.Classify(ToSample(_loop.Start), ToSample(_loop.End), MockGrid());
        var snap = on.Snap switch
        {
            StemSplitter.Core.Player.LoopSnap.Bar => LoopSnap.Bar,
            StemSplitter.Core.Player.LoopSnap.Beat => LoopSnap.Beat,
            _ => LoopSnap.Off,
        };
        return _loop with { Snap = snap, Bars = on.Bars };
    }

    private CountInSnapshot CountInNow()
    {
        var source = _track is null ? TempoSource.None : TempoNow()!.Source;
        double bpm = source == TempoSource.None ? _ciBpm : TempoNow()!.Bpm!.Value;
        double beat = 60.0 / bpm;
        int sounding = _countLeft > 0 ? Math.Min(_ciBeats, (int)((_ciBeats * beat - _countLeft) / beat) + 1) : 0;
        double? detected = _track is null || Scenario.NoSteadyBeat ? null : MockDetectedBpm;
        return new CountInSnapshot(_ciOn, _ciBeats, bpm, _ciFromLoop, sounding, source, detected, detected is null ? 0 : 0.9);
    }

    private void ReplaceInLibrary(TrackInfo track)
    {
        var i = _library.FindIndex(t => t.Id == track.Id);
        if (i >= 0) _library[i] = track;
    }

    // ------------------------------------------------------------------ seed data

    private void SeedLibrary()
    {
        var now = _now();
        _library.Add(NewTrack("3fa1c2d4e5b60718-htdemucs", "The Meters - Cissy Strut", 185.4, 1) with { LastUsed = now.AddMinutes(-14) });
        _library.Add(NewTrack("9b2e7c11a0d4f388-htdemucs", "Vulfpeck - Dean Town", 213.0, 1) with { LastUsed = now.AddHours(-3) });
        _library.Add(NewTrack("live5c0a77e2b913-htdemucs", "Live: Safari", 1342.0, 1) with { Kind = "capture", LastUsed = now.AddDays(-1).AddHours(-2) });
        _library.Add(NewTrack("1c0ffee2d3e4f5a6-htdemucs", "James Jamerson practice loop", 96.2, 0.4) with { LastUsed = now.AddDays(-2) });
        _library.Add(NewTrack("70b5aa9e2c3d4e1f-htdemucs", "Stevie Wonder - I Wish", 252.7, 1) with { LastUsed = now.AddDays(-6) });
        _library.Add(NewTrack("e4d3c2b1a0f9e8d7-htdemucs", "Rehearsal take 3 (set opener)", 301.9, 1) with { LastUsed = now.AddDays(-19) });
    }

    /// <summary>Changes a song of the library, for tests and pictures.</summary>
    public void EditSong(string id, Func<TrackInfo, TrackInfo> change)
    {
        lock (_gate)
        {
            var at = _library.FindIndex(t => t.Id == id);
            _library[at] = change(_library[at]);
        }
    }

    /// <summary>A song's size: what a test gave it, else that of its stems.</summary>
    private static long MockBytes(TrackInfo track) => track.Bytes > 0 ? track.Bytes : track.NumSamples * 4 * track.Sources.Count;

    private static TrackInfo NewTrack(string id, string title, double duration, double readyFraction)
    {
        const int chunk = 441000;
        var samples = (long)(duration * 44100);
        var chunks = (int)((samples + chunk - 1) / chunk);
        var readyCount = (int)Math.Round(chunks * readyFraction);
        var ready = Enumerable.Range(0, chunks).Select(i => i < readyCount).ToArray();
        return new TrackInfo
        {
            Id = id,
            Title = title,
            Sources = DefaultSources,
            NumSamples = samples,
            Duration = duration,
            ChunkSamples = chunk,
            NumChunks = chunks,
            ChunksReady = ready,
            Complete = readyCount == chunks,
        };
    }

    /// <summary>A plausible song-shaped overview: intro, verses, a louder chorus, a breakdown, an outro.</summary>
    private static PeaksData MakePeaks(TrackInfo t)
    {
        const int buckets = 1200;
        var seed = StableHash(t.Id);
        var min = new float[buckets];
        var max = new float[buckets];
        for (var i = 0; i < buckets; i++)
        {
            var x = (double)i / buckets;
            var section = x < 0.06 ? 0.35 : x < 0.3 ? 0.62 : x < 0.42 ? 0.9 : x < 0.6 ? 0.66 : x < 0.68 ? 0.3 : x < 0.88 ? 0.95 : 0.5 * (1 - (x - 0.88) / 0.12) + 0.1;
            var beat = 0.75 + 0.25 * Math.Abs(Math.Sin(i * 0.9 + seed % 7));
            var n = Noise(t.Id, i) + 0.5;
            var hi = section * beat * (0.7 + 0.3 * n);
            max[i] = (float)Math.Clamp(hi, 0.02, 1);
            min[i] = (float)-Math.Clamp(hi * (0.85 + 0.2 * (Noise(t.Id, i + 9999) + 0.5)), 0.02, 1);
        }
        return new PeaksData(buckets, min, max);
    }

    private static int StableHash(string s)
    {
        unchecked
        {
            var h = (int)2166136261;
            foreach (var c in s) h = (h ^ c) * 16777619;
            return h & 0x7fffffff;
        }
    }

    // ------------------------------------------------------------------ arguments and catalog

    private static string? Str(JsonElement a, string name) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement a, string name) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static bool? Bool(JsonElement a, string name) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    private static IReadOnlyList<CommandSpec> BuildCatalog()
    {
        (string Name, string Summary, CommandScope Scope)[] specs =
        [
            (UiCommandNames.Load, "Open a song file or a library track.", CommandScope.Remote),
            (UiCommandNames.Play, "Play.", CommandScope.Remote),
            (UiCommandNames.Pause, "Pause.", CommandScope.Remote),
            (UiCommandNames.Seek, "Jump to a position in seconds.", CommandScope.Remote),
            (UiCommandNames.LoopSet, "Set the A/B loop.", CommandScope.Remote),
            (UiCommandNames.LoopToggle, "Turn the A/B loop on or off.", CommandScope.Remote),
            (UiCommandNames.LoopClear, "Remove the A/B loop.", CommandScope.Remote),
            (UiCommandNames.LoopBars, "Loop a number of bars from the playhead.", CommandScope.Remote),
            (UiCommandNames.LoopShift, "Move the loop back or forward by its length.", CommandScope.Remote),
            (UiCommandNames.LoopScale, "Halve or double the loop.", CommandScope.Remote),
            (UiCommandNames.CountInSet, "Set the count-in.", CommandScope.Remote),
            (UiCommandNames.TempoTap, "Tap the tempo.", CommandScope.Remote),
            (UiCommandNames.TempoClear, "Go back to the detected tempo.", CommandScope.Remote),
            (UiCommandNames.TempoSet, "Correct the tempo and grid.", CommandScope.Remote),
            (UiCommandNames.TempoGrid, "Show the beat grid.", CommandScope.Remote),
            (UiCommandNames.TrainerSet, "Start the speed trainer on the loop.", CommandScope.Remote),
            (UiCommandNames.TrainerStop, "Stop the speed trainer.", CommandScope.Remote),
            (UiCommandNames.StemGain, "Set a stem's gain in dB.", CommandScope.Remote),
            (UiCommandNames.StemMute, "Mute or unmute a stem.", CommandScope.Remote),
            (UiCommandNames.StemSolo, "Solo or unsolo a stem.", CommandScope.Remote),
            (UiCommandNames.MasterGain, "Set the master gain in dB.", CommandScope.Remote),
            (UiCommandNames.MixerReset, "Put every fader at 0 dB and clear every mute and solo.", CommandScope.Remote),
            (UiCommandNames.SoloOthers, "Soft solo: the level of the stems that are not soloed.", CommandScope.Remote),
            (UiCommandNames.PlaybackSpeed, "Play slower or faster without changing the pitch.", CommandScope.Remote),
            (UiCommandNames.PlaybackTranspose, "Shift the pitch in semitones without changing the tempo.", CommandScope.Remote),
            (UiCommandNames.LibraryList, "List the library.", CommandScope.Batch),
            (UiCommandNames.LibraryInfo, "Describe one library track.", CommandScope.Batch),
            (UiCommandNames.LibraryDelete, "Delete a track from the library.", CommandScope.Batch),
            (UiCommandNames.LibraryKeep, "Keep a song or stop keeping it.", CommandScope.Batch),
            (UiCommandNames.LibraryShare, "Show or turn on sharing songs.", CommandScope.Batch),
            (UiCommandNames.AppsList, "List the apps that may ask for splits.", CommandScope.Batch),
            (UiCommandNames.AppsRemove, "Take away an app's permission.", CommandScope.Batch),
            (UiCommandNames.ModelsList, "List the models.", CommandScope.Batch),
            (UiCommandNames.ModelsInstall, "Install a model.", CommandScope.Batch),
            (UiCommandNames.Doctor, "Check this machine.", CommandScope.Batch),
            (UiCommandNames.Bench, "Measure this machine.", CommandScope.Batch),
            (UiCommandNames.DevicesList, "List audio devices.", CommandScope.Remote),
            (UiCommandNames.CaptureSources, "List what can be captured.", CommandScope.Remote),
            (UiCommandNames.CaptureStart, "Start a live capture.", CommandScope.Remote),
            (UiCommandNames.CaptureStop, "Stop the live capture.", CommandScope.Remote),
            (UiCommandNames.MonitorSet, "Set input monitoring.", CommandScope.Remote),
            (UiCommandNames.RecordStart, "Start recording the output.", CommandScope.Remote),
            (UiCommandNames.RecordStop, "Stop recording.", CommandScope.Remote),
            (UiCommandNames.SettingsGet, "Read the settings.", CommandScope.Remote),
            (UiCommandNames.SettingsSet, "Change the settings.", CommandScope.Remote),
            (UiCommandNames.ShellReveal, "Show a file in the file manager.", CommandScope.Remote),
            (UiCommandNames.Export, "Write a finished track's stems to files.", CommandScope.Batch),
            (UiCommandNames.PermissionsRequest, "Ask the OS for a permission.", CommandScope.Remote),
        ];
        return specs.Select(s => new CommandSpec(s.Name, s.Summary, s.Scope, typeof(JsonElement), typeof(JsonElement))).ToList();
    }
}
