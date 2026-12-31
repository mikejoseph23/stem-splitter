using StemSplitter.Core.Platform;
using StemSplitter.Platform.Audio;

namespace StemSplitter.Platform.Tests.Audio;

/// <summary>What the window reads every frame answers while the OS's sound system does not, and stays right without the engine's lock.</summary>
public class StalledDeviceTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(5);

    /// <summary>A device that opens nothing, and whose call named <see cref="StallIn"/> blocks until <see cref="Release"/>.</summary>
    private sealed class FakeDevice : IStemAudioDevice
    {
        public volatile string? StallIn;
        public double Latency = 0.01;
        public readonly ManualResetEventSlim Entered = new();
        public readonly ManualResetEventSlim Release = new();

        private int Call(string name)
        {
            if (StallIn == name)
            {
                Entered.Set();
                Release.Wait();
            }
            return StemAudioNative.Ok;
        }

        public int List(StemAudioHandle e, int kind, byte[] records, int capacity) => Call("list");
        public int Open(StemAudioHandle e, string? outputId, string? inputId) => Call("open");
        public int Start(StemAudioHandle e) => Call("start");
        public int Stop(StemAudioHandle e) => Call("stop");
        public void Close(StemAudioHandle e) => Call("close");

        public double OutputLatency(StemAudioHandle e)
        {
            Call("latency");
            return Volatile.Read(ref Latency);
        }
    }

    private static readonly AudioEngineConfig TwoStems = new(null, null, 2);

    private static MiniAudioEngine Engine(IStemAudioDevice device) => new(StemAudioNative.sa_abi_version, MiniAudioEngine.DefaultRingFrames, device);

    [Theory]
    [InlineData("open")]
    [InlineData("close")]
    [InlineData("start")]
    [InlineData("stop")]
    [InlineData("list")]
    [InlineData("latency")]
    public async Task Levels_and_clock_answer_while_a_device_call_stalls(string call)
    {
        var device = new FakeDevice();
        await using var e = Engine(device);
        e.Open(TwoStems);
        e.Flush(3);
        e.Write(Enumerable.Repeat(0.5f, 100 * 4).ToArray(), 3);
        e.RenderOffline(new float[100 * 2]);

        device.StallIn = call;
        var stalled = Task.Run(() =>
        {
            switch (call)
            {
                case "open": e.Open(TwoStems); break;
                case "close": e.Close(); break;
                case "start": e.Start(); break;
                case "stop": e.Stop(); break;
                case "list": e.Devices(DeviceKind.Output); break;
                default: break; // the engine's own timer asks for the latency
            }
        }, TestContext.Current.CancellationToken);
        try
        {
            Assert.True(device.Entered.Wait(Soon, TestContext.Current.CancellationToken), "the device call was not made");
            var read = Task.Run(() =>
            {
                var peaks = new float[2];
                e.ReadLevels(peaks, out _, out float master);
                return (e.Clock, peaks[0], master);
            }, TestContext.Current.CancellationToken);
            Assert.True(await Task.WhenAny(read, Task.Delay(Soon, TestContext.Current.CancellationToken)) == read, "reading the levels and the clock waited for the device");

            var (clock, peak, masterPeak) = await read;
            if (call == "open") return; // opening has already reset the mixer
            Assert.Equal(new PlaybackClock(100, 3, 0, 0.01), clock);
            Assert.True(peak > 0 && masterPeak > 0, "the levels were lost");
        }
        finally
        {
            device.Release.Set();
            await stalled;
        }
    }

    [Fact]
    public async Task The_latency_of_a_device_the_OS_switched_to_reaches_the_clock()
    {
        var device = new FakeDevice();
        await using var e = Engine(device);
        e.Open(TwoStems);
        Assert.Equal(0.01, e.Clock.OutputLatencySeconds);
        Volatile.Write(ref device.Latency, 0.2);
        Assert.True(SpinWait.SpinUntil(() => e.Clock.OutputLatencySeconds == 0.2, Soon));
    }

    /// <summary>Flushes, renders and reopens on one thread while another reads: within a generation the frames only grow, and never come from another one.</summary>
    [Fact]
    public async Task The_clock_is_never_torn_or_backwards_while_the_engine_plays_flushes_and_reopens()
    {
        var device = new FakeDevice();
        await using var e = Engine(device);
        e.Open(TwoStems);
        using var done = new CancellationTokenSource();
        string? wrong = null;
        long reads = 0;
        var reader = Task.Run(() =>
        {
            uint generation = 0;
            long frames = 0;
            while (!done.IsCancellationRequested)
            {
                var c = e.Clock;
                e.ReadLevels(new float[2], out _, out _);
                reads++;
                // Generation g plays exactly g % 7 + 1 blocks of g % 50 + 1 frames, so a mix of two generations shows.
                long block = c.Generation % 50 + 1;
                if (c.FramesPlayed % block != 0 || c.FramesPlayed > block * (c.Generation % 7 + 1)) wrong ??= $"torn: {c}";
                if (c.Generation == generation && c.FramesPlayed < frames) wrong ??= $"backwards: {frames} then {c}";
                if (c.Generation < generation && c.Generation != 0) wrong ??= $"an old generation after {generation}: {c}";
                (generation, frames) = (c.Generation, c.FramesPlayed);
            }
        }, TestContext.Current.CancellationToken);

        for (uint g = 1; g <= 20_000; g++)
        {
            if (g % 500 == 0) e.Open(TwoStems);
            e.Flush(g);
            int block = (int)(g % 50 + 1);
            for (int i = 0; i <= g % 7; i++)
            {
                e.Write(new float[block * 4], g);
                e.RenderOffline(new float[block * 2]);
            }
        }
        done.Cancel();
        await reader;
        Assert.Null(wrong);
        Assert.True(reads > 100, "the reader never ran beside the engine");
    }

    [Fact]
    public async Task Reading_while_the_engine_is_disposed_answers_with_silence()
    {
        for (int i = 0; i < 200; i++)
        {
            var e = Engine(new FakeDevice());
            e.Open(TwoStems);
            using var started = new ManualResetEventSlim();
            var reader = Task.Run(() =>
            {
                for (int k = 0; k < 2000; k++)
                {
                    _ = e.Clock;
                    e.ReadLevels(new float[2], out _, out _);
                    started.Set();
                }
            }, TestContext.Current.CancellationToken);
            started.Wait(TestContext.Current.CancellationToken);
            e.Dispose();
            Assert.Equal(default, e.Clock);
            await reader;
        }
    }
}
