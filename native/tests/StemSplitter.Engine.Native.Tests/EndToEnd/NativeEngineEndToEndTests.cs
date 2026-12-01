using StemSplitter.Conformance;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Library;
using StemSplitter.Hosting;
using StemSplitter.Tests;

namespace StemSplitter.Engine.Native.Tests;

/// <summary>
/// M8 on the native (Core ML) engine: decode, split and store through the job manager, finish a track the Python engine
/// started, and the whole-song speed. The Python engine runs the same checks in <c>StemSplitter.Core.Tests</c>. The
/// model comes from <see cref="NativeModelFixture"/> (installed into a temp data root); the library is a temp folder.
/// </summary>
[Slow]
[Collection("coreml-gpu")]
public class NativeEngineEndToEndTests(NativeModelFixture fixture, ITestOutputHelper output) : IClassFixture<NativeModelFixture>
{
    private const double MinSnrDb = 40; // the M1 quality gate, per stem

    private void Say(string line)
    {
        Console.WriteLine(line);
        output.WriteLine(line);
    }

    private EngineRig Rig => new("native", new GridSeparator(fixture.Model), fixture.Host.Get<IAudioDecoder>());

    [Fact]
    public void Each_test_track_splits_stores_and_hits_the_cache_on_a_second_run() =>
        EngineChecks.EachTrackSplitsStoresAndHitsTheCache(Rig, Say, minSumVersusMixDb: 20);

    [Fact]
    public void A_track_python_half_split_is_finished_natively_and_every_stem_meets_the_quality_gate()
    {
        using var temp = new TempFolder();
        string library = Path.Combine(temp.Path, "library"), reference = Path.Combine(temp.Path, "reference");
        var outcome = EngineChecks.PythonStartsAndThisEngineFinishes(Rig, library, reference, Say);

        using var mine = new StemLibrary(library);
        using var theirs = new StemLibrary(reference);
        var native = Measure.PerStemSnr(theirs, outcome.Id, mine, outcome.Id, fromChunk: 3);
        var whole = Measure.PerStemSnr(theirs, outcome.Id, mine, outcome.Id);
        var names = mine.Info(outcome.Id).Sources;
        Say("[native] finished track against the all-Python run, SNR per stem (native chunks only): " +
            string.Join(", ", names.Select((n, i) => $"{n} {native[i]:0.0} dB")) + "; whole file: " + string.Join(", ", whole.Select(d => $"{d:0.0}")));
        for (int i = 0; i < native.Length; i++)
            Assert.True(native[i] >= MinSnrDb, $"{names[i]}: {native[i]:0.0} dB against the Python reference, the gate is {MinSnrDb} dB");
    }

    [Fact]
    public void A_whole_song_runs_at_the_player_tier_or_better()
    {
        var run = EngineChecks.BenchmarkWholeSong(Rig, Say);
        Assert.True(run.Realtime >= 3, $"{run.Realtime:0.0}x realtime; the GPU tier needs at least 3x");
        Assert.True(run.FirstChunkSeconds <= 10, $"first chunk after {run.FirstChunkSeconds:0.0} s");
    }
}
