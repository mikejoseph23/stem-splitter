using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Library;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;

namespace StemSplitter.Core.Commands.Handlers;

/// <summary>
/// <c>doctor</c>: ffmpeg, the model and its engine, the hardware tier, the audio output, the library folder and the
/// control socket, each as one plain sentence with a fix when something is wrong. Nothing here loads the model or opens
/// a device.
/// </summary>
public sealed class DoctorHandler : CommandHandler<NoArgs, DoctorResult>
{
    private readonly IToolLocator _tools;
    private readonly WindowModelRegistry _registry;
    private readonly ModelStore _store;
    private readonly ITierPolicySource _tier;
    private readonly TierCalibrator _calibrator;
    private readonly Lazy<IAudioEngine> _audio;
    private readonly IAppPaths _paths;
    private readonly StemLibrary _library;
    private readonly Lazy<IControlStatus> _control;
    private readonly Lazy<IPlayer> _player;
    private readonly EngineLoadMonitor? _engine;

    public DoctorHandler(IToolLocator tools, WindowModelRegistry registry, ModelStore store, ITierPolicySource tier,
        TierCalibrator calibrator, Lazy<IAudioEngine> audio, IAppPaths paths, StemLibrary library, Lazy<IControlStatus> control, Lazy<IPlayer> player,
        EngineLoadMonitor? engine = null) : base(CommandNames.Doctor)
    {
        _engine = engine;
        _tools = tools;
        _registry = registry;
        _store = store;
        _tier = tier;
        _calibrator = calibrator;
        _audio = audio;
        _paths = paths;
        _library = library;
        _control = control;
        _player = player;
    }

    protected override async Task<DoctorResult> RunAsync(NoArgs args, CommandContext context)
    {
        const string modelId = DefaultManifest.DefaultModelId;
        var choice = await _registry.ChooseAsync(modelId, context.Ct).ConfigureAwait(false);
        var compute = ComputeOf(modelId, choice);
        var (model, engine) = await ModelCheckAsync(modelId, choice, compute, context.Ct).ConfigureAwait(false);
        var policy = _tier.Current;
        if (policy.Tier is null && choice is { Entry: { } entry, Capability.Supported: true })
        {
            // A process that has not loaded the model has no tier yet; the saved measurement for this engine and machine still answers.
            var descriptor = new ModelDescriptor(entry.Id, entry.Sources, entry.SampleRate, entry.Channels, entry.SegmentSamples, entry.Engine);
            policy = await _calibrator.CurrentPolicyAsync(descriptor, context.Ct).ConfigureAwait(false);
        }
        return new DoctorResult(
            policy.Tier ?? HardwareTier.Cpu,
            TierSentence(policy),
            engine,
            model,
            modelId,
            FFmpegCheck(),
            AudioCheck(),
            LibraryCheck(),
            SocketCheck(),
            // A process that has not built the player (a batch-only run) has played nothing; asking would load the model.
            _player.IsValueCreated ? _player.Value.Current.Underruns : 0,
            compute?.Units,
            compute?.Note);
    }

    /// <summary>
    /// Where the engine computes: the model loaded in this process when it is the one chosen, else the engine's note of
    /// its last load on this machine (nothing here loads the model).
    /// </summary>
    private EngineCompute? ComputeOf(string modelId, EngineChoice choice)
    {
        if (_engine?.Latest is { Stage: EngineLoadStage.Ready, Compute: { } loaded } latest
            && latest.ModelId == modelId && latest.EngineKind == choice.Entry?.Engine)
            return loaded;
        return _registry.LastCompute(choice);
    }

    private async Task<(DoctorCheck Check, string Engine)> ModelCheckAsync(string modelId, EngineChoice choice, EngineCompute? compute, CancellationToken ct)
    {
        string engine = choice.Entry?.Engine ?? "none";
        if (choice.Capability.Supported)
            return (new DoctorCheck(true, $"The {modelId} model is ready and runs on the {engine} engine{ComputeText(compute)}"), engine);

        string reason = choice.Capability.Reason ?? $"The {modelId} model cannot run here.";
        var statuses = await _store.ListAsync(ct).ConfigureAwait(false);
        bool notInstalled = statuses.Any(s => string.Equals(s.Entry.Id, modelId, StringComparison.Ordinal) && !s.Installed);
        return notInstalled
            ? (new DoctorCheck(false, reason, "Install the model, then try again.", $"stem-splitter models install {modelId}"), engine)
            : (new DoctorCheck(false, reason, "Fix that, then run doctor again."), engine);
    }

    private DoctorCheck FFmpegCheck()
    {
        var ffmpeg = _tools.FFmpeg;
        if (ffmpeg.Path is not null) return new DoctorCheck(true, $"ffmpeg is installed at {ffmpeg.Path}.");
        string? install = OperatingSystem.IsMacOS() ? "brew install ffmpeg" : OperatingSystem.IsWindows() ? "winget install --id Gyan.FFmpeg -e" : null;
        return new DoctorCheck(false, ffmpeg.Availability.Reason ?? "ffmpeg was not found.",
            "Install ffmpeg: it reads your music files and writes MP3s.", install);
    }

    private DoctorCheck AudioCheck()
    {
        var audio = _audio.Value;
        if (!audio.Output.Supported)
            return new DoctorCheck(false, audio.Output.Reason ?? "Audio output is not available here.", $"Check that an output device is connected and selected in {PlatformWording.SoundSettings(PlatformWording.Current)}.");
        try
        {
            var devices = audio.Devices(DeviceKind.Output);
            var def = devices.FirstOrDefault(d => d.IsDefault);
            return devices.Count == 0
                ? new DoctorCheck(false, "No audio output device was found.", "Connect speakers or headphones.")
                : new DoctorCheck(true, def is null
                    ? $"{devices.Count} audio output devices are available."
                    : $"Audio plays through {def.Name} ({devices.Count} output devices available).");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new DoctorCheck(false, $"The audio devices could not be listed: {ex.Message}", "Check the audio settings of this computer.");
        }
    }

    private DoctorCheck LibraryCheck()
    {
        try
        {
            int tracks = _library.List().Count;
            return new DoctorCheck(true, $"The library at {_paths.LibraryRoot} holds {tracks} {(tracks == 1 ? "track" : "tracks")}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DoctorCheck(false, $"The library folder {_paths.LibraryRoot} cannot be read: {ex.Message}", "Check the folder's permissions.");
        }
    }

    private DoctorCheck SocketCheck()
    {
        var control = _control.Value;
        return control.Listening
            ? new DoctorCheck(true, $"This process is listening for commands at {control.Endpoint}.")
            : new DoctorCheck(true, $"Commands can reach a running app or host through {control.Endpoint}. None is running in this process.");
    }

    /// <summary>" (directml).", or " (cpu)." and the note when there is one, or "." for the model sentence.</summary>
    private static string ComputeText(EngineCompute? compute) =>
        compute is null ? "." : compute.Note is null ? $" ({compute.Units})." : $" ({compute.Units}). {compute.Note}";

    /// <summary>The tier in one sentence a user can read.</summary>
    public static string TierSentence(TierPolicy policy) => policy.Tier switch
    {
        HardwareTier.Gpu => "This machine separates fast enough to play a track while it is still being split, and it can capture live audio.",
        HardwareTier.Cpu => policy.PlayWhileSplittingReason ?? "This machine is too slow to play while splitting: a track is split first and played when it is done.",
        _ => "This machine has not been measured yet. It is measured the first time a model is loaded.",
    };
}
