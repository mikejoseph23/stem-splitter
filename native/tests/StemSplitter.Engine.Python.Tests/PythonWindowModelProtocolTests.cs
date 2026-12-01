using StemSplitter.Core.Engine;
using StemSplitter.Core.Platform;

namespace StemSplitter.Engine.Python.Tests;

/// <summary>The sidecar client against scripted sidecars: no Python, no model.</summary>
public class PythonWindowModelProtocolTests
{
    private const int Seg = ScriptedRunner.Segment;

    // The locator only has to return something that exists: the scripted runner ignores the path.
    private static PythonInterpreterLocator Locator { get; } = new(_ => Environment.ProcessPath, AppContext.BaseDirectory);

    private static PythonWindowModelOptions Options(TimeSpan? request = null) => new()
    {
        PythonPath = Environment.ProcessPath,
        RequestTimeout = request ?? TimeSpan.FromSeconds(20),
        StartupTimeout = TimeSpan.FromSeconds(20),
    };

    private static PythonWindowModel Start(ScriptedRunner runner, PythonWindowModelOptions? options = null, ListLogger<PythonWindowModel>? log = null) =>
        new(runner, options ?? Options(), Locator, log);

    private static float[] Mix(int seed = 1) => Enumerable.Range(0, 2 * Seg).Select(i => (float)Math.Sin(i * 0.37 + seed)).ToArray();

    private static void AssertHealthy(PythonWindowModel model, float[]? mix = null)
    {
        mix ??= Mix();
        var stems = new float[4 * 2 * Seg];
        model.Infer(mix, stems);
        for (int k = 0; k < 4; k++)
            for (int i = 0; i < 2 * Seg; i++)
                Assert.Equal(mix[i] / 4, stems[k * 2 * Seg + i]);
    }

    [Fact]
    public void Hello_describes_the_model()
    {
        var runner = new ScriptedRunner();
        using var model = Start(runner);

        Assert.Equal("htdemucs", model.Descriptor.Id);
        Assert.Equal(new[] { "drums", "bass", "other", "vocals" }, model.Descriptor.Sources);
        Assert.Equal((44100, 2, Seg, "python"), (model.Descriptor.SampleRate, model.Descriptor.Channels, model.Descriptor.SegmentSamples, model.Descriptor.EngineKind));
        Assert.Equal("fake", model.Device);
    }

    [Fact]
    public void The_sidecar_is_started_as_a_module_with_the_model_and_flags()
    {
        var runner = new ScriptedRunner();
        using var model = Start(runner, Options() with { Model = "htdemucs_ft", Device = "cpu", Fake = true, FakeSegmentSamples = 1000 });

        var spec = Assert.Single(runner.Specs);
        Assert.Equal(new[] { "-m", "stem_splitter.sidecar", "--model", "htdemucs_ft", "--device", "cpu", "--fake", "--segment-samples", "1000" }, spec.Arguments);
        Assert.Equal("1", spec.Environment!["PYTHONUNBUFFERED"]);
    }

    [Fact]
    public void Infer_round_trips_windows_on_one_sidecar()
    {
        var runner = new ScriptedRunner();
        using var model = Start(runner);
        for (int seed = 0; seed < 4; seed++) AssertHealthy(model, Mix(seed));
        Assert.Single(runner.Processes);
        Assert.Equal(4, runner.Processes[0].InferCount);
    }

    [Fact]
    public void A_crash_restarts_the_sidecar_once_and_retries_the_window()
    {
        var runner = new ScriptedRunner(i => i == 0 ? new SidecarScript { CrashAfterInfers = 1 } : new SidecarScript());
        using var model = Start(runner);

        AssertHealthy(model);   // the only window the first sidecar answers
        AssertHealthy(model, Mix(2)); // it dies on this one; the retry runs on a new sidecar

        Assert.Equal(2, runner.Processes.Count);
        Assert.Equal(1, model.RestartCount);
        AssertHealthy(model, Mix(3)); // and the new sidecar carries on
        Assert.Equal(2, runner.Processes.Count);
    }

    [Fact]
    public void A_second_crash_is_an_error_not_a_loop()
    {
        var runner = new ScriptedRunner(_ => new SidecarScript { CrashAfterInfers = 0 });
        using var model = Start(runner);

        var ex = Assert.Throws<EngineException>(() => model.Infer(Mix(), new float[4 * 2 * Seg]));

        Assert.Contains("did not recover", ex.Message);
        Assert.Equal(2, runner.Processes.Count);
    }

    [Fact]
    public void A_model_error_is_reported_and_does_not_restart_anything()
    {
        var runner = new ScriptedRunner(_ => new SidecarScript { InferError = "out of memory" });
        using var model = Start(runner);

        var ex = Assert.Throws<EngineException>(() => model.Infer(Mix(), new float[4 * 2 * Seg]));

        Assert.Contains("out of memory", ex.Message);
        Assert.Single(runner.Processes);
        Assert.Equal(0, model.RestartCount);
        Assert.False(runner.Processes[0].HasExited);
    }

    [Fact]
    public void A_hung_sidecar_is_killed_and_replaced()
    {
        var runner = new ScriptedRunner(i => i == 0 ? new SidecarScript { HangOnInfer = true } : new SidecarScript());
        using var model = Start(runner, Options(TimeSpan.FromMilliseconds(400)));

        AssertHealthy(model);

        Assert.Equal(2, runner.Processes.Count);
        Assert.True(runner.Processes[0].HasExited);
        Assert.Equal(1, model.RestartCount);
    }

    [Fact]
    public void A_missing_executable_gives_one_readable_sentence()
    {
        var runner = new ScriptedRunner(startFailure: ScriptedFailures.MissingExecutable());
        var ex = Assert.Throws<EngineException>(() => Start(runner));
        Assert.Contains("could not be started", ex.Message);
        Assert.DoesNotContain('\n', ex.Message);
    }

    [Fact]
    public void A_missing_interpreter_is_reported_before_anything_starts()
    {
        var runner = new ScriptedRunner();
        var options = Options() with { PythonPath = Path.Combine(Path.GetTempPath(), "no-such-python") };
        var ex = Assert.Throws<EngineException>(() => Start(runner, options));
        Assert.Contains("engine.python.path", ex.Message);
        Assert.Empty(runner.Specs);
    }

    [Fact]
    public void A_sidecar_that_dies_while_loading_reports_its_last_stderr_line()
    {
        var runner = new ScriptedRunner(_ => new SidecarScript { DieBeforeHello = true, StderrOnHello = new[] { "loading htdemucs", "ModuleNotFoundError: No module named 'torch'" } });
        var ex = Assert.Throws<EngineException>(() => Start(runner));
        Assert.Contains("did not start", ex.Message);
        Assert.Contains("No module named 'torch'", ex.Message);
    }

    [Fact]
    public void Stderr_lines_are_forwarded_to_the_log()
    {
        var log = new ListLogger<PythonWindowModel>();
        var runner = new ScriptedRunner(_ => new SidecarScript { StderrOnHello = new[] { "sidecar: ready on mps" } });
        using var model = Start(runner, log: log);

        Assert.Contains(log.Messages.ToArray(), m => m.Contains("sidecar: ready on mps"));
    }

    [Fact]
    public void Dispose_asks_the_sidecar_to_quit_and_ends_the_process()
    {
        var runner = new ScriptedRunner();
        var model = Start(runner);
        var process = runner.Processes[0];

        model.Dispose();

        Assert.True(process.QuitReceived);
        Assert.True(process.HasExited);
        Assert.Throws<ObjectDisposedException>(() => model.Infer(Mix(), new float[4 * 2 * Seg]));
        model.Dispose(); // twice is fine
    }

    [Fact]
    public void Wrong_buffer_sizes_are_rejected_before_anything_is_sent()
    {
        var runner = new ScriptedRunner();
        using var model = Start(runner);
        Assert.Throws<ArgumentException>(() => model.Infer(new float[3], new float[4 * 2 * Seg]));
        Assert.Throws<ArgumentException>(() => model.Infer(Mix(), new float[3]));
        Assert.Equal(0, runner.Processes[0].InferCount);
    }
}
