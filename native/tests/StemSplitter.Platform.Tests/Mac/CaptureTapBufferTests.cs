using System.Runtime.InteropServices;
using StemSplitter.Platform.Mac.Capture;

namespace StemSplitter.Platform.Tests;

/// <summary>
/// Which buffer of the aggregate device's input holds the tap. With the default output on a duplex device (an audio
/// interface with inputs) the aggregate's input is the interface's own inputs followed by the tap; reading buffer 0 captured
/// the microphone inputs at twice the rate. These run the shim's real layout choice (<c>sc_extract_tap</c>) on hand-built
/// <c>AudioBufferList</c>s: no Core Audio, no tap, no permission. They need <c>libstemcapture</c> (macOS only; the fast gate builds it).
/// </summary>
public sealed class CaptureTapBufferTests : IDisposable
{
    private const float Tap = 0.5f, Mic = -0.25f;
    private readonly List<IntPtr> _allocations = new();

    [Fact]
    public void A_tap_alone_on_a_device_with_no_inputs_is_read_from_the_only_buffer()
    {
        var list = List(Interleaved(2, 4, left: 0.1f, right: 0.2f));
        var (frames, samples) = Extract(list, 2, 8);
        Assert.Equal(4u, frames);
        Assert.Equal(new[] { 0.1f, 0.2f, 0.1f, 0.2f, 0.1f, 0.2f, 0.1f, 0.2f }, samples);
    }

    [Fact]
    public void With_a_duplex_output_the_interfaces_input_before_the_tap_is_ignored()
    {
        // Two inputs as one interleaved stereo buffer (the old code would have read it), then the tap.
        var list = List(Interleaved(2, 6, Mic, Mic), Interleaved(2, 6, Tap, Tap * 2));
        var (frames, samples) = Extract(list, 2, 12);
        Assert.Equal(6u, frames); // the tap's count, not a count doubled by reading two buffers as planar
        Assert.All(Enumerable.Range(0, 6), i => { Assert.Equal(Tap, samples[i * 2]); Assert.Equal(Tap * 2, samples[i * 2 + 1]); });
    }

    [Fact]
    public void With_a_mono_input_before_the_interleaved_tap_the_tap_is_still_found()
    {
        var list = List(Interleaved(1, 5, Mic, Mic), Interleaved(2, 5, Tap, -Tap));
        var (frames, samples) = Extract(list, 2, 10);
        Assert.Equal(5u, frames);
        Assert.Equal(Tap, samples[0]);
        Assert.Equal(-Tap, samples[1]);
    }

    [Fact]
    public void Planar_buffers_take_the_trailing_two_as_the_tap()
    {
        var list = List(Interleaved(1, 3, Mic, Mic), Interleaved(1, 3, Mic, Mic), Interleaved(1, 3, 0.3f, 0.3f), Interleaved(1, 3, 0.6f, 0.6f));
        var (frames, samples) = Extract(list, 2, 6);
        Assert.Equal(3u, frames);
        Assert.Equal(new[] { 0.3f, 0.6f, 0.3f, 0.6f, 0.3f, 0.6f }, samples);
    }

    [Fact]
    public void One_wide_interleaved_buffer_takes_its_last_two_channels_as_the_tap()
    {
        // A four channel frame: two interface inputs, then the tap.
        var list = List(Wide(4, 3, 0.9f, 0.8f, 0.1f, 0.2f));
        var (frames, samples) = Extract(list, 2, 6);
        Assert.Equal(3u, frames);
        Assert.Equal(new[] { 0.1f, 0.2f, 0.1f, 0.2f, 0.1f, 0.2f }, samples);
    }

    [Fact]
    public void An_empty_list_or_a_buffer_with_no_data_yields_nothing()
    {
        Assert.Equal(0u, Extract(List(), 2, 4).Frames);
        Assert.Equal(0u, Extract(List(new Buf(2, 0, IntPtr.Zero)), 2, 4).Frames);
    }

    [Fact]
    public void Only_as_many_frames_as_fit_are_written_and_the_full_count_is_reported()
    {
        var list = List(Interleaved(2, 10, Tap, Tap));
        var (frames, samples) = Extract(list, 2, 6);
        Assert.Equal(10u, frames);
        Assert.Equal(6, samples.Length);
    }

    // ------------------------------------------------------------------------------------------------ helpers

    private readonly record struct Buf(uint Channels, uint Bytes, IntPtr Data);

    private Buf Interleaved(int channels, int frames, float left, float right)
    {
        var floats = new float[channels * frames];
        for (int i = 0; i < frames; i++)
            for (int c = 0; c < channels; c++) floats[i * channels + c] = c == 0 ? left : right;
        return Make(channels, floats);
    }

    private Buf Wide(int channels, int frames, params float[] frame)
    {
        var floats = new float[channels * frames];
        for (int i = 0; i < frames; i++)
            for (int c = 0; c < channels; c++) floats[i * channels + c] = frame[c];
        return Make(channels, floats);
    }

    private Buf Make(int channels, float[] floats)
    {
        IntPtr data = Marshal.AllocHGlobal(floats.Length * sizeof(float));
        _allocations.Add(data);
        Marshal.Copy(floats, 0, data, floats.Length);
        return new Buf((uint)channels, (uint)(floats.Length * sizeof(float)), data);
    }

    /// <summary>An <c>AudioBufferList</c>: a uint32 count, 4 bytes of padding, then 16-byte <c>AudioBuffer</c>s.</summary>
    private IntPtr List(params Buf[] buffers)
    {
        IntPtr list = Marshal.AllocHGlobal(8 + 16 * Math.Max(1, buffers.Length));
        _allocations.Add(list);
        Marshal.WriteInt32(list, 0, buffers.Length);
        Marshal.WriteInt32(list, 4, 0);
        for (int i = 0; i < buffers.Length; i++)
        {
            Marshal.WriteInt32(list, 8 + 16 * i, (int)buffers[i].Channels);
            Marshal.WriteInt32(list, 12 + 16 * i, (int)buffers[i].Bytes);
            Marshal.WriteIntPtr(list, 16 + 16 * i, buffers[i].Data);
        }
        return list;
    }

    private static (uint Frames, float[] Samples) Extract(IntPtr list, int channels, int capacityFloats)
    {
        if (!OperatingSystem.IsMacOS()) Assert.Skip("libstemcapture is built for macOS only");
        var output = new float[capacityFloats];
        uint frames = StemCaptureNative.sc_extract_tap(list, channels, output, (uint)(capacityFloats / channels));
        return (frames, output);
    }

    public void Dispose()
    {
        foreach (IntPtr p in _allocations) Marshal.FreeHGlobal(p);
    }
}
