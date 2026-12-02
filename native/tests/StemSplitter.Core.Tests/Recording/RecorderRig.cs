#pragma warning disable xUnit1051
using StemSplitter.Core.Platform;
using StemSplitter.Core.Recording;

namespace StemSplitter.Core.Tests.Recording;

/// <summary>
/// A fake engine on a manual clock with a recorder over it. The signals are multiples of 1/256 and the gains powers of
/// two, so every sum is exact in float and the recorded file can be compared to the expected mix sample for sample.
/// </summary>
internal sealed class RecorderRig : IDisposable
{
    public const int Rate = 44100;
    public const int Stems = 2;

    public RecorderRig(RecorderOptions? options = null, Func<string, Stream>? openFile = null, int stems = Stems)
    {
        Folder = Directory.CreateTempSubdirectory("rec").FullName;
        Clock = new ManualClock();
        Audio = new FakeAudioEngine(Clock, capacityFrames: 10 * Rate);
        StemCount = stems;
        Audio.Open(new AudioEngineConfig(null, "fake-in", stems));
        Audio.Start();
        var o = (options ?? new RecorderOptions()) with { Folder = Folder, RunThread = options?.RunThread ?? false, TimeZone = TimeZoneInfo.Utc, MinFreeBytes = 0 };
        Recorder = new Recorder(Audio, Clock, o, openFile: openFile);
    }

    public string Folder { get; }
    public ManualClock Clock { get; }
    public FakeAudioEngine Audio { get; }
    public Recorder Recorder { get; }
    public int StemCount { get; }

    /// <summary>Stem <paramref name="stem"/>, channel <paramref name="channel"/>, frame <paramref name="frame"/>: a multiple of 1/256 below 1/8.</summary>
    public static float StemValue(long frame, int stem, int channel) => (((frame * 7 + stem * 13 + channel * 3) % 64) - 32) / 256f;

    /// <summary>The input device's sample: a multiple of 1/128 below 1/4.</summary>
    public static float InputValue(long frame, int channel) => (((frame * 11 + channel * 5) % 64) - 32) / 128f;

    /// <summary>Queues <paramref name="count"/> frames of the stems starting at <paramref name="start"/>.</summary>
    public void QueueStems(long start, int count)
    {
        var data = new float[count * StemCount * 2];
        for (int f = 0; f < count; f++)
            for (int s = 0; s < StemCount; s++)
                for (int c = 0; c < 2; c++)
                    data[f * StemCount * 2 + s * 2 + c] = StemValue(start + f, s, c);
        Assert.Equal(count, Audio.Write(data, 0));
    }

    /// <summary>Pushes <paramref name="count"/> frames of the input device starting at <paramref name="start"/>.</summary>
    public void PushInput(long start, int count)
    {
        var data = new float[count * 2];
        for (int f = 0; f < count; f++)
            for (int c = 0; c < 2; c++)
                data[f * 2 + c] = InputValue(start + f, c);
        Audio.PushInput(data);
    }

    /// <summary>Lets <paramref name="frames"/> of device time pass.</summary>
    public void Play(long frames) => Clock.Advance(TimeSpan.FromTicks((long)Math.Round(frames * 10_000_000.0 / Rate)));

    /// <summary>The stems' contribution at the output for one channel of one frame: stems summed in order, at their gains, times master.</summary>
    public double Stem(long frame, int channel, float[] gains, float master)
    {
        float sum = 0;
        for (int s = 0; s < StemCount; s++) sum += StemValue(frame, s, channel) * gains[s];
        return sum * master;
    }

    public string[] Files() => Directory.GetFiles(Folder, "*.wav");

    public void Dispose()
    {
        Recorder.Dispose();
        try { Directory.Delete(Folder, recursive: true); } catch (IOException) { }
    }
}
