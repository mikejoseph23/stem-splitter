using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Platform;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Display;
using StemSplitter.ViewModels.Localization;
using StemSplitter.ViewModels.Mock;
using StemSplitter.ViewModels.State;
using PlaybackSpeed = StemSplitter.Core.Player.PlaybackSpeed;
using PlaybackTranspose = StemSplitter.Core.Player.PlaybackTranspose;

namespace StemSplitter.ViewModels;

/// <summary>
/// The main window: transport, strips, status, library, live, input, recording, settings and the shortcuts. Talks
/// only to <see cref="ICommandBus"/>, <see cref="IPlayerStateFeed"/> and <see cref="IUiDispatcher"/>. It maps state
/// to properties and user actions to commands; the player's rules live in the core.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    /// <summary>File types the picker and the drop accept (the web version's list).</summary>
    public static IReadOnlyList<string> AudioExtensions { get; } =
        [".mp3", ".wav", ".flac", ".m4a", ".aac", ".aif", ".aiff", ".ogg", ".opus"];

    /// <summary>The error code <c>load</c> gives for a song that needs ffmpeg when there is none.</summary>
    public const string NeedsFfmpegCode = "decoder.needsFfmpeg";

    private const double SeekStep = 5;

    private readonly BusClient _bus;
    private readonly IPlayerStateFeed _feed;
    private readonly IUiDispatcher _dispatcher;
    private readonly Func<DateTimeOffset> _now;
    private PlayerSnapshot _state = PlayerSnapshot.Empty;
    private string _stripKey = string.Empty;
    private string? _trackId;
    private bool _playIntent;
    private string? _shownError;
    private float[] _levels = new float[8];
    private Task _ready = Task.CompletedTask;
    private string _startupText = UiText.Get("Main.LoadingModel");
    private readonly TimeSpan? _gainInterval;

    /// <remarks>
    /// <c>gainInterval</c> is the shortest gap between two gain commands while a fader moves
    /// (<see cref="LatestValueSender{T}.DefaultInterval"/> when null; tests that want every move sent at once pass zero).
    /// <c>updates</c> is the app's updater; without one, the menu item and the Updates group say updates come through the app.
    /// <c>services</c> is what the window reads from the platform besides commands (app icons, the browser, the M4A encoder,
    /// the export folder); without it, apps get the plain tile and M4A is not offered.
    /// </remarks>
    public MainWindowViewModel(
        ICommandBus bus,
        IPlayerStateFeed feed,
        IUiDispatcher dispatcher,
        MockScenario? mock = null,
        Func<DateTimeOffset>? now = null,
        TimeSpan? gainInterval = null,
        IUpdateService? updates = null,
        WindowServices? services = null)
    {
        services ??= new WindowServices();
        _shell = services.Shell;
        _bus = new BusClient(bus);
        _feed = feed;
        _dispatcher = dispatcher;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _gainInterval = gainInterval;

        Status = new StatusViewModel();
        Splits = new SplitAnnouncer(() => AlertText, _now);
        Master = new MasterStripViewModel(_bus, ShowError, ClearMutesAndSolos, ResetMixer, gainInterval);
        Library = new LibraryViewModel(_bus, ShowError, LoadTrack, _now) { ExportTrack = OpenExport };
        Live = new LiveViewModel(_bus, ShowError, () => Library.Refresh(), services.AppIcons);
        Live.PickFile = () => PickFile is null ? Task.FromResult<string?>(null) : PickFile();
        Input = new InputStripViewModel(_bus, ShowError, gainInterval);
        Recorder = new RecorderViewModel(_bus, ShowError);
        Settings = new SettingsViewModel(_bus, ShowError, dispatcher);
        Settings.ModelSetup.Finished += () => { if (UiText.IsModelNotSetUp(AlertText)) DismissAlert(); };
        Guide = new FfmpegGuideViewModel(_bus, OpenPath);
        Benchmark = new BenchmarkViewModel(_bus, dispatcher);
        if (mock is not null) MockControls = new MockControlsViewModel(mock, Settings.Check);
        Updates = new UpdatesViewModel(updates ?? new NoUpdates(), dispatcher, ShowError);
        Export = new ExportViewModel(_bus, ShowError,
            services.M4a ?? Capability.No(StemSplitter.Core.Localization.CoreText.Get("Encoder.NoM4a")), services.M4aBitsPerSecond,
            services.ExportFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)) { ShowFfmpegGuide = Guide.ShowForExport };
        Trainer = new SpeedTrainerViewModel(_bus, LoopBars, PlayTrainedLoop);

        Library.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(LibraryViewModel.IsOpen)) OnPropertyChanged(nameof(IsOverlayOpen)); };
        Live.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(LiveViewModel.IsPickerOpen)) OnPropertyChanged(nameof(IsOverlayOpen)); };
        Settings.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SettingsViewModel.IsOpen)) OnPropertyChanged(nameof(IsOverlayOpen)); };
        Guide.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(FfmpegGuideViewModel.IsOpen)) OnPropertyChanged(nameof(IsOverlayOpen)); };
        Shortcuts.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ShortcutsViewModel.IsOpen)) OnPropertyChanged(nameof(IsOverlayOpen)); };
        Export.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ExportViewModel.IsOpen)) OnPropertyChanged(nameof(IsOverlayOpen)); };
        Trainer.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SpeedTrainerViewModel.IsOpen)) OnPropertyChanged(nameof(IsOverlayOpen)); };
        Input.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(InputStripViewModel.Device)) OnDevicesChanged(); };
        Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.OutputDevice) && Settings.OutputDevice is { } output) OutputDeviceName = output;
        };
        Settings.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SettingsViewModel.IsOpen) && Settings.IsOpen) Updates.Refresh(); };

        BuildPractice();
        _feed.Changed += OnFeedChanged;
        _feed.SplitChanged += OnSplitChanged;
        Apply(_feed.Current);
    }

    // ---------------------------------------------------------------- parts

    public StatusViewModel Status { get; }

    /// <summary>What a screen reader says about the songs being split.</summary>
    public SplitAnnouncer Splits { get; }

    public ObservableCollection<StripViewModel> Strips { get; } = [];
    public MasterStripViewModel Master { get; }
    public LibraryViewModel Library { get; }
    public LiveViewModel Live { get; }
    public InputStripViewModel Input { get; }
    public RecorderViewModel Recorder { get; }
    public SettingsViewModel Settings { get; }

    /// <summary>The ffmpeg guide: opens when a song's format or an MP3 export needs ffmpeg and it is not installed.</summary>
    public FfmpegGuideViewModel Guide { get; }

    /// <summary>Help > Run Benchmark (its own small window).</summary>
    public BenchmarkViewModel Benchmark { get; }

    /// <summary>"Check for Updates…" in the application menu, and the Updates group in Settings.</summary>
    public UpdatesViewModel Updates { get; }

    /// <summary>The mock's switches, or null when running against the real player.</summary>
    public MockControlsViewModel? MockControls { get; }

    /// <summary>True with <c>--mock</c>.</summary>
    public bool IsMock => MockControls is not null;

    /// <summary>The keyboard shortcuts sheet (<c>?</c>, the Shortcuts link, Help > Keyboard Shortcuts).</summary>
    public ShortcutsViewModel Shortcuts { get; } = new();

    /// <summary>The Export stems sheet (File > Export Stems…, a song's menu in the library).</summary>
    public ExportViewModel Export { get; }

    /// <summary>The speed trainer sheet (Practice > Speed Trainer…, the waveform's menu, a right-click on the speed readout).</summary>
    public SpeedTrainerViewModel Trainer { get; }

    /// <summary>The latest state (tests, and views that draw from it).</summary>
    public PlayerSnapshot State => _state;

    /// <summary>Set by the view: shows the OS file picker and returns a path, or null if cancelled.</summary>
    public Func<Task<string?>>? PickFile { get; set; }

    // ---------------------------------------------------------------- what is on screen

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    private string _title = UiText.Get("Main.NoSong");

    /// <summary>A short second line under the title.</summary>
    [ObservableProperty]
    private string _meta = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDeckView), nameof(IsFileDeck))]
    private bool _isEmptyView = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFileDeck))]
    private bool _isLiveView;

    /// <summary>Transport and strips are on screen.</summary>
    public bool IsDeckView => !IsEmptyView;

    /// <summary>The file transport (seek bar) rather than the live status.</summary>
    public bool IsFileDeck => !IsEmptyView && !IsLiveView;

    /// <summary>A file is being dragged over the window.</summary>
    [ObservableProperty]
    private bool _isDragOver;

    /// <summary>The name of a file being opened, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpening))]
    private string? _openingName;

    public bool IsOpening => OpeningName is not null;

    public string WindowTitle => _trackId is null && !IsLiveView ? UiText.Get("Main.AppName") : UiText.Format("Main.WindowTitle", Title);

    /// <summary>A drawer or sheet is open (the scrim shows, Esc closes it).</summary>
    public bool IsOverlayOpen => Library.IsOpen || Live.IsPickerOpen || Settings.IsOpen || Guide.IsOpen || Shortcuts.IsOpen || Export.IsOpen || Trainer.IsOpen;

    /// <summary>A sheet is open over the window: transport and mixer keys wait until it closes.</summary>
    private bool IsSheetOpen => Settings.IsOpen || Guide.IsOpen || Shortcuts.IsOpen || Export.IsOpen || Trainer.IsOpen;

    // ---------------------------------------------------------------- devices (the quiet line at the bottom)

    /// <summary>The output device in use, by name; null until it has been read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOutputDevice), nameof(HasDeviceLine))]
    private string? _outputDeviceName;

    /// <summary>The input device on the Input strip, by name, or null.</summary>
    public string? InputDeviceName => string.IsNullOrEmpty(Input.Device) ? null : Input.Device;

    public bool HasInputDevice => InputDeviceName is not null;

    public bool HasOutputDevice => !string.IsNullOrEmpty(OutputDeviceName);

    /// <summary>The device line shows (something has been read).</summary>
    public bool HasDeviceLine => HasInputDevice || HasOutputDevice;

    /// <summary>The device line's tooltip.</summary>
    public string DeviceLineTip => UiText.Get("Main.DeviceLineTip");

    private void OnDevicesChanged()
    {
        OnPropertyChanged(nameof(InputDeviceName));
        OnPropertyChanged(nameof(HasInputDevice));
        OnPropertyChanged(nameof(HasDeviceLine));
    }

    /// <summary>Reads which output device plays: the one chosen in Settings, else the system's default.</summary>
    public async Task RefreshOutputDevice()
    {
        var settings = await _bus.RunAsync<UiSettings>(UiCommandNames.SettingsGet);
        if (settings.Value?.OutputDevice is { Length: > 0 } chosen) { OutputDeviceName = chosen; return; }
        var outputs = await _bus.RunAsync<DevicesResult>(UiCommandNames.DevicesList, new { kind = "output" });
        OutputDeviceName = outputs.Value?.Devices.FirstOrDefault(d => d.IsDefault)?.Name ?? outputs.Value?.Devices.FirstOrDefault()?.Name;
    }

    /// <summary>Opens Settings on the Audio pane (clicking the device line).</summary>
    [RelayCommand]
    public Task OpenAudioSettings() => Settings.OpenAt(SettingsPane.Audio);

    // ---------------------------------------------------------------- help

    /// <summary>The Stem Splitter guide on the web (Help > Stem Splitter Guide).</summary>
    public static Uri GuideUrl { get; } = new("https://www.iadev.net/stem-splitter/guide/");

    private readonly IShellIntegration? _shell;

    /// <summary>Opens the guide in the browser; where the browser cannot be opened from here, says why.</summary>
    [RelayCommand]
    public Task OpenGuide() => OpenUrl(GuideUrl);

    /// <summary>Homebrew's home page, for the ffmpeg guide on a Mac.</summary>
    public static Uri HomebrewUrl { get; } = new("https://brew.sh");

    /// <summary>Opens Homebrew's page in the browser.</summary>
    [RelayCommand]
    public Task OpenHomebrew() => OpenUrl(HomebrewUrl);

    private async Task OpenUrl(Uri url)
    {
        if (_shell is not { Availability.Supported: true } shell)
        {
            ShowError(UiText.Core(_shell?.Availability.Reason ?? StemSplitter.Core.Localization.CoreText.Get("Shell.Unavailable")));
            return;
        }
        try { await shell.OpenUrlAsync(url); }
        catch (Exception ex) when (ex is not OperationCanceledException) { ShowError(UiText.Core(ex.Message)); }
    }

    // ---------------------------------------------------------------- export

    /// <summary>The open song can be exported: a song file (not live audio), every chunk separated.</summary>
    public bool CanExportCurrent => !IsLiveView && _state.Track is { } t && (t.Complete || (_state.ChunksReady.Count > 0 && _state.ChunksReady.All(r => r)));

    /// <summary>File > Export Stems…'s tooltip: what it does, or why it cannot yet.</summary>
    public string ExportCurrentTip => CanExportCurrent ? UiText.Get("Main.ExportTip")
        : _state.Track is null || IsLiveView ? UiText.Get("Main.ExportNoSong")
        : UiText.Get("Main.ExportNotSeparated");

    /// <summary>Opens the Export sheet for the open song (File > Export Stems…, Command-E).</summary>
    [RelayCommand(CanExecute = nameof(CanExportCurrent))]
    public void ExportCurrent()
    {
        if (CanExportCurrent) Export.Open(_state.Track!);
    }

    /// <summary>Opens the Export sheet for a library song (its menu in the drawer).</summary>
    private Task OpenExport(TrackInfo track)
    {
        Export.Open(track);
        return Task.CompletedTask;
    }

    // ---------------------------------------------------------------- transport

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PositionText))]
    private double _position;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DurationText))]
    private double _duration;

    public string PositionText => Format.Time(Position);

    public string DurationText => UiText.Format("Main.OfDuration", Format.Time(Duration));

    /// <summary>Per-chunk separated flags for the seek bar's overlay.</summary>
    [ObservableProperty]
    private IReadOnlyList<bool> _chunksReady = [];

    /// <summary>Seconds per chunk, for the overlay.</summary>
    [ObservableProperty]
    private double _chunkSeconds = 10;

    /// <summary>The waveform overview of the open track; null until it arrives.</summary>
    [ObservableProperty]
    private PeaksData? _peaks;

    /// <summary>The play button shows pause.</summary>
    [ObservableProperty]
    private bool _isRolling;

    /// <summary>The play button's busy ring turns (buffering, or play pressed while the first chunk separates).</summary>
    [ObservableProperty]
    private bool _isWaiting;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TogglePlayCommand), nameof(SeekBackCommand), nameof(SeekForwardCommand))]
    private bool _canPlay;

    // ---------------------------------------------------------------- speed

    /// <summary>Playback speed as a ratio (pitch unchanged), from the snapshot.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpeedText), nameof(IsSlowed))]
    [NotifyCanExecuteChangedFor(nameof(SlowerCommand), nameof(FasterCommand), nameof(ResetSpeedCommand))]
    private double _speed = PlaybackSpeed.Normal;

    /// <summary>A track is open in file mode, so the speed can change (live audio always plays at normal speed).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpeedTip), nameof(TransposeTip))]
    [NotifyCanExecuteChangedFor(nameof(SlowerCommand), nameof(FasterCommand), nameof(ResetSpeedCommand),
        nameof(TransposeDownCommand), nameof(TransposeUpCommand), nameof(ResetTransposeCommand))]
    private bool _canChangeSpeed;

    /// <summary>The speed readout: "75 %".</summary>
    public string SpeedText => UiText.Format("Main.SpeedValue", PlaybackSpeed.ToPercent(Speed));

    /// <summary>Playing at a speed other than normal (the readout lights up).</summary>
    public bool IsSlowed => PlaybackSpeed.ToPercent(Speed) != 100;

    /// <summary>What the speed control does, or why it cannot be used now; while the trainer runs, its pass and next speed.</summary>
    public string SpeedTip => SpeedTrainerViewModel.ReadoutTip(TrainerState)
        ?? (CanChangeSpeed || !IsLiveView ? UiText.Get("Main.SpeedTip") : UiText.Get("Main.SpeedNotLive"));

    private bool CanSlower => CanChangeSpeed && Speed > PlaybackSpeed.Min + 1e-9;
    private bool CanFaster => CanChangeSpeed && Speed < PlaybackSpeed.Max - 1e-9;
    private bool CanResetSpeed => CanChangeSpeed && (IsSlowed || IsTraining);

    /// <summary>The speed trainer's block from the snapshot (null in live mode); its pass moves without a change event.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTraining), nameof(IsTrainerDone), nameof(SpeedTip), nameof(SpeedReadoutName))]
    [NotifyCanExecuteChangedFor(nameof(ResetSpeedCommand))]
    private TrainerSnapshot? _trainerState;

    /// <summary>The trainer runs: the readout carries its mark, and clicking the number stops it.</summary>
    public bool IsTraining => TrainerState is { On: true };

    /// <summary>The trainer has reached its target (the mark turns green).</summary>
    public bool IsTrainerDone => TrainerState is { On: true, Done: true };

    /// <summary>The readout's accessible name while training ("Stop the speed trainer"); null otherwise (the view's own name).</summary>
    public string? SpeedReadoutName => IsTraining ? UiText.Get("Main.TrainerStopName") : null;

    /// <summary>The readout has just stepped up (or down): a brief wash behind the number, for <see cref="StepGlowSeconds"/>.</summary>
    [ObservableProperty]
    private bool _isSpeedStepping;

    /// <summary>How long the readout stays washed after a step, in seconds.</summary>
    public const double StepGlowSeconds = 0.6;

    private double _stepGlowLeft;

    /// <summary>5 % slower (the minus key).</summary>
    [RelayCommand(CanExecute = nameof(CanSlower))]
    public Task Slower() => SetSpeed(PlaybackSpeed.Slower(Speed));

    /// <summary>5 % faster (the plus key).</summary>
    [RelayCommand(CanExecute = nameof(CanFaster))]
    public Task Faster() => SetSpeed(PlaybackSpeed.Faster(Speed));

    /// <summary>
    /// Clicking the readout: stops the speed trainer first (the speed stays where it is), and otherwise returns to normal
    /// speed.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanResetSpeed))]
    public async Task ResetSpeed()
    {
        if (IsTraining)
        {
            if (await _bus.RunAsync(UiCommandNames.TrainerStop) is { } error) ShowError(error);
            Apply(_feed.Current);
            return;
        }
        await SetSpeed(PlaybackSpeed.Normal);
    }

    /// <summary>After the trainer sheet's Start: plays the loop from its start unless something is playing already.</summary>
    private async Task PlayTrainedLoop()
    {
        Apply(_feed.Current);
        if (IsRolling || Loop is not { } loop) return;
        var at = _feed.Current.Position;
        if (at < loop.Start || at >= loop.End) await SeekTo(loop.Start);
        await TogglePlay();
    }

    private async Task SetSpeed(double speed)
    {
        if (await _bus.RunAsync(UiCommandNames.PlaybackSpeed, new { percent = PlaybackSpeed.ToPercent(speed) }) is { } error) ShowError(error);
    }

    // ---------------------------------------------------------------- transpose

    /// <summary>Transpose in semitones (tempo unchanged), from the snapshot.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TransposeText), nameof(IsTransposed))]
    [NotifyCanExecuteChangedFor(nameof(TransposeDownCommand), nameof(TransposeUpCommand), nameof(ResetTransposeCommand))]
    private int _transpose;

    /// <summary>The transpose readout: "+2", "−1", "0".</summary>
    public string TransposeText => PlaybackTranspose.Format(Transpose);

    /// <summary>Transposed (the readout lights up).</summary>
    public bool IsTransposed => Transpose != PlaybackTranspose.None;

    /// <summary>What the transpose control does, or why it cannot be used now.</summary>
    public string TransposeTip => CanChangeSpeed || !IsLiveView ? UiText.Get("Main.TransposeTip") : UiText.Get("Main.TransposeNotLive");

    private bool CanTransposeDown => CanChangeSpeed && Transpose > PlaybackTranspose.Min;
    private bool CanTransposeUp => CanChangeSpeed && Transpose < PlaybackTranspose.Max;
    private bool CanResetTranspose => CanChangeSpeed && IsTransposed;

    /// <summary>One semitone down (the [ key).</summary>
    [RelayCommand(CanExecute = nameof(CanTransposeDown))]
    public Task TransposeDown() => SetTranspose(PlaybackTranspose.Down(Transpose));

    /// <summary>One semitone up (the ] key).</summary>
    [RelayCommand(CanExecute = nameof(CanTransposeUp))]
    public Task TransposeUp() => SetTranspose(PlaybackTranspose.Up(Transpose));

    /// <summary>Back to no transpose (clicking the readout).</summary>
    [RelayCommand(CanExecute = nameof(CanResetTranspose))]
    public Task ResetTranspose() => SetTranspose(PlaybackTranspose.None);

    private async Task SetTranspose(int semitones)
    {
        if (await _bus.RunAsync(UiCommandNames.PlaybackTranspose, new { semitones }) is { } error) ShowError(error);
    }

    /// <summary>When play is refused (CPU tier splitting first), why; otherwise null.</summary>
    [ObservableProperty]
    private string? _playBlockedReason;

    /// <summary>The player status, for the waveform's buffering treatment.</summary>
    [ObservableProperty]
    private PlayerStatus _playerStatus;

    // ---------------------------------------------------------------- loop

    /// <summary>The A/B loop of the open track, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLoop), nameof(IsLoopOn), nameof(LoopStart), nameof(LoopEnd), nameof(LoopText), nameof(LoopTimesText))]
    [NotifyCanExecuteChangedFor(nameof(ToggleLoopCommand), nameof(ClearLoopCommand))]
    private LoopSnapshot? _loop;

    /// <summary>A loop is set (on or off).</summary>
    public bool HasLoop => Loop is not null;

    /// <summary>The loop is set and on.</summary>
    public bool IsLoopOn => Loop?.On == true;

    /// <summary>Where the loop starts, in seconds (0 when none).</summary>
    public double LoopStart => Loop?.Start ?? 0;

    /// <summary>Where the loop ends, in seconds (0 when none).</summary>
    public double LoopEnd => Loop?.End ?? 0;

    /// <summary>The loop button's label: its length in whole bars ("4 bars") when it sits on the grid, else the range ("1:25 to 1:33"), or "Loop".</summary>
    public string LoopText => Loop switch
    {
        { Bars: > 0 and var bars } => UiText.Plural("Main.LoopBars", bars),
        { } l => UiText.Format("Main.LoopRange", Format.Time(l.Start), Format.Time(l.End)),
        _ => UiText.Get("Main.LoopNone"),
    };

    /// <summary>The loop button's tooltip, under what it does: the loop's exact times (and its bars), or null with no loop.</summary>
    public string? LoopTimesText => Loop switch
    {
        { Bars: > 0 and var bars } l => UiText.Format("Main.LoopTipBars", Format.Elapsed(l.Start), Format.Elapsed(l.End), UiText.Plural("Main.LoopBars", bars)),
        { } l => UiText.Format("Main.LoopTipTimes", Format.Elapsed(l.Start), Format.Elapsed(l.End)),
        _ => null,
    };

    /// <summary>Turns the loop on or off (R, the loop button).</summary>
    [RelayCommand(CanExecute = nameof(HasLoop))]
    public Task ToggleLoop() => RunLoop(UiCommandNames.LoopToggle, new { on = !IsLoopOn });

    /// <summary>Removes the loop (Shift + R, Clear Loop in the Practice menu).</summary>
    [RelayCommand(CanExecute = nameof(HasLoop))]
    public Task ClearLoop() => RunLoop(UiCommandNames.LoopClear);

    /// <summary>Sets the loop to a region, both ends snapping as the snap setting says.</summary>
    public Task SetLoop(double start, double end) => SetLoop(new LoopRequest(start, end));

    /// <summary>The loop starts at the playhead (I); off the beat with the bypass key (<paramref name="free"/>).</summary>
    public Task SetLoopStartHere(bool free = false) =>
        RunLoop(UiCommandNames.LoopSet, new { start = _feed.Current.Position, snap = free ? "off" : SnapName(SnapMode) });

    /// <summary>The loop ends at the playhead (O); off the beat with the bypass key (<paramref name="free"/>).</summary>
    public Task SetLoopEndHere(bool free = false) =>
        RunLoop(UiCommandNames.LoopSet, new { end = _feed.Current.Position, snap = free ? "off" : SnapName(SnapMode) });

    private async Task RunLoop(string name, object? args = null)
    {
        if (IsLiveView) { ShowError(UiText.Core(StemSplitter.Core.Player.StemPlayer.LoopNotLive)); return; }
        if (_state.Track is null) return;
        if (await _bus.RunAsync(name, args) is { } error) ShowError(error);
        Apply(_feed.Current);
    }

    // ---------------------------------------------------------------- count-in

    /// <summary>The count-in settings, or null in a live session.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCountIn), nameof(IsCountInOn), nameof(CountInBeats), nameof(CountInBpmText), nameof(CountInFromLoopStart),
        nameof(IsCountInBeats2), nameof(IsCountInBeats4), nameof(IsCountInBeats8), nameof(CountInOfText), nameof(CountInHint),
        nameof(HasTempoBadge), nameof(TempoBadgeText), nameof(IsTempoTapped), nameof(TempoSourceText))]
    private CountInSnapshot? _countIn;

    /// <summary>The beat sounding now (1 to the number of clicks), or 0 when not counting in. Moves every frame.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCountingIn), nameof(CountInBeatText))]
    private int _countInBeat;

    /// <summary>The count-in is available (a track is open, not a live session).</summary>
    public bool HasCountIn => CountIn is not null;

    /// <summary>The count-in is on.</summary>
    public bool IsCountInOn => CountIn?.On == true;

    /// <summary>The number of clicks.</summary>
    public int CountInBeats => CountIn?.Beats ?? 4;

    public bool IsCountInBeats2 => CountInBeats == 2;

    public bool IsCountInBeats4 => CountInBeats == 4;

    public bool IsCountInBeats8 => CountInBeats == 8;

    /// <summary>The tempo as the field shows it (no trailing zero: 120 or 97.5).</summary>
    public string CountInBpmText => Tempo is not null && !HasTempo ? "" // a song with no tempo: the box waits for one (its placeholder is a dash)
        : (CountIn?.Bpm ?? 120).ToString("0.#", CultureInfo.CurrentCulture);

    /// <summary>Play starts from the loop's start when the playhead is inside a loop that is on.</summary>
    public bool CountInFromLoopStart => CountIn?.FromLoopStart ?? true;

    /// <summary>The count-in is running: the big number shows.</summary>
    public bool IsCountingIn => CountInBeat > 0;

    /// <summary>The big number on the waveform.</summary>
    public string CountInBeatText => CountInBeat.ToString(CultureInfo.CurrentCulture);

    /// <summary>"of 4" under the big number.</summary>
    public string CountInOfText => UiText.Format("Main.CountInOf", CountInBeats);

    /// <summary>The count-in button's tooltip: what it does and where the tempo comes from, or why it is not available.</summary>
    public string CountInHint => IsLiveView
        ? UiText.Core(StemSplitter.Core.Player.StemPlayer.CountInNotLive)
        : TempoSourceText is { Length: > 0 } source && HasTempoBadge
            ? UiText.Get("Main.CountInHint") + "\n\n" + (CountIn!.Source == TempoSource.None ? source : UiText.Format("Main.CountInHintTempo", TempoBadgeText, source))
            : UiText.Get("Main.CountInHint");

    /// <summary>The tempo badge on the count-in button shows (a track is open).</summary>
    public bool HasTempoBadge => CountIn is not null && _trackId is not null;

    /// <summary>The badge: the tempo in effect (120), or "pre-roll" when there is none.</summary>
    public string TempoBadgeText => CountIn is { Source: not TempoSource.None } c
        ? Math.Round(c.Bpm).ToString(CultureInfo.CurrentCulture)
        : UiText.Get("Main.CountInBadgePreRoll");

    /// <summary>The tempo or grid is the user's (tapped, typed or corrected), so "use detected" is offered.</summary>
    public bool IsTempoTapped => (Tempo?.Source ?? CountIn?.Source) == TempoSource.Tapped;

    /// <summary>
    /// The popover's line about the grid: detected from the drums or from the other parts and how sure, the user's, or
    /// the pre-roll and why.
    /// </summary>
    public string TempoSourceText => (CountIn, Tempo) switch
    {
        (null, _) => string.Empty,
        (_, { Source: TempoSource.Detected, DetectedFrom: TempoOrigin.Others } t) => UiText.Format("Main.TempoFromOthers", Percent(t.Confidence)),
        (_, { Source: TempoSource.Detected } t) => UiText.Format("Main.CountInDetected", Percent(t.Confidence)),
        ({ Source: TempoSource.Detected } c, null) => UiText.Format("Main.CountInDetected", Percent(c.Confidence)),
        ({ DetectedBpm: { } d }, _) when IsTempoTapped => UiText.Format("Main.CountInTapped", d.ToString("0.#", CultureInfo.CurrentCulture)),
        _ when IsTempoTapped => UiText.Get("Main.CountInTappedNoDetection"),
        _ when _trackId is null => string.Empty,
        _ => UiText.Get("Main.CountInPreRoll"),
    };

    private static string Percent(double fraction) => Math.Round(fraction * 100).ToString(CultureInfo.CurrentCulture);

    /// <summary>Forgets the tapped or typed tempo and every correction, and goes back to the detected grid.</summary>
    [RelayCommand(CanExecute = nameof(IsTempoTapped))]
    public Task UseDetectedTempo()
    {
        ForgetCorrections();
        return RunCountIn(UiCommandNames.TempoClear);
    }

    /// <summary>Turns the count-in on or off (C, the count-in switch).</summary>
    [RelayCommand(CanExecute = nameof(HasCountIn))]
    public Task ToggleCountIn() => RunCountIn(UiCommandNames.CountInSet, new { on = !IsCountInOn });

    /// <summary>Sets the number of clicks.</summary>
    public Task SetCountInBeats(int beats) => RunCountIn(UiCommandNames.CountInSet, new { beats });

    /// <summary>The 2, 4 and 8 buttons: the parameter is the number, as text.</summary>
    [RelayCommand(CanExecute = nameof(HasCountIn))]
    public Task PickCountInBeats(string? beats) =>
        int.TryParse(beats, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? SetCountInBeats(n) : Task.CompletedTask;

    /// <summary>Starts from the loop's start, or not.</summary>
    [RelayCommand(CanExecute = nameof(HasCountIn))]
    public Task ToggleCountInFromLoopStart() => RunCountIn(UiCommandNames.CountInSet, new { fromLoopStart = !CountInFromLoopStart });

    /// <summary>
    /// Sets the tempo from what was typed; an entry that is not a number puts the old tempo back. With a track open it is
    /// the song's tempo (<c>tempo.set</c>), so the grid gets a phase as well as a speed.
    /// </summary>
    public async Task SetCountInBpmFromText(string? text)
    {
        if (!TryParseTempo(text, out var bpm))
        {
            OnPropertyChanged(nameof(CountInBpmText));
            return;
        }
        if (_state.Track is not null) await RunCountIn(UiCommandNames.TempoSet, new { bpm }); // resets half or double
        else await RunCountIn(UiCommandNames.CountInSet, new { bpm });
        OnPropertyChanged(nameof(CountInBpmText));
    }

    /// <summary>One tap of the tempo (T, the tap button): the average of the last taps becomes the tempo.</summary>
    [RelayCommand(CanExecute = nameof(HasCountIn))]
    public Task TapTempo() => RunCountIn(UiCommandNames.TempoTap);

    private static bool TryParseTempo(string? text, out double bpm)
    {
        bpm = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        return (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out bpm) || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out bpm))
            && double.IsFinite(bpm);
    }

    private async Task RunCountIn(string name, object? args = null)
    {
        if (IsLiveView) { ShowError(UiText.Core(StemSplitter.Core.Player.StemPlayer.CountInNotLive)); return; }
        if (await _bus.RunAsync(name, args) is { } error) ShowError(error);
        Apply(_feed.Current);
    }

    // ---------------------------------------------------------------- alert

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAlert))]
    private string? _alertText;

    /// <summary>The alert for a screen reader: <see cref="AlertText"/>, also when the same alert comes twice.</summary>
    [ObservableProperty]
    private string? _alertSpoken;

    partial void OnAlertTextChanged(string? value) => AlertSpoken = value;

    /// <summary>The alert offers to choose another file.</summary>
    [ObservableProperty]
    private bool _alertOffersFile;

    public bool HasAlert => AlertText is not null;

    [RelayCommand]
    public void DismissAlert()
    {
        AlertText = null;
        AlertOffersFile = false;
    }

    /// <summary>Shows a sentence in the alert bar.</summary>
    public void ShowError(string message)
    {
        if (message == AlertText) AlertSpoken = SplitAnnouncer.Again(AlertSpoken, message);
        AlertText = message;
        AlertOffersFile = false;
        // Every way to ask for a split ends here when there is no model: a file, a library song, live audio, a restarted split.
        if (UiText.IsModelNotSetUp(message)) _ = ShowSetupForSplit();
    }

    private bool _showingSetup;

    /// <summary>A split needs the model: shows its setup over whatever drawer the split was asked from. Starts nothing.</summary>
    private async Task ShowSetupForSplit()
    {
        if (_showingSetup) return; // the command and the player's state both say it
        _showingSetup = true;
        try
        {
            Library.Close();
            Live.ClosePicker();
            await ShowSetup();
        }
        finally { _showingSetup = false; }
    }

    // ---------------------------------------------------------------- start up

    /// <summary>The host is still starting (the model loads and, on the first launch, the machine is measured).</summary>
    [ObservableProperty]
    private bool _isStarting;

    /// <summary>
    /// Reads the library and settings; opens the first-run sheet the first time. <paramref name="ready"/> is the host's
    /// start-up: while it runs the window is already on screen, shows what is happening in the status window (and, on the
    /// first launch, in the first-run sheet), and holds back anything that needs the model. It completes when the host is
    /// ready; the app reports a failure itself, so a faulted task is only noted here.
    /// </summary>
    public async Task InitializeAsync(Task? ready = null)
    {
        var settings = await _bus.RunAsync<UiSettings>(UiCommandNames.SettingsGet);
        var firstRun = settings.Ok && !settings.Value!.FirstRunDone;
        if (ready is not null)
        {
            _ready = ready;
            if (!ready.IsCompleted)
            {
                IsStarting = true;
                Status.ApplyStarting(UiText.Get("Main.StartingUp"), _startupText);
                if (firstRun) Settings.BeginFirstRun(_startupText);
            }
            try { await ready; }
            catch (Exception ex) { ShowError(UiText.Core(ex.Message)); }
            finally
            {
                IsStarting = false;
                Status.Apply(_state, OpeningName);
            }
        }
        if (settings.Ok) ApplySnapSetting(settings.Value!.LoopSnap);
        await Library.Refresh();
        await Input.RefreshDevices();
        await RefreshOutputDevice();
        if (firstRun) await Settings.OpenFirstRun();
    }

    /// <summary>Says what the host is doing while it starts. Safe from any thread; ignored once the host is ready.</summary>
    public void ReportStartup(string text)
    {
        text = UiText.Core(text);
        void Show()
        {
            _startupText = text;
            if (!IsStarting) return;
            Status.ApplyStarting(UiText.Get("Main.StartingUp"), text);
            Settings.CheckingText = text;
        }
        if (_dispatcher.CheckAccess()) Show();
        else _dispatcher.Post(Show);
    }

    /// <summary>Waits for the host to be ready (a command that needs the model must not run before it).</summary>
    private async Task WaitForHost()
    {
        try { await _ready; }
        catch { /* reported by whoever started the host */ }
    }

    // ---------------------------------------------------------------- actions

    /// <summary>Play or pause (Space).</summary>
    [RelayCommand(CanExecute = nameof(CanPlay))]
    public async Task TogglePlay()
    {
        if (!CanPlay) return;
        if (PlayBlockedReason is not null) { ShowError(PlayBlockedReason); return; }
        var pause = IsRolling;
        _playIntent = !pause;
        if (await _bus.RunAsync(pause ? UiCommandNames.Pause : UiCommandNames.Play) is { } error)
        {
            _playIntent = false;
            ShowError(error);
        }
        Apply(_feed.Current);
    }

    /// <summary>Back 5 seconds.</summary>
    [RelayCommand(CanExecute = nameof(CanPlay))]
    public Task SeekBack() => SeekTo(_feed.Current.Position - SeekStep);

    /// <summary>Forward 5 seconds.</summary>
    [RelayCommand(CanExecute = nameof(CanPlay))]
    public Task SeekForward() => SeekTo(_feed.Current.Position + SeekStep);

    /// <summary>Seek to a time (the seek bar).</summary>
    public async Task SeekTo(double seconds)
    {
        if (IsLiveView)
        {
            // Only a kept session can be rewound; the end of the bar follows the live edge again.
            if (!Live.CanRewind) { ShowError(UiText.Core(StemSplitter.Core.Player.StemPlayer.RewindNeedsKeptStems)); return; }
            var edge = _feed.Current.Duration;
            if (seconds >= edge - 0.25) await Live.BackToLive();
            else if (await _bus.RunAsync(UiCommandNames.Seek, new { seconds = Math.Max(0, seconds) }) is { } liveError) ShowError(liveError);
            Apply(_feed.Current);
            return;
        }
        if (_state.Track is null) return;
        var t = Math.Clamp(seconds, 0, _state.Duration);
        if (await _bus.RunAsync(UiCommandNames.Seek, new { seconds = t }) is { } error) ShowError(error);
        Apply(_feed.Current);
    }

    /// <summary>Shows the file picker, then opens the file.</summary>
    [RelayCommand]
    public async Task ChooseFile()
    {
        if (PickFile is null) return;
        var path = await PickFile();
        if (path is not null) await OpenPath(path);
    }

    /// <summary>Opens the first file of a drop. Anything is passed on; the player says when it is not audio.</summary>
    public Task OpenPaths(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        if (list.Count == 0) return Task.CompletedTask;
        var audio = list.FirstOrDefault(p => AudioExtensions.Contains(Path.GetExtension(p).ToLowerInvariant()));
        return OpenPath(audio ?? list[0]);
    }

    /// <summary>Opens a song file.</summary>
    public async Task OpenPath(string path)
    {
        IsDragOver = false;
        DismissAlert();
        _shownError = null;
        _playIntent = false;
        OpeningName = Path.GetFileName(path);
        Status.Apply(_state, OpeningName);
        try
        {
            await WaitForHost();
            var result = await _bus.RunAsync<System.Text.Json.JsonElement>(UiCommandNames.Load, new { path });
            if (result.ErrorCode == NeedsFfmpegCode)
            {
                // The built-in decoder cannot open this format and ffmpeg is not installed: the guide says what to do.
                await Guide.Show(path);
            }
            else if (UiText.IsModelNotSetUp(result.Error)) ShowError(result.Error!); // another file would not help
            else if (result.Error is not null)
            {
                AlertText = result.Error;
                AlertOffersFile = true;
            }
        }
        finally
        {
            OpeningName = null;
        }
        Apply(_feed.Current);
        await Library.Refresh();
    }

    /// <summary>Opens a library track.</summary>
    public async Task LoadTrack(TrackInfo track)
    {
        DismissAlert();
        _shownError = null;
        _playIntent = false;
        await WaitForHost();
        if (await _bus.RunAsync(UiCommandNames.Load, new { id = track.Id }) is { } error) ShowError(error);
        Apply(_feed.Current);
        await Library.Refresh();
    }

    /// <summary>Clears every mute and solo (0, or the master strip's Clear).</summary>
    public async Task ClearMutesAndSolos()
    {
        foreach (var s in _state.Stems)
        {
            if (s.Mute && await _bus.RunAsync(UiCommandNames.StemMute, new { stem = s.Name, on = false }) is { } e1) { ShowError(e1); return; }
            if (s.Solo && await _bus.RunAsync(UiCommandNames.StemSolo, new { stem = s.Name, on = false }) is { } e2) { ShowError(e2); return; }
        }
        Apply(_feed.Current);
    }

    /// <summary>Reset all (the master strip): every fader and the master at 0 dB, no mutes or solos.</summary>
    public async Task ResetMixer()
    {
        if (await _bus.RunAsync(UiCommandNames.MixerReset) is { } error) { ShowError(error); return; }
        Apply(_feed.Current);
    }

    /// <summary>Shows the first-run sheet again (the mock menu).</summary>
    [RelayCommand]
    private Task ShowFirstRun() => Settings.OpenFirstRun();

    /// <summary>
    /// Shows set-up, where the model is agreed to and downloaded (<c>stem-splitter://setup</c>). Nothing when it is finished.
    /// It only shows the sheet: any web page can open that link, so it accepts and starts nothing.
    /// </summary>
    public async Task ShowSetup()
    {
        await Settings.ModelSetup.Refresh(); // waits for the host while it is starting
        if (Settings.ModelSetup.IsDeclined) Settings.ModelSetup.Reconsider(); // declining was for then: asks again, and still starts nothing
        if (Settings.ModelSetup.IsInstalled || (Settings.IsOpen && Settings.Pane == SettingsPane.ModelAndSongs)) return;
        await Settings.OpenAt(SettingsPane.ModelAndSongs);
    }

    /// <summary>Opens the settings sheet.</summary>
    [RelayCommand]
    private Task OpenSettings() => Settings.Open();

    /// <summary>Opens or closes the source picker.</summary>
    [RelayCommand]
    private Task ToggleSourcePicker()
    {
        if (!Live.IsPickerOpen) return Live.OpenPicker();
        Live.ClosePicker();
        return Task.CompletedTask;
    }

    /// <summary>Closes whatever overlay is open (the scrim, Esc).</summary>
    [RelayCommand]
    public void CloseOverlays()
    {
        if (Guide.IsOpen) { Guide.Close(); return; } // first: an MP3 export's guide stands in for the Export sheet
        if (Export.IsOpen) { Export.Close(); return; }
        if (Trainer.IsOpen) { Trainer.Close(); return; }
        if (Shortcuts.IsOpen) { Shortcuts.Close(); return; }
        if (Library.CancelDelete()) return;
        if (Library.IsOpen) { Library.Close(); return; }
        if (Live.IsPickerOpen) { Live.ClosePicker(); return; }
        if (Settings.IsOpen && Settings.Sharing.TakeBack()) return;
        if (Settings.IsOpen) { _ = Settings.Close(); return; }
        if (HasAlert) DismissAlert();
    }

    /// <summary>
    /// Runs a keyboard shortcut. Returns true when it did something, so the view marks the key handled (which is what
    /// stops a focused button from also taking Space).
    /// </summary>
    /// <remarks><paramref name="free"/>: the bypass key was held (I and O set the edge off the beat).</remarks>
    public bool HandleShortcut(Shortcut shortcut, int digit = 0, bool free = false)
    {
        switch (shortcut)
        {
            case Shortcut.Close:
                if (!IsOverlayOpen && !HasAlert) return false;
                CloseOverlays();
                return true;
            case Shortcut.Library:
                _ = Library.Toggle();
                return true;
        }

        // Transport and mixer keys do nothing under a sheet, so they cannot act on something hidden.
        if (IsSheetOpen) return false;

        switch (shortcut)
        {
            case Shortcut.ShowShortcuts:
                Shortcuts.Open();
                return true;
            case Shortcut.ExportStems:
                if (CanExportCurrent) ExportCurrent();
                else ShowError(ExportCurrentTip);
                return true;
        }

        switch (shortcut)
        {
            case Shortcut.PlayPause:
                // Always handled, so a focused button never also takes Space.
                if (CanPlay) _ = TogglePlay();
                return true;
            case Shortcut.SeekBack:
            case Shortcut.SeekForward:
                if (!CanPlay) return false;
                _ = SeekTo(_feed.Current.Position + (shortcut == Shortcut.SeekBack ? -SeekStep : SeekStep));
                return true;
            case Shortcut.Slower:
            case Shortcut.Faster:
                if (IsLiveView) { ShowError(UiText.Get("Main.SpeedNotLive")); return true; }
                if (!CanChangeSpeed) return false;
                _ = shortcut == Shortcut.Slower ? Slower() : Faster();
                return true;
            case Shortcut.TransposeDown:
            case Shortcut.TransposeUp:
                if (IsLiveView) { ShowError(UiText.Get("Main.TransposeNotLive")); return true; }
                if (!CanChangeSpeed) return false;
                _ = shortcut == Shortcut.TransposeDown ? TransposeDown() : TransposeUp();
                return true;
            case Shortcut.Mute:
            case Shortcut.Solo:
            {
                var strip = digit >= 1 && digit <= Strips.Count ? Strips[digit - 1] : null;
                if (strip is null) return false;
                _ = shortcut == Shortcut.Mute ? strip.ToggleMute() : strip.ToggleSolo();
                return true;
            }
            case Shortcut.ClearMutesAndSolos:
                if (Strips.Count == 0) return false;
                _ = ClearMutesAndSolos();
                return true;
            case Shortcut.CountInToggle or Shortcut.TapTempo:
                if (_state.Track is null && !IsLiveView) return false;
                _ = shortcut == Shortcut.CountInToggle ? RunCountIn(UiCommandNames.CountInSet, new { on = !IsCountInOn }) : RunCountIn(UiCommandNames.TempoTap);
                return true;
            case Shortcut.LoopStart or Shortcut.LoopEnd or Shortcut.LoopToggle or Shortcut.LoopClear
                or Shortcut.LoopHalve or Shortcut.LoopDouble or Shortcut.LoopBack or Shortcut.LoopForward:
                if (_state.Track is null && !IsLiveView) return false;
                _ = shortcut switch
                {
                    Shortcut.LoopStart => SetLoopStartHere(free),
                    Shortcut.LoopEnd => SetLoopEndHere(free),
                    Shortcut.LoopToggle => RunLoop(UiCommandNames.LoopToggle),
                    Shortcut.LoopHalve => RunLoop(UiCommandNames.LoopScale, new { change = "half" }),
                    Shortcut.LoopDouble => RunLoop(UiCommandNames.LoopScale, new { change = "double" }),
                    Shortcut.LoopBack => RunLoop(UiCommandNames.LoopShift, new { direction = "back" }),
                    Shortcut.LoopForward => RunLoop(UiCommandNames.LoopShift, new { direction = "forward" }),
                    _ => RunLoop(UiCommandNames.LoopClear),
                };
                return true;
            case Shortcut.LoopBars:
                if (digit is not (1 or 2 or 4 or 8) || (_state.Track is null && !IsLiveView)) return false;
                _ = LoopBars(digit);
                return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- state

    private void OnFeedChanged(PlayerSnapshot snapshot)
    {
        // Always the latest state, never the event's: events can arrive out of step with the thread that applies them.
        if (_dispatcher.CheckAccess()) Apply(_feed.Current);
        else _dispatcher.Post(() => Apply(_feed.Current));
    }

    private void OnSplitChanged(SplitNews news)
    {
        if (_dispatcher.CheckAccess()) Splits.Apply(news);
        else _dispatcher.Post(() => Splits.Apply(news));
    }

    /// <summary>Called by the view once per frame: position, clocks, and levels for the meters.</summary>
    public void OnFrame(double dt)
    {
        var s = _feed.Current;
        if (!ReferenceEquals(s.Track, _state.Track) || s.Status != _state.Status || s.Mode != _state.Mode) Apply(s);
        Position = s.Position;
        CountInBeat = IsLiveView ? 0 : s.CountIn?.Beat ?? 0;
        ApplyTrainer(s); // the pass moves without a change event
        if (_stepGlowLeft > 0 && (_stepGlowLeft -= dt) <= 0) IsSpeedStepping = false;
        Recorder.Apply(s.Recording);
        Live.OnFrame(s, dt);
        if (IsLiveView)
        {
            // The live edge and the captured seconds move without a change event; so does what the status window says about them.
            Duration = s.Duration;
            Status.Apply(s, OpeningName);
        }
        Library.OnFrame(dt);

        if (_levels.Length < Strips.Count) _levels = new float[Strips.Count];
        _feed.ReadLevels(_levels.AsSpan(0, Strips.Count), out var monitor, out var master);
        for (var i = 0; i < Strips.Count; i++) Strips[i].Level = _levels[i];
        Master.Level = master;
        Input.Level = monitor;
    }

    /// <summary>Maps a snapshot onto every bindable property.</summary>
    public void Apply(PlayerSnapshot s)
    {
        _state = s;
        var live = s.Mode == PlayerMode.Live && s.Live is not null;
        IsLiveView = live;
        IsEmptyView = s.Track is null && !live;
        PlayerStatus = s.Status;

        // Strips: one per stem, in order; rebuilt only when the stem list changes.
        var names = s.Stems.Count > 0 ? s.Stems.Select(x => x.Name).ToList() : s.Track?.Sources.ToList() ?? [];
        var key = string.Join('|', names);
        if (key != _stripKey)
        {
            _stripKey = key;
            Strips.Clear();
            for (var i = 0; i < names.Count; i++) Strips.Add(new StripViewModel(names[i], i, _bus, ShowError, _gainInterval));
        }
        var anySolo = s.Stems.Any(x => x.Solo);
        foreach (var strip in Strips)
        {
            var st = s.Stems.FirstOrDefault(x => x.Name == strip.Name) ?? new StemSnapshot(strip.Name, 0, false, false);
            strip.Apply(st, anySolo, s.SoloOthersDb);
        }
        Master.Apply(s.MasterDb, s.Stems.Any(x => x.Mute || x.Solo),
            s.MasterDb != 0 || s.Stems.Any(x => x.Mute || x.Solo || x.GainDb != 0), s.SoloOthersDb);
        Input.Apply(s.Monitor);
        Recorder.Apply(s.Recording);
        Live.Apply(s);
        Status.Apply(s, OpeningName);
        Shortcuts.MarkSongOnly = live;

        // Track and transport.
        var track = s.Track;
        if (track?.Id != _trackId)
        {
            _trackId = track?.Id;
            Peaks = null;
            ForgetCorrections();
            Library.MarkActive(_trackId);
            if (track is not null) _ = FetchPeaks(track.Id);
            OnPropertyChanged(nameof(WindowTitle));
        }
        if (live)
        {
            Title = UiText.Format("Main.LiveTitle", s.Live!.Source);
            Meta = UiText.Plural("Main.LiveMeta", names.Count);
        }
        else if (track is not null)
        {
            Title = track.Title;
            Meta = track.IsCapture
                ? UiText.Format("Main.RecordedMeta", Format.Time(track.Duration))
                : UiText.Plural("Main.TrackMeta", track.Sources.Count, track.Model);
        }
        else
        {
            Title = UiText.Get("Main.NoSong");
            Meta = string.Empty;
        }

        Duration = s.Duration;
        Position = s.Position;
        Loop = live ? null : s.Loop;
        CountIn = live ? null : s.CountIn;
        Tempo = live ? null : s.Tempo;
        FollowGrid(s, live);
        CountInBeat = live ? 0 : s.CountIn?.Beat ?? 0;
        OnPropertyChanged(nameof(CountInHint));
        ToggleCountInCommand.NotifyCanExecuteChanged();
        PickCountInBeatsCommand.NotifyCanExecuteChanged();
        ToggleCountInFromLoopStartCommand.NotifyCanExecuteChanged();
        TapTempoCommand.NotifyCanExecuteChanged();
        UseDetectedTempoCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasTempoBadge));
        OnPropertyChanged(nameof(TempoSourceText));
        ChunksReady = s.ChunksReady;
        ChunkSeconds = track?.ChunkSeconds ?? 10;

        if (s.Status is PlayerStatus.Paused or PlayerStatus.Ready or PlayerStatus.Ended or PlayerStatus.Error or PlayerStatus.Empty)
            _playIntent = false;
        if (s.Status == PlayerStatus.Playing) _playIntent = true;
        IsRolling = s.Status is PlayerStatus.Playing or PlayerStatus.Buffering || (s.Status == PlayerStatus.Loading && _playIntent);
        IsWaiting = s.Status == PlayerStatus.Buffering || (s.Status == PlayerStatus.Loading && _playIntent);
        CanPlay = (track is not null || (live && Live.CanRewind)) && s.Status != PlayerStatus.Error;
        // A step of the trainer washes the readout briefly; a speed set by hand stops the trainer, so it never does.
        if (!live && s.Trainer is { On: true } && TrainerState is { On: true } && PlaybackSpeed.ToPercent(s.Speed) != PlaybackSpeed.ToPercent(Speed))
        {
            _stepGlowLeft = StepGlowSeconds;
            IsSpeedStepping = true;
        }
        Speed = s.Speed;
        ApplyTrainer(s);
        if (!IsTraining && IsSpeedStepping) { _stepGlowLeft = 0; IsSpeedStepping = false; }
        Transpose = s.Transpose;
        CanChangeSpeed = track is not null && !live;
        OnPropertyChanged(nameof(SpeedTip));
        OnPropertyChanged(nameof(TransposeTip));
        PlayBlockedReason = s.Status == PlayerStatus.Splitting
            ? UiText.Get(PlatformWording.Current == PlatformKind.MacOS ? "Main.SplitsFirst.Mac" : "Main.SplitsFirst.Other")
            : null;

        OnPropertyChanged(nameof(CanExportCurrent));
        OnPropertyChanged(nameof(ExportCurrentTip));
        ExportCurrentCommand.NotifyCanExecuteChanged();
        UpdatePractice();

        if (s.Status == PlayerStatus.Error && s.Error is { } error && error != _shownError)
        {
            _shownError = error;
            ShowError(UiText.Core(error));
            AlertOffersFile = s.Mode == PlayerMode.File && !UiText.IsModelNotSetUp(error);
        }
    }

    private async Task FetchPeaks(string id)
    {
        var result = await _bus.RunAsync<LibraryInfoResult>(UiCommandNames.LibraryInfo, new { id, peaks = true });
        if (result.Ok && _trackId == id) Peaks = result.Value!.Peaks;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _feed.Changed -= OnFeedChanged;
        _feed.SplitChanged -= OnSplitChanged;
        Updates.Dispose();
    }
}

/// <summary>
/// What the window reads from the platform besides commands: app icons for the Live audio drawer, the browser for the
/// guide, whether M4A can be written (and at what bitrate), and the folder exports go to by default.
/// </summary>
public sealed record WindowServices
{
    /// <summary>Apps' icons; null leaves every app on the plain tile.</summary>
    public IAppIcons? AppIcons { get; init; }

    /// <summary>Opens the guide in the browser; null says it cannot.</summary>
    public IShellIntegration? Shell { get; init; }

    /// <summary>Whether M4A can be written here; null means it cannot.</summary>
    public Capability? M4a { get; init; }

    /// <summary>The AAC bitrate written, in bits per second.</summary>
    public int M4aBitsPerSecond { get; init; }

    /// <summary>Where exports go until the user picks another folder; null for the user's Music folder.</summary>
    public string? ExportFolder { get; init; }
}
