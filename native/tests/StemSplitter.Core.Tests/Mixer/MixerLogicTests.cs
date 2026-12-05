using System.Text.Json;
using System.Text.Json.Nodes;
using StemSplitter.Core.Mixer;

namespace StemSplitter.Core.Tests;

/// <summary>
/// Every case in <c>native/golden/mixer/*.json</c>, which <c>scripts/make_golden_mixer.mjs</c> writes by running
/// <c>stem_splitter/web/mixer-logic.js</c>. The C# mixer has to give the same answers.
/// </summary>
public class MixerLogicTests
{
    private static JsonElement[] Cases(string file, int atLeast)
    {
        using var doc = GoldenFiles.Json("mixer", file);
        var cases = doc.RootElement.GetProperty("cases").EnumerateArray().Select(c => c.Clone()).ToArray();
        Assert.True(cases.Length >= atLeast, $"{file} has too few cases ({cases.Length})");
        return cases;
    }

    private static JsonNode? Node(JsonElement e) => JsonNode.Parse(e.GetRawText());

    private static void Near(double expected, double actual, string name)
    {
        // The two languages round 10 ** x differently in the last bit.
        Assert.True(Math.Abs(expected - actual) <= 1e-12 * Math.Max(1, Math.Abs(expected)), $"{name}: expected {expected}, got {actual}");
    }

    private static MixerStem[] Stems(JsonElement list) => list.EnumerateArray().Select(s => new MixerStem(
        s.GetProperty("name").GetString()!, s.GetProperty("gainDb").GetDouble(), s.GetProperty("mute").GetBoolean(), s.GetProperty("solo").GetBoolean())).ToArray();

    [Fact]
    public void ClampDb_matches_the_javascript()
    {
        foreach (var c in Cases("clamp-db.json", 30))
        {
            string name = c.GetProperty("name").GetString()!;
            var input = Node(c.GetProperty("input").GetProperty("db"));
            Assert.True(c.GetProperty("expected").GetDouble() == MixerLogic.ClampDb(input), $"{name}: expected {c.GetProperty("expected").GetDouble()}, got {MixerLogic.ClampDb(input)}");
        }
    }

    [Fact]
    public void DbToGain_matches_the_javascript()
    {
        foreach (var c in Cases("db-to-gain.json", 20))
        {
            string name = c.GetProperty("name").GetString()!;
            double db = MixerLogic.JsNumber(Node(c.GetProperty("input").GetProperty("db")));
            Near(c.GetProperty("expected").GetDouble(), MixerLogic.DbToGain(db), name);
        }
    }

    [Fact]
    public void AudibleFlags_match_the_javascript()
    {
        foreach (var c in Cases("audible-flags.json", 10))
        {
            var expected = c.GetProperty("expected").EnumerateArray().Select(e => e.GetBoolean()).ToArray();
            Assert.Equal(expected, MixerLogic.AudibleFlags(Stems(c.GetProperty("input").GetProperty("stems"))));
        }
    }

    [Fact]
    public void ResolveGains_match_the_javascript()
    {
        foreach (var c in Cases("resolve-gains.json", 10))
        {
            string name = c.GetProperty("name").GetString()!;
            var expected = c.GetProperty("expected").EnumerateArray().Select(e => e.GetDouble()).ToArray();
            var input = c.GetProperty("input");
            var stems = Stems(input.GetProperty("stems"));
            var actual = input.TryGetProperty("soloOthersDb", out var level)
                ? MixerLogic.ResolveGains(stems, MixerLogic.JsNumber(Node(level)))
                : MixerLogic.ResolveGains(stems);
            Assert.Equal(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++) Near(expected[i], actual[i], $"{name} stem {i}");
        }
    }

    [Fact]
    public void ClampSoloOthersDb_matches_the_javascript()
    {
        foreach (var c in Cases("clamp-solo-others-db.json", 10))
        {
            string name = c.GetProperty("name").GetString()!;
            double actual = MixerLogic.ClampSoloOthersDb(Node(c.GetProperty("input").GetProperty("db")));
            Assert.True(c.GetProperty("expected").GetDouble() == actual, $"{name}: expected {c.GetProperty("expected").GetDouble()}, got {actual}");
        }
    }

    [Fact]
    public void RestoreMix_matches_the_javascript()
    {
        foreach (var c in Cases("restore-mix.json", 60))
        {
            string name = c.GetProperty("name").GetString()!;
            var input = c.GetProperty("input");
            var names = input.GetProperty("names").EnumerateArray().Select(n => n.GetString()!).ToArray();
            var actual = MixerLogic.RestoreMix(Node(input.GetProperty("saved")), names);

            var expected = c.GetProperty("expected");
            Assert.Equal(expected.GetProperty("masterDb").GetDouble(), actual.MasterDb);
            var expectedStems = Stems(expected.GetProperty("stems"));
            Assert.True(expectedStems.SequenceEqual(actual.Stems), $"{name}: stems differ");
        }
    }

    [Fact]
    public void MergeMix_matches_the_javascript()
    {
        foreach (var c in Cases("merge-mix.json", 60))
        {
            string name = c.GetProperty("name").GetString()!;
            var input = c.GetProperty("input");
            var actual = MixerLogic.MergeMix(Node(input.GetProperty("saved")), Stems(input.GetProperty("stems")), input.GetProperty("masterDb").GetDouble());
            var expected = Node(c.GetProperty("expected"));
            Assert.True(JsonNode.DeepEquals(expected, actual), $"{name}: expected {expected!.ToJsonString()}, got {actual.ToJsonString()}");
        }
    }

    [Fact]
    public void SecondsToSample_matches_the_javascript()
    {
        foreach (var c in Cases("seconds-to-sample.json", 20))
        {
            var input = c.GetProperty("input");
            double seconds = MixerLogic.JsNumber(Node(input.GetProperty("seconds")));
            long actual = MixerLogic.SecondsToSample(seconds, input.GetProperty("samplerate").GetInt32(), input.GetProperty("numSamples").GetInt64());
            Assert.True(c.GetProperty("expected").GetInt64() == actual, $"{c.GetProperty("name").GetString()}: expected {c.GetProperty("expected").GetInt64()}, got {actual}");
        }
    }

    [Fact]
    public void ChunkIndexAt_matches_the_javascript()
    {
        foreach (var c in Cases("chunk-index-at.json", 15))
        {
            var input = c.GetProperty("input");
            int actual = MixerLogic.ChunkIndexAt(input.GetProperty("sample").GetInt64(), input.GetProperty("chunkSamples").GetInt32(), input.GetProperty("numSamples").GetInt64());
            Assert.True(c.GetProperty("expected").GetInt32() == actual, $"{c.GetProperty("name").GetString()}: expected {c.GetProperty("expected").GetInt32()}, got {actual}");
        }
    }

    [Fact]
    public void The_fader_range_and_ramp_are_the_web_ones()
    {
        Assert.Equal(-60, MixerLogic.DbMin);
        Assert.Equal(6, MixerLogic.DbMax);
        Assert.Equal(0.015, MixerLogic.RampSeconds);
        Assert.Equal(0, MixerLogic.DbToGain(-60));
        Assert.Equal(1, MixerLogic.DbToGain(0));
    }

    [Fact]
    public void A_saved_mixer_survives_a_round_trip_through_json()
    {
        var state = new MixerState(new[] { new MixerStem("drums", -4.5, true, false), new MixerStem("bass", 3, false, true) }, -2);
        var again = MixerLogic.RestoreMix(JsonNode.Parse(MixerLogic.ToJson(state).ToJsonString()), new[] { "bass", "drums" });
        Assert.Equal(new[] { new MixerStem("bass", 3, false, true), new MixerStem("drums", -4.5, true, false) }, again.Stems);
        Assert.Equal(-2, again.MasterDb);
    }
}
