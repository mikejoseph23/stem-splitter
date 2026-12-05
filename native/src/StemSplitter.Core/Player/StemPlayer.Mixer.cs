using Microsoft.Extensions.Logging;
using StemSplitter.Core.Mixer;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Player;

public sealed partial class StemPlayer
{
    // The mixer is global and last-used: every change is merged into the saved state by stem name (so a stem this track
    // does not have keeps its setting) and written to settings.json, and a track loaded later restores it by name.

    /// <inheritdoc />
    public void SetStemGain(string stem, double db) =>
        ChangeStem(stem, s => s with { GainDb = MixerLogic.ClampDb(db) });

    /// <inheritdoc />
    public void SetStemMute(string stem, bool on) => ChangeStem(stem, s => s with { Mute = on });

    /// <inheritdoc />
    public void SetStemSolo(string stem, bool on) => ChangeStem(stem, s => s with { Solo = on });

    /// <inheritdoc />
    public void SetMasterGain(double db)
    {
        (PlayerSnapshot, long) published;
        lock (_gate)
        {
            ThrowIfDisposed();
            _masterDb = MixerLogic.ClampDb(db);
            MixerChangedLocked();
            published = PublishLocked();
        }
        Raise(published);
    }

    /// <inheritdoc />
    public void SetSoloOthers(double db)
    {
        (PlayerSnapshot, long) published;
        lock (_gate)
        {
            ThrowIfDisposed();
            _soloOthersDb = MixerLogic.ClampSoloOthersDb(db);
            _settings.SoloOthersDb = _soloOthersDb;
            ApplyGainsLocked();
            published = PublishLocked();
        }
        Raise(published);
    }

    /// <inheritdoc />
    public void ResetMixer()
    {
        (PlayerSnapshot, long) published;
        lock (_gate)
        {
            ThrowIfDisposed();
            for (int i = 0; i < _stems.Length; i++) _stems[i] = MixerStem.Default(_stems[i].Name);
            _masterDb = 0;
            MixerChangedLocked();
            published = PublishLocked();
        }
        Raise(published);
    }

    /// <inheritdoc />
    public void ClearMutesAndSolos()
    {
        (PlayerSnapshot, long) published;
        lock (_gate)
        {
            ThrowIfDisposed();
            for (int i = 0; i < _stems.Length; i++) _stems[i] = _stems[i] with { Mute = false, Solo = false };
            MixerChangedLocked();
            published = PublishLocked();
        }
        Raise(published);
    }

    private void ChangeStem(string name, Func<MixerStem, MixerStem> change)
    {
        (PlayerSnapshot, long) published;
        lock (_gate)
        {
            ThrowIfDisposed();
            int i = Array.FindIndex(_stems, s => string.Equals(s.Name, name, StringComparison.Ordinal));
            if (i < 0)
            {
                throw new PlayerRefusedException(_info is null
                    ? CoreText.Get("Player.OpenTrackFirst")
                    : CoreText.Format("Player.NoSuchStem", name, string.Join(", ", _sources)));
            }
            _stems[i] = change(_stems[i]);
            MixerChangedLocked();
            published = PublishLocked();
        }
        Raise(published);
    }

    private void MixerChangedLocked()
    {
        ApplyGainsLocked();
        _savedMixer = MixerLogic.MergeMix(_savedMixer, _stems, _masterDb);
        _settings.SaveMixer(_savedMixer);
    }

    // ----------------------------------------------------------------------------------------- shutdown

    /// <summary>
    /// Stops playing, stops the feeder thread, closes the audio device and lets go of the job subscription. Safe to
    /// call more than once. Settings are the settings store's to flush.
    /// </summary>
    public void Dispose()
    {
        Thread? feeder;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _stopFeeder = true;
            feeder = _feeder;
        }
        try { _wake.Release(); }
        catch (SemaphoreFullException) { }
        if (feeder is not null && feeder != Thread.CurrentThread) feeder.Join(TimeSpan.FromSeconds(5));

        lock (_gate)
        {
            _pos = PositionLocked();
            StopRunLocked();
            try { _audio.Close(); }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { _log.LogDebug(ex, "close failed"); }
            _engineOpen = false;
            _jobSubscription?.Dispose();
            _jobSubscription = null;
            StopTempoLocked();
        }
        _audio.StatusChanged -= OnEngineStatus;
        _tier.Changed -= OnTierChanged;
        _wake.Dispose();
    }
}
