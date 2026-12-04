#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Engine;
using StemSplitter.Core.Library;
using StemSplitter.Core.Live;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Settings;
using StemSplitter.Core.Tests.Models;

namespace StemSplitter.Core.Tests.Live;

/// <summary>
/// A live session over a <see cref="SyntheticCaptureSource"/> played by a real <see cref="StemPlayer"/> into a
/// <see cref="FakeAudioEngine"/>, all on one <see cref="ManualClock"/> with no threads: <see cref="Step"/> moves the clock
/// and runs one capture pump, one worker pass and one feeder step, in that order. A small window (0.2 s by default)
/// keeps the tests fast; the grid and delay rules are the same for any window length.
/// </summary>
internal sealed class LiveRig : IDisposable
{
    public const int Rate = 44100;

    private readonly object _collectGate = new();
    private readonly List<float[]> _runs = new();
    private readonly List<float> _tap = new();

    public LiveRig(
        float[] audio,
        int captureRate = Rate,
        int captureChannels = 2,
        int segment = 8820,
        bool keep = false,
        double windowP99 = 0.05,
        SyntheticCaptureOptions? capture = null,
        IWindowModel? model = null,
        DriftOptions? drift = null)
    {
        Jobs = new JobRig();
        Paths = new ModelTestPaths();
        Clock = new ManualClock();
        Audio = new FakeAudioEngine(Clock);
        Settings = new SettingsStore(Paths, new SettingsStoreOptions { FlushDelay = TimeSpan.Zero });
        Tier = new TierPolicyHolder(TierPolicyHolder.Gpu);
        Player = new StemPlayer(Jobs.Library, Jobs.Manager, Audio, Settings, Tier, new PlayerOptions { RunFeeder = false });
        Model = model ?? new FakeWindowModel(segmentSamples: segment);
        // One capture block per 10 ms step by default, so the live edge read at any step is exact.
        Source = new SyntheticCaptureSource(audio, new AudioFormat(captureRate, captureChannels), Clock,
            capture ?? new SyntheticCaptureOptions { AtEnd = SyntheticEnd.Stop, PeriodFrames = captureRate / 100 });
        Delay = LiveDelay.Compute(Model.Descriptor.SegmentSamples, Rate, windowP99);
        if (keep)
        {
            TrackId = StemLibrary.NewCaptureTrackId(Model.Descriptor.Id);
            Folder = new LiveSessionFolder(Jobs.Root, TrackId, Model.Descriptor.Sources.Count, Rate);
        }
        Session = new LiveSession(Source, "Test Source", Model, Delay,
            Folder is null ? null : new LiveKeep(Folder, Jobs.Library, "Test Source session"),
            new LiveSessionOptions { RunThreads = false, Drift = drift ?? new DriftOptions() });
        Session.Separated += (start, length, stems) =>
        {
            lock (_collectGate)
            {
                Assert.Equal(SeparatedCount, start);
                _runs.Add(stems.ToArray());
                RunLengths.Add(length);
                SeparatedCount += length;
            }
        };
    }

    public JobRig Jobs { get; }
    public ModelTestPaths Paths { get; }
    public ManualClock Clock { get; }
    public FakeAudioEngine Audio { get; }
    public SettingsStore Settings { get; }
    public TierPolicyHolder Tier { get; }
    public StemPlayer Player { get; }
    public IWindowModel Model { get; }
    public SyntheticCaptureSource Source { get; }
    public LiveDelayInfo Delay { get; }
    public LiveSession Session { get; }
    public LiveSessionFolder? Folder { get; }
    public string? TrackId { get; }
    public List<int> RunLengths { get; } = new();
    public long SeparatedCount { get; private set; }
    public int Stems => Model.Descriptor.Sources.Count;
    public long D => Delay.Samples;

    /// <summary>Starts the capture and puts the player in live mode at the live edge.</summary>
    public void Start()
    {
        Session.Start();
        Player.EnterLive(Session);
    }

    /// <summary>Moves the clock by <paramref name="frames"/> output frames and runs one pump, worker pass and feeder step.</summary>
    public void Step(int frames = Rate / 100, bool worker = true)
    {
        Clock.Advance(TimeSpan.FromTicks((long)Math.Round(frames * 10_000_000.0 / Rate)));
        Session.PumpCapture();
        if (worker) Session.RunWorker();
        Player.Pump();
        DrainTap();
    }

    /// <summary>Runs <paramref name="seconds"/> of steps.</summary>
    public void Run(double seconds, bool worker = true)
    {
        int steps = (int)Math.Round(seconds * 100);
        for (int i = 0; i < steps; i++) Step(worker: worker);
    }

    private void DrainTap()
    {
        var buf = new float[8192];
        int n;
        while ((n = Audio.ReadRecordTap(buf)) > 0) _tap.AddRange(buf.AsSpan(0, n * 2).ToArray());
    }

    /// <summary>Everything the engine has played (post-master, interleaved L R), from the first frame of the session.</summary>
    public float[] Tap
    {
        get
        {
            DrainTap();
            return _tap.ToArray();
        }
    }

    /// <summary>All separated stems so far, planar <c>[S][2][n]</c>.</summary>
    public float[] Separated()
    {
        lock (_collectGate)
        {
            long n = SeparatedCount;
            var all = new float[Stems * 2 * n];
            long at = 0;
            for (int r = 0; r < _runs.Count; r++)
            {
                int len = RunLengths[r];
                for (int row = 0; row < Stems * 2; row++)
                    _runs[r].AsSpan(row * len, len).CopyTo(all.AsSpan((int)(row * n + at), len));
                at += len;
            }
            return all;
        }
    }

    /// <summary>
    /// What the fake engine plays for session samples <c>[start, start + count)</c>: each stem times its gain, summed in
    /// stem order, times the master; samples before 0 or past what was separated are silence. Interleaved L R.
    /// </summary>
    public float[] Expected(long start, int count, float[]? gains = null, float master = 1f, float[]? stems = null, Func<float, float>? quantize = null)
    {
        stems ??= Separated();
        long n = stems.Length / (Stems * 2);
        var mix = new float[count * 2];
        for (int i = 0; i < count; i++)
        {
            long p = start + i;
            for (int c = 0; c < 2; c++)
            {
                float sum = 0;
                for (int s = 0; s < Stems; s++)
                {
                    float v = p >= 0 && p < n ? stems[(s * 2 + c) * n + p] : 0f;
                    if (quantize is not null) v = quantize(v);
                    float l = v * (gains is null ? 1f : gains[s]);
                    sum += l;
                }
                mix[i * 2 + c] = sum * master;
            }
        }
        return mix;
    }

    public void Dispose()
    {
        Player.Dispose();
        Session.Dispose();
        Settings.Dispose();
        Jobs.Dispose();
        Paths.Dispose();
    }
}
