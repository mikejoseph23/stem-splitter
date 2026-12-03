using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Library;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Localization;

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
            return (new DoctorCheck(true, ModelReady(modelId, engine, compute)), engine);

        string reason = choice.Capability.Reason ?? CoreText.Format("Doctor.ModelCannotRun", modelId);
        var statuses = await _store.ListAsync(ct).ConfigureAwait(false);
        bool notInstalled = statuses.Any(s => string.Equals(s.Entry.Id, modelId, StringComparison.Ordinal) && !s.Installed);
        return notInstalled
            ? (new DoctorCheck(false, reason, CoreText.Get("Doctor.ModelInstallFix"), $"stem-splitter models install {modelId}"), engine)
            : (new DoctorCheck(false, reason, CoreText.Get("Doctor.FixThenRunAgain")), engine);
    }

    private DoctorCheck FFmpegCheck()
    {
        var ffmpeg = _tools.FFmpeg;
        if (ffmpeg.Path is not null) return new DoctorCheck(true, CoreText.Format("Doctor.FfmpegInstalled", ffmpeg.Path));
        string? install = OperatingSystem.IsMacOS() ? "brew install ffmpeg" : OperatingSystem.IsWindows() ? "winget install --id Gyan.FFmpeg -e" : null;
        return new DoctorCheck(false, ffmpeg.Availability.Reason ?? CoreText.Get("Doctor.FfmpegNotFound"),
            CoreText.Get("Doctor.FfmpegInstallFix"), install);
    }

    private DoctorCheck AudioCheck()
    {
        var audio = _audio.Value;
        if (!audio.Output.Supported)
            return new DoctorCheck(false, audio.Output.Reason ?? CoreText.Get("Doctor.AudioUnavailable"),
                CoreText.Format("Doctor.AudioOutputFix", PlatformWording.SoundSettings(PlatformWording.Current)));
        try
        {
            var devices = audio.Devices(DeviceKind.Output);
            var def = devices.FirstOrDefault(d => d.IsDefault);
            return devices.Count == 0
                ? new DoctorCheck(false, CoreText.Get("Doctor.NoOutputDevice"), CoreText.Get("Doctor.NoOutputDeviceFix"))
                : new DoctorCheck(true, def is null
                    ? CoreText.Format("Doctor.OutputDevicesAvailable", devices.Count)
                    : CoreText.Format("Doctor.AudioPlaysThrough", def.Name, devices.Count));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new DoctorCheck(false, CoreText.Format("Doctor.DevicesNotListed", ex.Message), CoreText.Get("Doctor.DevicesNotListedFix"));
        }
    }

    private DoctorCheck LibraryCheck()
    {
        try
        {
            int tracks = _library.List().Count;
            return new DoctorCheck(true, CoreText.Format(tracks == 1 ? "Doctor.Library.One" : "Doctor.Library.Other", tracks, _paths.LibraryRoot));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DoctorCheck(false, CoreText.Format("Doctor.LibraryUnreadable", _paths.LibraryRoot, ex.Message), CoreText.Get("Doctor.LibraryUnreadableFix"));
        }
    }

    private DoctorCheck SocketCheck()
    {
        var control = _control.Value;
        return control.Listening
            ? new DoctorCheck(true, CoreText.Format("Doctor.SocketListening", control.Endpoint))
            : new DoctorCheck(true, CoreText.Format("Doctor.SocketNotListening", control.Endpoint));
    }

    /// <summary>The model sentence: with where it computes (" (directml)."), and the note when there is one.</summary>
    private static string ModelReady(string modelId, string engine, EngineCompute? compute) =>
        compute is null ? CoreText.Format("Doctor.ModelReady", modelId, engine)
        : compute.Note is null ? CoreText.Format("Doctor.ModelReadyOn", modelId, engine, compute.Units)
        : CoreText.Format("Doctor.ModelReadyOnWithNote", modelId, engine, compute.Units, compute.Note);

    /// <summary>The tier in one sentence a user can read.</summary>
    public static string TierSentence(TierPolicy policy) => policy.Tier switch
    {
        HardwareTier.Gpu => CoreText.Get("Doctor.Tier.Gpu"),
        HardwareTier.Cpu => policy.PlayWhileSplittingReason ?? CoreText.Get("Doctor.Tier.Cpu"),
        _ => CoreText.Get("Doctor.Tier.Unmeasured"),
    };
}
