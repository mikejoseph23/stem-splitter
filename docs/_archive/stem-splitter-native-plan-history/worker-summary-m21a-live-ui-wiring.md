# Worker summary: M21 part A, live UI wiring

**Status:** Completed (part A only; part B items are listed below as left)

**Start:** 2026-12-01 20:48  **End:** 2026-12-01 21:19

**Commits:** `d94e1486e260ca5732084d8573394d5629b5842d` (the wiring), `ef4be4bb4ad4723332049c4e2af624474a7c2a45` (deterministic live tests, one view model line)

## Items

| Item | State |
|---|---|
| Read `live.notice` and `live.noticeKind`, show them in the live status | Done in part A. A notice shows in a strip under the live status and, for the two warning kinds (source quit, silence suspected), the top status window goes amber and says the sentence. Device and format changes show as plain notes. |
| `SecondsCaptured`, `AtLiveEdge`, `LateWindows` on `ViewModels.State.LiveSnapshot`; live view model drops its own fill counting; `SnapshotShapeTests` exact | Done in part A. The UI snapshot is now field for field the core's `PlayerLive` (plus a UI enum `LiveNoticeKind` mirroring `CaptureEventKind`, checked by `SnapshotShapeTests`). Fill is `SecondsCaptured < DelaySeconds`. |
| Source picker, live status, input strip, record button, keep-stems setting on the real bus; real reasons for permission and not-supported | Done in part A against the real bus on a test host (`capture.sources/start/stop`, `monitor.set`, `record.start/stop`, `settings.get/set`, `shell.reveal`, `permissions.request`, `devices.list`). Not-supported and permission states print the provider's own sentences (tested with a fake provider's reasons). A refused start shows the core's sentence, keeps the picker open and re-reads the sources. The real macOS provider and real prompts are part B. |
| Live status shows the session's delay in plain words | Done in part A: "8.6 seconds behind Safari" plus "What you hear happened 8.6 seconds ago. The delay is fixed for the whole session." The figure is the session's calibrated `D`; M20 still has to measure it end to end. |
| Captured sessions appear in the library drawer when keep-stems is on, and replay like any track | Done in part A. Stopping refreshes the library, so a kept session shows in the drawer (marked as captured) at once; opening it plays like a track and the live mixer settings carry over by stem name. |
| Test-only way to start a simulated session | Done, see below. |
| Tests | Done in part A, see below. |
| Rebuild bundle and CLI, walk the checklist | **Left for part B** (no bundle rebuilt, nothing launched). |
| Fast lane green under 3 minutes; slow lane green for the whole milestone | Fast lane done (below). Whole-milestone slow lane sign-off **left for part B**; I ran the App.Tests slow lane (2 tests) six times, green each time. |
| Pause for owner sign-off | **Left for part B.** |

## What was built

- **Rewind in the UI.** A kept session has a rewind row in the live status: play or pause, a bar over the captured timeline with a LIVE cap (lit while following the edge), "N:NN behind live" and a Back to live button. Drag or click to replay; dragging into the cap, or the button, follows the edge again. Left and Right step 5 s and Space pauses and resumes while a kept session is live. A session that is not kept says how to keep it (`StemPlayer.RewindNeedsKeptStems`) instead of rewinding.
- **Status window.** Live states: filling the delay ("Sound starts in N s"), on air, replaying ("N:NN behind live"), paused, notice warning (amber, the sentence), error.
- **Small windows.** At the 980 x 660 minimum the live panel drops its explanation lines and tightens (screenshot below); the mixer stays usable.
- **Mock.** `MockSession` now reports the same live block as the real player (playing from the first second, captured seconds, delay behind them, rewind when keeping, notices via `RaiseLiveNotice`, `simulate` start).

## One core change (smallest possible)

`SeekHandler` (`Core/Commands/Handlers/PlayerHandlers.cs`) refused with "Open a track first." in live mode because a live session has no track, so rewinding from the UI, the CLI or MCP could never work. It now accepts a seek when there is a track or a live session. Tests added in `CaptureCommandTests`: a kept session rewinds and a seek past the edge follows it again; a session that is not kept answers `RewindNeedsKeptStems`. For the plan's Contracts: **`seek` also works in live mode (position on the session timeline; at or past the live edge follows it; before it needs keep-stems).** There is no separate "go live" command; the UI seeks to a far-future time (`LiveViewModel.FollowEdgeSeconds`).

## Test-only simulated source (how)

The picker has a "For testing" row, "Play a file as if captured", that asks for a file and starts `capture.start {simulate: path}`. It is hidden unless the app is launched with `--simulate-source` or the environment variable `STEM_SIMULATE_SOURCE=1` (use `open --env STEM_SIMULATE_SOURCE=1 ...` for the bundle); `--mock` shows it always. A normal launch does not show it (`LiveViewModel.SimulateEnabled`, default false; tested in the gallery suite). It never opens a device or tap and raises no prompt.

## Tests

- **Fast lane: `native/gate.sh fast` GREEN in 29 s, 983 tests, 0 failed** (was 961), cross-builds and the Python and JS lane included. Taken under the merge lock.
- New fast tests: `ViewModels.Tests/LiveSurfaceTests` (9, mock), `App.Tests/LiveWiringTests` (8, the view model against the real bus on `HostOptions.ForTests` with `FakeCaptureSources`: picker, permission and capability reasons, refusal at start, fill then on air, notices, keep-stems setting, rewind and back to live, stop into the drawer and replay, record, reveal, monitor), `HeadWiringTests` live mapping (1), `CaptureCommandTests` live seek (2), gallery suite (2 new states). `SnapshotShapeTests` is exact.
- **Slow:** `App.Tests/LiveSlowTests` drives a simulated session (real model, real ffmpeg, fake sound card in real time) from the view model: keep-stems setting, start, delay fills, on air, rewind to 2 s, mute vocals, replay moves on, back to live, stop, drawer shows the kept session, open it from the drawer and play. About 20 s. Six runs of the App slow lane green.
- The two slow tests share the model data root with settings (the saved mixer persisted across runs and flipped a mute on alternate runs); the new slow test resets the mix first and restores settings after. `FilePlayerSlowTests` helpers (`Paths`, `Fixture`, `RealTimeDevice`) are now `internal` so both use them.
- `OnFeedChanged` in `MainWindowViewModel` now applies the latest feed state, not the event's snapshot (events can arrive out of step with the applying thread); production behaviour is the same because the UI thread path already re-read `Current`. The live tests use a `PumpedDispatcher` (runs player-posted work only when the test pumps it) rather than `ImmediateDispatcher`, which ran it on the player's thread.
- `ScreenshotTests` rewrite `player-playing.png`, `player-live.png`, `library-open.png` in the screenshots folder on every run, as before; `player-live.png` now shows the new live panel.

## Files

Source: `native/src/StemSplitter.ViewModels/{LiveViewModel,MainWindowViewModel,StatusViewModel}.cs`, `State/PlayerSnapshot.cs`, `Commands/UiCommandShapes.cs`, `Mock/MockSession.cs`; `native/src/StemSplitter.App/{MainWindow.axaml,MainWindow.axaml.cs,App.axaml.cs,AppLaunchOptions.cs}`, `Views/SourcePicker.axaml`, `State/CorePlayerFeed.cs`, new `Controls/RewindBarControl.cs`; core: `native/src/StemSplitter.Core/Commands/Handlers/PlayerHandlers.cs`.
Tests: `native/tests/StemSplitter.ViewModels.Tests/LiveSurfaceTests.cs` (new), `native/tests/StemSplitter.App.Tests/{LiveWiringTests,LiveSlowTests,PumpedDispatcher}.cs` (new), `{GalleryTests,HeadWiringTests,FilePlayerSlowTests}.cs`, `native/tests/StemSplitter.Core.Tests/Player/SnapshotShapeTests.cs`, `native/tests/StemSplitter.Hosting.Tests/Commands/CaptureCommandTests.cs`.

## Notes for the orchestrator and later milestones

- **Plan edits for you to apply.** M21: tick the first, second, third (picker, status, strip, record, keep-stems wiring), fourth (delay in plain words) and fifth (drawer) items as "part A done against the simulated and fake-provider paths; re-verify with the real provider in part B". Contracts, "Live additions (from M16)": append "The seek command works in live mode: a kept session rewinds, a seek at or past the live edge follows it, a session that is not kept refuses with a sentence." Contracts, "Additions from M13", last bullet ("the view model counts it itself until then"): replace with "Done in M21 part A: the view model reads `secondsCaptured`, `atLiveEdge`, `lateWindows`, `notice` and `noticeKind` from the snapshot."
- **For part B.** The rewind and notice UI is only exercised against the fake provider and the simulated source; nothing real has been captured. Check on the real provider: the notice strip with a real silence event (the denied-permission case), device change on a real device, and that Space pauses a kept session while the app's own output is muted. The delay figure on screen is the calibrated `D`, not a measurement (M20). The checklist step "Settings, keep live stems, drag the seek bar back" now means the rewind bar in the live panel (the file seek bar is not shown in live mode).
- Pausing a session that is not kept is not offered in the UI (the core allows it, but the next Play jumps to the live edge); only a kept session shows the pause key.
- The saved mixer is shared by every host on one data root: a stem muted in a test lingers for the next run unless the test resets it (see above).
- The first-run sheet opens on a fresh data root (tests close it first).

## Review Materials

Images (rendered from real view-model states through the mock, headless):

- `/Users/michaeljosephwork/git/stem-splitter/.orchestrator/stem-splitter-native-plan/screenshots/m21a-live-kept.png` (kept session, on air)
- `/Users/michaeljosephwork/git/stem-splitter/.orchestrator/stem-splitter-native-plan/screenshots/m21a-live-rewound-notice.png` (rewound, silence warning)
- `/Users/michaeljosephwork/git/stem-splitter/.orchestrator/stem-splitter-native-plan/screenshots/m21a-live-kept-small.png` (smallest window)
- `/Users/michaeljosephwork/git/stem-splitter/.orchestrator/stem-splitter-native-plan/screenshots/m21a-picker-simulate.png` (the test-only row)
- `/Users/michaeljosephwork/git/stem-splitter/.orchestrator/stem-splitter-native-plan/screenshots/player-live.png` (refreshed by the gate)

To see it moving on mock data: `cd ~/git/stem-splitter && native/dotnet.sh run --project native/src/StemSplitter.App -- --mock` (Listen live, pick System, turn on keep live stems in Settings first to get the rewind bar).
