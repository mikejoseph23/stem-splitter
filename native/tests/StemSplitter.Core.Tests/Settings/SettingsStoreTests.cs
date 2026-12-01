#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Text.Json.Nodes;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Mixer;
using StemSplitter.Core.Settings;
using StemSplitter.Core.Tests.Models;

namespace StemSplitter.Core.Tests;

public class SettingsStoreTests : IDisposable
{
    private readonly ModelTestPaths _paths = new();

    public void Dispose() => _paths.Dispose();

    private SettingsStore Store(TimeSpan? delay = null) =>
        new(_paths, new SettingsStoreOptions { FlushDelay = delay ?? TimeSpan.Zero });

    private JsonObject OnDisk() => (JsonObject)JsonNode.Parse(File.ReadAllText(_paths.SettingsFile))!;

    [Fact]
    public void Nothing_is_set_on_a_fresh_install()
    {
        using var store = Store();
        Assert.Null(store.OutputDevice);
        Assert.Null(store.InputDevice);
        Assert.False(store.KeepLiveStems);
        Assert.False(store.FirstRunDone);
        Assert.Null(store.ManifestUrl);
        Assert.Null(store.PythonPath);
        Assert.Null(store.SavedMixer);
        Assert.False(File.Exists(_paths.SettingsFile));
    }

    [Fact]
    public void Every_setting_is_written_where_the_ui_and_the_plan_expect_it_and_reads_back()
    {
        using (var store = Store())
        {
            store.OutputDevice = "out-1";
            store.InputDevice = "in-2";
            store.KeepLiveStems = true;
            store.FirstRunDone = true;
            store.ManifestUrl = "https://example.test/manifest.json";
            store.PythonPath = "/opt/py/bin/python";
        }

        var json = OnDisk();
        Assert.Equal("out-1", (string?)json["outputDevice"]);
        Assert.Equal("in-2", (string?)json["inputDevice"]);
        Assert.True((bool)json["live"]!["keepStems"]!);
        Assert.True((bool)json["firstRunDone"]!);
        Assert.Equal("https://example.test/manifest.json", (string?)json["models"]!["manifestUrl"]);
        Assert.Equal("/opt/py/bin/python", (string?)json["engine"]!["python"]!["path"]);

        using var again = Store();
        Assert.Equal("out-1", again.OutputDevice);
        Assert.Equal("in-2", again.InputDevice);
        Assert.True(again.KeepLiveStems);
        Assert.True(again.FirstRunDone);
        Assert.Equal("https://example.test/manifest.json", again.ManifestUrl);
        Assert.Equal("/opt/py/bin/python", again.PythonPath);
    }

    [Fact]
    public void Clearing_a_device_removes_the_key_so_the_system_default_applies()
    {
        using var store = Store();
        store.OutputDevice = "out-1";
        store.OutputDevice = null;
        Assert.Null(store.OutputDevice);
        Assert.Null(OnDisk()["outputDevice"]);
        Assert.False(OnDisk().ContainsKey("outputDevice"));
    }

    [Fact]
    public void Unknown_keys_survive_every_write()
    {
        Directory.CreateDirectory(_paths.DataRoot);
        File.WriteAllText(_paths.SettingsFile, """{"futureThing":{"a":[1,2,3]},"live":{"keepStems":false,"other":"kept"},"zzz":7}""");
        using (var store = Store())
        {
            store.KeepLiveStems = true;
            store.OutputDevice = "x";
            store.SaveMixer(MixerLogic.ToJson(new MixerState([MixerStem.Default("drums")], -3)));
        }

        var json = OnDisk();
        Assert.Equal(3, json["futureThing"]!["a"]!.AsArray().Count);
        Assert.Equal("kept", (string?)json["live"]!["other"]);
        Assert.True((bool)json["live"]!["keepStems"]!);
        Assert.Equal(7, (int)json["zzz"]!);
        Assert.Equal(-3, (double)json["mixer"]!["masterDb"]!);
    }

    [Fact]
    public void A_change_another_process_made_is_not_lost_by_a_later_write()
    {
        using var store = Store();
        store.FirstRunDone = true;
        // Another process (the CLI, say) saves its own key meanwhile.
        var json = OnDisk();
        json["tierCalibration"] = new JsonObject { ["tier"] = "gpu" };
        File.WriteAllText(_paths.SettingsFile, json.ToJsonString());

        store.OutputDevice = "out";
        Assert.Equal("gpu", (string?)OnDisk()["tierCalibration"]!["tier"]);
        Assert.Equal("out", (string?)OnDisk()["outputDevice"]);
    }

    [Fact]
    public void Writes_are_atomic_and_leave_no_temp_files()
    {
        using var store = Store();
        for (int i = 0; i < 20; i++) store.OutputDevice = $"device-{i}";
        Assert.Equal("device-19", OnDisk()["outputDevice"]!.GetValue<string>());
        Assert.Equal(new[] { "settings.json" }, Directory.GetFiles(_paths.DataRoot).Select(Path.GetFileName).ToArray());
    }

    [Fact]
    public void Changes_are_gathered_and_written_once_after_the_delay_or_on_flush()
    {
        using var store = Store(TimeSpan.FromHours(1)); // the timer never fires in this test
        store.OutputDevice = "a";
        store.KeepLiveStems = true;
        Assert.False(File.Exists(_paths.SettingsFile));
        Assert.Equal("a", store.OutputDevice);   // reads see what is waiting
        Assert.True(store.KeepLiveStems);

        store.Flush();
        Assert.Equal("a", (string?)OnDisk()["outputDevice"]);
        Assert.True((bool)OnDisk()["live"]!["keepStems"]!);
    }

    [Fact]
    public void Dispose_writes_what_is_waiting()
    {
        var store = Store(TimeSpan.FromHours(1));
        store.FirstRunDone = true;
        store.Dispose();
        Assert.True((bool)OnDisk()["firstRunDone"]!);
    }

    [Fact]
    public async Task The_delay_writes_by_itself()
    {
        using var store = Store(TimeSpan.FromMilliseconds(30));
        store.FirstRunDone = true;
        for (int i = 0; i < 100 && !File.Exists(_paths.SettingsFile); i++) await Task.Delay(30);
        Assert.True((bool)OnDisk()["firstRunDone"]!);
    }

    [Fact]
    public void A_file_that_is_not_an_object_is_never_overwritten()
    {
        Directory.CreateDirectory(_paths.DataRoot);
        File.WriteAllText(_paths.SettingsFile, "[1,2]");
        using var store = Store();
        Assert.Throws<SettingsFileException>(() => store.WriteNow("a", JsonValue.Create(1)));
        Assert.Equal("[1,2]", File.ReadAllText(_paths.SettingsFile));
        Assert.Null(store.GetNode("a"));
        Assert.Null(store.OutputDevice);
    }

    [Fact]
    public void A_file_that_is_not_json_is_never_overwritten_and_a_waiting_change_stays_in_memory()
    {
        Directory.CreateDirectory(_paths.DataRoot);
        File.WriteAllText(_paths.SettingsFile, "{ not json");
        var store = Store();
        store.OutputDevice = "kept-in-memory"; // zero delay: the write fails and is logged, not thrown
        Assert.Equal("{ not json", File.ReadAllText(_paths.SettingsFile));
        Assert.Equal("kept-in-memory", store.OutputDevice);
        Assert.Throws<SettingsFileException>(() => store.Flush());
        File.Delete(_paths.SettingsFile);
        store.Flush(); // the user fixed the file: the waiting change lands
        Assert.Equal("kept-in-memory", (string?)OnDisk()["outputDevice"]);
        store.Dispose();
    }

    [Fact]
    public void The_tier_calibration_keeps_its_file_format_and_lives_beside_the_other_keys()
    {
        using var store = Store();
        store.OutputDevice = "o";
        var calibration = new TierCalibration(HardwareTier.Gpu, "coreml", "htdemucs",
            new MachineInfo("Apple M3 Ultra", 32, 512L << 30, "macOS 27", "macos", "arm64"), new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), 0.7, 0.35, 28.5, 4);
        var tiers = new TierCalibrationStore(store);
        tiers.Write(calibration);

        var json = OnDisk();
        Assert.Equal("gpu", (string?)json["tierCalibration"]!["tier"]);
        Assert.Equal("coreml", (string?)json["tierCalibration"]!["engine"]);
        Assert.Equal("o", (string?)json["outputDevice"]);
        Assert.Equal(calibration, tiers.Read());
    }

    [Fact]
    public void Setting_raises_changed_with_the_key()
    {
        using var store = Store();
        var keys = new List<string>();
        store.Changed += keys.Add;
        store.KeepLiveStems = true;
        store.OutputDevice = "x";
        Assert.Equal(new[] { SettingsStore.KeepLiveStemsKey, SettingsStore.OutputDeviceKey }, keys);
    }

    [Fact]
    public void A_fader_drag_does_not_pile_up_changes_while_the_file_cannot_be_written()
    {
        Directory.CreateDirectory(_paths.DataRoot);
        File.WriteAllText(_paths.SettingsFile, "{ broken");
        var store = Store();
        for (int i = 0; i < 5000; i++) store.SaveMixer(new JsonObject { ["masterDb"] = i % 7 });
        Assert.Equal(4999 % 7, (int)store.SavedMixer!["masterDb"]!);

        File.Delete(_paths.SettingsFile);
        store.Flush();
        Assert.Equal(4999 % 7, (int)OnDisk()["mixer"]!["masterDb"]!);
        store.Dispose();
    }
}
