using StemSplitter.Conformance;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Library;
using StemSplitter.Engine.Python;
using StemSplitter.Platform;
using StemSplitter.Tests;

namespace StemSplitter.Core.Tests.Conformance;

/// <summary>One Python sidecar for the class (the model loads once), the real decoder, and a separator over them.</summary>
public sealed class PythonRigFixture : IDisposable
{
    private readonly PythonWindowModel _model = new(new SystemProcessRunner(), new PythonWindowModelOptions(), new PythonInterpreterLocator());

    internal EngineRig Rig { get; }

    public PythonRigFixture() =>
        Rig = new EngineRig("python", new GridSeparator(_model), new FfmpegDecoder(Clips.Locator, new SystemProcessRunner()));

    public void Dispose() => _model.Dispose();
}

/// <summary>
/// M8 on the Python engine, from C#: decode, split and store through the job manager, resume a track Python started,
/// and the whole-song speed. The native engine runs the same checks in <c>StemSplitter.Engine.Native.Tests</c>.
/// </summary>
[Slow]
[Collection("python-sidecar")]
public class PythonEngineEndToEndTests(PythonRigFixture fixture, ITestOutputHelper output) : IClassFixture<PythonRigFixture>
{
    private void Say(string line)
    {
        Console.WriteLine(line);
        output.WriteLine(line);
    }

    [Fact]
    public void Each_test_track_splits_stores_and_hits_the_cache_on_a_second_run() =>
        EngineChecks.EachTrackSplitsStoresAndHitsTheCache(fixture.Rig, Say, minSumVersusMixDb: 20);

    [Fact]
    public void A_track_python_half_split_is_finished_here_and_equals_an_all_python_run_within_one_int16_step()
    {
        using var temp = new TempFolder();
        string library = Path.Combine(temp.Path, "library"), reference = Path.Combine(temp.Path, "reference");
        var outcome = EngineChecks.PythonStartsAndThisEngineFinishes(fixture.Rig, library, reference, Say);

        int worst = Measure.MaxInt16Difference(outcome.StemsFile(reference), outcome.StemsFile(library));
        Say($"[python] finished file against the all-Python run: largest difference {worst} int16 step(s)");
        Assert.True(worst <= 1, $"the finished stems file differs from an all-Python run by {worst} int16 steps");
    }

    [Fact]
    public void A_whole_song_runs_at_the_player_tier_or_better()
    {
        var run = EngineChecks.BenchmarkWholeSong(fixture.Rig, Say);
        Assert.True(run.Realtime >= 3, $"{run.Realtime:0.0}x realtime; the GPU tier needs at least 3x");
        Assert.True(run.FirstChunkSeconds <= 10, $"first chunk after {run.FirstChunkSeconds:0.0} s");
    }
}
