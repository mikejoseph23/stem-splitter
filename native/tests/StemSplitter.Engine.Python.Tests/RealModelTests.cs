using System.Text.Json;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Tests;
using StemSplitter.Engine.Python;
using StemSplitter.Hosting;
using StemSplitter.Tests;

namespace StemSplitter.Engine.Python.Tests;

/// <summary>
/// Slow lane: the real Demucs model behind the sidecar. The C# grid over it must match Python's
/// <c>DemucsSeparator.separate_chunk</c> to 1e-6 on every clip in <c>native/golden/generated/</c>
/// (write them with <c>.venv/bin/python scripts/make_golden.py --model</c>).
/// </summary>
[Slow]
[Collection("python-sidecar")]
public class RealModelTests
{
    private const float Tolerance = 1e-6f;

    [Fact]
    public void The_grid_over_the_python_model_matches_python_on_every_generated_clip()
    {
        string dir = GoldenFiles.Dir("generated");
        var clips = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json").OrderBy(f => f).ToArray() : Array.Empty<string>();
        if (clips.Length == 0)
            Assert.Fail($"No generated clips in {dir}. Run: .venv/bin/python scripts/make_golden.py --model");

        using var model = new PythonWindowModel(new RecordingRunner(), new PythonWindowModelOptions(), new PythonInterpreterLocator());
        var separator = new GridSeparator(model);
        var report = new List<string>();

        foreach (string clipFile in clips)
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(clipFile));
            var c = doc.RootElement;
            string name = c.GetProperty("name").GetString()!;
            int n = c.GetProperty("num_samples").GetInt32();
            int chunkSamples = c.GetProperty("chunk_samples").GetInt32();
            Assert.Equal(c.GetProperty("model").GetString(), separator.Name);
            Assert.Equal(c.GetProperty("sources").EnumerateArray().Select(e => e.GetString()!), separator.Sources);

            var wav = new AudioBuffer(GoldenFiles.Floats("generated", c.GetProperty("mix").GetString()!), 2, n);
            var expected = GoldenFiles.Floats("generated", c.GetProperty("stems").GetString()!);
            var track = separator.Prepare(wav);
            Assert.Equal(c.GetProperty("mean").GetDouble(), track.Mean, 12);
            Assert.Equal(c.GetProperty("std").GetDouble(), track.Std, 12);

            var plan = new ChunkPlan(n, chunkSamples);
            int stems = separator.Sources.Count;
            float worst = 0;
            for (int index = 0; index < plan.NumChunks; index++)
            {
                var (start, end) = plan.Bounds(index);
                int len = (int)(end - start);
                var dest = new float[stems * 2 * len];
                separator.SeparateChunk(track, plan, index, dest);
                for (int row = 0; row < stems * 2; row++)
                {
                    var want = expected.AsSpan(row * n + (int)start, len);
                    var got = dest.AsSpan(row * len, len);
                    for (int i = 0; i < len; i++) worst = Math.Max(worst, Math.Abs(want[i] - got[i]));
                }
            }
            report.Add($"{name}: max abs difference {worst:E2} over {n} samples");
            Assert.True(worst <= Tolerance, $"{name}: max abs difference {worst} exceeds {Tolerance}");
        }
        Assert.NotEmpty(report);
    }

    [Fact]
    public void A_killed_sidecar_restarts_and_gives_the_same_stems()
    {
        var runner = new RecordingRunner();
        using var model = new PythonWindowModel(runner, new PythonWindowModelOptions(), new PythonInterpreterLocator());
        int seg = model.Descriptor.SegmentSamples;
        var mix = new float[2 * seg];
        for (int i = 0; i < mix.Length; i++) mix[i] = 0.3f * MathF.Sin(i * 0.017f) + 0.1f * MathF.Sin(i * 0.211f);
        var first = new float[model.Descriptor.Sources.Count * 2 * seg];
        var second = new float[first.Length];

        model.Infer(mix, first);
        runner.Started[0].Kill();
        model.Infer(mix, second);

        Assert.Equal(1, model.RestartCount);
        Assert.Equal(2, runner.Started.Count);
        Assert.True(first.AsSpan().SequenceEqual(second), "stems differ after a restart");
        Assert.Contains(first, v => v != 0);
    }

    [Fact]
    public async Task The_production_host_resolves_the_python_model_and_a_separator_over_it()
    {
        string temp = Directory.CreateTempSubdirectory("stem-prod-host").FullName;
        try
        {
            // Real seams for this OS, library and data under a temp folder; nothing is opened until it is resolved.
            var options = HostOptions.ForTests(temp) with { UseFakes = false };
            await using var host = StemSplitterHost.Create(options);

            var model = host.Get<IWindowModel>();
            var separator = host.Get<ISeparator>();

            Assert.IsType<PythonWindowModel>(model);
            Assert.Same(model, host.Get<IWindowModel>());
            Assert.Equal("python", model.Descriptor.EngineKind);
            Assert.Equal(model.Descriptor.Id, separator.Name);
            Assert.Equal(4, separator.Sources.Count);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }
}
