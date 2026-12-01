using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Harness;

/// <summary>
/// Route 3: the network as a Core ML package, called through libstemcoreml.dylib
/// (coreml-shim/StemCoreML.swift); STFT and iSTFT in C# (HtdemucsStft).
/// The .mlpackage is compiled once into an .mlmodelc next to it (keyed by units-free
/// file name; delete it to measure the first-ever compile again).
/// </summary>
public sealed unsafe class CoreMLModel : IWindowModel
{
    const string Lib = "libstemcoreml";
    const int Seg = Grid.Seg, Bins = HtdemucsStft.Bins, Frames = HtdemucsStft.Frames;

    [DllImport(Lib)] static extern int scm_compile(string src, string dst, byte* err, int errLen);
    [DllImport(Lib)] static extern IntPtr scm_load(string path, int units, int sources, byte* err, int errLen);
    [DllImport(Lib)] static extern void scm_free(IntPtr handle);
    [DllImport(Lib)] static extern int scm_predict(IntPtr h, float* mix, float* spec, float* specOut, float* waveOut, byte* err, int errLen);

    readonly IntPtr _handle;
    readonly HtdemucsStft _stft = new();
    readonly float[] _mix = new float[2 * Seg];
    readonly float[] _spec = new float[4 * Bins * Frames];
    readonly float[] _specOut, _waveOut;
    public double CompileSeconds;
    public double StftSeconds, NetSeconds, IstftSeconds;

    public CoreMLModel(string package, string units, string compiledDir, int sources = 4)
    {
        Sources = sources;
        Name = $"coreml-direct/{units}";
        int u = units switch { "CPUOnly" => 0, "CPUAndGPU" => 1, "ALL" => 2, "CPUAndNeuralEngine" => 3, _ => throw new ArgumentException(units) };
        var err = new byte[512];
        fixed (byte* e = err)
        {
            if (!Directory.Exists(compiledDir))
            {
                var sw = Stopwatch.StartNew();
                if (scm_compile(package, compiledDir, e, err.Length) != 0) throw new InvalidOperationException(Msg(err));
                CompileSeconds = sw.Elapsed.TotalSeconds;
            }
            _handle = scm_load(compiledDir, u, sources, e, err.Length);
            if (_handle == IntPtr.Zero) throw new InvalidOperationException(Msg(err));
        }
        _specOut = new float[sources * 4 * Bins * Frames];
        _waveOut = new float[sources * 2 * Seg];
    }

    static string Msg(byte[] err) => Encoding.UTF8.GetString(err, 0, Math.Max(0, Array.IndexOf(err, (byte)0)));

    public string Name { get; }
    public int Sources { get; }

    public void Infer(ReadOnlySpan<float> mix, Span<float> stems)
    {
        long t0 = Stopwatch.GetTimestamp();
        mix.CopyTo(_mix);
        _stft.Spec(_mix, _spec);
        long t1 = Stopwatch.GetTimestamp();
        var err = new byte[512];
        int rc;
        fixed (float* m = _mix, s = _spec, so = _specOut, wo = _waveOut)
        fixed (byte* e = err)
            rc = scm_predict(_handle, m, s, so, wo, e, err.Length);
        if (rc != 0) throw new InvalidOperationException(Msg(err));
        long t2 = Stopwatch.GetTimestamp();
        _waveOut.CopyTo(stems);
        _stft.ISpecAdd(_specOut, Sources, stems);
        long t3 = Stopwatch.GetTimestamp();
        StftSeconds += Stopwatch.GetElapsedTime(t0, t1).TotalSeconds;
        NetSeconds += Stopwatch.GetElapsedTime(t1, t2).TotalSeconds;
        IstftSeconds += Stopwatch.GetElapsedTime(t2, t3).TotalSeconds;
    }

    public void Dispose() => scm_free(_handle);
}
