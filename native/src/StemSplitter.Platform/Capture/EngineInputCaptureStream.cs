using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Platform;

namespace StemSplitter.Platform.Capture;

/// <summary>
/// Capture from an input device through the audio engine (<see cref="IAudioEngine.ReadInput"/>): the engine's input tap
/// already delivers stereo frames at 44.1 kHz, converted from whatever the device runs at, so this stream only reads it and
/// watches for silence. The engine opens the device when the player switches to live mode (the capture controller asks the
/// player to hold that input open), so a read before then returns nothing.
/// </summary>
/// <remarks>
/// A microphone the OS refuses to deliver, or an input with nothing plugged in, gives exact zeros. After a few seconds of
/// them the stream raises <see cref="CaptureEventKind.SilenceSuspected"/> once, and again-says "audio is arriving" when it
/// stops. The check runs on a timer, not in <see cref="Read"/>, so an event handler never runs on the pump thread.
/// </remarks>
internal sealed class EngineInputCaptureStream : ICaptureStream
{
    private readonly IAudioEngine _audio;
    private readonly string _device;
    private readonly TimeSpan _silenceAfter;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private Timer? _timer;
    private long _lastNonzero;   // timestamp, via Interlocked
    private bool _silenceRaised;
    private bool _stopped;

    private readonly string? _silenceSentence;

    /// <summary>
    /// Builds the stream over <paramref name="audio"/> for the device named <paramref name="deviceName"/> (for sentences).
    /// <paramref name="silenceSentence"/> replaces the input device's sentence when only silence arrives (a monitor source
    /// is silent whenever nothing plays, which needs other words than a microphone does).
    /// </summary>
    public EngineInputCaptureStream(IAudioEngine audio, string deviceName, TimeSpan? silenceAfter = null, TimeProvider? time = null, ILogger? log = null,
        string? silenceSentence = null)
    {
        _audio = audio;
        _device = deviceName;
        _silenceSentence = silenceSentence;
        _silenceAfter = silenceAfter ?? TimeSpan.FromSeconds(5);
        _time = time ?? TimeProvider.System;
        _log = log ?? NullLogger.Instance;
    }

    /// <inheritdoc />
    public AudioFormat Format => new(44100, 2);

    /// <inheritdoc />
    public event Action<CaptureEvent>? Changed;

    /// <inheritdoc />
    public void Start()
    {
        if (!_audio.Monitoring.Supported)
            throw new InvalidOperationException(_audio.Monitoring.Reason ?? "Input devices are not available on this machine.");
        Interlocked.Exchange(ref _lastNonzero, _time.GetTimestamp());
        _stopped = false;
        _timer ??= new Timer(_ => Check(), null, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500));
    }

    /// <inheritdoc />
    public void Stop()
    {
        _stopped = true;
        _timer?.Dispose();
        _timer = null;
    }

    /// <inheritdoc />
    public int Read(Span<float> interleaved)
    {
        int want = interleaved.Length & ~1;
        if (want == 0) return 0;
        int got;
        try { got = _audio.ReadInput(interleaved[..want]); }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ObjectDisposedException)
        {
            return 0; // the engine is closing or reopening; the next read tries again
        }
        got = Math.Min(got * 2, want);
        for (int i = 0; i < got; i++)
        {
            if (interleaved[i] != 0f)
            {
                Interlocked.Exchange(ref _lastNonzero, _time.GetTimestamp());
                break;
            }
        }
        return got;
    }

    /// <summary>One look at how long the input has been silent. Called by the timer; tests call it directly.</summary>
    internal void Check()
    {
        if (_stopped) return;
        var silent = _time.GetElapsedTime(Interlocked.Read(ref _lastNonzero));
        if (silent >= _silenceAfter && !_silenceRaised)
        {
            _silenceRaised = true;
            Raise(CaptureEventKind.SilenceSuspected, _silenceSentence ?? (PlatformWording.Current == PlatformKind.Linux
                ? $"Only silence is arriving from {_device}. Check its cable, and that it is not muted or turned down in {MicrophoneSettings}."
                : $"Only silence is arriving from {_device}. Check its cable and level, and that Stem Splitter may use the microphone ({MicrophoneSettings})."));
        }
        else if (silent < _silenceAfter && _silenceRaised)
        {
            _silenceRaised = false;
            Raise(CaptureEventKind.FormatChanged, "Audio is arriving again.");
        }
    }

    private static string MicrophoneSettings => PlatformWording.Current switch
    {
        PlatformKind.Windows => "Windows Settings, Privacy & security, Microphone",
        PlatformKind.Linux => PlatformWording.SoundSettings(PlatformKind.Linux),
        _ => "System Settings, Privacy & Security, Microphone",
    };

    private void Raise(CaptureEventKind kind, string message)
    {
        try { Changed?.Invoke(new CaptureEvent(kind, message)); }
        catch (Exception ex) { _log.LogError(ex, "a capture event handler failed"); }
    }

    /// <inheritdoc />
    public void Dispose() => Stop();
}
