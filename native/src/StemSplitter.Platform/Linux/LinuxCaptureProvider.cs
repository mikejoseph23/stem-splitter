using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Live;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Settings;
using StemSplitter.Platform.Capture;

namespace StemSplitter.Platform.Linux;

/// <summary>
/// Capture on Linux, through PulseAudio (or PipeWire's Pulse server) and the shared audio engine.
/// <para><b>The whole system</b> is the monitor source of the default output device (<c>&lt;sink&gt;.monitor</c>): what
/// that device plays, read by the audio engine as its input device, the same path as a microphone. A monitor hears
/// everything the device plays, Stem Splitter's own output included, so the system cannot be captured while Stem Splitter
/// plays to that same device: the separated sound would be captured and separated again. Then
/// <see cref="Supports"/> says so and how to get round it (another output device for Stem Splitter).</para>
/// <para><b>Input devices</b> are every source the engine lists, monitors of other output devices included (PulseAudio
/// names them "Monitor of …"): playing an app to a device of its own and capturing that device's monitor is how one app is
/// captured on its own. The monitor of the device Stem Splitter plays to is left out, for the reason above.</para>
/// <para><b>One app</b> is not offered: PulseAudio can record one app's stream, but not keep the app from being heard,
/// and PipeWire's way of doing both means rewiring the user's audio graph. The original keeps playing for every kind.</para>
/// <para>Nothing needs a permission outside a Flatpak or Snap sandbox (<see cref="LinuxPermissions"/>).</para>
/// </summary>
public sealed class LinuxCaptureProvider : ICaptureProvider, ICaptureMuting, ICaptureThroughAudioEngine
{
    /// <summary>The suffix PulseAudio and PipeWire give a sink's monitor source.</summary>
    public const string MonitorSuffix = ".monitor";

    /// <summary>Why one app cannot be captured, as users and the commands read it.</summary>
    public const string AppReason =
        "Capturing a single app is not available on Linux. Capture the system's sound instead, or play the app to an output device of its own and capture that device's monitor (\"Monitor of …\") as an input device.";

    /// <summary>Why the system cannot be captured when the audio system has no monitor sources (ALSA without PulseAudio).</summary>
    public const string NoMonitorReason =
        "The system's sound cannot be captured here: it needs PulseAudio or PipeWire, whose monitor sources carry what each output device plays.";

    private readonly IAudioEngine _audio;
    private readonly Func<string?> _chosenOutput;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger _log;

    /// <summary>Builds the provider over the app's audio engine; <paramref name="settings"/> says which output device the player uses.</summary>
    public LinuxCaptureProvider(IAudioEngine audio, SettingsStore settings, ILoggerFactory? loggers = null)
        : this(audio, () => settings.OutputDevice, loggers)
    {
    }

    /// <summary>For tests: <paramref name="chosenOutput"/> is the output device the player was told to use (null: the default).</summary>
    internal LinuxCaptureProvider(IAudioEngine audio, Func<string?> chosenOutput, ILoggerFactory? loggers = null)
    {
        _audio = audio;
        _chosenOutput = chosenOutput;
        _loggers = loggers ?? NullLoggerFactory.Instance;
        _log = _loggers.CreateLogger<LinuxCaptureProvider>();
    }

    /// <summary>The sentence when the system's sound plays through the device Stem Splitter plays to.</summary>
    public static string FeedbackReason(string deviceName) =>
        $"Stem Splitter plays through {deviceName}, the device whose sound it would capture, so it would capture its own separated sound again. Choose another output device for Stem Splitter in Settings, then capture the system again.";

    /// <inheritdoc />
    public Capability Supports(CaptureKind kind) => kind switch
    {
        CaptureKind.App => Capability.No(AppReason),
        CaptureKind.InputDevice => _audio.Monitoring,
        _ => Look().System,
    };

    /// <inheritdoc />
    public Task<IReadOnlyList<CaptureTarget>> ListTargetsAsync() => Task.Run<IReadOnlyList<CaptureTarget>>(() =>
    {
        var targets = new List<CaptureTarget>();
        if (!_audio.Monitoring.Supported) return targets;
        var look = Look();
        if (look.System.Supported) targets.Add(new CaptureTarget(CaptureKind.System, look.SystemMonitor!.Id, "System"));
        targets.AddRange(look.Inputs
            .Where(d => !IsMonitorOf(d.Id, look.Output?.Id))
            .Select(d => new CaptureTarget(CaptureKind.InputDevice, d.Id, d.Name)));
        return targets;
    });

    /// <inheritdoc />
    public Task<PermissionState> CheckPermissionAsync(CaptureKind kind) =>
        Task.FromResult(Supports(kind).Supported ? PermissionState.Granted : PermissionState.Unsupported);

    /// <inheritdoc />
    /// <exception cref="NotSupportedException">This kind of capture does not work here.</exception>
    /// <exception cref="InvalidOperationException">The source is what Stem Splitter itself plays to.</exception>
    public ICaptureStream Open(CaptureTarget target, CaptureOptions options)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(options);
        var support = Supports(target.Kind);
        if (!support.Supported) throw new NotSupportedException(support.Reason);

        var look = Look();
        if (look.Output is { } output && IsMonitorOf(target.Id, output.Id))
            throw new InvalidOperationException(FeedbackReason(output.Name));
        bool monitor = target.Id.EndsWith(MonitorSuffix, StringComparison.Ordinal);
        string name = target.Kind == CaptureKind.System ? "the system's sound" : target.DisplayName;
        string? silence = monitor
            ? $"Only silence is arriving from {(target.Kind == CaptureKind.System ? look.SystemOutputName ?? "the output device" : target.DisplayName)}: nothing is playing there right now."
            : null;
        _log.LogInformation("capturing {Target} through the audio engine's input {Id}", target.DisplayName, target.Id);
        return new EngineInputCaptureStream(_audio, name, log: _loggers.CreateLogger<EngineInputCaptureStream>(), silenceSentence: silence);
    }

    /// <summary>Nothing is silenced on Linux: the original keeps playing for every kind of source.</summary>
    public bool SilencesSource(CaptureKind kind) => false;

    /// <summary>The system and input devices are both the audio engine's input; one app is not captured at all.</summary>
    public bool ReadsThroughAudioEngine(CaptureKind kind) => kind is CaptureKind.System or CaptureKind.InputDevice;

    /// <summary>True when <paramref name="sourceId"/> is the monitor of the sink <paramref name="sinkId"/>.</summary>
    internal static bool IsMonitorOf(string sourceId, string? sinkId) =>
        sinkId is { Length: > 0 } && string.Equals(sourceId, sinkId + MonitorSuffix, StringComparison.Ordinal);

    /// <summary>What the devices say right now: the player's output, the system's monitor and whether it can be captured.</summary>
    private sealed record Devices(AudioDevice? Output, AudioDevice? SystemMonitor, string? SystemOutputName, IReadOnlyList<AudioDevice> Inputs, Capability System);

    private Devices Look()
    {
        if (!_audio.Monitoring.Supported) return new Devices(null, null, null, [], _audio.Monitoring);
        IReadOnlyList<AudioDevice> outputs, inputs;
        try
        {
            outputs = _audio.Devices(DeviceKind.Output);
            inputs = _audio.Devices(DeviceKind.Input);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or DllNotFoundException)
        {
            _log.LogWarning(ex, "the audio devices could not be listed");
            return new Devices(null, null, null, [], Capability.No($"The audio devices could not be listed: {ex.Message}"));
        }

        var systemOutput = outputs.FirstOrDefault(d => d.IsDefault);
        // The player opens the chosen device when it still exists, else the default (StemPlayer.Engine).
        var chosen = _chosenOutput();
        var output = (chosen is null ? null : outputs.FirstOrDefault(d => d.Id == chosen)) ?? systemOutput;

        var monitor = systemOutput is null ? null : inputs.FirstOrDefault(d => IsMonitorOf(d.Id, systemOutput.Id));
        monitor ??= inputs.FirstOrDefault(d => d.Id.EndsWith(MonitorSuffix, StringComparison.Ordinal));
        string? monitoredName = monitor is null ? null
            : outputs.FirstOrDefault(d => IsMonitorOf(monitor.Id, d.Id))?.Name ?? systemOutput?.Name;

        Capability system = monitor is null ? Capability.No(NoMonitorReason)
            : output is not null && IsMonitorOf(monitor.Id, output.Id) ? Capability.No(FeedbackReason(output.Name))
            : Capability.Yes;
        return new Devices(output, monitor, monitoredName, inputs, system);
    }
}
