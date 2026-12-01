using StemSplitter.Core.Dsp;

namespace StemSplitter.Engine.Native;

/// <summary>Which code computes the spectrogram and its inverse around the network.</summary>
public enum SpectralBackend
{
    /// <summary>
    /// Accelerate (vDSP) in <c>libstemmodel</c>: the same arithmetic as <see cref="DemucsSpectral"/> in optimized native
    /// code. The default: it keeps the spectral share of a window small even in a Debug build.
    /// </summary>
    Accelerate,

    /// <summary>The portable managed <see cref="DemucsSpectral"/> in Core (the reference; about 7% of a window in a Release build).</summary>
    Managed,
}

/// <summary>
/// The spectral steps of one window: <c>_spec</c> of the mix, and <c>_ispec</c> of the network's spectral output added
/// to its time branch, written straight into the caller's stems. One call at a time.
/// </summary>
internal interface ISpectralPath : IDisposable
{
    int SpecLength { get; }
    int Bins { get; }
    int Frames { get; }
    void Spec(float[] mix, float[] spec);
    void ISpecAdd(float[] specOut, int sources, float[] time, Span<float> stems);
}

internal static class SpectralPath
{
    public static ISpectralPath Create(SpectralBackend backend, int segmentSamples) => backend switch
    {
        SpectralBackend.Managed => new ManagedSpectralPath(segmentSamples),
        _ => new AccelerateSpectralPath(segmentSamples),
    };
}

internal sealed class ManagedSpectralPath(int segmentSamples) : ISpectralPath
{
    private readonly DemucsSpectral _spectral = new(segmentSamples);
    private float[]? _wave;

    public int SpecLength => _spectral.SpecLength;
    public int Bins => _spectral.Bins;
    public int Frames => _spectral.Frames;

    public void Spec(float[] mix, float[] spec) => _spectral.Spec(mix, spec);

    public void ISpecAdd(float[] specOut, int sources, float[] time, Span<float> stems)
    {
        _wave ??= new float[time.Length];
        _spectral.ISpec(specOut, sources, _wave);
        var wave = _wave.AsSpan();
        for (int i = 0; i < stems.Length; i++) stems[i] = time[i] + wave[i];
    }

    public void Dispose() { }
}

internal sealed class AccelerateSpectralPath : ISpectralPath
{
    private readonly SpectralHandle _handle;

    public AccelerateSpectralPath(int segmentSamples)
    {
        _handle = CoreMLInterop.CreateSpectral(segmentSamples, DemucsSpectral.DefaultNfft);
        Bins = DemucsSpectral.DefaultNfft / 2;
        Frames = (segmentSamples + DemucsSpectral.DefaultNfft / 4 - 1) / (DemucsSpectral.DefaultNfft / 4);
    }

    public int SpecLength => 4 * Bins * Frames;
    public int Bins { get; }
    public int Frames { get; }

    public void Spec(float[] mix, float[] spec) => CoreMLInterop.Spec(_handle, mix, spec);

    public void ISpecAdd(float[] specOut, int sources, float[] time, Span<float> stems) =>
        CoreMLInterop.ISpec(_handle, specOut, sources, time, stems);

    public void Dispose() => _handle.Dispose();
}
