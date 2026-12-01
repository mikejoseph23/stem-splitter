using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Platform;
using StemSplitter.Platform;

namespace StemSplitter.Engine.Python.Tests;

/// <summary>Starts a process through the real runner and remembers it, so a test can kill it.</summary>
internal sealed class RecordingRunner : IProcessRunner
{
    private readonly IProcessRunner _inner = new SystemProcessRunner();
    public List<TrackedProcess> Started { get; } = new();
    public Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken ct = default) => _inner.RunAsync(spec, ct);
    public IRunningProcess Start(ProcessSpec spec)
    {
        var process = new TrackedProcess(_inner.Start(spec));
        Started.Add(process);
        return process;
    }
}

/// <summary>A started process that notes whether it had already exited by the time it was disposed (a clean quit).</summary>
internal sealed class TrackedProcess : IRunningProcess
{
    private readonly IRunningProcess _inner;
    public TrackedProcess(IRunningProcess inner) => _inner = inner;
    public bool Disposed { get; private set; }
    public bool ExitedBeforeDispose { get; private set; }
    public Stream StandardInput => _inner.StandardInput;
    public Stream StandardOutput => _inner.StandardOutput;
    public event Action<string> ErrorLine { add => _inner.ErrorLine += value; remove => _inner.ErrorLine -= value; }
    public bool HasExited => Disposed || _inner.HasExited;
    public Task<int> WaitForExitAsync(CancellationToken ct = default) => _inner.WaitForExitAsync(ct);
    public void Kill() => _inner.Kill();
    public void Dispose()
    {
        if (Disposed) return;
        ExitedBeforeDispose = _inner.HasExited;
        Disposed = true;
        _inner.Dispose();
    }
}

/// <summary>
/// The real Python process with <c>--fake</c> (no torch, no model, starts in a fraction of a second): the sidecar
/// protocol end to end, the grid over it, and a real crash and restart. Needs the repo's <c>.venv</c>, which the fast
/// gate already needs for pytest.
/// </summary>
[Collection("python-sidecar")]
public class SidecarProcessTests
{
    private const int Seg = 1000;

    private static PythonWindowModelOptions Fake() => new() { Fake = true, FakeSegmentSamples = Seg, StartupTimeout = TimeSpan.FromSeconds(60) };

    private static AudioBuffer Signal(int n)
    {
        var wav = new AudioBuffer(2, n);
        for (int c = 0; c < 2; c++)
            for (int i = 0; i < n; i++) wav.Channel(c)[i] = 0.5f * MathF.Sin(i * (0.02f + 0.01f * c));
        return wav;
    }

    [Fact]
    public void The_python_fake_sidecar_answers_hello_and_infer()
    {
        var runner = new RecordingRunner();
        using var model = new PythonWindowModel(runner, Fake(), new PythonInterpreterLocator());

        Assert.Equal("htdemucs", model.Descriptor.Id);
        Assert.Equal(Seg, model.Descriptor.SegmentSamples);
        Assert.Equal("fake", model.Device);

        var mix = Enumerable.Range(0, 2 * Seg).Select(i => (float)Math.Cos(i * 0.01)).ToArray();
        var stems = new float[4 * 2 * Seg];
        model.Infer(mix, stems);
        for (int k = 0; k < 4; k++)
            for (int i = 0; i < 2 * Seg; i++) Assert.Equal(mix[i] / 4, stems[k * 2 * Seg + i]);
    }

    [Fact]
    public void The_grid_over_the_python_fake_sums_back_to_the_input_and_survives_a_killed_sidecar()
    {
        var runner = new RecordingRunner();
        using var model = new PythonWindowModel(runner, Fake(), new PythonInterpreterLocator());
        var separator = new GridSeparator(model);
        int n = 4321;
        var wav = Signal(n);
        var track = separator.Prepare(wav);
        var plan = new ChunkPlan(n, 1500);

        float[] Run(int index)
        {
            var (start, end) = plan.Bounds(index);
            var dest = new float[4 * 2 * (int)(end - start)];
            separator.SeparateChunk(track, plan, index, dest);
            return dest;
        }

        var before = Run(1);
        runner.Started[0].Kill(); // the sidecar dies between windows
        var after = Run(1);       // the next window finds it gone, restarts it and carries on

        Assert.True(before.AsSpan().SequenceEqual(after), "a restart changed the result");
        Assert.Equal(1, model.RestartCount);
        Assert.Equal(2, runner.Started.Count);

        var (start1, end1) = plan.Bounds(1);
        int len = (int)(end1 - start1);
        for (int c = 0; c < 2; c++)
            for (int i = 0; i < len; i += 13)
            {
                float sum = 0;
                for (int s = 0; s < 4; s++) sum += after[(s * 2 + c) * len + i];
                sum -= 3 * (float)track.Mean; // each stem is mapped back with + mean
                Assert.True(Math.Abs(sum - wav.Channel(c)[(int)start1 + i]) < 1e-5f);
            }
    }

    [Fact]
    public void Dispose_quits_the_python_process_cleanly()
    {
        var runner = new RecordingRunner();
        var model = new PythonWindowModel(runner, Fake(), new PythonInterpreterLocator());
        var process = runner.Started[0];
        Assert.False(process.HasExited);

        model.Dispose();

        Assert.True(process.Disposed);
        Assert.True(process.ExitedBeforeDispose, "the sidecar was still running when it was disposed: quit did not end it");
    }
}
