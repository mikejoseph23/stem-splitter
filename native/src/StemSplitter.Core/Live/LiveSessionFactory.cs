using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Audio;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Library;
using StemSplitter.Core.Platform;
using StemSplitter.Core.Player;
using StemSplitter.Core.Settings;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Live;

/// <summary>
/// Builds live sessions the way the app runs them: refuses on the CPU tier with the tier's sentence, fixes the delay
/// from the tier calibration, keeps the stems when the <c>live.keepStems</c> setting says so, and starts the session.
/// The host's capture commands (M17) call <see cref="Start"/> with a provider's stream, or <see cref="StartSimulated"/>
/// for <c>capture.start --simulate &lt;file&gt;</c>; then <see cref="StemPlayer.EnterLive"/> plays it.
/// </summary>
public sealed class LiveSessionFactory
{
    private readonly Func<IWindowModel> _model;
    private readonly ITierPolicySource _tier;
    private readonly TierCalibrationStore? _calibration;
    private readonly StemLibrary _library;
    private readonly SettingsStore _settings;
    private readonly IAudioDecoder _decoder;
    private readonly IClock _clock;
    private readonly LiveSessionOptions _options;
    private readonly ILoggerFactory _loggers;
    private readonly LiveSessionRecovery? _recovery;

    /// <summary>Builds the factory. <paramref name="model"/> is called when a session starts, so building the factory loads nothing.</summary>
    public LiveSessionFactory(
        Func<IWindowModel> model,
        ITierPolicySource tier,
        TierCalibrationStore? calibration,
        StemLibrary library,
        SettingsStore settings,
        IAudioDecoder decoder,
        IClock clock,
        LiveSessionOptions? options = null,
        ILoggerFactory? loggers = null,
        LiveSessionRecovery? recovery = null)
    {
        _recovery = recovery;
        _model = model;
        _tier = tier;
        _calibration = calibration;
        _library = library;
        _settings = settings;
        _decoder = decoder;
        _clock = clock;
        _options = options ?? new LiveSessionOptions();
        _loggers = loggers ?? NullLoggerFactory.Instance;
    }

    /// <summary>The delay a session would get with this model on this machine, from the saved calibration.</summary>
    public LiveDelayInfo DelayFor(ModelDescriptor model)
    {
        var saved = _calibration?.Read();
        if (saved is not null && (saved.Engine != model.EngineKind || saved.Model != model.Id)) saved = null;
        return LiveDelay.FromCalibration(saved, model);
    }

    /// <summary>
    /// Checks that a session could start now, before anything is opened or muted: the tier offers live capture and the
    /// model loads. Returns the model's descriptor.
    /// </summary>
    /// <exception cref="PlayerRefusedException">The machine's tier does not offer live capture; the message is the tier's reason.</exception>
    /// <exception cref="EngineException">The model cannot be loaded; the message says why.</exception>
    public ModelDescriptor EnsureReady()
    {
        var policy = _tier.Current;
        if (!policy.LiveCapture)
            throw new PlayerRefusedException(policy.LiveCaptureReason ?? CoreText.Get("Live.Unavailable"));
        return _model().Descriptor;
    }

    /// <summary>
    /// Starts a session on an open capture stream (the session takes ownership of it). <paramref name="keepStems"/>
    /// overrides the <c>live.keepStems</c> setting.
    /// </summary>
    /// <exception cref="PlayerRefusedException">The machine's tier does not offer live capture; the message is the tier's reason.</exception>
    public LiveSession Start(ICaptureStream stream, string sourceName, bool? keepStems = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var policy = _tier.Current;
        if (!policy.LiveCapture)
        {
            stream.Dispose();
            throw new PlayerRefusedException(policy.LiveCaptureReason ?? CoreText.Get("Live.Unavailable"));
        }

        IWindowModel model;
        try { model = _model(); }
        catch
        {
            stream.Dispose();
            throw;
        }
        var d = model.Descriptor;
        var delay = DelayFor(d);

        LiveKeep? keep = null;
        if (keepStems ?? _settings.KeepLiveStems)
        {
            string id = StemLibrary.NewCaptureTrackId(d.Id);
            string title = $"{sourceName} {_clock.UtcNow.ToLocalTime().ToString("yyyy-MM-dd HH.mm", CultureInfo.InvariantCulture)}";
            var meta = new LiveSessionMeta(title, d.Id, d.Sources.ToArray(), d.SampleRate);
            _recovery?.Claim(LiveSessionFolder.Prefix + id); // before the folder exists: the startup pass must not take it for a crash's
            keep = new LiveKeep(new LiveSessionFolder(_library.Root, id, d.Sources.Count, d.SampleRate, meta), _library, title);
        }

        var session = new LiveSession(stream, sourceName, model, delay, keep, _options, _loggers.CreateLogger<LiveSession>());
        try
        {
            session.Start();
        }
        catch
        {
            session.Dispose();
            throw;
        }
        return session;
    }

    /// <summary>
    /// <c>capture.start --simulate &lt;file&gt;</c>: decodes the file and plays it into a session as if it were being
    /// captured, at real time on this host's clock. The source is named after the file.
    /// </summary>
    public LiveSession StartSimulated(string path, SyntheticCaptureOptions? options = null, bool? keepStems = null, CancellationToken ct = default)
    {
        var wav = _decoder.Decode(path, ct);
        var interleaved = new float[checked((int)(wav.Length * wav.Channels))];
        for (int c = 0; c < wav.Channels; c++)
        {
            var channel = wav.Channel(c);
            for (int i = 0; i < channel.Length; i++) interleaved[i * wav.Channels + c] = channel[i];
        }
        var source = new SyntheticCaptureSource(interleaved, new AudioFormat(FfmpegDecoder.SampleRate, wav.Channels), _clock, options);
        return Start(source, FileNames.Stem(path), keepStems);
    }
}
