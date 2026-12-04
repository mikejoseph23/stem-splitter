# Worker Summary: M13 UI Design and Shell

**Status:** Completed

**Start:** 2026-12-01 17:05. **End:** 2026-12-01 17:45.

**Commit:** `ff91d65` Build the desktop UI shell on mock data.

## Work Completed

- [x] **View models** in `StemSplitter.ViewModels`, no Avalonia: `MainWindowViewModel`, `StripViewModel`, `MasterStripViewModel`, `InputStripViewModel`, `RecorderViewModel`, `LibraryViewModel` and `LibraryItemViewModel`, `LiveViewModel` and `CaptureSourceItemViewModel`, `SettingsViewModel`, `StatusViewModel`. They talk only to `ICommandBus` (through a small `BusClient`), `IPlayerStateFeed` and `IUiDispatcher`. Display helpers: `FaderLaw` (the web taper, also used by the meters), `Format`.
- [x] **`MockSession`** (`ViewModels/Mock/`): an `ICommandBus` plus state feed with separation at a set speed, moving position, buffering, ended, fake levels honoring mute and solo, a seeded library (one captured session, one half-separated track), devices, permissions, recording, monitoring and a live session with an 8.6 s fill. `--mock` selects it. `MockScenario` switches (CPU tier, slow separation, ffmpeg missing, model missing, fail the next file, permission states, capture unsupported) are in a "Mock data" menu in the top bar, so every surface is reachable by hand. `--first-run` and `--cpu` start in those states.
- [x] **Empty state:** the whole window is the drop target; a recessed bay with one-into-four stems art, "Choose a file", "Listen live instead" and an "Open again" row. Drag-over lights the bay; over a loaded deck a full-window "Drop to open" overlay shows.
- [x] **Transport:** 84 px play key with a busy ring, back and forward keys with key caps, a DIN clock, the waveform seek bar with separated, pending (hatched) and played regions plus a chunk ribbon, and the record key.
- [x] **Strips:** one per entry in the state's stems (never four by hand; a test drives six and then two). LCD scribble strip glowing in the stem color, hand-drawn fader with dB scale and double-click reset, 64 px mute and solo, LED meter. Master strip with Clear. Muted strips go dark and hatched; strips silenced by a solo elsewhere step back.
- [x] **Meters:** a render-thread `CompositionCustomVisualHandler` (`Controls/MeterControl.cs`). The UI thread hands it the latest peak each frame; attack, release and peak hold run on the render thread. **Waveform:** a `Render` control whose bar `StreamGeometry` and hatch are built only on load and resize (a test checks the build count does not change during playback).
- [x] **Status treatment** for idle, opening, loading, CPU-tier splitting with percent and progress, separating with "Ready to 1:30 of 3:41", fully separated, buffering, ended, live filling, live, and error. Errors show in an alert bar with "Choose another file".
- [x] **Library drawer:** recent first, click to load, delete with an in-row confirmation, captured sessions marked "Live session", part-separated tracks show progress, the open track is marked.
- [x] **Live surfaces:** source picker drawer (System, apps, input devices) with permission-needed ("Allow access"), denied (where to change it in System Settings), not-supported (prints the capability reason) and CPU-tier refusal states. Live deck shows the source, the fixed delay as a large readout, the fill progress, keep-stems indicator, elapsed, and Stop listening.
- [x] **Input strip:** device picker, monitor key, gain fader, meter. **Record key** with elapsed time and a "Show in Finder" link (named per OS) once stopped.
- [x] **First-run and settings sheet:** tier in one sentence, model, ffmpeg and audio checks with the fix and a copyable command, "Install the model", keep-live-stems switch, output and input device choices. No delay or tier setting (a test checks there is no settable tier or delay property).
- [x] **Shortcuts:** Space, Left and Right, 1 to 9, Shift plus 1 to 9, 0, L, Esc, all in the footer legend and on the keys. Space goes through a tunnel handler on the window and is always handled, so a focused button never takes it (headless test).
- [x] **Hit targets and layout:** size classes swap resources for short (under 820 px), normal, large (1700 x 1000) and very large (2200 x 1200) windows, like the web version. Narrow windows drop button labels. Checked at 1024 x 680 to 2560 x 1440 (headless renders and a test on strip widths and key heights).
- [x] **Tests:** 61 plain xUnit view-model tests against `MockSession`; 26 headless tests (fader drag, fine drag and unity detent, double-click reset, Space with a focused button, number and Shift keys, arrows, L and Esc, file drop, seek click and cached geometry, laptop hit targets, the three screenshots, and a gallery of every surface).
- [x] **Screenshots** rendered by `ScreenshotTests`, every state reached through the mock, nothing staged.

## Files

All under `native/src/StemSplitter.ViewModels/**`, `native/src/StemSplitter.App/**`, `native/tests/StemSplitter.ViewModels.Tests/**`, `native/tests/StemSplitter.App.Tests/**`. No shared file was changed. No new package.

## Tests

- `native/gate.sh fast`: **GREEN in 26 s**, 508 .NET tests passed, 0 failed (ViewModels 61 in 0.3 s, App 26 in 15.7 s), Python and JS lane passed, cross-builds for `win-x64` and `linux-x64` passed.
- `native/dotnet.sh run --project native/src/StemSplitter.App -- --mock` started and showed the window on this Mac (traffic lights sit in the top bar). It ran without errors for the time I left it open.

## Choices Made Without the Owner

- Meters on the render thread (the plan's first choice); it worked, so there is no `Render` + `RequestAnimationFrame` fallback.
- Separated-region colors and the hatch follow the web version. The waveform is a seek bar only; scrubbing previews the time and says "not separated yet" over pending regions.
- Without `--mock` the app shows an `OfflineSession` that says in one sentence that no player is connected yet (until M14 wires the real bus).
- The headless platform reports no click count, so the fader also times its own presses for double-click (450 ms, widened in the test because a headless click takes most of a second).
- Mock library titles are real song names, for realism in screenshots. No streaming service is named anywhere.

## Notes for the Orchestrator and Later Milestones

**What M10 must provide (state feed).** `ViewModels/State/IPlayerStateFeed.cs` and `PlayerSnapshot.cs` are the UI's side of the snapshot contract: `Current` (never blocks, position moves while playing), `Changed` (any thread, for anything but position), and `ReadLevels(stemPeaks, out monitorPeak, out masterPeak)` polled each frame (linear, stem order, post-fader pre-master). Fields mirror the plan's JSON; two additions: `status` may be `ended`, and `recording.error` carries why a recording stopped by itself. `TrackInfo` adds optional `kind` and `used` (last-used, UTC) to the web shape. Hosting cannot reference ViewModels, so M14 should build the feed adapter in the App head (or M10 can produce `PlayerSnapshot` directly) and register nothing in Hosting for it. Note that M7's `StemSplitter.Core.Library.TrackInfo` shares the type name; the view models never import that namespace, and M14 maps one to the other in one place.

**What M11 must provide (commands).** Shapes the view models send and read are in `ViewModels/Commands/UiCommandShapes.cs`, camelCase on the wire. Error results are `{ "error": "…" }` or `{ "error": { "message": "…" } }`. Argument names used: `load {path | id}`, `seek {seconds}`, `stem.gain {stem, db}`, `stem.mute {stem, on}`, `stem.solo {stem, on}`, `master.gain {db}`, `library.info {id, peaks: true}` returning `{track, peaks: {buckets, min, max}}` (the seek bar needs peaks, and no catalog command returns them yet), `library.delete {id}`, `devices.list {kind: "input" | "output"}`, `capture.start {kind, id}`, `monitor.set {device?, on?, gainDb?}`, `record.start` and `record.stop` returning `{path}`, `doctor` returning tier, one-sentence tier text, and model, ffmpeg and audio checks each with `ok`, `summary`, `fix`, `fixCommand`.

**Catalog additions needed (not in the plan's table):** `settings.get` and `settings.set` (`keepLiveStems`, `outputDevice`, `inputDevice`, `firstRunDone`), `shell.reveal {path}` (reveal through `IShellIntegration`), `permissions.request {kind: "systemAudio" | "microphone"}`. And `capture.sources` should return capabilities and permission states with the targets (see `CaptureSourcesResult`). These keep the view models on the bus only, as the plan asks.

**Other notes.**

- The live fill progress is counted in the view model from session start, because the snapshot has no "seconds captured" field. If M16 can report it, add it to `live` and the view model will use it.
- Several workers write to the shared scratchpad folder; another worker's sync script overwrote my build copy once. Worth telling future workers to use a folder named after their milestone.
- `GalleryTests` writes every surface to `STEM_GALLERY_DIR` when set; useful for M14 and M21 visual passes.

## Review Materials

- `/Users/michaeljosephwork/git/stem-splitter/.orchestrator/stem-splitter-native-plan/screenshots/player-playing.png`: mock, file opened, separation at 2.2x realtime, played 40 s, bass muted with key 2, vocals at −4.5 dB, drums at +1.5 dB, meters live. Shows "Playing while separating" with the separated region ahead of the playhead.
- `/Users/michaeljosephwork/git/stem-splitter/.orchestrator/stem-splitter-native-plan/screenshots/player-live.png`: mock, Safari chosen in the source picker, 9.5 s in (delay filled), vocals muted with key 4, input monitoring on, recording for 12.3 s.
- `/Users/michaeljosephwork/git/stem-splitter/.orchestrator/stem-splitter-native-plan/screenshots/library-open.png`: mock, a file opened, library opened, delete asked on the kept live session (the in-row confirmation).
- Running app: `cd ~/git/stem-splitter && native/dotnet.sh run --project native/src/StemSplitter.App -- --mock` (add `--first-run` for the welcome sheet, `--cpu` for the split-first tier; the "Mock data" chip in the top bar holds the other switches).
