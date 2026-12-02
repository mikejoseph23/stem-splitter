#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Live;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Settings;
using StemSplitter.Core.Tests.Models;

namespace StemSplitter.Core.Tests.Hardware;

/// <summary>The calibration stores the window p99 and the live delay is computed from it.</summary>
public class TierCalibratorWindowP99Tests : IDisposable
{
    private readonly ModelTestPaths _paths = new();
    private readonly ManualClock _clock = new();
    private readonly FixedMachine _machine = new(TestMachine.Studio);

    public void Dispose() => _paths.Dispose();

    private TierCalibrator Calibrator() => new(new TierCalibrationStore(new SettingsStore(_paths)), _machine, _clock, _ => null);

    /// <summary>A model whose windows take the times in <paramref name="seconds"/>, in order, then the last one for ever.</summary>
    private sealed class ScriptedTimes(ManualClock clock, params double[] seconds) : IWindowModel
    {
        private readonly FakeWindowModel _inner = new();
        private int _n;

        public ModelDescriptor Descriptor => _inner.Descriptor;

        public void Infer(ReadOnlySpan<float> mix, Span<float> stems)
        {
            _inner.Infer(mix, stems);
            clock.Advance(TimeSpan.FromSeconds(seconds[Math.Min(_n++, seconds.Length - 1)]));
        }

        public void Dispose() { }
    }

    [Fact]
    public async Task The_p99_is_the_slowest_of_the_warm_windows_and_the_cold_chunk_does_not_count()
    {
        // Windows in order: 2 cold (very slow, as a first run is), then 8 warm, one of them a spike.
        using var model = new ScriptedTimes(_clock, 3.0, 3.0, 0.10, 0.10, 0.11, 0.10, 0.10, 0.25, 0.10, 0.10);
        var cal = await Calibrator().EnsureAsync(model);

        Assert.Equal(HardwareTier.Gpu, cal.Tier);
        Assert.Equal(10, cal.Windows);
        Assert.Equal(0.25, cal.WindowP99Seconds, 6); // nearest rank over eight warm windows is the slowest one
    }

    [Fact]
    public async Task The_extra_warm_chunks_are_skipped_on_a_machine_that_is_not_quick()
    {
        using var model = new ScriptedTimes(_clock, 1.0); // 2 s per chunk: still the GPU tier, but past the limit for the extra chunks
        var cal = await Calibrator().EnsureAsync(model);
        Assert.Equal(4, cal.Windows);
        Assert.Equal(1.0, cal.WindowP99Seconds, 6);
    }

    [Fact]
    public async Task A_gpu_calibration_saved_without_a_p99_is_measured_again_once()
    {
        var store = new TierCalibrationStore(new SettingsStore(_paths));
        using var model = new SlowFakeModel(_clock, TimeSpan.FromSeconds(0.2));
        var machine = await _machine.GetAsync(default);
        store.Write(new TierCalibration(HardwareTier.Gpu, "python", "htdemucs", machine, DateTimeOffset.UnixEpoch, 0.5, 0.4, 25, 4)); // as an older build saved it

        var cal = await Calibrator().EnsureAsync(model);
        Assert.True(model.InferCount > 0, "the old record has no p99, so the machine is measured again");
        Assert.Equal(0.2, cal.WindowP99Seconds, 6);

        int ran = model.InferCount;
        await Calibrator().EnsureAsync(model);
        Assert.Equal(ran, model.InferCount); // and now the record is reused
    }

    [Fact]
    public async Task The_live_delay_uses_the_stored_p99()
    {
        using var model = new SlowFakeModel(_clock, TimeSpan.FromSeconds(0.2));
        var cal = await Calibrator().EnsureAsync(model);
        var delay = LiveDelay.FromCalibration(cal, model.Descriptor);

        Assert.Equal("calibration", delay.Basis);
        Assert.Equal(0.2, delay.WindowP99Seconds, 6);
        Assert.Equal(model.Descriptor.SegmentSamples / 44100.0 + 2 * 0.2 + LiveDelay.MarginSeconds, delay.Seconds, 6);
    }

    [Fact]
    public async Task The_p99_survives_the_settings_file()
    {
        var store = new TierCalibrationStore(new SettingsStore(_paths));
        var machine = await _machine.GetAsync(default);
        var written = new TierCalibration(HardwareTier.Gpu, "coreml", "htdemucs", machine, DateTimeOffset.UnixEpoch, 0.5, 0.3, 33, 10, WindowP99Seconds: 0.098);
        store.Write(written);
        Assert.Equal(written, new TierCalibrationStore(new SettingsStore(_paths)).Read());
    }
}
