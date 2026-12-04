# Worker summary: M17 part A (live sessions core, commands, simulate)

**Status:** Completed (every part A item done; part B items untouched, as instructed).
**Start:** 2026-12-01 20:12. **End:** 2026-12-01 20:47.
**Commit:** `046bc24` on `develop` (not pushed). Merge lock taken for the gate and the commit, released.

## Milestone items

| Item | Result |
|---|---|
| Keep the job worker off the model during a live session | Done in A. `JobManager.Pause(timeout)` returns a counted lease, waits for the chunk in flight to commit, then the worker picks nothing until the last lease is disposed (`IJobManager.Pause` / `IsPaused` added). The capture controller pauses before it opens anything. `split` is refused while paused. Tested at the job level and through the controller (a chunk in the model delays the start; no file chunk runs during the session; the track finishes after stop). |
| Register `capture.start` / `capture.stop` | Done in A. `capture.start` (`--app`, `--system`, `--input`, `--simulate`, `--keep-stems`; the picker's `kind` + `id` also work) and `capture.stop`. `--simulate` works end to end. `--app/--system/--input` go through `ICaptureProvider`; on the macOS placeholder they answer with the provider's `Capability` reason. Real stream path (`LiveSessionFactory.Start(stream, name)` then `EnterLive`) is tested with a fake provider. `LiveSession.Failed` puts the player in `Error` (live mode stays until `capture.stop`); `CaptureChanged` shows in `live.notice` / `live.noticeKind`. |
| Window p99 in the tier calibration, D from it | Done in A. `TierCalibration.WindowP99Seconds` (settings key `tierCalibration`), nearest-rank over the warm windows only. `LiveDelay.FromCalibration` uses it (`Basis` = `calibration`); an old record falls back to the mean (`calibration-mean`). |
| CLI text for `monitor.*`, `record.*`, `capture.*` | Done in A (`Cli/Formatter.cs`). |
| Recover or delete `.live-*` folders at startup | Done in A. `LiveSessionRecovery`, run in the background by `AppHost.StartAsync` (`AppHost.LiveRecovery` is the task). |
| `libstemcapture` | **Left for part B.** Nothing created under `native/shim/stemcapture-mac/`. |
| Real `MacCaptureProvider` (apps, System, muting, restore) | **Left for part B.** The placeholder now lists input devices from `IAudioEngine` and answers every kind with a "not built yet" reason. It opens nothing. |
| Permission request flow, denied-means-silence | **Left for part B.** Part A: the controller checks `provider.CheckPermissionAsync`, asks `IPermissions.RequestAsync` once when it is `NotDetermined`, and refuses on `Denied` or a dismissed prompt with a sentence saying where to turn it on. `MacPermissions` is still the stub. |
| Events from the OS | **Left for part B.** Part A: events a stream raises are shown in the snapshot. |
| Windows and Linux stubs | Done in A, reasons say what a port needs (per-process loopback; PipeWire link rerouting). |
| `capture.sources` | Done in A (`CaptureSourcesResult` in the shape `UiCommandShapes` reads: sources `{kind,id,name}`, App/System/Input capabilities, permission words, `tierRefusal`). |
| Host wiring | Done in A. `CaptureController` uses the host's `StemPlayer`, so one `IAudioEngine` and one mixer. Starting while a file plays stops the file; `load` while live is refused ("Stop the live capture before opening a track."); stopping reloads the previous file track paused at its old position. Stopping the host ends a running capture first (kept sessions are written out). |
| Fast tests with a fake provider, plus the slow simulate test | Done in A (list below). Hardware-lane tests: **left for part B.** |

## What changed that other work touches

- **Contracts (all additive):** `IJobManager.Pause/IsPaused`; `TierCalibration.WindowP99Seconds`; `PlayerLive.Notice` and `NoticeKind`; three catalog commands (`capture.sources`, `capture.start`, `capture.stop`); `HostOptions.FakeCaptureSources`. `LiveDelayInfo.Basis` has a new value, `calibration-mean`.
- **Calibration costs a little more on a fast machine:** after the warm chunk, three more warm chunks run (only when the first warm chunk took 1.5 s or less) so the p99 rests on 8 windows, not 2. `TierCalibration.Windows` now counts every window run (10 on a fast machine). A saved GPU calibration without a p99 is measured once more at the next start (about a second on the Mac Studio). `TierCalibratorTests` was updated for the count.
- **`.live-<id>` folders now contain `session.json`** (title, model, stem names, rate) so a crashed one can be turned back into a track. Both libraries already ignore these folders and Python never reads the file, so `library-format.md` is unchanged; mention it there if you want it recorded.
- **UI (M13/M21):** the view model's `LiveSnapshot` does not read `notice`, `noticeKind`, `secondsCaptured`, `atLiveEdge` or `lateWindows` yet. `SnapshotShapeTests` lists them as core-only extras. A live failure shows as the snapshot's `error` with status `error`; the status window already maps that to "Live capture stopped".
- **Files outside the milestone's list that I edited:** `Commands/Handlers/SplitHandlers.cs` (refuse `split` while the model is the session's), `Commands/CommandCatalog.cs`, `native/README.md` (four command lines), `Hosting/StemSplitterHost.cs` and `HostOptions.cs` (the fake provider option), and these tests: `TierCalibratorTests`, `LiveSessionTests`, `SnapshotShapeTests`, `LiveSlowTests` (asserts the stored p99), `CommandRig`.

## Notes for part B

- `MacCaptureProvider(IAudioEngine)` is the constructor DI uses; keep it or change the registration in `StemSplitterHost.cs`. `Supports(kind)` must be `Yes` for real kinds; `CheckPermissionAsync` returning `Unknown` does not block a start (only `Denied` and an unanswered `NotDetermined` do).
- The controller passes `CaptureOptions(MuteSource: true)` and reports `SourceMuted: true` for every provider capture; if the provider can fail to mute, it should say so through an event.
- "Denied means silence": a provider that raises `CaptureEventKind.SilenceSuspected` gets a sentence in `live.notice`; the controller does not stop the session on it.
- `LiveSessionFactory.EnsureReady()` runs before anything is opened or muted, so a missing model or the CPU tier refuses cleanly.
- `bench` runs its own copy of the model and is not guarded during a session; a bench during a live capture would add window time. Not needed for part A; mention if you want it refused too.
- Part B's hardware tests should drive the bundle with `open` and the CLI as the plan says; `capture start --simulate` also works against the bundle for a smoke test with no permission.

## Tests

- Fast lane: `native/gate.sh fast` GREEN in 29 s, **961 tests** (was 896; 65 new), 0 failed. Python/JS lane green (46 JS).
- New fast tests: `JobManagerPauseTests` (4), `TierCalibratorWindowP99Tests` (5), `LiveSessionRecoveryTests` (8), `CaptureControllerTests` (26: target listing, permission states, start and stop, mode switching, restore of the file track, job pause, kept session, simulate, refusals, events, failure, undo on a failed start, shutdown), `CaptureCommandTests` (9, through the bus on the host), `LiveLifecycleTests` (3: startup recovery, host stop ends a capture), `CaptureVerbTests` (6, verbs and CLI text), `CaptureProviderStubTests` (3).
- Slow lane: `CaptureSimulateSlowTests` (`capture start --simulate test-tracks/1.m4a --keep-stems` through a host on the Core ML engine, real ffmpeg, fake real-time audio device): D in the state equals the factory's D (9.300 s here: that host forces the GPU tier, so there is no calibration and the basis is `assumed`), levels show sound once D has passed, 0 late windows, 0 underruns, `capture stop` returns the opened track and the kept session is a library track; 15 s. `LiveSlowTests` (2) still passes with its new assertion that the calibration stored a p99. I did not run the whole slow lane.
- **One unexplained failure:** in one of the first back-to-back gate runs a single dotnet test failed (the output was cut off by my `grep`, so I did not see which). It did not reproduce in 6 solution runs, 14 more gate runs, 9 runs under a 70-process CPU load, or 5 runs with a forced rebuild first. The one timing assertion of mine that could plausibly do it (`Pause_returns_only_after...` assumed a thread-pool task had started within 150 ms) now polls instead. If a red run appears, suspect that area first.
- Real capture, mute, permission prompts and the hardware lane were not touched. No tap, aggregate device or input device was opened; no port 8377; the real library was not read or written (temp roots only).

## Review Materials

None. (Nothing needs the owner until part B. To see part A by hand against the app: `stem-splitter capture start --simulate <file>`, then `stem-splitter status`, `stem-splitter capture stop`.)
