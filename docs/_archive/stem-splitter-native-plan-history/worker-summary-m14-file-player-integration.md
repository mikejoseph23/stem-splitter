# M14 File Player Integration and Hands-On Sign-Off: worker summary

**Status:** Completed. The owner's hands-on pass is auto-approved by the run's instruction; the checklist goes to M21 with the split below (what I checked, what needs a person).

**Start / end:** 2026-12-01 19:18 / 2026-12-01 20:12

**Commit:** `24c8716` (develop, not pushed). Summary written after the commit; the merge lock was taken for the gate and the commit and released.

## Items against the milestone

| Item | Done |
|---|---|
| Start `AppHost` in the app, bind view models to the real bus, `--mock` still works | Done. `Program` builds an `AppHost`; `App` starts it behind the window (`AppHost.StartWithControlAsync`: refuse a second copy, load the model, calibrate, open the control socket). `--mock` launched from the bundle and runs. |
| Drop and picker call `load`; drawer lists the shared library and refreshes while open | Done. Drop and picker were already `OpenPaths`/`ChooseFile` in the view model and now reach the real `load`. The drawer rereads every 2 s while open (`LibraryViewModel.OnFrame`), keeping rows, scroll and an open delete prompt when nothing changed. |
| First run: calibration with visible short progress; model and ffmpeg checks with readable guidance | Done. The first-run sheet opens at once in a checking state (text from `EngineLoadMonitor`, an indeterminate bar, Start disabled) while the host starts; the status window says "Starting up" with the same text. Doctor guidance read on a bare data root with bad `STEM_PYTHON` and `STEM_FFMPEG`: it names the Python interpreter and gives `brew install ffmpeg`. Outcome is A, so the model install is the manifest install; with no native model the registry falls back to the Python engine and the guidance names the Python environment. |
| `make-app.sh` | Done. Publishes self-contained `osx-arm64` (single file; the two shim dylibs and the Avalonia natives sit beside it), assembles `native/artifacts/Stem Splitter.app` (bundle id `net.iadev.stem-splitter`, version 0.3.0, `NSMicrophoneUsageDescription`, `NSAudioCaptureUsageDescription`, min macOS 15), signs nested libraries first, then the bundle, with the first "Apple Development" identity (`STEM_CODESIGN_IDENTITY` overrides). Signing ran with no password prompt: `Authority=Apple Development: Michael Joseph (QKF29JJR25)`, `codesign --verify --deep --strict` valid. Each codesign has a 60 s limit and falls back to ad hoc with the warning if the identity fails. Build takes about 12 s. Bundle is 112 MB. No icon yet (the script picks up `native/build/StemSplitter.icns` if one is added). |
| Slow end-to-end test | Done. `App.Tests/FilePlayerSlowTests`: real `AppHost` (native engine, ffmpeg, temp library, fake real-time sound card), the head's `CorePlayerFeed` and `GatedCommandBus` under the real `MainWindowViewModel`; drop, title from tags, Space, play to `ended`, zero dropouts, track listed complete. 15 s. |
| Measure the three tracks | Done, below. |
| Walk the checklist, fix what is found | Done as far as a locked screen allows, below. Fixes listed under "Found and fixed". |
| Fast lane green and under 3 minutes; slow lane green | Fast: 896 tests, 27 to 29 s, GREEN (5 runs in a row after the fixes). Slow: 67 .NET tests plus 34 pytest, GREEN in 361 s. |
| Pause for owner sign-off | Auto-approved. Hand-over below. |

Extra items:

- `channels` is on `TrackWire` and `CommandWire.Track` (from the library's value; `PlayerTrack` gained a trailing `Channels = 2`). The pin in `CliBatchSlowTests` is gone; it now asserts the CLI list has every field the Python server sends.
- Underruns are in the player snapshot (`PlayerSnapshot.Underruns`, also on the `status` wire), in `doctor` (`DoctorResult.Underruns`, a `playback` line in the CLI only when above 0) and in `stem-splitter status` (`Dropouts: n`). The end of a track is not counted as a dropout (the device running dry after the last sample); this was a real double count seen on the bundle.
- Native model installed into the owner's real data root with the export command: `~/Library/Application Support/stem-splitter/`, `models/htdemucs/htdemucs.net.mlpackage` (200 MB) plus the archive `model-archives/htdemucs.net.mlpackage.zip` (209,699,914 bytes, sha256 `91a10a46...176ade88`, tree hash `2e142c79...392348`); Core ML vs PyTorch 116.7 dB; export took 9.8 s. The one smoke launch on the real roots then compiled the model cache (`models/htdemucs/cache`, 200 MB) and wrote the tier calibration. Data root now holds 600 MB; the library was not touched (it lists the owner's 3 tracks, 1, 2, 3). The first-run sheet has not been dismissed there, so the owner still sees it on first launch.

## Measurements (bundle, native Core ML engine, real speakers at master -30 dB, temp library, cold = track not in library)

Drop = `load`; first audio = load returned, then `play`, until position moves; 0 dropouts in all six runs.

| Track | Length | Load returned | First audio | Fully separated (decode included, playing meanwhile) | Speed |
|---|---|---|---|---|---|
| 1.m4a | 339.0 s | 0.80 to 0.83 s | 1.12 to 1.18 s | 10.0 to 10.1 s | 33.5x to 33.8x |
| 2.m4a | 183.2 s | 0.56 to 0.57 s | 1.00 to 1.15 s | 5.7 to 5.9 s | 31.0x to 31.9x |
| 3.m4a | 416.6 s | 0.80 to 0.83 s | 1.51 s | 12.7 s | 32.8x to 32.9x |

Web version (`stem-player-v1-plan.md`): about 1 s to first audio, about 25x end to end. Native is about 1.0 to 1.5 s and 31x to 34x. A full song (1.m4a, bass muted, real device): played 339.0 s in 339.1 s wall time, worst position error against the wall clock 21 ms (poll jitter included), 1 "dropout" which was the end-of-track count now fixed. A seek 30 s from the end of a 62-minute file: buffering for 0.88 s, then playing, 0 dropouts. Opening a library track (web-made): 0.11 s. The App slow test also records "first audio" in the test output.

## Checklist: what I did and what is left

The Mac's screen was at the login window the whole run (another user session is active), so nothing could be seen or heard by me. `caffeinate -u` let the bundle start (without it Avalonia throws the RenderTimer error). Everything below was driven through the control socket against the real bundle (temp roots), plus headless screenshots.

1. First launch hardware check, then empty window; one sentence "plays while it splits". Checked: the checking state renders (screenshot `GalleryTests`, `first-launch-starting`), the sheet fills with the doctor result when the host is ready; the sentence is "This machine separates fast enough to play a track while it is still being split, and it can capture live audio." (wording pinned by an existing test; says "machine", not "Mac"). **Owner: look at the real window on a first launch.**
2. Drag a song, Space, playback in seconds, separated region growing. Done by command (drop = `load`, Space = `play`): first audio 1.0 to 1.5 s. The seek-bar overlay is the M13 view bound to `chunksReady`; **owner: see it.** A real drag from Finder was not done (no display).
3. Press `2`, bass drops out with no click. Mute through the bus confirmed (state, persisted); the click-free ramp is covered by the M9/M12 render tests. **Owner: listen.**
4. Full song with bass muted. Done: 1.m4a, 339 s, real device, 0 dropouts, 21 ms worst drift. One unexplained pause earlier: a first full-song run was paused by something external at 84 s with no error in the snapshot (another user session was active on the machine); a rerun with stderr captured ran clean to `ended`. **Owner: note if playback pauses by itself when switching users.**
5. Solo each stem, faders, meters. Mixer commands through the bus only; sound and meters **left for the owner**.
6. Seek far ahead into an unseparated region. Done on the 62-minute fixture: 0.88 s buffering, then playing. UI buffering state is in the gallery.
7. Compare one song with the web version by ear. **Left for the owner** (no ears). Numerically: the native engine is 91.6 dB or better against Python (M6).
8. Quit and reopen, `L`, load the first song: opens instantly, bass still muted, title from tags. Done: killed the app, relaunched, `load` of the library track took 0.11 s with bass muted. Title from tags was **broken** (never wired) and is fixed, see below; checked on a tagged track made by the web server (`Fixture Artist - Fixture Song`).
9. Shared library with the web server. Done on a temp root with the web server on port 8378: a track split by the native app showed in `GET /api/tracks` complete with `channels`; a tagged file posted to the web server showed in `stem-splitter library list` and opened instantly. The native drawer's rescan-while-open is unit tested; **owner: do it once by hand with the real windows.**
10. Judge the look. **Left for the owner.** I looked at the headless gallery only.
11. Drop a non-audio file: readable error, app still usable. Done by command on `/etc/hosts` and `pyproject.toml`: "The file hosts is not a readable audio file (Invalid data found when processing input)." and the player stayed usable. The alert plus "Choose another file" button is the M13 view.

Also done: a second copy (`open -n`) stays alive, shows the "another Stem Splitter is already running" message and leaves the first untouched; the first instance kept answering.

## Found and fixed

- Titles were never read from tags (`FfmpegProbe` was registered but nothing used it): `JobManagerOptions.TitleOf`, set in `StemSplitterHost.Library.cs`, used by `JobManager.Submit` when no title is given.
- A dropped non-audio file showed the raw "could not decode" line: `LoadHandler.Readable` gives the web version's sentence.
- Idle CPU: a paused deck rendered at 60 fps (about 45 percent of a core) because every meter was woken by every per-frame level. A settled silent meter now ignores a silent level (about 2 percent paused). `InteractionTests.Small_moves_near_unity...` leaned on that slowness to keep two presses apart (the fader times its own double-click); it now waits out the double-click time.
- Flaky `RecordCommandTests.Recording_a_playing_track_...` (red about 1 in 5 gates, 0 of 32 after the fix under 8-way parallel stress): `Recorder.Start` started its thread before announcing, so `record.start` could return before the player showed `Active`. It now announces first, then starts the thread. The assertion also names the state it saw.
- End-of-track no longer counts as a dropout (see extra items).

## Files

Added: `native/src/StemSplitter.App/State/CorePlayerFeed.cs`, `.../State/GatedCommandBus.cs`, `native/tests/StemSplitter.App.Tests/FilePlayerSlowTests.cs`, `.../HeadWiringTests.cs`, `native/tests/StemSplitter.ViewModels.Tests/StartupAndLibraryTests.cs`.

Modified: `native/build/make-app.sh`, `native/README.md`, App (`App.axaml.cs`, `Program.cs`, `Controls/MeterControl.cs`, `Views/SettingsSheet.axaml`), ViewModels (`MainWindowViewModel`, `LibraryViewModel`, `SettingsViewModel`, `StatusViewModel`, `State/OfflineSession`), Hosting (`AppHost`, `StemSplitterHost.Library`), Core (`CommandTypes`, `CommandWire`, `DoctorHandler`, `PlayerHandlers`, `JobManager`, `JobTypes`, `PlayerSnapshot`, `StemPlayer`, `StemPlayer.Feeder`, `Recorder`), Cli (`Formatter`), and the tests for each.

## Notes for the orchestrator

- No contract changes. Additive only: `PlayerSnapshot.Underruns`, `PlayerTrack.Channels`, `TrackWire.channels`, `DoctorResult.Underruns`, `JobManagerOptions.TitleOf`, `AppHost.StartWithControlAsync`. Suggested contract text: "Additions from M14: the player snapshot, `status` and `doctor` carry `underruns` (device dropouts since the player started, not counting the end of a track); the track wire carries `channels`; `JobManagerOptions.TitleOf` names a file opened with no title from its tags."
- Plan text for the tracker: M14 ✅ Complete, 54 min, `24c8716`; first audio 1.0 to 1.5 s, 31x to 34x end to end on the bundle (web: 1 s, 25x); signed with the Apple Development identity; hands-on moved to M21.
- Control socket: with a long data path (the temp roots) the socket falls back to `$TMPDIR/stem-splitter-<uid>/ctl.sock`, not `/tmp`; the real data root has a short path and uses `<data>/ctl.sock`.
- Cost while playing: the window uses roughly half a core during playback (meters and waveform redraw every frame); idle and paused are about 2 percent. Worth a profile in M22 if the owner notices fans.
- The first-run sheet's Start button is disabled while checking, so a first launch cannot be dismissed before the machine has been measured.
- Live (M17, M21): `CorePlayerFeed` maps `live` without `SecondsCaptured`, `AtLiveEdge`, `LateWindows` (the UI's `LiveSnapshot` has no such fields yet; `LiveViewModel` counts seconds itself). M21 needs to add them to the UI type and the mapping.
- M21 must give the owner these, which I could not do: look at the first launch, drag from Finder, hear mute/solo/faders/meters, compare with the web by ear, judge the look, change user sessions with a song playing. Start command for the owner: `cd ~/git/stem-splitter && native/build/make-app.sh && open "native/artifacts/Stem Splitter.app"`. If the screen is asleep, `caffeinate -u` first.
- `git worktree` used once for a bisect was removed. Scratch files: `/private/tmp/claude-503/-Users-michaeljosephwork-git-stem-splitter/6927a9bc-8e38-492f-aa92-7e7eb200dc2c/scratchpad/m14/` (gallery PNGs, measure scripts, temp roots).

## Review Materials

- App bundle (built, signed): `/Users/michaeljosephwork/git/stem-splitter/native/artifacts/Stem Splitter.app`; start with `open "/Users/michaeljosephwork/git/stem-splitter/native/artifacts/Stem Splitter.app"` (it uses the real library and the Core ML model now installed in the real data root).
- Gallery, including the new first-launch state: `/private/tmp/claude-503/-Users-michaeljosephwork-git-stem-splitter/6927a9bc-8e38-492f-aa92-7e7eb200dc2c/scratchpad/m14/gallery/first-launch-starting.png` (and the rest of that folder).
- Gate logs: `/Users/michaeljosephwork/git/stem-splitter/native/artifacts/gate/m14-fast-3.log`, `/Users/michaeljosephwork/git/stem-splitter/native/artifacts/gate/m14-slow.log`.
