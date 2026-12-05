using System.Globalization;
using System.Text.Json.Nodes;

namespace StemSplitter.Core.Mixer;

/// <summary>One stem's fader, mute and solo.</summary>
/// <param name="Name">The stem's name (<c>drums</c>), which is how saved mixer state finds it again.</param>
/// <param name="GainDb">Fader, from <see cref="MixerLogic.DbMin"/> to <see cref="MixerLogic.DbMax"/>.</param>
/// <param name="Mute">Muted.</param>
/// <param name="Solo">Soloed.</param>
public readonly record struct MixerStem(string Name, double GainDb, bool Mute, bool Solo)
{
    /// <summary>A stem at 0 dB, unmuted, not soloed: how a stem the saved state has never seen starts.</summary>
    public static MixerStem Default(string name) => new(name, 0, false, false);
}

/// <summary>The mixer as saved: a stem list for one track and the master fader.</summary>
public sealed record MixerState(IReadOnlyList<MixerStem> Stems, double MasterDb);

/// <summary>
/// The pure parts of the mixer, with the same results as <c>stem_splitter/web/mixer-logic.js</c>: the fader range,
/// dB to gain, mute and solo resolution, and saved mixer state restored and merged by stem name. The golden files in
/// <c>native/golden/mixer/</c> are written by running the JavaScript module (<c>scripts/make_golden_mixer.mjs</c>) and
/// read by the tests of this class, so the two cannot drift. Where JavaScript coerces a value with <c>Number()</c>, so
/// does this class, so malformed saved state is tolerated field by field the same way.
/// </summary>
public static class MixerLogic
{
    /// <summary>Bottom of the fader; at or below it a stem is silent.</summary>
    public const double DbMin = -60;

    /// <summary>Top of the fader.</summary>
    public const double DbMax = 6;

    /// <summary>Soft solo off: the stems that are not soloed are silent (the bottom of the fader).</summary>
    public const double SoloOthersOff = DbMin;

    /// <summary>The loudest soft solo level: the stems that are not soloed play at their own fader.</summary>
    public const double SoloOthersMax = 0;

    /// <summary>Gain changes ramp over this long on the audio thread, so there are no clicks.</summary>
    public const double RampSeconds = 0.015;

    /// <summary>Clamps a fader value to the supported range; anything that is not a finite number is 0 dB.</summary>
    public static double ClampDb(double db) => double.IsFinite(db) ? Math.Clamp(db, DbMin, DbMax) : 0;

    /// <summary>Like <see cref="ClampDb(double)"/> for a value read from saved JSON, coerced as JavaScript's <c>Number()</c> does.</summary>
    public static double ClampDb(JsonNode? db) => ClampDb(JsNumber(db));

    /// <summary>dB to linear gain. The bottom of the fader (-60 dB or lower) is true silence; a value that is not a number is unity.</summary>
    public static double DbToGain(double db)
    {
        if (double.IsNaN(db)) return 1;
        return db <= DbMin ? 0 : Math.Pow(10, db / 20);
    }

    /// <summary>
    /// Is each stem audible? Any solo silences every stem that is not soloed, and mute wins over solo on the same stem.
    /// </summary>
    public static bool[] AudibleFlags(IReadOnlyList<MixerStem> stems)
    {
        bool anySolo = false;
        foreach (var s in stems) anySolo |= s.Solo;
        var flags = new bool[stems.Count];
        for (int i = 0; i < flags.Length; i++) flags[i] = (!anySolo || stems[i].Solo) && !stems[i].Mute;
        return flags;
    }

    /// <summary>Clamps a soft solo level to -60 (off) to 0 dB; anything that is not a finite number is off.</summary>
    public static double ClampSoloOthersDb(double db) => double.IsFinite(db) ? Math.Clamp(db, SoloOthersOff, SoloOthersMax) : SoloOthersOff;

    /// <summary>Like <see cref="ClampSoloOthersDb(double)"/> for a value read from JSON, coerced as JavaScript's <c>Number()</c> does.</summary>
    public static double ClampSoloOthersDb(JsonNode? db) => ClampSoloOthersDb(JsNumber(db));

    /// <summary>
    /// Effective linear gain per stem (fader, mute and solo combined), in stem order. While any stem is soloed, a stem
    /// that is neither soloed nor muted plays at its fader plus <paramref name="soloOthersDb"/> (soft solo, a quiet
    /// reference); at -60, the default, it is silent, as a plain solo. Mute always silences.
    /// </summary>
    public static double[] ResolveGains(IReadOnlyList<MixerStem> stems, double soloOthersDb = SoloOthersOff)
    {
        var audible = AudibleFlags(stems);
        double others = DbToGain(ClampSoloOthersDb(soloOthersDb));
        var gains = new double[stems.Count];
        for (int i = 0; i < gains.Length; i++)
            gains[i] = audible[i] ? DbToGain(stems[i].GainDb) : stems[i].Mute ? 0 : DbToGain(stems[i].GainDb) * others;
        return gains;
    }

    /// <summary>Seconds to a whole sample position inside the track: rounded half up, clamped to <c>[0, numSamples]</c>; not a number is 0.</summary>
    public static long SecondsToSample(double seconds, int sampleRate, long numSamples)
    {
        if (!double.IsFinite(seconds)) return 0;
        // JavaScript's Math.round rounds halves toward +infinity, which is not Math.Round's default.
        double rounded = Math.Floor(seconds * sampleRate + 0.5);
        if (rounded <= 0) return 0;
        return rounded >= numSamples ? numSamples : (long)rounded;
    }

    /// <summary>Which chunk holds <paramref name="sample"/>, clamped to a real chunk (0 for a track with none).</summary>
    public static int ChunkIndexAt(long sample, int chunkSamples, long numSamples)
    {
        long count = numSamples <= 0 ? 0 : (numSamples + chunkSamples - 1) / chunkSamples;
        long last = Math.Max(0, count - 1);
        long index = (long)Math.Floor((double)sample / chunkSamples);
        return (int)Math.Clamp(index, 0, last);
    }

    /// <summary>
    /// Turns saved mixer state into the stem list for a track, matching by stem name. A stem the saved state has never
    /// seen starts at 0 dB, unmuted, not soloed; saved stems the track does not have are ignored (but see
    /// <see cref="MergeMix"/>). Malformed saved data is tolerated field by field.
    /// </summary>
    /// <param name="saved">The saved state, or anything (a missing or malformed value gives defaults).</param>
    /// <param name="names">The track's stem names, in order.</param>
    public static MixerState RestoreMix(JsonNode? saved, IReadOnlyList<string> names)
    {
        var savedStems = (saved as JsonObject)?["stems"] as JsonObject;
        var stems = new MixerStem[names.Count];
        for (int i = 0; i < stems.Length; i++)
        {
            string name = names[i];
            var s = savedStems is not null && savedStems.TryGetPropertyValue(name, out var node) ? node as JsonObject : null;
            stems[i] = new MixerStem(
                name,
                s is not null && s.TryGetPropertyValue("gainDb", out var gain) ? ClampDb(gain) : 0,
                IsTrue(s, "mute"),
                IsTrue(s, "solo"));
        }
        double master = saved is JsonObject obj && obj.TryGetPropertyValue("masterDb", out var m) ? ClampDb(m) : 0;
        return new MixerState(stems, master);
    }

    /// <summary>
    /// Folds the current mixer into the saved state without forgetting stems this track does not have (a later 6-stem
    /// track still finds its "guitar" fader). Returns a new object; the input is not modified.
    /// </summary>
    public static JsonObject MergeMix(JsonNode? saved, IReadOnlyList<MixerStem> stems, double masterDb)
    {
        var merged = new JsonObject();
        if ((saved as JsonObject)?["stems"] is JsonObject baseStems)
            foreach (var (key, value) in baseStems) merged[key] = value?.DeepClone();
        foreach (var s in stems)
        {
            merged[s.Name] = new JsonObject
            {
                ["gainDb"] = ClampDb(s.GainDb),
                ["mute"] = s.Mute,
                ["solo"] = s.Solo,
            };
        }
        return new JsonObject { ["stems"] = merged, ["masterDb"] = ClampDb(masterDb) };
    }

    /// <summary>The saved JSON for a mixer, as <see cref="MergeMix"/> with nothing saved before.</summary>
    public static JsonObject ToJson(MixerState state) => MergeMix(null, state.Stems, state.MasterDb);

    private static bool IsTrue(JsonObject? obj, string key) =>
        obj is not null && obj.TryGetPropertyValue(key, out var v) && v is JsonValue value && value.TryGetValue<bool>(out bool b) && b;

    /// <summary>JavaScript's <c>Number(value)</c> for a JSON value: null and false are 0, true is 1, a string is parsed after trimming, an array of one element is that element.</summary>
    public static double JsNumber(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return 0;
            case JsonArray array:
                return array.Count switch { 0 => 0, 1 => JsNumber(array[0]), _ => double.NaN };
            case JsonObject:
                return double.NaN;
            case JsonValue value:
                if (value.TryGetValue<bool>(out bool b)) return b ? 1 : 0;
                if (value.TryGetValue<string>(out string? text)) return StringToNumber(text);
                if (value.TryGetValue<double>(out double d)) return d;
                return double.NaN;
            default:
                return double.NaN;
        }
    }

    private static double StringToNumber(string? text)
    {
        string t = (text ?? "").Trim();
        if (t.Length == 0) return 0;
        if (t.Length > 2 && t[0] == '0')
        {
            int radix = t[1] switch { 'x' or 'X' => 16, 'o' or 'O' => 8, 'b' or 'B' => 2, _ => 0 };
            if (radix != 0)
            {
                try { return Convert.ToInt64(t[2..], radix); }
                catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException) { return double.NaN; }
            }
        }
        // JavaScript spells the specials Infinity, -Infinity and NaN, and accepts nothing else for them.
        if (t is "Infinity" or "+Infinity") return double.PositiveInfinity;
        if (t == "-Infinity") return double.NegativeInfinity;
        if (t.Any(char.IsLetter) && !t.Contains('e') && !t.Contains('E')) return double.NaN;
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double result) ? result : double.NaN;
    }
}
