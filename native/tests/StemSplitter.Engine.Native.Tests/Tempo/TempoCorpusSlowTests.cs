using System.Globalization;
using StemSplitter.Conformance;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Library;
using StemSplitter.Core.Tempo;
using StemSplitter.Tests;

namespace StemSplitter.Engine.Native.Tests;

/// <summary>
/// The tempo corpus on the real model: every song in <c>native/tests/tools/TempoBench/corpus.csv</c> that has a recorded
/// true tempo is split into a temp library (never the real one), the beat grid is detected as the player does it (chunk
/// by chunk, from the separated stems), and the tempo must be within 1 % of the recorded value, or the track must be
/// untrusted (the count-in and loops then do not use it). A trusted grid that is off by an octave is a failure unless
/// <see cref="KnownOctaveMisses"/> lists it. A miss is a finding to report, never a reason to widen the tolerance.
/// </summary>
/// <remarks>
/// The corpus is provisional (the three songs in <c>test-tracks/</c>; the owner curates it, FU9). Songs 1 and 3 drift in
/// tempo, so their recorded value is the mean over the song and is soft; the 1 % holds on the whole track nonetheless.
/// The songs are not in git: a checkout without them fails with the reason.
/// </remarks>
[Slow]
[Collection("coreml-gpu")]
public class TempoCorpusSlowTests(NativeModelFixture fixture, ITestOutputHelper output) : IClassFixture<NativeModelFixture>
{
    /// <summary>Tolerance of the tempo, as a fraction of the recorded one.</summary>
    private const double Tolerance = 0.01;

    /// <summary>
    /// Songs (file names from the corpus) known to be detected an octave off while trusted. Empty: none has been found.
    /// A song listed here is still reported, so the owner sees it.
    /// </summary>
    private static readonly HashSet<string> KnownOctaveMisses = new(StringComparer.OrdinalIgnoreCase);

    private void Say(string line)
    {
        Console.WriteLine(line);
        output.WriteLine(line);
    }

    [Fact]
    public void Each_corpus_song_has_its_tempo_within_one_percent_or_is_untrusted_and_no_trusted_grid_is_an_octave_off()
    {
        var corpus = ReadCorpus();
        Assert.NotEmpty(corpus);
        var misses = new List<string>();
        var rig = new EngineRig("native", new GridSeparator(fixture.Model), fixture.Host.Get<IAudioDecoder>());

        foreach (var (file, truth) in corpus)
        {
            using var temp = new TempFolder();
            using var library = new StemLibrary(Path.Combine(temp.Path, "library"));
            var info = Runs.Split(library, rig.Separator, rig.Decoder, TestTrack(file)).Info;

            // As the player does it: the detector hears about the chunks one by one, and the last grid is what it keeps.
            BeatGrid? last = null;
            using (var session = new TempoDetector(library).Open(info, g => last = g))
            {
                var ready = new bool[info.NumChunks];
                for (int c = 0; c < info.NumChunks; c++)
                {
                    ready[c] = true;
                    session.ChunksReady(ready);
                    Assert.True(session.WaitIdle(TimeSpan.FromSeconds(60)), $"{file}: chunk {c} took over a minute to analyse");
                }
            }
            var grid = last ?? BeatGrid.None(info.SampleRate);
            var inEffect = TrackTempo.None.Apply(grid, info.NumSamples, info.SampleRate); // nothing corrected: what the player shows

            double ratio = grid.Bpm / truth;
            double error = 100 * (grid.Bpm - truth) / truth;
            string octave = OctaveOf(ratio);
            bool trusted = grid.IsUsable && inEffect.HasTempo && inEffect.Usable.Count > 0;
            Say(string.Create(CultureInfo.InvariantCulture,
                $"[tempo corpus] {file}: true {truth:0.#}, detected {grid.Bpm:0.00} ({error:+0.00;-0.00} %, octave {octave}) at {grid.Confidence:0.00} from {grid.Source}, {(trusted ? "trusted" : "untrusted")}, {inEffect.Bars.Count} bars"));

            if (!trusted) continue;
            if (Math.Abs(ratio - 1) <= Tolerance) continue;
            bool listed = KnownOctaveMisses.Contains(file) && octave is "half" or "double";
            if (listed) Say($"[tempo corpus] {file}: trusted and an octave off, listed in KnownOctaveMisses");
            else misses.Add($"{file}: trusted at {grid.Bpm:0.00} bpm, the recorded tempo is {truth:0.#} ({error:+0.00;-0.00} %, octave {octave})");
        }

        Assert.True(misses.Count == 0, "Beyond 1 % of the recorded tempo while trusted (a finding to report, not a tolerance to widen):\n" + string.Join("\n", misses));
    }

    /// <summary>"right" within 4 % of the true tempo, else the musical ratio it is off by, else "wrong".</summary>
    private static string OctaveOf(double ratio)
    {
        foreach (var (r, name) in new[] { (1.0, "right"), (0.5, "half"), (2.0, "double"), (2.0 / 3, "2:3"), (1.5, "3:2"), (0.25, "quarter"), (4.0, "4x") })
            if (Math.Abs(ratio / r - 1) <= 0.04) return name;
        return "wrong";
    }

    /// <summary>The corpus rows that have a recorded tempo: file name and beats per minute.</summary>
    private static List<(string File, double Bpm)> ReadCorpus()
    {
        string path = Path.Combine(NativeTestModel.NativeDir, "tests", "tools", "TempoBench", "corpus.csv");
        Assert.True(File.Exists(path), $"{path} is missing");
        var rows = new List<(string, double)>();
        foreach (var line in File.ReadAllLines(path).Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith('#')).Skip(1)) // the header
        {
            var cells = line.Split(',', 3); // file and bpm hold no commas; the note and category may
            if (cells.Length > 1 && cells[0].Trim().Length > 0
                && double.TryParse(cells[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double bpm))
                rows.Add((cells[0].Trim(), bpm));
        }
        return rows;
    }

    /// <summary>
    /// A song in <c>test-tracks/</c>, found by walking up from the build output (so a worktree under the repo finds the
    /// main checkout's folder). They are not in git, so a clean checkout fails here with the reason.
    /// </summary>
    private static string TestTrack(string file)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "test-tracks", file);
            if (File.Exists(candidate)) return candidate;
        }
        Assert.Fail($"test-tracks/{file} was not found above {AppContext.BaseDirectory}; the slow lane needs the owner's test tracks (they are not in git).");
        return "";
    }
}
