#pragma warning disable xUnit1051 // short tests on a manual clock: responsiveness to a cancelled test run is not worth a token on every call
using StemSplitter.Core.Platform;
using StemSplitter.Platform.Capture;

namespace StemSplitter.Platform.Tests;

/// <summary>Capture from an input device through the audio engine's input tap.</summary>
public class EngineInputCaptureStreamTests
{
    private readonly FakeAudioEngine _audio = new(new ManualClock());
    private readonly ManualTime _time = new();
    private readonly List<CaptureEvent> _events = new();

    private EngineInputCaptureStream Stream()
    {
        var s = new EngineInputCaptureStream(_audio, "Scarlett", TimeSpan.FromSeconds(5), _time);
        s.Changed += e => _events.Add(e);
        return s;
    }

    [Fact]
    public void Read_passes_the_engines_input_frames_through_as_stereo_44_1_kHz()
    {
        _audio.Open(new AudioEngineConfig(null, "fake-in", 1));
        _audio.PushInput(Enumerable.Repeat(0.25f, 8).ToArray());
        using var stream = Stream();
        stream.Start();

        var buffer = new float[20];
        Assert.Equal(8, stream.Read(buffer));
        Assert.All(buffer[..8], v => Assert.Equal(0.25f, v));
        Assert.Equal(0, stream.Read(buffer));
        Assert.Equal(new AudioFormat(44100, 2), stream.Format);
    }

    [Fact]
    public void Read_before_the_engine_has_the_input_open_returns_nothing()
    {
        using var stream = Stream();
        stream.Start();
        Assert.Equal(0, stream.Read(new float[64]));
    }

    [Fact]
    public void Five_seconds_of_exact_zeros_is_reported_once_and_cleared_when_sound_arrives()
    {
        _audio.Open(new AudioEngineConfig(null, "fake-in", 1));
        using var stream = Stream();
        stream.Start();

        _audio.PushInput(new float[64]);
        stream.Read(new float[64]);
        _time.Advance(TimeSpan.FromSeconds(4));
        stream.Check();
        Assert.Empty(_events);

        _time.Advance(TimeSpan.FromSeconds(2));
        stream.Check();
        stream.Check();
        var e = Assert.Single(_events);
        Assert.Equal(CaptureEventKind.SilenceSuspected, e.Kind);
        Assert.Contains("Scarlett", e.Message);
        // Where to look: the microphone privacy setting on macOS and Windows; Linux has none, only the sound settings.
        Assert.Contains(OperatingSystem.IsLinux() ? "sound settings" : "Microphone", e.Message);

        _audio.PushInput([0.1f, 0.1f]);
        stream.Read(new float[64]);
        stream.Check();
        Assert.Equal(2, _events.Count);
        Assert.Equal("Audio is arriving again.", _events[1].Message);
    }

    [Fact]
    public void A_monitor_source_reports_silence_in_its_own_words()
    {
        _audio.Open(new AudioEngineConfig(null, "fake-in", 1));
        using var stream = new EngineInputCaptureStream(_audio, "the system's sound", TimeSpan.FromSeconds(5), _time,
            silenceSentence: "Only silence is arriving from RDP Sink: nothing is playing there right now.");
        stream.Changed += e => _events.Add(e);
        stream.Start();

        _time.Advance(TimeSpan.FromSeconds(6));
        stream.Check();

        Assert.Equal("Only silence is arriving from RDP Sink: nothing is playing there right now.", Assert.Single(_events).Message);
    }

    [Fact]
    public void Starting_without_input_support_says_why()
    {
        var audio = new UnsupportedAudioEngine("Input devices cannot be used here.");
        var stream = new EngineInputCaptureStream(audio, "x");
        var ex = Assert.Throws<InvalidOperationException>(() => stream.Start());
        Assert.Equal("Input devices cannot be used here.", ex.Message);
    }
}
