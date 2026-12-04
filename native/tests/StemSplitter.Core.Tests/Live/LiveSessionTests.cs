using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Library;
using StemSplitter.Core.Live;
using StemSplitter.Core.Player;

namespace StemSplitter.Core.Tests.Live;

/// <summary>
/// The live pipeline end to end with a fake model, a synthetic capture source and the manual clock: what comes out of
/// the audio engine is what went in, D samples later; late windows play as silence and the stream rejoins on time;
/// the tail is flushed at stop; a kept session rewinds, returns to live, and becomes a library track.
/// </summary>
public class LiveSessionTests(ITestOutputHelper output)
{
    private const int Rate = LiveRig.Rate;

    /// <summary>Music-like stereo test audio, with an optional DC offset.</summary>
    internal static float[] Music(double seconds, int rate = Rate, int seed = 1, double dc = 0.01)
    {
        long n = (long)Math.Round(seconds * rate);
        var x = new float[n * 2];
        var random = new Random(seed);
        for (long i = 0; i < n; i++)
        {
            double t = (double)i / rate;
            double tone = 0.3 * Math.Sin(2 * Math.PI * 110 * t) + 0.15 * Math.Sin(2 * Math.PI * 440 * t + 1) + 0.08 * Math.Sin(2 * Math.PI * 2093 * t);
            double env = 0.6 + 0.4 * Math.Sin(2 * Math.PI * 0.7 * t);
            x[i * 2] = (float)(env * tone + 0.03 * (random.NextDouble() - 0.5) + dc);
            x[i * 2 + 1] = (float)(env * tone * 0.8 + 0.03 * (random.NextDouble() - 0.5) + dc);
        }
        return x;
    }

    private static void AssertClose(float[] expected, float[] actual, float tolerance, string what)
    {
        Assert.True(expected.Length == actual.Length, $"{what}: expected {expected.Length / 2} frames, got {actual.Length / 2}");
        for (int i = 0; i < expected.Length; i++)
            Assert.True(Math.Abs(expected[i] - actual[i]) <= tolerance, $"{what}: frame {i / 2} channel {i % 2}: expected {expected[i]}, got {actual[i]}");
    }

    private static float[] Slice(float[] interleaved, long fromFrame, int frames) =>
        interleaved.AsSpan((int)(fromFrame * 2), frames * 2).ToArray();

    [Fact]
    public void Output_is_the_input_delayed_by_exactly_D_samples()
    {
        var audio = Music(4);
        using var rig = new LiveRig(audio);
        rig.Start();
        rig.Run(3.5);

        var tap = rig.Tap;
        long frames = tap.Length / 2;
        Assert.Equal((long)(3.5 * Rate), frames);
        Assert.Equal(0, rig.Session.LateWindows);
        Assert.Equal(0, rig.Player.Underruns);

        // The first D frames are silence; after that frame j is input frame j - D (the four fake stems sum back to it).
        Assert.All(Slice(tap, 0, (int)rig.D), v => Assert.Equal(0f, v));
        int played = (int)(frames - rig.D);
        AssertClose(Slice(audio, 0, played), Slice(tap, rig.D, played), 1e-6f, "delayed output");
        // ... and exactly the separated stems mixed, sample for sample.
        Assert.Equal(rig.Expected(0, played), Slice(tap, rig.D, played));

        var snapshot = rig.Player.Current;
        Assert.Equal(PlayerMode.Live, snapshot.Mode);
        Assert.Equal(PlayerStatus.Playing, snapshot.Status);
        Assert.Equal((double)rig.D / Rate, snapshot.Live!.DelaySeconds, 9);
        Assert.Equal(rig.Delay.Seconds, snapshot.Live.DelaySeconds, 4);
        Assert.InRange(snapshot.Live.SecondsCaptured, 3.48, 3.5);
        Assert.True(snapshot.Live.AtLiveEdge);
        Assert.Equal(frames - rig.D, snapshot.PositionSamples);
    }

    [Fact]
    public void The_delay_is_the_window_plus_twice_the_p99_plus_half_a_second()
    {
        var d = LiveDelay.Compute(FakeWindowModel.Segment, Rate, 0.17);
        Assert.Equal(343980.0 / Rate + 0.34 + 0.5, d.Seconds, 9);
        Assert.Equal((long)Math.Ceiling(d.Seconds * Rate), d.Samples);

        // From a calibration: the warm 10 s chunk is two windows.
        var machine = new Core.Hardware.MachineInfo("cpu", 8, 1L << 34, "os", "macOS", "Arm64");
        var calibration = new Core.Hardware.TierCalibration(Core.Hardware.HardwareTier.Gpu, "coreml", "htdemucs", machine, DateTimeOffset.UnixEpoch, 0.5, 0.34, 29.4, 4);
        var fromCalibration = LiveDelay.FromCalibration(calibration, new FakeWindowModel().Descriptor);
        Assert.Equal(0.17, fromCalibration.WindowP99Seconds, 9);
        Assert.Equal(d.Seconds, fromCalibration.Seconds, 9);
        Assert.Equal("calibration-mean", fromCalibration.Basis); // no stored p99 (saved by an older build): the mean stands in

        // A calibration that stored the window p99 uses it, not the chunk time.
        var stored = calibration with { WindowP99Seconds = 0.2 };
        var fromP99 = LiveDelay.FromCalibration(stored, new FakeWindowModel().Descriptor);
        Assert.Equal(0.2, fromP99.WindowP99Seconds, 9);
        Assert.Equal(LiveDelay.Compute(FakeWindowModel.Segment, Rate, 0.2).Seconds, fromP99.Seconds, 9);
        Assert.Equal("calibration", fromP99.Basis);
        Assert.Equal("assumed", LiveDelay.FromCalibration(null, new FakeWindowModel().Descriptor).Basis);
    }

    [Fact]
    public void A_file_through_the_live_path_equals_the_file_path()
    {
        // No DC offset: the fake model adds the track mean back to every stem (as the real path's denormalization
        // does), so an offset would only measure the fake. The real-model comparison is the slow test.
        var audio = Music(3, seed: 4, dc: 0);
        long n = audio.Length / 2;
        using var rig = new LiveRig(audio);
        rig.Start();
        while (!rig.Source.ReachedEnd) rig.Step();
        Assert.Null(rig.Session.Stop());
        Assert.Equal(n, rig.SeparatedCount);

        var live = rig.Separated();
        // Bit for bit the file path with the stream's normalization (mean 0, standard deviation 1).
        Assert.Equal(IncrementalGridTests.FilePath(rig.Model, audio), live);

        // Against the file path as the app runs it (whole-track mean and standard deviation): per-stem SNR.
        var sep = new GridSeparator(rig.Model);
        var prepared = sep.Prepare(IncrementalGridTests.Planar(audio));
        var file = new float[rig.Stems * 2 * n];
        sep.SeparateChunk(prepared, new ChunkPlan(n, checked((int)n)), 0, file);
        for (int s = 0; s < rig.Stems; s++)
        {
            double snr = StemSnr(file, live, s, n);
            output.WriteLine($"{rig.Model.Descriptor.Sources[s]}: {snr:0.0} dB live against file");
            Assert.True(snr >= 60, $"{rig.Model.Descriptor.Sources[s]}: {snr:0.0} dB");
        }
    }

    internal static double StemSnr(float[] reference, float[] actual, int stem, long n)
    {
        double signal = 0, noise = 0;
        for (long i = stem * 2 * n; i < (stem + 1) * 2 * n; i++)
        {
            signal += (double)reference[i] * reference[i];
            double e = (double)actual[i] - reference[i];
            noise += e * e;
        }
        return noise == 0 ? double.PositiveInfinity : 10 * Math.Log10(signal / noise);
    }

    [Theory]
    [InlineData(1.0)]     // shorter than the delay: nothing was heard yet
    [InlineData(2.345)]   // a tail of short windows
    public void Stop_flushes_the_tail_with_the_short_window_rule(double seconds)
    {
        var audio = Music(seconds, seed: 7);
        long n = audio.Length / 2;
        using var rig = new LiveRig(audio);
        rig.Start();
        while (!rig.Source.ReachedEnd) rig.Step();
        long before = rig.SeparatedCount;
        Assert.True(before < n);
        rig.Player.ExitLive();
        rig.Session.Stop();
        Assert.Equal(n, rig.SeparatedCount);
        Assert.Equal(IncrementalGridTests.FilePath(rig.Model, audio), rig.Separated());
        Assert.Equal(PlayerMode.File, rig.Player.Current.Mode);
        Assert.Equal(PlayerStatus.Empty, rig.Player.Current.Status);
    }

    [Fact]
    public void A_late_window_plays_as_silence_is_counted_and_the_stream_rejoins_on_time()
    {
        var audio = Music(6, seed: 2);
        using var rig = new LiveRig(audio);
        rig.Start();
        rig.Run(1.5);
        double delayBefore = rig.Player.Current.Live!.DelaySeconds;

        rig.Run(1.0, worker: false); // inference stalls for a second
        Assert.True(rig.Session.LateWindows > 0, "the stall made windows late");
        long lateWindows = rig.Session.LateWindows;
        rig.Run(2.5);                // and catches up

        Assert.Equal(lateWindows, rig.Session.LateWindows);
        Assert.Equal(delayBefore, rig.Player.Current.Live!.DelaySeconds);
        Assert.Equal(lateWindows, rig.Player.Current.Live!.LateWindows);
        var stats = rig.Session.Stats;
        output.WriteLine($"{stats.LateWindows} late windows, {stats.LateFrames} late frames");

        var tap = rig.Tap;
        long frames = tap.Length / 2;
        var expected = rig.Expected(-rig.D, (int)frames);
        long silent = 0, firstLate = -1, lastLate = -1;
        for (long j = 0; j < frames; j++)
        {
            bool same = tap[j * 2] == expected[j * 2] && tap[j * 2 + 1] == expected[j * 2 + 1];
            if (same) continue;
            Assert.True(tap[j * 2] == 0 && tap[j * 2 + 1] == 0, $"frame {j} is neither on time nor silent");
            silent++;
            if (firstLate < 0) firstLate = j;
            lastLate = j;
        }
        Assert.Equal(stats.LateFrames, silent);
        // The gap is one stretch inside the stall, and everything after it is on time again, still D behind.
        Assert.InRange(firstLate, (long)(1.5 * Rate), (long)(2.5 * Rate));
        Assert.True(lastLate - firstLate + 1 == silent, "the late frames are one stretch");
        Assert.True(lastLate < (long)(3.0 * Rate));
    }

    [Fact]
    public void Clock_drift_between_capture_and_output_is_corrected_and_the_queue_stays_bounded()
    {
        // The capture device runs 4000 ppm fast (far more than real hardware, so the test is short): without correction
        // the queue would grow 4 ms a second. DriftControllerTests covers realistic drift over a simulated hour.
        var audio = Music(70, seed: 3);
        using var rig = new LiveRig(audio, capture: new SyntheticCaptureOptions { DriftPpm = 4000, AtEnd = SyntheticEnd.Stop, Jitter = TimeSpan.FromMilliseconds(3) },
            drift: new DriftOptions { MaxPpm = 6000 });
        rig.Start();
        double worstFill = 0;
        for (int step = 0; step < 60 * 100; step++)
        {
            rig.Step();
            if (step > 300)
            {
                double fill = (double)(rig.Session.CapturedSamples - (rig.Player.Current.PositionSamples)) / Rate - rig.Delay.Seconds;
                worstFill = Math.Max(worstFill, Math.Abs(fill));
            }
        }
        var stats = rig.Session.Stats;
        output.WriteLine($"{stats.DriftCorrections} corrections, learned {stats.DriftCompensationPpm:+0;-0} ppm, ratio now {(stats.RatioAdjust - 1) * 1e6:+0;-0} ppm, worst fill error {stats.WorstFillErrorSeconds * 1000:0} ms, worst seen {worstFill * 1000:0} ms");
        Assert.InRange(stats.DriftCorrections, 1, 4);
        Assert.InRange(stats.DriftCompensationPpm, -4100, -3900);
        Assert.True(worstFill < 0.15, $"the queue wandered {worstFill * 1000:0} ms");
        Assert.Equal(0, rig.Session.LateWindows);
        Assert.Equal(0, rig.Player.Underruns);
    }

    [Fact]
    public void A_capture_at_48_kHz_mono_is_resampled_before_separation()
    {
        int n48 = 48000 * 2;
        var mono = new float[n48];
        for (int i = 0; i < n48; i++) mono[i] = (float)(0.5 * Math.Sin(2 * Math.PI * 440 * i / 48000.0));
        using var rig = new LiveRig(mono, captureRate: 48000, captureChannels: 1);
        rig.Start();
        while (!rig.Source.ReachedEnd) rig.Step();
        rig.Session.Stop();
        Assert.Equal(Rate * 2, rig.SeparatedCount);

        // The stems sum back to a 440 Hz tone at 44.1 kHz on both channels.
        var stems = rig.Separated();
        long n = rig.SeparatedCount;
        double worst = 0;
        for (long i = 1000; i < n - 1000; i++)
        {
            double ideal = 0.5 * Math.Sin(2 * Math.PI * 440 * i / (double)Rate);
            for (int c = 0; c < 2; c++)
            {
                double sum = 0;
                for (int s = 0; s < rig.Stems; s++) sum += stems[(s * 2 + c) * n + i];
                worst = Math.Max(worst, Math.Abs(sum - ideal));
            }
        }
        Assert.True(worst < 1e-4, $"worst error {worst}");
    }

    [Fact]
    public void Mixer_meters_mute_and_solo_act_on_the_delayed_stems_as_in_file_mode()
    {
        var audio = Music(5, seed: 5);
        using var rig = new LiveRig(audio, model: new PositionalFakeModel(8820));
        rig.Start();
        var names = rig.Model.Descriptor.Sources;
        Assert.Equal(names, rig.Player.Current.Stems.Select(s => s.Name));
        rig.Run(1.5);

        rig.Player.SetStemMute(names[1], true);
        rig.Player.SetStemGain(names[2], -6);
        rig.Player.SetMasterGain(-3);
        long from = rig.Tap.Length / 2;
        rig.Run(1.0);
        var tap = rig.Tap;
        var gains = new[] { 1f, 0f, (float)Mixer.MixerLogic.DbToGain(-6), 1f };
        float master = (float)Mixer.MixerLogic.DbToGain(-3);
        int frames = (int)(tap.Length / 2 - from);
        Assert.Equal(rig.Expected(from - rig.D, frames, gains, master), Slice(tap, from, frames));

        // Solo: only that stem; mute wins over solo on the same stem.
        rig.Player.SetStemSolo(names[3], true);
        from = tap.Length / 2;
        rig.Run(0.5);
        tap = rig.Tap;
        frames = (int)(tap.Length / 2 - from);
        Assert.Equal(rig.Expected(from - rig.D, frames, new[] { 0f, 0f, 0f, 1f }, master), Slice(tap, from, frames));

        // Meters are post-fader, per stem, like file mode.
        Span<float> peaks = stackalloc float[4];
        rig.Player.ReadLevels(peaks, out _, out _); // reading resets the peaks
        rig.Run(0.1);
        rig.Player.ReadLevels(peaks, out _, out float masterPeak);
        Assert.Equal(0f, peaks[0]);
        Assert.Equal(0f, peaks[1]);
        Assert.True(peaks[3] > 0 && masterPeak > 0);

        // The mixer is saved by stem name like any track's.
        Assert.True(rig.Player.Current.Stems[1].Mute);
        Assert.NotNull(rig.Settings.SavedMixer);
    }

    [Fact]
    public void A_kept_session_rewinds_replays_and_returns_to_live()
    {
        var audio = Music(10, seed: 6);
        using var rig = new LiveRig(audio, keep: true);
        rig.Start();
        rig.Run(5.0);

        // Back to 0.5 s: older than the in-memory window, so it comes from the session folder (int16, as the library stores it).
        long seekFrame = rig.Tap.Length / 2;
        rig.Player.Seek(0.5);
        Assert.False(rig.Player.Current.Live!.AtLiveEdge);
        rig.Run(1.0);
        var tap = rig.Tap;
        int frames = (int)(tap.Length / 2 - seekFrame);
        static float Q(float v) => Int16Pcm.ToFloat(Int16Pcm.ToInt16(v));
        var fromDisk = rig.Expected((long)(0.5 * Rate), frames, quantize: Q);
        AssertClose(fromDisk, Slice(tap, seekFrame, frames), 1e-6f, "replay from the session folder");
        Assert.InRange(rig.Player.Current.Position, 1.49, 1.51);

        // Pause and play continue from the same place.
        rig.Player.Pause();
        rig.Run(0.5);
        Assert.Equal(PlayerStatus.Paused, rig.Player.Current.Status);
        long pausedAt = rig.Player.Current.PositionSamples;
        rig.Player.Play();
        long playFrame = rig.Tap.Length / 2;
        rig.Run(0.2);
        tap = rig.Tap;
        frames = (int)(tap.Length / 2 - playFrame);
        AssertClose(rig.Expected(pausedAt, frames, quantize: Q), Slice(tap, playFrame, frames), 1e-6f, "after pause");

        // Back to live: once more D behind the capture.
        rig.Player.GoLive();
        Assert.True(rig.Player.Current.Live!.AtLiveEdge);
        long liveFrame = rig.Tap.Length / 2;
        long anchor = rig.Player.Current.PositionSamples;
        rig.Run(1.0);
        tap = rig.Tap;
        frames = (int)(tap.Length / 2 - liveFrame);
        Assert.Equal(rig.Expected(anchor, frames), Slice(tap, liveFrame, frames));
        long behind = (long)Math.Round(rig.Clock.UtcNow.Subtract(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)).TotalSeconds * Rate) - rig.Player.Current.PositionSamples;
        Assert.InRange(behind, rig.D, rig.D + rig.Source.Format.SampleRate / 50); // D, plus at most the capture's last period
        Assert.Equal(0, rig.Session.LateWindows);
    }

    [Fact]
    public void A_device_that_is_slow_to_start_does_not_add_its_start_up_to_the_live_delay()
    {
        var audio = Music(6, seed: 9);
        using var rig = new LiveRig(audio);
        rig.Audio.StartDelay = TimeSpan.FromMilliseconds(40); // a real output device takes 20 to 50 ms
        rig.Start();
        Assert.True(rig.Audio.IsStarted);
        Assert.Equal(PlayerStatus.Playing, rig.Player.Current.Status);
        rig.Run(2.0);
        // The edge is read once the device plays, so every sample sounds exactly D after it was captured.
        Assert.Equal(rig.D, rig.Session.CapturedSamples - rig.Player.Current.PositionSamples);

        // Pause and play: the device stops, and starts again just as slowly.
        rig.Player.Pause();
        rig.Run(0.5);
        rig.Player.Play();
        rig.Run(1.0);
        Assert.Equal(rig.D, rig.Session.CapturedSamples - rig.Player.Current.PositionSamples);

        // A pause while the device is still starting, then play again.
        rig.Player.Pause();
        rig.Run(0.2);
        rig.Player.Play();
        rig.Step();
        rig.Player.Pause();
        rig.Player.Play();
        rig.Run(1.0);
        Assert.Equal(rig.D, rig.Session.CapturedSamples - rig.Player.Current.PositionSamples);
        Assert.Equal(0, rig.Player.Underruns);
        Assert.Equal(0, rig.Session.LateWindows);
    }

    [Fact]
    public void A_rewound_kept_session_plays_on_from_its_place_when_the_device_is_slow_to_start()
    {
        var audio = Music(6, seed: 10);
        using var rig = new LiveRig(audio, keep: true);
        rig.Audio.StartDelay = TimeSpan.FromMilliseconds(40);
        rig.Start();
        rig.Run(3.0);
        rig.Player.Seek(0.5);
        rig.Run(0.5);
        rig.Player.Pause();
        rig.Run(0.5);
        long pausedAt = rig.Player.Current.PositionSamples;

        // Away from the live edge the playhead is a place, not a time: no silence first, nothing skipped.
        rig.Player.Play();
        Assert.Equal(pausedAt, rig.Player.Current.PositionSamples);
        long playFrame = rig.Tap.Length / 2;
        rig.Run(0.5);
        var tap = rig.Tap;
        int frames = (int)(tap.Length / 2 - playFrame);
        Assert.Equal((int)Math.Round(0.5 * Rate) - 40 * Rate / 1000, frames); // nothing plays while the device starts
        // Partly from the session folder (int16) and partly from memory, so within int16 steps of the separated stems.
        AssertClose(rig.Expected(pausedAt, frames), Slice(tap, playFrame, frames), 2e-4f, "after a slow start");
        Assert.Equal(pausedAt + frames, rig.Player.Current.PositionSamples);
    }

    [Fact]
    public void Without_kept_stems_nothing_is_written_and_rewind_is_refused()
    {
        var audio = Music(4, seed: 8);
        using var rig = new LiveRig(audio, keep: false);
        rig.Start();
        rig.Run(2.0);
        var refused = Assert.Throws<PlayerRefusedException>(() => rig.Player.Seek(0.2));
        Assert.Equal(StemPlayer.RewindNeedsKeptStems, refused.Message);
        Assert.True(rig.Player.Current.Live!.AtLiveEdge);

        // Pause then play follows the live edge again.
        rig.Player.Pause();
        rig.Run(0.5);
        rig.Player.Play();
        // The device starts on silence; once it plays, the run takes the live edge as it is then.
        long primeFrame = rig.Tap.Length / 2;
        rig.Step();
        long liveFrame = rig.Tap.Length / 2;
        Assert.True(liveFrame > primeFrame);
        Assert.All(Slice(rig.Tap, primeFrame, (int)(liveFrame - primeFrame)), v => Assert.Equal(0f, v));
        long anchor = rig.Player.Current.PositionSamples;
        Assert.Equal(rig.Session.LiveEdge, anchor);
        rig.Run(0.5);
        var tap = rig.Tap;
        int frames = (int)(tap.Length / 2 - liveFrame);
        Assert.Equal(rig.Expected(anchor, frames), Slice(tap, liveFrame, frames));

        while (!rig.Source.ReachedEnd) rig.Step();
        rig.Player.ExitLive();
        Assert.Null(rig.Session.Stop());
        Assert.Empty(Directory.GetFileSystemEntries(rig.Jobs.Root));
        Assert.Empty(rig.Jobs.Library.List());
    }

    [Fact]
    public void A_finalized_session_is_a_pinned_capture_track_in_the_library()
    {
        var audio = Music(3.3, seed: 9);
        long n = audio.Length / 2;
        using var rig = new LiveRig(audio, keep: true);
        rig.Start();
        string folder = rig.Folder!.Path;
        Assert.True(Directory.Exists(folder));
        Assert.Empty(rig.Jobs.Library.List()); // a session in progress is not a track
        while (!rig.Source.ReachedEnd) rig.Step();
        rig.Player.ExitLive();
        var info = rig.Session.Stop();

        Assert.NotNull(info);
        Assert.Equal(rig.TrackId, info!.Id);
        Assert.StartsWith("live", info.Id);
        Assert.Equal(TrackKind.Capture, info.Kind);
        Assert.Equal(n, info.NumSamples);
        Assert.True(info.Complete);
        Assert.Equal("Test Source session", info.Title);
        Assert.False(Directory.Exists(folder));

        // A fresh library instance (as another process would) sees it, pinned, with the captured mix and its peaks.
        using var library = new StemLibrary(rig.Jobs.Root);
        var listed = Assert.Single(library.List());
        Assert.Equal(info.Id, listed.Id);
        Assert.Contains("\"pinned\":true", library.RawMeta(info.Id));
        Assert.Contains("\"kind\":\"capture\"", library.RawMeta(info.Id));
        Assert.Equal(LockState.None, library.GetLockState(info.Id));
        Assert.EndsWith("source.wav", library.SourcePath(info.Id));

        var live = rig.Separated();
        for (int i = 0; i < info.NumChunks; i++)
        {
            var (start, end) = info.Plan.Bounds(i);
            int len = (int)(end - start);
            var chunk = library.ReadChunk(info.Id, i);
            for (int row = 0; row < rig.Stems * 2; row++)
                for (int f = 0; f < len; f++)
                    Assert.Equal(Int16Pcm.ToFloat(Int16Pcm.ToInt16(live[row * n + start + f])), chunk[row * len + f]);
        }

        // source.wav holds the captured mix as 16-bit PCM; the peaks are those of its decode (x / 32768).
        var wav = File.ReadAllBytes(library.SourcePath(info.Id));
        Assert.Equal(44 + n * 4, wav.Length);
        var decoded = new AudioBuffer(2, n);
        for (long i = 0; i < n; i++)
        {
            short l = BitConverter.ToInt16(wav, (int)(44 + i * 4));
            short r = BitConverter.ToInt16(wav, (int)(44 + i * 4 + 2));
            Assert.True(Math.Abs(l / 32768f - audio[i * 2]) <= 1.6e-5f);
            decoded.Data[(int)i] = l / 32768f;
            decoded.Data[(int)(n + i)] = r / 32768f;
        }
        var peaks = library.ReadPeaks(info.Id);
        var expected = PeaksCalculator.Compute(decoded);
        Assert.Equal(expected.Buckets, peaks.Buckets);
        Assert.Equal(expected.Min, peaks.Min);
        Assert.Equal(expected.Max, peaks.Max);
    }

    [Fact]
    public void The_cpu_tier_refuses_a_session_with_the_tiers_reason()
    {
        var machine = new Core.Hardware.MachineInfo("cpu", 8, 1L << 34, "os", "macOS", "Arm64");
        var slow = new Core.Hardware.TierCalibration(Core.Hardware.HardwareTier.Cpu, "python", "htdemucs", machine, DateTimeOffset.UnixEpoch, 9, 8, 1.25, 4);
        var policy = Core.Hardware.TierPolicy.From(slow);
        using var rig = new LiveRig(Music(1));
        rig.Tier.Set(policy);
        var factory = new LiveSessionFactory(() => rig.Model, rig.Tier, null, rig.Jobs.Library, rig.Settings, new FakeDecoder(), rig.Clock,
            new LiveSessionOptions { RunThreads = false });
        var source = new SyntheticCaptureSource(Music(1), new Platform.AudioFormat(Rate, 2), rig.Clock);
        var refused = Assert.Throws<PlayerRefusedException>(() => factory.Start(source, "Something"));
        Assert.Equal(policy.LiveCaptureReason, refused.Message);
        Assert.Contains("live capture needs at least 3x realtime", refused.Message);
    }

    [Fact]
    public void The_factory_keeps_stems_when_the_setting_says_so()
    {
        using var rig = new LiveRig(Music(1));
        var factory = new LiveSessionFactory(() => rig.Model, rig.Tier, null, rig.Jobs.Library, rig.Settings, new FakeDecoder(), rig.Clock,
            new LiveSessionOptions { RunThreads = false });

        using (var off = factory.Start(new SyntheticCaptureSource(Music(1), new Platform.AudioFormat(Rate, 2), rig.Clock), "Off"))
        {
            Assert.False(off.KeepingStems);
            Assert.Equal("assumed", off.Delay.Basis);
        }

        rig.Settings.KeepLiveStems = true;
        using var on = factory.Start(new SyntheticCaptureSource(Music(1), new Platform.AudioFormat(Rate, 2), rig.Clock), "On");
        Assert.True(on.KeepingStems);
        Assert.Single(Directory.GetDirectories(rig.Jobs.Root, LiveSessionFolder.Prefix + "*"));
        on.Dispose(); // disposing without Stop keeps nothing
        Assert.Empty(Directory.GetDirectories(rig.Jobs.Root, LiveSessionFolder.Prefix + "*"));
    }

    [Fact]
    public void The_startup_pass_leaves_the_folder_of_a_session_this_process_started_alone()
    {
        // The pass runs in the background after the host starts; on a slow machine a capture can start first, and the
        // pass once took the new session's folder for a crash's and removed it (the session then had nothing to keep).
        using var rig = new LiveRig(Music(1));
        rig.Settings.KeepLiveStems = true;
        var recovery = new LiveSessionRecovery(rig.Jobs.Library);
        var factory = new LiveSessionFactory(() => rig.Model, rig.Tier, null, rig.Jobs.Library, rig.Settings, new FakeDecoder(), rig.Clock,
            new LiveSessionOptions { RunThreads = false }, recovery: recovery);
        using var session = factory.Start(new SyntheticCaptureSource(Music(1), new Platform.AudioFormat(Rate, 2), rig.Clock), "Busy");

        var result = recovery.Run();

        Assert.Empty(result.Deleted);
        Assert.Empty(result.Recovered);
        Assert.Single(Directory.GetDirectories(rig.Jobs.Root, LiveSessionFolder.Prefix + "*"));
    }
}
