using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Recording;
using StemSplitter.Platform.Audio;

namespace StemSplitter.Hosting;

public sealed partial class StemSplitterHost
{
    // M18: input monitoring and recording. Called from RegisterCommands, next to the handlers that use them.
    // Register here and nowhere else. Constructor injection only.
    private static void RegisterRecording(IServiceCollection services, HostOptions options, PlatformKind os)
    {
        // Monitoring: the permission gate in front of the player's monitor state.
        services.AddSingleton(sp => new InputMonitor(
            sp.GetRequiredService<StemPlayer>(),
            sp.GetRequiredService<IPermissions>(),
            sp.GetRequiredService<ILogger<InputMonitor>>()));
        services.AddSingleton<IMonitorControl>(sp => sp.GetRequiredService<InputMonitor>());

        // What the audio path adds between a sound and its recording: the shim's own numbers when this is its engine.
        services.AddSingleton<ILatencySource>(sp => sp.GetRequiredService<IAudioEngine>() is MiniAudioEngine engine
            ? new MiniAudioLatencySource(engine)
            : new ClockLatencySource(sp.GetRequiredService<IAudioEngine>()));

        // Recording: a WAV writer fed from the post-master tap, and the service that names the file and publishes state.
        services.AddSingleton(sp => new Recorder(
            sp.GetRequiredService<IAudioEngine>(),
            sp.GetRequiredService<IClock>(),
            new RecorderOptions { Folder = options.RecordingsRoot ?? sp.GetRequiredService<IAppPaths>().RecordingsRoot },
            sp.GetRequiredService<ILogger<Recorder>>()));
        services.AddSingleton(sp => new Mp3Converter(sp.GetRequiredService<IToolLocator>(), sp.GetRequiredService<IProcessRunner>()));
        services.AddSingleton(sp => new RecordingService(
            sp.GetRequiredService<StemPlayer>(),
            sp.GetRequiredService<Recorder>(),
            sp.GetRequiredService<ILatencySource>(),
            sp.GetRequiredService<Mp3Converter>(),
            sp.GetRequiredService<IShellIntegration>(),
            sp.GetRequiredService<ILogger<RecordingService>>()));
        services.AddSingleton<IRecordingControl>(sp => sp.GetRequiredService<RecordingService>());
    }

    /// <summary>Reads the shim's device numbers: the output latency, the input buffer, and the monitor ring's fill when the input is a second device.</summary>
    private sealed class MiniAudioLatencySource : ILatencySource
    {
        private readonly MiniAudioEngine _engine;

        public MiniAudioLatencySource(MiniAudioEngine engine) => _engine = engine;

        public LatencyReport Read()
        {
            var s = _engine.Stats;
            double input = s.InputDeviceSampleRate > 0 ? s.InputDevicePeriodFrames / s.InputDeviceSampleRate : 0;
            bool shared = s.Duplex || s.InputDeviceSampleRate <= 0;
            return new LatencyReport(s.OutputLatencySeconds, input, shared ? 0 : s.MonitorFillSeconds, shared);
        }
    }
}
