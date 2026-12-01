#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json.Nodes;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Tests.Models;

namespace StemSplitter.Core.Tests.Hardware;

public class TierCalibratorTests : IDisposable
{
    private readonly ModelTestPaths _paths = new();
    private readonly ManualClock _clock = new();
    private readonly FixedMachine _machine = new(TestMachine.Studio);

    public void Dispose() => _paths.Dispose();

    private SettingsJsonFile Settings => new(_paths);

    private TierCalibrator Calibrator(Func<string, string?>? env = null) =>
        new(new TierCalibrationStore(Settings), _machine, _clock, env ?? (_ => null));

    private SlowFakeModel Model(double secondsPerWindow, string engine = "python", string id = "htdemucs") =>
        new(_clock, TimeSpan.FromSeconds(secondsPerWindow), engine, id);

    [Fact]
    public async Task A_fast_engine_is_the_gpu_tier_and_the_answer_is_saved()
    {
        using var model = Model(0.4); // two windows per 10 s chunk: 0.8 s warm, 12.5x
        var cal = await Calibrator().EnsureAsync(model);

        Assert.Equal(HardwareTier.Gpu, cal.Tier);
        Assert.Equal(TierCalibration.MeasuredSource, cal.Source);
        Assert.Equal(0.8, cal.WarmChunkSeconds, 6);
        Assert.Equal(12.5, cal.RealtimeFactor, 6);
        Assert.Equal(4, cal.Windows);
        Assert.Equal(4, model.InferCount);
        Assert.Equal("python", cal.Engine);
        Assert.Equal("htdemucs", cal.Model);
        Assert.Equal(TestMachine.Studio.Fingerprint, cal.Machine.Fingerprint);

        var saved = new TierCalibrationStore(Settings).Read();
        Assert.Equal(cal, saved);
    }

    [Fact]
    public async Task A_slow_engine_is_the_cpu_tier()
    {
        using var model = Model(2.0); // 4 s per chunk: 2.5x
        var cal = await Calibrator().EnsureAsync(model);
        Assert.Equal(HardwareTier.Cpu, cal.Tier);
        Assert.Equal(2.5, cal.RealtimeFactor, 6);
    }

    [Fact]
    public async Task A_matching_saved_calibration_is_reused_without_running_the_model()
    {
        using var first = Model(0.4);
        var cal = await Calibrator().EnsureAsync(first);

        using var again = Model(9.0); // would be CPU if it were measured
        var reused = await Calibrator().EnsureAsync(again);

        Assert.Equal(0, again.InferCount);
        Assert.Equal(cal, reused);
    }

    [Theory]
    [InlineData("engine")]
    [InlineData("model")]
    [InlineData("machine")]
    public async Task Calibration_is_repeated_when_the_engine_the_model_or_the_machine_changes(string what)
    {
        using var first = Model(0.4);
        await Calibrator().EnsureAsync(first);

        using var second = what switch
        {
            "engine" => Model(2.0, engine: "coreml"),
            "model" => Model(2.0, id: "htdemucs_ft"),
            _ => Model(2.0),
        };
        if (what == "machine") _machine.Info = TestMachine.Laptop;

        var cal = await Calibrator().EnsureAsync(second);

        Assert.True(second.InferCount > 0, "the model should have been measured again");
        Assert.Equal(HardwareTier.Cpu, cal.Tier);
        Assert.Equal(cal, new TierCalibrationStore(Settings).Read());
    }

    [Fact]
    public async Task A_memory_change_of_a_few_megabytes_does_not_trigger_a_new_calibration()
    {
        using var first = Model(0.4);
        await Calibrator().EnsureAsync(first);

        _machine.Info = TestMachine.Studio with { MemoryBytes = TestMachine.Studio.MemoryBytes - (40L << 20) };
        using var second = Model(2.0);
        await Calibrator().EnsureAsync(second);
        Assert.Equal(0, second.InferCount);
    }

    [Fact]
    public async Task An_engine_too_slow_to_finish_two_chunks_gives_up_after_the_first()
    {
        using var model = Model(10.0); // 20 s per chunk, past the 15 s cutoff
        var cal = await Calibrator().EnsureAsync(model);
        Assert.Equal(HardwareTier.Cpu, cal.Tier);
        Assert.Equal(2, model.InferCount);
    }

    [Fact]
    public async Task Other_settings_keys_survive_the_write()
    {
        Directory.CreateDirectory(_paths.DataRoot);
        File.WriteAllText(_paths.SettingsFile, """{"theme":"dark","engine":{"python":{"path":"/x/python"}},"list":[1,2,3]}""");

        using var model = Model(0.4);
        await Calibrator().EnsureAsync(model);

        var root = JsonNode.Parse(File.ReadAllText(_paths.SettingsFile))!.AsObject();
        Assert.Equal("dark", (string?)root["theme"]);
        Assert.Equal("/x/python", (string?)root["engine"]!["python"]!["path"]);
        Assert.Equal(3, root["list"]!.AsArray().Count);
        Assert.NotNull(root["tierCalibration"]);
        Assert.Empty(Directory.GetFiles(_paths.DataRoot, "*.tmp"));
    }

    [Fact]
    public async Task A_settings_file_that_is_not_json_is_left_alone_and_the_result_is_still_returned()
    {
        Directory.CreateDirectory(_paths.DataRoot);
        File.WriteAllText(_paths.SettingsFile, "{ this is hand-edited and broken");

        using var model = Model(0.4);
        var cal = await Calibrator().EnsureAsync(model);

        Assert.Equal(HardwareTier.Gpu, cal.Tier);
        Assert.Equal("{ this is hand-edited and broken", File.ReadAllText(_paths.SettingsFile));
    }

    [Theory]
    [InlineData("gpu", HardwareTier.Gpu)]
    [InlineData("CPU", HardwareTier.Cpu)]
    [InlineData(" gpu ", HardwareTier.Gpu)]
    public async Task The_environment_override_forces_the_tier_without_measuring_or_saving(string value, HardwareTier expected)
    {
        using var model = Model(5.0);
        var calibrator = Calibrator(name => name == "STEM_TIER" ? value : null);

        var cal = await calibrator.EnsureAsync(model);

        Assert.Equal(expected, cal.Tier);
        Assert.Equal(TierCalibration.OverrideSource, cal.Source);
        Assert.Equal(0, model.InferCount);
        Assert.False(File.Exists(_paths.SettingsFile));
        Assert.Equal(expected, (await calibrator.CurrentPolicyAsync(model.Descriptor)).Tier);
    }

    [Fact]
    public async Task An_override_does_not_hide_a_real_calibration_once_it_is_removed()
    {
        using var model = Model(0.4);
        await Calibrator().EnsureAsync(model);
        var forced = await Calibrator(_ => "cpu").EnsureAsync(model);
        Assert.Equal(HardwareTier.Cpu, forced.Tier);

        var back = await Calibrator().EnsureAsync(model);
        Assert.Equal(HardwareTier.Gpu, back.Tier);
        Assert.Equal(TierCalibration.MeasuredSource, back.Source);
    }

    [Fact]
    public async Task An_unrecognised_override_value_is_ignored_and_the_machine_is_measured()
    {
        using var model = Model(0.4);
        var cal = await Calibrator(_ => "turbo").EnsureAsync(model);
        Assert.Equal(TierCalibration.MeasuredSource, cal.Source);
        Assert.True(model.InferCount > 0);
    }

    [Fact]
    public async Task The_current_policy_is_unmeasured_until_a_calibration_exists_and_never_measures()
    {
        using var model = Model(0.4);
        var calibrator = Calibrator();

        var before = await calibrator.CurrentPolicyAsync(model.Descriptor);
        Assert.Null(before.Tier);
        Assert.False(before.LiveCapture);
        Assert.Equal(0, model.InferCount);

        await calibrator.EnsureAsync(model);
        var after = await calibrator.CurrentPolicyAsync(model.Descriptor);
        Assert.Equal(HardwareTier.Gpu, after.Tier);
        Assert.True(after.PlayWhileSplitting);
        Assert.True(after.LiveCapture);

        _machine.Info = TestMachine.Laptop;
        Assert.Null((await calibrator.CurrentPolicyAsync(model.Descriptor)).Tier);
    }
}

public class SettingsJsonFileTests : IDisposable
{
    private readonly ModelTestPaths _paths = new();

    public void Dispose() => _paths.Dispose();

    [Fact]
    public void Writing_creates_the_file_and_the_folder_and_reads_back()
    {
        var file = new SettingsJsonFile(_paths);
        Assert.Null(file.Read("a"));
        file.Write("a", JsonNode.Parse("""{"x":1}"""));
        Assert.Equal(1, (int)file.Read("a")!["x"]!);
    }

    [Fact]
    public void A_file_that_is_not_an_object_is_never_overwritten()
    {
        Directory.CreateDirectory(_paths.DataRoot);
        File.WriteAllText(_paths.SettingsFile, "[1,2]");
        var file = new SettingsJsonFile(_paths);
        Assert.Throws<SettingsFileException>(() => file.Write("a", JsonValue.Create(1)));
        Assert.Equal("[1,2]", File.ReadAllText(_paths.SettingsFile));
        Assert.Null(file.Read("a"));
    }
}
