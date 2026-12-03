using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StemSplitter.Engine.Onnx;

/// <summary>
/// The check a graphics card must pass before it separates anything: one fixed, formula-built window run twice on
/// DirectML must give identical output, and every stem must match the CPU provider's output for the same window.
/// </summary>
/// <remarks>
/// <para>Why the reference is computed on this machine rather than committed: it is the model's output, so it is derived
/// from Meta's weights (which are never committed) and is 11 MB; it would also pin one ONNX Runtime build's CPU arithmetic.
/// The CPU provider is the trusted side: it was repeatable on every machine in the D12 spike and scored 69 dB or better
/// against Python on every clip. So the first load on a machine runs the window once on the CPU and keeps the result in
/// the model's cache folder, keyed by the model's hash and the window's formula version; every later load checks the
/// graphics card against that file. The check doubles as the warm-up window, so a load costs no extra time after the
/// first.</para>
/// <para>What it catches: DirectML's graph fusion bug (about −100 dB, the D12 spike), a driver that is not repeatable
/// (the failure ONNX Runtime's Core ML provider showed on the Mac), and non-finite output. Only one graphics card was
/// tested; others fall back to the CPU with the reason rather than separating badly.</para>
/// </remarks>
internal static class OnnxSelfCheck
{
    /// <summary>Bump when <see cref="Window"/> changes, so old references are not compared against a new window.</summary>
    public const int WindowVersion = 1;

    /// <summary>
    /// The check window: planar float32 [2, seg], already normalized (mean near 0, standard deviation near 1). A bass
    /// tone, a chord that swells, a click every quarter second and integer-hash noise, different per channel, so every
    /// stem of the network has something to do. Built only from integer arithmetic and <see cref="Math.Sin"/>.
    /// </summary>
    public static float[] Window(int segmentSamples)
    {
        const double sr = 44100;
        var x = new double[2 * segmentSamples];
        for (int c = 0; c < 2; c++)
        {
            for (int i = 0; i < segmentSamples; i++)
            {
                double t = i / sr;
                double bass = 0.6 * Math.Sin(2 * Math.PI * (55 + 2 * c) * t);
                double chord = (0.25 * Math.Sin(2 * Math.PI * 440 * t) + 0.2 * Math.Sin(2 * Math.PI * 554.37 * t) + 0.15 * Math.Sin(2 * Math.PI * 659.25 * t))
                               * (0.6 + 0.4 * Math.Sin(2 * Math.PI * 0.5 * t));
                int phase = i % 11025;
                double click = phase < 400 ? 0.9 * (1 - phase / 400.0) * Noise(i, 7 + c) : 0;
                x[c * segmentSamples + i] = bass + chord + click + 0.1 * Noise(i, 1 + c);
            }
        }
        double mean = 0;
        foreach (double v in x) mean += v;
        mean /= x.Length;
        double var = 0;
        foreach (double v in x) var += (v - mean) * (v - mean);
        double std = Math.Sqrt(var / (x.Length - 1));
        var window = new float[x.Length];
        for (int i = 0; i < x.Length; i++) window[i] = (float)((x[i] - mean) / std);
        return window;
    }

    /// <summary>Deterministic noise in [-1, 1) from an integer hash (splitmix64), the same on every machine.</summary>
    private static double Noise(int i, int stream)
    {
        ulong z = (ulong)i * 0x9E3779B97F4A7C15UL + (ulong)stream * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return (z >> 11) * (2.0 / (1UL << 53)) - 1.0;
    }

    /// <summary>The verdict on a graphics card's two runs of the window.</summary>
    /// <param name="Passed">True when the card may separate.</param>
    /// <param name="WorstSnrDb">The lowest per-stem SNR against the reference (positive infinity when identical, NaN when not finite).</param>
    /// <param name="Reason">When it failed, one sentence a user can read, ending with what happens instead.</param>
    public sealed record Verdict(bool Passed, double WorstSnrDb, string? Reason)
    {
        /// <summary>Each stem's SNR against the reference, in model order, when the runs were finite and repeatable.</summary>
        public IReadOnlyList<double> StemSnrDb { get; init; } = Array.Empty<double>();
    }

    /// <summary>Compares two runs of the window on the graphics card with the CPU reference.</summary>
    public static Verdict Judge(float[] reference, float[] first, float[] second, IReadOnlyList<string> sources, double minSnrDb)
    {
        if (first.Length != reference.Length || second.Length != reference.Length)
            throw new ArgumentException("The runs and the reference must have the same length.");
        const string instead = "so the CPU separates instead";
        if (!AllFinite(first) || !AllFinite(second))
            return new Verdict(false, double.NaN, $"DirectML gave invalid numbers on this graphics card's check window, {instead}.");
        if (!first.AsSpan().SequenceEqual(second))
            return new Verdict(false, Snr(first, second, 0, first.Length),
                $"DirectML gave different results for the same window twice on this graphics card, {instead}.");

        int per = reference.Length / sources.Count;
        double worst = double.PositiveInfinity;
        var stems = new double[sources.Count];
        string worstStem = sources[0];
        for (int s = 0; s < sources.Count; s++)
        {
            double snr = stems[s] = Snr(reference, first, s * per, per);
            if (snr < worst || double.IsNaN(snr)) { worst = snr; worstStem = sources[s]; }
        }
        if (!(worst >= minSnrDb))
            return new Verdict(false, worst,
                $"DirectML's results on this graphics card differ from the CPU's ({worst:0.0} dB on {worstStem}, at least {minSnrDb:0} dB needed), {instead}.") { StemSnrDb = stems };
        return new Verdict(true, worst, null) { StemSnrDb = stems };
    }

    private static bool AllFinite(float[] values)
    {
        foreach (float v in values) if (!float.IsFinite(v)) return false;
        return true;
    }

    /// <summary>10 log10(signal / error) over a range, with <paramref name="reference"/> as the signal.</summary>
    public static double Snr(float[] reference, float[] actual, int offset, int length)
    {
        double signal = 0, error = 0;
        for (int i = offset; i < offset + length; i++)
        {
            double r = reference[i], d = r - actual[i];
            signal += r * r;
            error += d * d;
        }
        if (error == 0) return double.PositiveInfinity;
        return 10 * Math.Log10(signal / error);
    }
}

/// <summary>
/// The files the ONNX engine keeps in a model's cache folder (<c>&lt;data&gt;/models/&lt;id&gt;/cache/</c>, disposable):
/// the CPU reference for the self-check and a note of what the last load chose, which <c>doctor</c> reads without
/// loading the model. Both are keyed by the start of the model's hash, so a new model never meets an old file.
/// </summary>
internal sealed class OnnxEngineCache
{
    public const string FolderName = "cache";
    private const int KeyLength = 16;

    public OnnxEngineCache(string modelDirectory, string modelSha256)
    {
        Root = Path.Combine(modelDirectory, FolderName);
        string key = modelSha256.Length >= KeyLength ? modelSha256[..KeyLength] : modelSha256;
        ReferencePath = Path.Combine(Root, $"onnx-check-{key}-w{OnnxSelfCheck.WindowVersion}.f32");
        LastLoadPath = Path.Combine(Root, $"onnx-last-load-{key}.json");
    }

    public string Root { get; }
    public string ReferencePath { get; }
    public string LastLoadPath { get; }

    /// <summary>The saved CPU reference, or null when there is none or it is not the expected length (then it is recomputed).</summary>
    public float[]? ReadReference(int length)
    {
        try
        {
            if (!File.Exists(ReferencePath)) return null;
            byte[] bytes = File.ReadAllBytes(ReferencePath);
            if (bytes.Length != length * sizeof(float)) return null;
            return MemoryMarshal.Cast<byte, float>(bytes).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Saves the reference (written to a temporary file and renamed, so a half-written file is never read).</summary>
    public void WriteReference(float[] reference) =>
        WriteAtomically(ReferencePath, MemoryMarshal.AsBytes(reference.AsSpan()).ToArray());

    public LastLoad? ReadLastLoad()
    {
        try
        {
            return File.Exists(LastLoadPath) ? JsonSerializer.Deserialize<LastLoad>(File.ReadAllBytes(LastLoadPath), Json) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public void WriteLastLoad(LastLoad record) => WriteAtomically(LastLoadPath, JsonSerializer.SerializeToUtf8Bytes(record, Json));

    private void WriteAtomically(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Root);
        string temp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    /// <summary>What a load chose.</summary>
    /// <param name="Provider"><c>directml</c> or <c>cpu</c>.</param>
    /// <param name="Note">Why the CPU runs when DirectML was wanted, or null.</param>
    /// <param name="CheckedAt">When (UTC).</param>
    /// <param name="WorstSnrDb">The graphics card's worst stem against the CPU reference, when it was checked and finite.</param>
    /// <param name="OnnxRuntime">The native runtime's version.</param>
    public sealed record LastLoad(string Provider, string? Note, DateTimeOffset CheckedAt, double? WorstSnrDb, string? OnnxRuntime);
}
