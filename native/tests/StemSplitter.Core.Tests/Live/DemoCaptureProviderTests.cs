using StemSplitter.Core.Live;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Tests.Live;

public class DemoCaptureProviderTests
{
    private static readonly CaptureTarget Chrome = new(CaptureKind.App, "com.google.Chrome", "Google Chrome");

    [Fact]
    public async Task Lists_its_apps_and_reports_every_permission_granted()
    {
        var provider = new DemoCaptureProvider([Chrome], () => new float[2], new ManualClock());

        Assert.Equal([Chrome], await provider.ListTargetsAsync());
        Assert.Equal(PermissionState.Granted, await provider.CheckPermissionAsync(CaptureKind.App));
        Assert.Equal(PermissionState.Granted, await provider.CheckPermissionAsync(CaptureKind.InputDevice));
        Assert.True(provider.Supports(CaptureKind.System).Supported);
    }

    [Fact]
    public void A_capture_streams_the_song_at_the_clock_and_starts_again_at_the_end()
    {
        var clock = new ManualClock();
        // One second of a ramp, so where each frame came from can be read off its value.
        var song = new float[44100 * 2];
        for (int i = 0; i < 44100; i++) song[i * 2] = song[i * 2 + 1] = i;
        var provider = new DemoCaptureProvider([Chrome], () => song, clock);

        using var stream = provider.Open(Chrome, new CaptureOptions());
        stream.Start();
        var buffer = new float[44100 * 2 * 2];
        Assert.Equal(0, stream.Read(buffer)); // nothing has played yet

        clock.Advance(TimeSpan.FromSeconds(1.5));
        int floats = stream.Read(buffer);
        int frames = floats / 2;
        Assert.InRange(frames, 44100 * 1.5 - 960, 44100 * 1.5); // whole device periods only
        Assert.Equal(44099f, buffer[44099 * 2]);
        Assert.Equal(0f, buffer[44100 * 2]);  // round again from the top
        Assert.Equal(10f, buffer[44110 * 2 + 1]);
    }

    [Fact]
    public void The_song_loads_once_and_a_failed_load_is_tried_again()
    {
        int loads = 0;
        var provider = new DemoCaptureProvider([Chrome], () => ++loads == 1 ? throw new FileNotFoundException("gone") : new float[4], new ManualClock());

        Assert.Throws<FileNotFoundException>(() => provider.Open(Chrome, new CaptureOptions()));
        provider.Open(Chrome, new CaptureOptions()).Dispose();
        provider.Open(Chrome, new CaptureOptions()).Dispose();
        Assert.Equal(2, loads);
    }
}
