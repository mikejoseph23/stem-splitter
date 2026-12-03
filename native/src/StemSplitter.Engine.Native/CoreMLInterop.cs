using System.Runtime.InteropServices;
using System.Text;
using StemSplitter.Core.Localization;

namespace StemSplitter.Engine.Native;

/// <summary>Which processors Core ML may use. Values are the shim's <c>units</c> argument.</summary>
public enum CoreMLComputeUnits
{
    /// <summary>CPU only: repeatable and slower (the Apple CPU tier, about 17x on the Mac Studio).</summary>
    CpuOnly = 0,

    /// <summary>CPU and GPU: the engine spike's best configuration (about 51x on the Mac Studio).</summary>
    CpuAndGpu = 1,

    /// <summary>Everything including the Neural Engine. Not used: the Neural Engine computes in float16, which ruins this model.</summary>
    All = 2,
}

/// <summary>
/// The C ABI of <c>libstemmodel.dylib</c> (<c>native/shim/stemmodel-mac/StemModel.swift</c>). Every call that can fail
/// fills an error buffer with one readable sentence.
/// </summary>
internal static unsafe class CoreMLInterop
{
    public const string Library = "stemmodel";

    /// <summary>The ABI this build was written against; the shim's <c>scm_abi_version</c> must return it.</summary>
    public const int AbiVersion = 3;

    private const int ErrorBytes = 1024;

    [DllImport(Library)] private static extern int scm_abi_version();
    [DllImport(Library)] private static extern int scm_compile(byte* src, byte* dst, byte* err, int errLen);
    [DllImport(Library)] private static extern IntPtr scm_load(byte* path, int units, int sources, int seg, int bins, int frames, byte* err, int errLen);
    [DllImport(Library)] internal static extern void scm_free(IntPtr handle);
    [DllImport(Library)] private static extern int scm_predict(IntPtr handle, float* mix, float* spec, float* specOut, float* waveOut, byte* err, int errLen);
    [DllImport(Library)] private static extern IntPtr scm_spectral_create(int seg, int nfft);
    [DllImport(Library)] internal static extern void scm_spectral_free(IntPtr handle);
    [DllImport(Library)] private static extern void scm_spec(IntPtr handle, float* mix, float* spec);
    [DllImport(Library)] private static extern void scm_ispec(IntPtr handle, float* specOut, int sources, float* add, float* wave);

    /// <summary>
    /// Whether the library can be loaded and speaks this ABI. Null when it can; otherwise one sentence saying why not.
    /// </summary>
    public static string? Probe()
    {
        try
        {
            int version = scm_abi_version();
            return version == AbiVersion
                ? null
                : $"The Core ML engine library is out of date (version {version}, this app needs {AbiVersion}); rebuild it with native/shim/stemmodel-mac/build.sh.";
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return "The Core ML engine library (libstemmodel.dylib) is not built; run native/shim/stemmodel-mac/build.sh.";
        }
    }

    /// <summary>Compiles an <c>.mlpackage</c> into an <c>.mlmodelc</c> folder. Throws <see cref="CoreMLException"/>.</summary>
    public static void Compile(string package, string compiled)
    {
        var err = new byte[ErrorBytes];
        int rc;
        fixed (byte* s = Utf8(package), d = Utf8(compiled), e = err)
            rc = scm_compile(s, d, e, err.Length);
        if (rc != 0) throw new CoreMLException(Message(err, CoreText.Get("Engine.CoreML.CompileFailed")));
    }

    /// <summary>Loads a compiled model and checks its tensor shapes. Throws <see cref="CoreMLException"/>.</summary>
    public static CoreMLModelHandle Load(string compiled, CoreMLComputeUnits units, int sources, int seg, int bins, int frames)
    {
        var err = new byte[ErrorBytes];
        IntPtr handle;
        fixed (byte* p = Utf8(compiled), e = err)
            handle = scm_load(p, (int)units, sources, seg, bins, frames, e, err.Length);
        if (handle == IntPtr.Zero) throw new CoreMLException(Message(err, CoreText.Get("Engine.CoreML.LoadFailed")));
        return new CoreMLModelHandle(handle);
    }

    /// <summary>Runs one window over caller-owned buffers. Throws <see cref="CoreMLException"/>.</summary>
    public static void Predict(CoreMLModelHandle handle, float[] mix, float[] spec, float[] specOut, float[] waveOut)
    {
        var err = new byte[ErrorBytes];
        int rc;
        bool added = false;
        try
        {
            handle.DangerousAddRef(ref added);
            fixed (float* m = mix, s = spec, so = specOut, wo = waveOut)
            fixed (byte* e = err)
                rc = scm_predict(handle.DangerousGetHandle(), m, s, so, wo, e, err.Length);
        }
        finally
        {
            if (added) handle.DangerousRelease();
        }
        if (rc != 0) throw new CoreMLException(Message(err, CoreText.Format("Engine.CoreML.PredictFailed", rc)));
    }

    /// <summary>The Accelerate spectral code for windows of <paramref name="seg"/> samples. Throws <see cref="CoreMLException"/>.</summary>
    public static SpectralHandle CreateSpectral(int seg, int nfft)
    {
        IntPtr handle = scm_spectral_create(seg, nfft);
        if (handle == IntPtr.Zero) throw new CoreMLException($"The Accelerate spectrogram does not support windows of {seg} samples with an FFT of {nfft}.");
        return new SpectralHandle(handle);
    }

    /// <summary><c>_spec</c>: mix planar [2, seg] to spec [4, bins, frames].</summary>
    public static void Spec(SpectralHandle handle, ReadOnlySpan<float> mix, Span<float> spec)
    {
        bool added = false;
        try
        {
            handle.DangerousAddRef(ref added);
            fixed (float* m = mix, s = spec) scm_spec(handle.DangerousGetHandle(), m, s);
        }
        finally { if (added) handle.DangerousRelease(); }
    }

    /// <summary><c>_ispec</c> of every source into <paramref name="wave"/>, plus <paramref name="add"/> when it is not empty.</summary>
    public static void ISpec(SpectralHandle handle, ReadOnlySpan<float> specOut, int sources, ReadOnlySpan<float> add, Span<float> wave)
    {
        bool added = false;
        try
        {
            handle.DangerousAddRef(ref added);
            fixed (float* so = specOut, a = add, w = wave) scm_ispec(handle.DangerousGetHandle(), so, sources, add.IsEmpty ? null : a, w);
        }
        finally { if (added) handle.DangerousRelease(); }
    }

    private static byte[] Utf8(string s)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(s) + 1];
        Encoding.UTF8.GetBytes(s, bytes);
        return bytes;
    }

    private static string Message(byte[] err, string fallback)
    {
        int end = Array.IndexOf(err, (byte)0);
        string text = Encoding.UTF8.GetString(err, 0, end < 0 ? err.Length : end).Trim();
        return text.Length > 0 ? text : fallback;
    }
}

/// <summary>Owns a loaded Core ML model; releasing it frees the model even if nobody called Dispose.</summary>
internal sealed class CoreMLModelHandle : SafeHandle
{
    public CoreMLModelHandle(IntPtr handle) : base(IntPtr.Zero, ownsHandle: true) => SetHandle(handle);

    public override bool IsInvalid => handle == IntPtr.Zero;

    protected override bool ReleaseHandle()
    {
        CoreMLInterop.scm_free(handle);
        return true;
    }
}

/// <summary>Owns the shim's spectral tables and buffers.</summary>
internal sealed class SpectralHandle : SafeHandle
{
    public SpectralHandle(IntPtr handle) : base(IntPtr.Zero, ownsHandle: true) => SetHandle(handle);

    public override bool IsInvalid => handle == IntPtr.Zero;

    protected override bool ReleaseHandle()
    {
        CoreMLInterop.scm_spectral_free(handle);
        return true;
    }
}

/// <summary>Core ML refused a compile, a load or a prediction. The message is the shim's readable sentence.</summary>
public sealed class CoreMLException : Exception
{
    /// <summary>Builds the exception.</summary>
    public CoreMLException(string message) : base(message) { }
}
