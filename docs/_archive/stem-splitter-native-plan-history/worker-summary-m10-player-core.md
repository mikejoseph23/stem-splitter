# Worker Summary: M10 Player Core and Host

**Status:** Completed

**Start:** 2026-12-01 17:50  **End:** 2026-12-01 18:16 (26 min)

**Commit:** `fa498a8` (develop, not pushed). Merge lock taken at 18:15 and released straight after the commit (no wait).

## Checklist

All items done.

- [x] `MixerLogic` (`Core/Mixer/MixerLogic.cs`): dB clamp, dB to gain, audible flags, resolve gains, restore and merge by stem name, plus `SecondsToSample` and `ChunkIndexAt` (the player uses them). JavaScript's `Number()` coercion is reproduced so malformed saved state behaves the same.
- [x] `scripts/make_golden_mixer.mjs` writes `native/golden/mixer/*.json` (8 files, 319 cases, about 180 KB, committed); `--check` regenerates in memory and compares. The C# tests (`MixerLogicTests`) run every case. `db-to-gain` and `resolve-gains` compare at relative 1e-12 (V8 and libm round `10 ** x` differently in the last bit); everything else is exact. Documented in `native/golden/README.md`.
- [x] `StemPlayer : IPlayer` (`Core/Player/`): load, play, pause, seek, feeder thread keeping about 1 s queued, position = audio clock less output latency (exact in samples, `PositionSamples` in the snapshot).
- [x] Buffering: asks `JobManager.SetPriority` for the missing chunk at once; keeps playing queued audio; once drained it stops the device, status `buffering`, and resumes by itself on the next feeder step (checks the library, so it works with or without job events). Seeking into an unseparated region does the same.
- [x] Web behavior from `BACKLOG.md`: no autoplay after a load; a second load stops the first and leaves the second not playing (status `ready`, as the web's `ready`); `ended` at the end; play after the end (or within 50 ms of it) restarts. Output latency is now subtracted (BACKLOG listed that as missing in the web version).
- [x] Snapshot, change events and level reader: `Current` (never blocks, position live), `Changed` (any thread, in order, never with a lock held), `ReadLevels`.
- [x] `SettingsStore` (`Core/Settings/`): `settings.json`, atomic writes, delayed (250 ms) and flushed on stop; unknown keys preserved; other-process changes not lost; invalid file never overwritten.
- [x] Tier policy: CPU tier gives `splitting` with progress and `Play()` throws `PlayerRefusedException` with the policy's sentence until the track is complete. `TierPolicy.Unmeasured` behaves like CPU. A late-arriving policy updates the snapshot.
- [x] `AppHost` (`Hosting/AppHost.cs`) plus registrations in `StemSplitterHost.Player.cs`.
- [x] Tests with fakes and the manual clock, all categories listed in the milestone.

Extra items:

- [x] **Audio seam promoted:** `AudioEngineStatus` (moved from Platform's `AudioDeviceStatus`, same four values; renamed in the Platform tests), `Status`, `StatusChanged`, `Close()`, `ResetTaps()` on `IAudioEngine`; `FakeAudioEngine` (plus `SimulateDeviceLost()` and `OutputLatencySeconds` for tests), `UnsupportedAudioEngine` (so the Windows and Linux stubs), `MiniAudioEngine` (so `MacAudioEngine`). The shim has no callback into managed code, so `MiniAudioEngine` raises `StatusChanged` after `Open`, `Start`, `Stop`, `Close` and from a 200 ms timer while a device is open (a lost device is noticed within about 200 ms). The player also checks `Status` in every feeder step. A lost device: the player pauses where it is, the snapshot carries `Error` = the engine's sentence, `Play` throws it, `SetOutputDevice(id)` clears it. Hardware-lane test `Opens_a_device_by_id_starts_and_stops` now also asserts the event sequence and passed on this Mac.
- [x] **Snapshot maps 1:1:** `PlayerSnapshot`, `PlayerStatus` (with `Ended`), `PlayerTrack` (with `Kind` and `Used`), `PlayerStem`, `PlayerLive`, `PlayerMonitor`, `PlayerRecording` (with `Error`). `SnapshotShapeTests` (can see both sides) fails if member or enum names drift. Core adds `PositionSamples`; `PlayerTrack.Used` is the UI's `LastUsed`; `Kind` is `TrackKind` where the UI has a string.
- [x] **Settings folds in earlier keys:** `tierCalibration` (same file format; `TierCalibrationStore` now sits on `SettingsStore` and still saves at once and still throws `SettingsFileException`), `models.manifestUrl` (`ManifestUrl`), `engine.python.path` (`PythonPath`), `live.keepStems` (`KeepLiveStems`), `outputDevice`, `inputDevice`, `firstRunDone`, `mixer`. Dotted paths are nested objects in the file.
- [x] **`SystemProcessRunner` early stderr:** lines read before the first subscriber are kept (up to 2000) and delivered to it in order before any later line; a second subscriber gets only later lines. Three tests. **M7's decoder workaround (re-running ffmpeg to get the message) can now be removed.**

## For the orchestrator to apply

1. **Python path wiring (M6's file, `native/src/StemSplitter.Hosting/StemSplitterHost.Engines.cs`).** Replace
   `services.AddSingleton(new PythonWindowModelOptions());`
   with
   `services.AddSingleton(sp => new PythonWindowModelOptions { PythonPath = sp.GetRequiredService<SettingsStore>().PythonPath });`
   and add `using StemSplitter.Core.Settings;`. `SettingsStore` is registered in `StemSplitterHost.Player.cs`, so it resolves. Likewise the manifest URL: `ModelStoreOptions` could take `sp.GetRequiredService<SettingsStore>().ManifestUrl` when the environment variable is unset (not done; the plan only asked for `engine.python.path`). Also update the comment above it ("until the settings store exists").
2. **Dead code to delete together (also M6's file).** `Engines.cs` still registers `SettingsJsonFile` (`services.AddSingleton<SettingsJsonFile>();`). It is now a three-line forwarding wrapper over `SettingsStore` in `Core/Hardware/SettingsJsonFile.cs` that nothing else uses (kept only so that line still compiles). Delete the line and then the class (keep `SettingsFileException`, which lives in the same file). The comment "The calibration lives in settings.json until the settings store takes it over" in `Engines.cs` is now stale.
3. **Plan text.**
   - Tracker row M10: `✅ Complete`, duration 26, notes: `fa498a8`; `StemPlayer`, `MixerLogic` with golden files, `SettingsStore`, `AppHost`; audio seam additions promoted.
   - Contracts, Audio Engine Seam, "Additions decided after M9": append "Done in M10: `AudioEngineStatus` lives in `StemSplitter.Core.Platform` (the Platform enum `AudioDeviceStatus` was renamed). `MiniAudioEngine` raises `StatusChanged` from a 200 ms timer while a device is open and after every managed state change."
   - Contracts, Player State and Mixer Rules, add: "The core types are in `StemSplitter.Core.Player`: `IPlayer`, `StemPlayer`, `PlayerSnapshot` (+ `PositionSamples`), `PlayerRefusedException`. Commands that cannot be carried out throw `PlayerRefusedException` with a sentence a user can read. File playback never opens an input device (that would raise the microphone prompt); monitoring opens it (M18)."
   - M11 notes below.

## Decisions taken where the plan was open

- Class is `StemPlayer`, not `Player`: a class named `Player` inside namespace `StemSplitter.Core.Player` makes `Player.X` resolve to the namespace.
- After a load the status is `ready` (not `paused`), as the web's `ready`; `paused` only after a pause. `loading` when the first chunk is not separated yet (GPU tier).
- `Play()` on a track the CPU tier cannot play yet, with no track, after an error, with a lost device, or with no audio output throws `PlayerRefusedException` (the bus turns it into an error result). The same exception type covers an unknown stem name (message lists the stem names).
- Unmeasured tier = `TierPolicy.Unmeasured` = nothing plays while splitting; snapshot `Tier` is `Cpu` then.
- The audio device opens on first play, with the track's stem count and the saved output device; if the saved device cannot be opened it falls back to the default (setting untouched).
- A separation error is fatal only when the player is waiting for audio that will never come (splitting, first chunk, buffering); a track playing separated audio carries on until the gap.
- The master fader is restored from settings at construction, so the snapshot has it before any track is open.
- Fakes host (`HostOptions.UseFakes`): `AppHost` uses the GPU policy instead of measuring (the manual clock cannot measure). A real host measures (saved calibration, else about 10 s) inside `StartAsync`, before the job worker starts.
- `AppHost.StartAsync` throws `EngineException` (readable) when no model can start, because `JobManager` takes its separator eagerly. M14's first-run flow must install the model before `StartAsync`, or the separator registration must become lazy. Flagging because the app cannot even open the library for already-split tracks without a model.

## Notes for later milestones

- **M11:** the catalog handlers call `IPlayer`: `load` is `LoadFileAsync(path)` or `LoadTrackAsync(id)`; `seek` takes seconds; `stem.gain/mute/solo` take the stem name; `mixer.reset` is `ResetMixer()` (all faders 0 dB, no mute or solo, master 0 dB; `ClearMutesAndSolos()` is the `0` key); `status` is `Current`; `levels` is `ReadLevels` (resets peaks, so one poller only); `devices.list` is `IAudioEngine.Devices`; the output device choice is `IPlayer.SetOutputDevice`. `settings.get/set` map to the typed `SettingsStore` properties. `IPlayer.Changed` is the `subscribe` feed (any thread, in order).
- **M14:** map `PlayerSnapshot` to the view model's in one place; `Changed` can fire on any thread. `AppHost` is the entry point (`AppHost.Create(HostOptions.Production)`, `await StartAsync()`, `await DisposeAsync()` on exit). `PlayerOptions.RunFeeder = false` plus `StemPlayer.Pump()` is how tests drive it without real time.
- **M12:** a fast host test cannot load a file through the host, because the host registers `FfmpegDecoder` even with fakes and `JobManager.Resume` decodes even a complete track (needs ffmpeg). My host-level end-to-end test (`AppHostTests.A_real_file_is_decoded_separated_played_to_the_end_and_shut_down_cleanly`) is `[Slow]` and writes its own PCM WAV; a fast one would need a decoder fake registered by the host.
- **M16 to M18:** `StemPlayer.SetLive`, `SetMonitor`, `SetRecording` put those blocks in the snapshot and raise `Changed`.
- `StemLibrary.ReadChunk` allocates a `byte[n * 2]` per call (about 880 KB, once per 10 s chunk). It is the only allocation left in the feed path; fine for now, a pooled buffer there would make the loop fully allocation-free.
- The player's lock is held while a chunk is read (about ten to twenty ms, once per 10 s); `Current`, `ReadLevels` and `Changed` never take it.

## Files

New: `native/src/StemSplitter.Core/Mixer/MixerLogic.cs`; `native/src/StemSplitter.Core/Player/` (`IPlayer.cs`, `PlayerSnapshot.cs`, `TierPolicySource.cs` with `PlayerOptions`, `StemPlayer.cs` and the partials `.Load`, `.Transport`, `.Feeder`, `.Engine`, `.Mixer`); `native/src/StemSplitter.Core/Settings/SettingsStore.cs`; `native/src/StemSplitter.Hosting/AppHost.cs`; `scripts/make_golden_mixer.mjs`; `native/golden/mixer/*.json`; tests under `native/tests/StemSplitter.Core.Tests/{Mixer,Player,Settings}/`, `FakeAudioEngineStatusTests.cs`, `StemSplitter.Hosting.Tests/AppHostTests.cs`, `StemSplitter.Platform.Tests/SystemProcessRunnerTests.cs`.

Changed: `Core/Platform/{IAudioEngine,FakeAudioEngine,NullSeams}.cs`, `Core/Hardware/{SettingsJsonFile,TierCalibration}.cs`, `Platform/Audio/MiniAudioEngine.cs`, `Platform/SystemProcessRunner.cs`, `Hosting/StemSplitterHost.Player.cs`, `native/README.md`, `native/golden/README.md`, and the tests that named `AudioDeviceStatus`, `SettingsJsonFile` or the old status (`DeviceHardwareTests`, `InputAndDeviceTests`, `HostTests`, `TierCalibratorTests`; the old `SettingsJsonFileTests` cases moved into `SettingsStoreTests`).

Not touched: M6's files, the planning document.

## Tests

- `native/gate.sh fast`: **GREEN in 29 s**, 643 tests, 0 failed (this includes M6's tests as they stood at 18:15). Cross-builds for `win-x64` and `linux-x64` succeed; JS lane 46 pass.
- New in this milestone: mixer golden 10, settings 14, player 38 (transport 12, buffering 10, mixer 8, device and shutdown 8 including a 4-thread hammer test), snapshot shape 4, fake engine status 6, process runner 3, AppHost 7 (one `[Slow]`, real ffmpeg, passed in under a second here).
- Hardware lane: only the lifecycle test run by hand (`Opens_a_device_by_id_starts_and_stops`, silent, default output), passed. The 60 s playback test was not re-run.
- The whole-track test (`A_whole_fake_track_plays_from_load_to_ended_with_exact_positions`) plays 3500 samples in uneven steps, asserts the position equals the sum of the steps at every step (including 1-sample steps), `ended` at exactly 3500, and compares every rendered sample with the expected mix (tolerance 1.5e-4, the int16 library step).
- Ran the player tests five times in a row: stable.

## Review Materials

none
