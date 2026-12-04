# Worker summary: M17 part B (macOS capture)

**Status:** Completed

**Start:** 2026-12-02 00:26  **End:** 2026-12-02 00:49

**Commit:** `56f7aa9` (Add libstemcapture and the real macOS capture provider). Not pushed.

## Milestone items

| Item | Done |
|---|---|
| `libstemcapture` (private taps, `CATapMutedWhenTapped`, no IO start on the UI thread, lock-free ring, flat C ABI, `build.sh` into `runtimes/osx-arm64/native/`, gitignored, startup reaper) | Done |
| `MacCaptureProvider` (audible apps by display name with helpers, System excluding this app, input devices through `IAudioEngine`, mute on by default, retarget on process-list change, released on every exit path) | Done |
| Permission state for system audio and microphone, request flow, denied-means-silence detection | Done (denied case not exercised on hardware, see issues) |
| Events: output device or format change (rebuild), source quit and restart, sustained silence | Done (device change covered by fast tests only) |
| `capture.sources`, `capture.start --app/--system/--input/--simulate`, `capture.stop` with CLI verbs, real sources | Done (commands were part A; the real sources now work through them) |
| Fast tests with a fake provider, hardware-lane tests driving the bundle | Done |
| Earlier items (job pause, tier calibration p99, Formatter, `.live-*` recovery, stubs, host wiring) | Done in part A |

## What was built

- `native/shim/stemcapture-mac/StemCapture.m`, `build.sh`, `README.md`. `build.sh` also builds `native/artifacts/stemcapture/tapctl` (from the spike's source, unchanged) for inspecting and reaping public taps.
- `StemSplitter.Platform/Mac/Capture/`: P/Invoke, `IMacCaptureNative` seam (real and fake), `MacProcessGroups`, `MacTapCaptureStream`, `EngineInputCaptureStream`, `LinearRateAdapter`. `MacCaptureProvider` and `MacPermissions` rewritten (provider also implements the new `ICaptureCleanup`).
- Core: `ICaptureCleanup` (new, `Core/Live`), `CaptureController` holds the input device open for `--input`, `StemPlayer.HoldInput(bool, string? deviceId = null)`, `FakeCaptureProvider.ReapCalls`. Hosting: `AppHost` calls `ReapLeftovers` once at startup.
- Build: `make-app.sh` checks `libstemcapture.dylib` came along (Info.plist already had `NSAudioCaptureUsageDescription`). `gate.sh hardware` builds the bundle and runs `tapctl reap net.iadev` before and after.
- Appended an "M17 notes" section to `live-capture-results.md`.

## Test status

- `native/gate.sh fast`: GREEN, 1042 tests (was 991), 0 failed, 30 s wall (limit 3 min). Python and JS fast lane green.
- Hardware, run individually (each ran with the real bundle started by `open`, no prompt appeared):
  - By app (afplay, 440 Hz at -20 dBFS): delay 9.300 s from the saved calibration, nothing at the master before the delay, master peak 0.003160 after it (expected 0.003162 at -30 dB master), 0 late windows, followed an afplay restart (SourceQuit, then "playing again"), recorded session tone amplitude 0.0990 against 0.1000, stop restored the previously open file track. About 32 s.
  - Whole system: same tone amplitude 0.0990 in the recorded session, 15.1 s captured, 0 late windows. About 22 s.
  - Input device (Scarlett 2i2): 8.5 s, no prompt (microphone already granted), 0 late windows. About 14 s.
  - Shim in the test process (3 tests, no tap, no prompt): library loads, processes listed, permission read, 0 leftover taps.
- After every run: `tapctl list net.iadev` showed 0 public taps, the default output was `Mac Studio Speakers`, no `Stem Splitter` process left. The bundle `native/artifacts/Stem Splitter.app` was rebuilt at the end and is not running.
- I did not run the whole `native/gate.sh hardware` lane (it plays music through the speakers in other tests); the three new hardware classes were run by filter.

## Issues and notes for the orchestrator

1. **No contract change.** Additions only: `ICaptureCleanup` (Core/Live), `StemPlayer.HoldInput(hold, deviceId)`. `CaptureEventKind` was not extended: the UI parses it by name (`CorePlayerFeed`), so a new member would throw there. "Waiting for permission", "no audio arriving" and silence use `SilenceSuspected` with their own sentence; "app is playing again" and "audio is arriving again" use `FormatChanged`.
2. **The whole-system test mutes the owner's other audio** (Firefox and Windows App were playing) for about 15 s. That is what system capture is. The `Windows App` and `Firefox` rows show in `capture sources` because they have audio output running; other users' sessions are filtered out.
3. **Not exercised on hardware:** an output device change mid-capture (this Mac has one output; the rebuild, the rate conversion and the sentence are covered by fast tests on a fake shim), a denied system-audio permission (the grant already exists; the M15 note that the switch would not turn off still stands), the prompts' wording, Safari/WebKit helper grouping (uses a private lookup `responsibility_get_pid_responsible_for_pid`, loaded at run time, restricted to `com.apple.WebKit.*` processes; fails soft to the executable name). Chrome helpers group by path under `Google Chrome.app`.
4. **Private API use:** `TCCAccessPreflight` (read only, run-time loaded) for the system-audio state, as the M15 notes allowed. It returns `Unknown` when the symbol is missing, and `Unknown` does not block a start. The OS caches its answer per process, so `MacPermissions` remembers a grant it saw itself.
5. **A start while the prompt is up:** `capture start` returns after 2 s and the player shows "Waiting for permission..." as a notice; the capture starts by itself when the user clicks Allow. Verified with a fake blocked start, not with a real prompt.
6. **Delay value:** `capture start` reported `delaySeconds` 9.300 in the test data root and 8.465 in a copy, because the two settings files hold different tier calibrations (window p99 stored). Not a bug; the M20 part B end-to-end measurement is still to do.
7. **A rebuilt tap leaves a short gap** (about the settle time plus the tap creation); the live session sees fewer samples for that moment. Not measured.
8. For `--input`, if the chosen device cannot be opened when the player goes live, the player drops the input (existing behavior) and the capture then reports silence after 5 s; there is no hard error at start.

## Commands for the M21 sign-off

Start the app (always `open`, never the binary):

```bash
open "/Users/michaeljosephwork/git/stem-splitter/native/artifacts/Stem Splitter.app"
```

Play something in Spotify or a browser, then (the CLI is `native/build/install-cli.sh` once, then `stem-splitter` on the PATH; or `native/dotnet.sh native/artifacts/bin/StemSplitter.Cli/debug/stem-splitter.dll ...`):

```bash
stem-splitter capture sources                 # lists apps that are playing; use the name exactly as shown
stem-splitter capture start --app Spotify     # or: --app "Google Chrome" / --app Safari / --app Firefox
stem-splitter capture start --system          # everything the Mac plays, except Stem Splitter
stem-splitter capture start --input "Scarlett 2i2 USB"
stem-splitter master gain -12                 # keep the output quiet while testing
stem-splitter capture stop                    # restores the source, returns to the file track that was open
```

If the Mac ever sounds silent after a crash: `native/artifacts/stemcapture/tapctl list`, then `tapctl reap net.iadev`. The shim's taps are private and muted only while read, so a crash should not need it.

## Review Materials

- `/Users/michaeljosephwork/git/stem-splitter/native/shim/stemcapture-mac/README.md` (what the shim does and why a crash cannot silence the Mac)
- `/Users/michaeljosephwork/git/stem-splitter/live-capture-results.md` ("M17 notes" inside the capture spike section)
- Hardware measurements: `/Users/michaeljosephwork/git/stem-splitter/native/artifacts/gate/m12-measurements.txt` (last lines)
- Running app for the sign-off: `open "/Users/michaeljosephwork/git/stem-splitter/native/artifacts/Stem Splitter.app"`
