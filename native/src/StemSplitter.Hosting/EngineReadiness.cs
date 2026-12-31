using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Engine;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Player;

namespace StemSplitter.Hosting;

/// <summary>
/// Loads the model and sets the hardware tier. The host does it at startup, so the first track starts at once, and a
/// finished model install does it again, so a host that started with no model begins to work without a restart.
/// A host built with fakes has no real clock to measure with, so it gets the GPU policy and measures nothing.
/// </summary>
public sealed class EngineReadiness : IEngineReadiness
{
    private readonly TierPolicyHolder _holder;
    private readonly TierCalibrator _calibrator;
    private readonly Func<IWindowModel> _model;
    private readonly bool _fakes;
    private readonly ILogger _log;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Builds the service. <paramref name="model"/> loads the model on first call and throws <see cref="EngineException"/> when it cannot.</summary>
    public EngineReadiness(TierPolicyHolder holder, TierCalibrator calibrator, Func<IWindowModel> model, bool fakes, ILogger<EngineReadiness>? logger = null)
    {
        _holder = holder;
        _calibrator = calibrator;
        _model = model;
        _fakes = fakes;
        _log = logger ?? NullLogger<EngineReadiness>.Instance;
    }

    /// <summary>Why the last attempt could not load a model (one sentence), or null when it loaded or none was made yet.</summary>
    public string? Problem { get; private set; }

    /// <inheritdoc />
    public string? LoadedEngine { get; private set; }

    /// <inheritdoc />
    public async Task EnsureAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_fakes)
            {
                _holder.Set(TierPolicyHolder.Gpu);
                LoadedEngine = _model().Descriptor.EngineKind; // the fake model is free; whether it can load is what a test of "no model" looks at
                Problem = null;
                return;
            }
            // Resolving the model loads it once; the job manager's separator shares the same instance.
            var model = await Task.Run(_model, ct).ConfigureAwait(false);
            LoadedEngine = model.Descriptor.EngineKind;
            var calibration = await _calibrator.EnsureAsync(model, ct).ConfigureAwait(false);
            _holder.Set(TierPolicy.From(calibration));
            Problem = null;
            _log.LogInformation("Engine ready: {Tier}", calibration.Tier);
        }
        catch (EngineException ex)
        {
            Problem = ex.Message;
            if (LoadedEngine is null) _holder.Set(ex.IsModelNotSetUp ? TierPolicy.NoModel : TierPolicy.Unmeasured);
            throw;
        }
        finally { _gate.Release(); }
    }
}
