# Worker Summary: M16 Live Pipeline in the Core

## Status

Completed. Commit `b17ae7b`.

- Start: 2026-12-01 18:18
- End: 2026-12-01 18:49

## The live delay on this machine

**D = 8.495 s** (374,612 samples) with Core ML, from this machine's tier calibration: window 7.800 s + 2 × 0.097 s + 0.5 s. The 7.8 s window dominates (92 percent); compute is 0.19 s and the fixed margin 0.5 s. The session's own measured window p99 was 0.098 s (p50 0.078 s), so the calibration estimate holds. With the Python sidecar it is 8.596 s (window 0.148 s).

The calibration does not record a p99 window time (M5's `TierCalibration` keeps the warm 10 s chunk time only), so `LiveDelay.FromCalibration` uses the warm chunk time divided by its two windows. Recommendation: add `WindowP99Seconds` to `TierCalibration` (Hardware is M5's folder, so I did not change it). A forced tier (`STEM_TIER=gpu`, no timings) assumes a 0.5 s window, so D is 9.3 s.

## Items

- [x] **Resampler** (`Core/Dsp/Resampler.cs`): streaming Kaiser-windowed sinc (64 zero crossings, cutoff 0.95 of the lower Nyquist, about 100 dB stopband, 1024-point table with linear interpolation), any rate and channel count, zero phase like ffmpeg, exact passthrough at equal rates, and a `RatioAdjust` for drift. Golden files by `scripts/make_golden_resampler.py` (ffmpeg 8.1, `aresample=…:resampler=swr`), 1.4 MB in `native/golden/resampler/` with a README. SNR against ffmpeg: 48→44.1 kHz 102.9 / 88.0 dB (sweep / noise), 96→44.1 101.5 / 90.6, 32→44.1 103.5 / 81.6 (band 13.6 kHz, the 32 kHz signals' top), 44.1→48 103.2 / 101.5. All above 70 dB.
- [x] **IncrementalGrid** (`Core/Live/IncrementalGrid.cs`): window k runs when sample `k·stride + segment` arrives and releases `[k·stride, (k+1)·stride)`; only the previous window's overlap is kept; `Complete()` runs the short windows centered. A finite stream equals `GridSeparator` (mean 0, std 1) bit for bit for every tested length and push size, including the real 343,980 window.
- [x] **Normalization:** identity kept. Real file through the live path against the file path (Core ML, first 60 s of `test-tracks/1.m4a`): drums 63.5 dB, bass 68.4, other 66.8, vocals 66.3 (identical with the Python sidecar). All above 60 dB, so no trailing 30 s estimate.
- [x] **LiveSession** (`Core/Live/LiveSession.cs`): pump thread (capture → stereo → resampler → queue), worker thread (grid, model inline), ring of D + 2 s, `ILiveFeed` for the player. D fixed at start (`LiveDelay`), reported in `PlayerSnapshot.Live.DelaySeconds`.
- [x] **Late inference:** a sample not final when the player queues it reads as silence; late frames and late windows are counted (session stats and `Live.LateWindows`); later samples play on time; D never changes.
- [x] **Clock drift** (`Core/Live/DriftController.cs`): the player reports its playhead at the live edge; the fill level (captured less played) settles over 2 s, is averaged per second, and when it is more than 100 ms off, the resampler ratio changes (learned drift plus a 10 s catch-up push, capped at 2000 ppm). Every correction is logged. Simulated hour: ±100, +500 and −1000 ppm each need one correction, worst fill error 95 to 106 ms, learned drift within 3 ppm.
- [x] **SyntheticCaptureSource** (`Core/Live/SyntheticCaptureSource.cs`): plays audio as a device would on an injected clock, with drift (ppm), period size, seeded arrival jitter, and stop, loop or silence at the end.
- [x] **Session recording** (`Core/Live/LiveSessionFolder.cs`): with `live.keepStems` on, stems (int16 interleaved) and the mix (16-bit WAV) grow in `<library>/.live-<trackId>/` (dot folders are skipped by both libraries). Rewind and replay read the ring or that folder. Stop finalizes a `kind: "capture"`, `pinned: true` track with `source.wav` and peaks (streamed, equal to `PeaksCalculator` on the decode). Off: nothing is written.
- [x] **Mixer in live mode:** live mode reuses the player's mixer, gains, meters and engine; a test checks mute, gain, master, solo (mute wins) and post-fader meters sample for sample on the delayed stems.
- [x] **CPU tier refusal:** `LiveSessionFactory.Start` throws `PlayerRefusedException` with `TierPolicy.LiveCaptureReason`.
- [x] **Tests:** every listed case, plus the 48 kHz mono capture, the factory, the host registration and the simulate entry point (see Test status).

## Player hooks (Core/Player)

`StemPlayer.EnterLive(ILiveFeed)`, `ExitLive()`, `GoLive()`. In live mode Play, Pause and Seek work on the session timeline (sample 0 is the first captured sample). Without kept stems a rewind is refused with `StemPlayer.RewindNeedsKeptStems`, and Pause then Play returns to the live edge. Loading a file while live is refused ("Stop the live capture before opening a track."). The live output queue is `PlayerOptions.LiveQueuedSeconds` = 0.25 s, taken from D's 0.5 s margin.

## Files

New: `native/src/StemSplitter.Core/Dsp/Resampler.cs`, `native/src/StemSplitter.Core/Live/{IncrementalGrid,LiveDelay,DriftController,SyntheticCaptureSource,LiveSessionFolder,LiveSession,LiveSessionFactory}.cs`, `native/src/StemSplitter.Core/Player/{ILiveFeed,StemPlayer.Live}.cs`, `native/golden/resampler/**`, `scripts/make_golden_resampler.py`, `native/tests/StemSplitter.Core.Tests/Dsp/ResamplerTests.cs`, `native/tests/StemSplitter.Core.Tests/Live/*`.

Changed: `Core/Player/{StemPlayer,StemPlayer.Transport,StemPlayer.Feeder,StemPlayer.Load,PlayerSnapshot,TierPolicySource}.cs`, `Hosting/StemSplitterHost.Live.cs`, `tests/…/Player/SnapshotShapeTests.cs`.

Commit: `b17ae7b`.

## Test status

- `native/gate.sh fast` in the shared checkout, under the merge lock (with the other workers' uncommitted files present): **GREEN, 788 tests, 0 failed, 28 s**.
- Same gate in an isolated copy of HEAD (`74c32bb`) plus M16 only: GREEN, 696 tests, 30 s.
- New fast tests: 46 in `StemSplitter.Core.Tests.Live` and `Dsp.ResamplerTests` (the drift session test is the longest, about 4 s).
- Slow (`LiveSlowTests`, run directly, 2 passed): the real-file comparison above, and Python's `StemCache` opening a finalized session (list, info, pinned, kind, stems, and peaks from Python's own ffmpeg decode of `source.wav`). The Core ML run needs the shims built (`gate.sh` does it) and the M6 export in `native/artifacts/test-data`; without it the test uses the Python sidecar and says so.

## Notes for the orchestrator

- **M17 must keep the job worker off the model during a live session.** The live worker calls `IWindowModel.Infer` from its own thread; `GridSeparator` serializes only its own calls, and `JobManager` has no pause. Either pause separation while live (needs a JobManager change) or wrap the host's model in one shared gate. A file chunk queued in front of a live window would also eat into D's budget.
- **What M17 registers:** `capture.start --simulate <file>` calls `LiveSessionFactory.StartSimulated(path)` (decodes with the host's `IAudioDecoder`, plays at real time on `IClock`, source named after the file). Real captures call `LiveSessionFactory.Start(stream, displayName)`. Then `StemPlayer.EnterLive(session)`. `capture.stop` calls `player.ExitLive()`, then `session.Stop()` (returns the kept `TrackInfo`, or null), `session.Dispose()`, then reloads the previous file track. `LiveSession.Failed` (model error) and `CaptureChanged` are events M17 should surface.
- **For M21:** `PlayerLive` gained `SecondsCaptured`, `AtLiveEdge` and `LateWindows` (additive, with defaults). `SnapshotShapeTests` now allows exactly these three extra fields; M21 adds them to `ViewModels.State.LiveSnapshot` and makes that test an exact match again. `SecondsCaptured` moves without a change event, like the position.
- **Contract additions to record** (Player State, additive): "`live` also carries `secondsCaptured`, `atLiveEdge` and `lateWindows`. In live mode `position` and `duration` are on the session timeline (0 is the first captured sample; `duration` is the live edge)." Under Capture Seam: "A capture stream with one channel is copied to both; with more than two, the first two are used. Any rate is resampled to 44.1 kHz in the core."
- **Owner-visible choice:** a kept session's title is `<source> yyyy-MM-dd HH.mm` (local time).
- **Follow-up:** a crash during a kept session leaves a `.live-*` folder in the library root that nothing recovers or deletes. Both libraries ignore it, but it uses disk space. Suggest that M17 or M20 recover such folders at startup, or delete them.
- The plan's estimate of 8.5 to 9 s is confirmed by arithmetic on measured window times. M20 still measures it end to end.

## Review Materials

Review Materials: none (core only, no UI). To see the numbers yourself: `native/gate.sh slow`, or run `LiveSlowTests` directly.
