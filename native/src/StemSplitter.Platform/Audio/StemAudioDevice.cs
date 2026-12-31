namespace StemSplitter.Platform.Audio;

/// <summary>
/// The shim's calls that reach the OS's sound system, and so can take as long as it likes to answer.
/// <see cref="MiniAudioEngine"/> makes them with its lock held; tests stand in for them.
/// </summary>
internal interface IStemAudioDevice
{
    int List(StemAudioHandle e, int kind, byte[] records, int capacity);
    int Open(StemAudioHandle e, string? outputId, string? inputId);
    int Start(StemAudioHandle e);
    int Stop(StemAudioHandle e);
    void Close(StemAudioHandle e);

    /// <summary>The open device's output latency in seconds; asks the device again after the OS switched to another.</summary>
    double OutputLatency(StemAudioHandle e);
}

/// <summary>The real device, through <c>libstemaudio</c>.</summary>
internal sealed class StemAudioDevice : IStemAudioDevice
{
    public int List(StemAudioHandle e, int kind, byte[] records, int capacity) => StemAudioNative.sa_devices(e, kind, records, capacity);
    public int Open(StemAudioHandle e, string? outputId, string? inputId) => StemAudioNative.sa_open(e, outputId, inputId);
    public int Start(StemAudioHandle e) => StemAudioNative.sa_start(e);
    public int Stop(StemAudioHandle e) => StemAudioNative.sa_stop(e);
    public void Close(StemAudioHandle e) => StemAudioNative.sa_close(e);

    public double OutputLatency(StemAudioHandle e)
    {
        StemAudioNative.sa_get_clock(e, out _, out _, out _, out double latency, out _, out _);
        return latency;
    }
}
