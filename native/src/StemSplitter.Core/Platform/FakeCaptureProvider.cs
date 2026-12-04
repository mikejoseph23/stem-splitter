using StemSplitter.Core.Live;

namespace StemSplitter.Core.Platform;

/// <summary>
/// An <see cref="ICaptureProvider"/> for tests. It lists the targets it is given, reports the capabilities and permission
/// states it is set to, and opens streams that play a fixed piece of audio (a quiet two-tone chord by default) on the
/// injected clock, as a device would. Each opened stream is a <see cref="FakeCaptureStream"/> a test can inspect and
/// can raise events on.
/// </summary>
public sealed class FakeCaptureProvider : ICaptureProvider, ICaptureCleanup, ICaptureThroughAudioEngine
{
    private readonly IClock _clock;
    private readonly List<FakeCaptureStream> _opened = new();
    private readonly object _gate = new();

    /// <summary>Builds a provider whose streams run on <paramref name="clock"/>.</summary>
    public FakeCaptureProvider(IClock clock)
    {
        _clock = clock;
        Targets =
        [
            new CaptureTarget(CaptureKind.App, "com.example.tone", "Tone Player"),
            new CaptureTarget(CaptureKind.App, "com.example.noise", "Noise Maker"),
            new CaptureTarget(CaptureKind.System, "system", "System"),
            new CaptureTarget(CaptureKind.InputDevice, "mic-1", "Test Microphone"),
        ];
        Audio = Chord(seconds: 20);
    }

    /// <summary>What <see cref="ListTargetsAsync"/> returns.</summary>
    public List<CaptureTarget> Targets { get; }

    /// <summary>Whether capturing one app works.</summary>
    public Capability App { get; set; } = Capability.Yes;

    /// <summary>Whether capturing the whole system works.</summary>
    public Capability System { get; set; } = Capability.Yes;

    /// <summary>Whether capturing an input device works.</summary>
    public Capability Input { get; set; } = Capability.Yes;

    /// <summary>The permission for capturing other apps' audio.</summary>
    public PermissionState SystemAudioPermission { get; set; } = PermissionState.Granted;

    /// <summary>The permission for input devices.</summary>
    public PermissionState MicrophonePermission { get; set; } = PermissionState.Granted;

    /// <summary>The audio every opened stream plays: interleaved frames of <see cref="Format"/>.</summary>
    public float[] Audio { get; set; }

    /// <summary>The format of <see cref="Audio"/>.</summary>
    public AudioFormat Format { get; set; } = new(44100, 2);

    /// <summary>What a stream does after the last frame of <see cref="Audio"/>.</summary>
    public SyntheticEnd AtEnd { get; set; } = SyntheticEnd.Silence;

    /// <summary>Frames per simulated device period: the audio arrives in blocks of this size.</summary>
    public int PeriodFrames { get; set; } = new SyntheticCaptureOptions().PeriodFrames;

    /// <summary>
    /// Kinds whose target is read as the audio engine's input device (as Linux reads the system's sound from a monitor
    /// source). Empty by default: only input devices are, as on macOS and Windows.
    /// </summary>
    public HashSet<CaptureKind> ThroughAudioEngine { get; } = new();

    /// <inheritdoc />
    public bool ReadsThroughAudioEngine(CaptureKind kind) => ThroughAudioEngine.Contains(kind);

    /// <summary>When set, <see cref="Open"/> throws it (the OS refused the tap).</summary>
    public Exception? OpenFailure { get; set; }

    /// <summary>When set, every stream raises it from <c>Start</c>, before anyone outside the session has subscribed (an app chosen before it plays).</summary>
    public CaptureEvent? EventOnStart { get; set; }

    /// <summary>Every stream opened so far, oldest first.</summary>
    public IReadOnlyList<FakeCaptureStream> Opened
    {
        get { lock (_gate) return _opened.ToList(); }
    }

    /// <summary>The stream opened last, or null.</summary>
    public FakeCaptureStream? LastOpened
    {
        get { lock (_gate) return _opened.Count == 0 ? null : _opened[^1]; }
    }

    /// <summary>How many times the host asked it to remove what an earlier run left behind (once, at startup).</summary>
    public int ReapCalls { get; private set; }

    /// <inheritdoc />
    public int ReapLeftovers()
    {
        lock (_gate) ReapCalls++;
        return 0;
    }

    /// <summary>The permission states the provider was asked about, in order (a test checks it never prompted).</summary>
    public List<CaptureKind> PermissionChecks { get; } = new();

    /// <inheritdoc />
    public Capability Supports(CaptureKind kind) => kind switch
    {
        CaptureKind.App => App,
        CaptureKind.System => System,
        _ => Input,
    };

    /// <inheritdoc />
    public Task<IReadOnlyList<CaptureTarget>> ListTargetsAsync() =>
        Task.FromResult<IReadOnlyList<CaptureTarget>>(Targets.ToList());

    /// <inheritdoc />
    public Task<PermissionState> CheckPermissionAsync(CaptureKind kind)
    {
        lock (_gate) PermissionChecks.Add(kind);
        return Task.FromResult(kind == CaptureKind.InputDevice ? MicrophonePermission : SystemAudioPermission);
    }

    /// <inheritdoc />
    public ICaptureStream Open(CaptureTarget target, CaptureOptions options)
    {
        if (OpenFailure is { } failure) throw failure;
        var inner = new SyntheticCaptureSource(Audio, Format, _clock, new SyntheticCaptureOptions { AtEnd = AtEnd, PeriodFrames = PeriodFrames });
        var stream = new FakeCaptureStream(inner, target, options) { EventOnStart = EventOnStart };
        lock (_gate) _opened.Add(stream);
        return stream;
    }

    /// <summary>A quiet chord of two sines, so the test audio is not silence: <paramref name="seconds"/> of interleaved stereo at 44.1 kHz.</summary>
    public static float[] Chord(double seconds, double leftHz = 220, double rightHz = 330, float level = 0.2f)
    {
        int frames = (int)Math.Round(seconds * 44100);
        var audio = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            double t = i / 44100.0;
            audio[i * 2] = (float)(level * Math.Sin(2 * Math.PI * leftHz * t));
            audio[i * 2 + 1] = (float)(level * Math.Sin(2 * Math.PI * rightHz * t));
        }
        return audio;
    }
}

/// <summary>A stream <see cref="FakeCaptureProvider"/> opened: plays the provider's audio, remembers what was done to it, and can raise events.</summary>
public sealed class FakeCaptureStream : ICaptureStream
{
    private readonly ICaptureStream _inner;

    internal FakeCaptureStream(ICaptureStream inner, CaptureTarget target, CaptureOptions options)
    {
        _inner = inner;
        Target = target;
        Options = options;
        _inner.Changed += e => Changed?.Invoke(e);
    }

    /// <summary>What was opened.</summary>
    public CaptureTarget Target { get; }

    /// <summary>The options it was opened with (<c>MuteSource</c> says whether the original is silenced while it runs).</summary>
    public CaptureOptions Options { get; }

    /// <summary>True between <see cref="Start"/> and <see cref="Stop"/> (or <see cref="Dispose"/>): the source is silenced only then.</summary>
    public bool Running { get; private set; }

    /// <summary>True once <see cref="Dispose"/> has been called.</summary>
    public bool Disposed { get; private set; }

    /// <summary>Raised from <see cref="Start"/> when set.</summary>
    public CaptureEvent? EventOnStart { get; init; }

    /// <summary>How many times <see cref="Stop"/> was called.</summary>
    public int StopCalls { get; private set; }

    /// <inheritdoc />
    public AudioFormat Format => _inner.Format;

    /// <inheritdoc />
    public event Action<CaptureEvent>? Changed;

    /// <summary>Raises an event as the OS would.</summary>
    public void Raise(CaptureEvent e) => Changed?.Invoke(e);

    /// <inheritdoc />
    public void Start()
    {
        Running = true;
        _inner.Start();
        if (EventOnStart is { } e) Changed?.Invoke(e);
    }

    /// <inheritdoc />
    public void Stop()
    {
        StopCalls++;
        Running = false;
        _inner.Stop();
    }

    /// <inheritdoc />
    public int Read(Span<float> interleaved) => _inner.Read(interleaved);

    /// <inheritdoc />
    public void Dispose()
    {
        Running = false;
        Disposed = true;
        _inner.Dispose();
    }
}
