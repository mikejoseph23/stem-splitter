using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Harness;

/// <summary>Every output of a model on the chosen provider against the CPU provider, in graph order.</summary>
static class Diff
{
    public static void Run(string modelPath, OrtConfig cfg, string windowPath)
    {
        var bytes = File.ReadAllBytes(windowPath);
        var mix = new float[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, mix, 0, bytes.Length);
        var spec = new float[4 * HtdemucsStft.Bins * HtdemucsStft.Frames];
        new HtdemucsStft().Spec(mix, spec);
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("mix", new DenseTensor<float>(mix, new[] { 1, 2, Grid.Seg })),
            NamedOnnxValue.CreateFromTensor("spec", new DenseTensor<float>(spec, new[] { 1, 4, HtdemucsStft.Bins, HtdemucsStft.Frames })),
        };
        Dictionary<string, float[]> RunOn(OrtConfig c)
        {
            using var s = OrtNetModel.Create(modelPath, c);
            using var r = s.Run(inputs);
            return r.ToDictionary(v => v.Name, v => v.AsEnumerable<float>().ToArray());
        }
        var cpu = RunOn(cfg with { Provider = "cpu" });
        var dev = RunOn(cfg);
        var dev2 = RunOn(cfg);
        using var meta = OrtNetModel.Create(modelPath, cfg with { Provider = "cpu" });
        foreach (var name in meta.OutputNames)
        {
            float[] a = cpu[name], b = dev[name], b2 = dev2[name];
            double sig = 0, err = 0, mx = 0; int nan = 0;
            for (int i = 0; i < a.Length; i++)
            {
                if (!float.IsFinite(b[i])) { nan++; continue; }
                double d = (double)a[i] - b[i];
                sig += (double)a[i] * a[i]; err += d * d; mx = Math.Max(mx, Math.Abs(d));
            }
            bool same = a.Length == b2.Length && b.AsSpan().SequenceEqual(b2);
            double snr = err == 0 ? double.PositiveInfinity : 10 * Math.Log10(sig / err);
            Console.WriteLine($"{name,-60} n {a.Length,10}  snr {snr,7:F1} dB  max|d| {mx,10:G3}  nonfinite {nan}  rerun-identical {same}");
        }
    }
}
