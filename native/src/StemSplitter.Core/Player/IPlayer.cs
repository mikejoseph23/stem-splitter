namespace StemSplitter.Core.Player;

/// <summary>
/// The player the commands, the view models and the control channel drive: load a track, transport, mixer, and the
/// state to show. Everything here may be called from any thread. Changes the caller cannot carry out throw
/// <see cref="PlayerRefusedException"/> with a sentence a user can read; the command bus turns it into an error result.
/// </summary>
public interface IPlayer
{
    /// <summary>The latest snapshot. Never blocks. <see cref="PlayerSnapshot.Position"/> moves while playing.</summary>
    PlayerSnapshot Current { get; }

    /// <summary>Raised on any thread when anything but the position changes. The argument is the new snapshot.</summary>
    event Action<PlayerSnapshot>? Changed;

    /// <summary>
    /// Reads the latest peak levels (linear): one per stem in snapshot order (post-fader, pre-master), the monitor input,
    /// the master output. Cheap enough to poll every frame; each reading resets the peaks, so only one reader should poll.
    /// </summary>
    void ReadLevels(Span<float> stemPeaks, out float monitorPeak, out float masterPeak);

    /// <summary>
    /// Opens an audio file: stops what is playing, registers the file with the job manager (which decodes it and starts
    /// separating it) and leaves the new track paused at 0. Playback never starts by itself. Returns null when a later
    /// load took over. A failure also puts the player in <see cref="PlayerStatus.Error"/> and is rethrown.
    /// </summary>
    Task<PlayerTrack?> LoadFileAsync(string path, string? title = null, CancellationToken ct = default);

    /// <summary>Opens a track that is already in the library, as <see cref="LoadFileAsync"/> does for a file.</summary>
    Task<PlayerTrack?> LoadTrackAsync(string trackId, CancellationToken ct = default);

    /// <summary>
    /// Starts playing from the playhead; from the top when it is at the end. Waits (<see cref="PlayerStatus.Buffering"/>)
    /// when the chunk is not separated yet.
    /// </summary>
    /// <exception cref="PlayerRefusedException">There is no track, the track failed, the audio device is lost or missing, or the machine is on the CPU tier and the track is still splitting.</exception>
    void Play();

    /// <summary>Pauses. Does nothing unless playing or buffering.</summary>
    void Pause();

    /// <summary>Moves the playhead (seconds, clamped to the track). Keeps playing if it was.</summary>
    void Seek(double seconds);

    /// <summary>
    /// Sets the A/B loop (seconds, clamped to the track) and turns it on. Given only a start or only an end, the other
    /// end is kept when it still makes a loop, otherwise it is the track's end or start. Playback that reaches the end goes
    /// back to the start without a gap; a run that starts after the end plays on past it. The ends given snap to the
    /// nearest beat or bar start where the beat grid is trusted: <paramref name="snap"/>, or the <c>loop.snap</c> setting
    /// when null.
    /// </summary>
    /// <exception cref="PlayerRefusedException">No track, a live session, neither end given, or the loop is too short.</exception>
    void SetLoop(double? startSeconds, double? endSeconds, LoopSnap? snap = null);

    /// <summary>
    /// Sets a loop of <paramref name="count"/> bars (1 to <see cref="Tempo.BeatSnap.MaxBars"/>) of the grid's real beats
    /// and turns it on: from the bar start at or before <paramref name="fromSeconds"/> (the playhead when null), or from
    /// the beat when the <c>loop.snap</c> setting is <c>beat</c>.
    /// </summary>
    /// <exception cref="PlayerRefusedException">No track, a live session, a count out of range, no trusted beat grid there, or not that many beats after it.</exception>
    void SetLoopBars(int count, double? fromSeconds = null);

    /// <summary>Moves the loop back or forward by its own length: in beats when it sits on the grid, in seconds otherwise.</summary>
    /// <exception cref="PlayerRefusedException">No track, a live session, or no loop is set.</exception>
    void ShiftLoop(bool forward);

    /// <summary>Halves or doubles the loop, keeping its start; it stays on the grid when it was on it.</summary>
    /// <exception cref="PlayerRefusedException">No track, a live session, no loop is set, or the loop would be too short.</exception>
    void ScaleLoop(bool doubled);

    /// <summary>Turns the loop on or off; it stays set either way.</summary>
    /// <exception cref="PlayerRefusedException">No track, a live session, or no loop is set.</exception>
    void SetLoopOn(bool on);

    /// <summary>Removes the loop.</summary>
    /// <exception cref="PlayerRefusedException">No track, or a live session.</exception>
    void ClearLoop();

    /// <summary>
    /// Changes the count-in (any argument may be left out): on or off, the clicks before the music (1 to 16), a tempo for
    /// the open track (30 to 300 bpm, the song's tempo; kept in the settings file, it overrides the detected tempo until
    /// <see cref="ClearTempo"/>), and whether play starts from a loop's start. The next play counts in; one already
    /// running is not changed.
    /// </summary>
    /// <exception cref="PlayerRefusedException">A live session, or a value out of range.</exception>
    void SetCountIn(bool? on, int? beats, double? bpm, bool? fromLoopStart);

    /// <summary>
    /// Forgets every correction of the open track's tempo and grid (tapped or typed tempo, half or double, nudge, bar
    /// start, beats per bar), so the grid and the count-in use the detected ones again.
    /// </summary>
    /// <exception cref="PlayerRefusedException">A live session, or no track is open.</exception>
    void ClearTempo();

    /// <summary>
    /// Corrects the open track's tempo and beat grid (any field of <paramref name="change"/> may be left out): a manual
    /// tempo with a phase, half or double, a nudge, where a bar starts, beats per bar. Kept for the track in the settings
    /// file; the count-in clicks on the corrected grid from the next play.
    /// </summary>
    /// <exception cref="PlayerRefusedException">A live session, no track, nothing given, a value out of range, or a bar start with no beats yet.</exception>
    void SetTempo(TempoChange change);

    /// <summary>The open track's tempo block and the beat grid in effect (the beats, the bars, where it is trusted).</summary>
    /// <exception cref="PlayerRefusedException">A live session, or no track is open.</exception>
    PlayerTempoGrid ReadTempoGrid();

    /// <summary>Sets a stem's fader (dB, clamped to the fader range).</summary>
    void SetStemGain(string stem, double db);

    /// <summary>Mutes or unmutes a stem.</summary>
    void SetStemMute(string stem, bool on);

    /// <summary>Solos or unsolos a stem.</summary>
    void SetStemSolo(string stem, bool on);

    /// <summary>Sets the master fader (dB, clamped).</summary>
    void SetMasterGain(double db);

    /// <summary>
    /// Soft solo: how loud the stems that are not soloed play while any stem is soloed, in dB under their own fader,
    /// -60 (off: silent, a plain solo) to 0 (clamped). Kept in the settings file; <see cref="ResetMixer"/> leaves it.
    /// </summary>
    void SetSoloOthers(double db);

    /// <summary>
    /// Plays slower or faster without changing the pitch: a ratio from <see cref="PlaybackSpeed.Min"/> to
    /// <see cref="PlaybackSpeed.Max"/> on a <see cref="PlaybackSpeed.Step"/>. Takes effect at once, playing or not, and
    /// stays for the next track. The playhead stays in seconds of the track. A speed set this way stops the speed trainer.
    /// </summary>
    /// <exception cref="PlayerRefusedException">Live mode, a speed off the steps or out of range, or no time stretcher here.</exception>
    void SetSpeed(double speed);

    /// <summary>
    /// Starts the speed trainer on the loop (<see cref="TrainerChange.On"/>), or only saves its rules: the values given
    /// replace the saved ones, and the result is saved. Starting sets the start speed at once and counts passes from the
    /// next time the loop's start is heard; every <see cref="SpeedTrainerPlan.Every"/> passes the speed steps towards the
    /// target, where it stays (done). It stops, leaving the speed where it is, when the loop is turned off or cleared, a
    /// track is opened, a live session starts, or the speed is set by hand; pausing keeps the count, and moving a loop
    /// edge keeps it running.
    /// </summary>
    /// <exception cref="PlayerRefusedException">Live mode, no track, a value out of range, no loop that is on, or no time stretcher here.</exception>
    void SetTrainer(TrainerChange change);

    /// <summary>Stops the speed trainer and leaves the speed where it is.</summary>
    /// <exception cref="PlayerRefusedException">Live mode.</exception>
    void StopTrainer();

    /// <summary>
    /// Shifts the pitch by whole semitones without changing the tempo: <see cref="PlaybackTranspose.Min"/> to
    /// <see cref="PlaybackTranspose.Max"/>, 0 for none. Applies to the whole stem mix (faders, mutes and solos are
    /// unaffected) at any speed; the count-in's clicks are not transposed. Takes effect at once, playing or not, and stays
    /// for the next track, as the speed does.
    /// </summary>
    /// <exception cref="PlayerRefusedException">Live mode, a transpose out of range, or no time stretcher here.</exception>
    void SetTranspose(int semitones);

    /// <summary>Every fader to 0 dB, no mutes, no solos, master to 0 dB.</summary>
    void ResetMixer();

    /// <summary>Clears every mute and solo and leaves the faders alone (the <c>0</c> key).</summary>
    void ClearMutesAndSolos();

    /// <summary>
    /// Chooses the output device (an id from the audio engine's device list, or null for the system default), saves the
    /// choice, and clears a lost-device refusal. A track that was playing stays paused at its position.
    /// </summary>
    /// <exception cref="PlayerRefusedException">The device cannot be opened.</exception>
    void SetOutputDevice(string? deviceId);
}

/// <summary>The player cannot do what was asked, for a reason the user can act on.</summary>
public sealed class PlayerRefusedException : Exception
{
    /// <summary>Builds the exception with the sentence to show.</summary>
    public PlayerRefusedException(string message, Exception? inner = null) : base(message, inner) { }
}
