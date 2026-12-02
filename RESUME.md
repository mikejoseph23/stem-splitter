# Stem Splitter — Resume Prompt

## Project Overview

Stem player for practicing along with music: separates a track into drums, bass, vocals and other with Demucs (htdemucs), and plays the stems with faders, mute and solo while separation stays ahead of playback. Two versions:

- **Web version (done, `stem_splitter/`):** Python, PyTorch 2.6.0 on MPS, FastAPI plus a vanilla JS browser UI (`stem-player`, port 8377).
- **Native app (in progress, `native/`):** .NET with Avalonia 12, Core ML engine through a Swift shim (`native/shim/stemmodel-mac`, arm64 + macOS 15), miniaudio shim (`libstemaudio`), Core Audio process taps for live capture (`native/shim/stemcapture-mac/StemCapture.m`, macOS 14.2+), CLI (`stem-splitter`), control socket and MCP server. Plan: `stem-splitter-native-plan.md`.

## Current Status

**Native plan: M1 to M20 done; M21 part B (agent prep for the owner sign-off) is running as an orchestrator worker; then the owner's hands-on M21 sign-off, then M23, then M22.**

- The orchestrator session is `.orchestrator/stem-splitter-native-plan/` (`state.json`, `prompts/`, `notes/`, `processed/`). Resume with `/iadev:orchestrator stem-splitter-native-plan.md`.
- **M21b worker** (`prompts/worker-prompt-m21b-live-signoff-prep.md`, Sonnet), dispatched 2026-12-02 about 02:55. Its job: rebuild the bundle and CLI, walk the checklist as far as an agent can, review the duplex capture fix, investigate GPU use during capture, optionally fix the live-edge rejoin and run loopback checks, then write the summary with the owner's morning handoff. It went quiet from 03:44 to 09:19, then started working again. Its uncommitted work in the tree: `StemCapture.m`, `StemCaptureNative.cs`, new `CaptureTapBufferTests.cs`. **Don't touch these files; they belong to the worker.**
- When its summary lands at `.orchestrator/stem-splitter-native-plan/worker-summary-m21b-live-signoff-prep.md`:
  - process it into the plan (tracker, checkboxes, log), then move it to `processed/`;
  - log `999de50` in the plan;
  - check that the Mac is still muted and that no test app, afplay or tap is left running;
  - give the owner the M21 sign-off Review block.

## What's Done

- Web version v1 (`stem-player-v1-plan.md`).
- Native M1 to M20: engine (Core ML, 42x to 69x on Mac Studio), library format, jobs, audio shim, player, commands/CLI/control, UI shell, file player sign-off, capture spike, live pipeline (D about 8.47 s), capture sources, monitoring and recording, MCP server, live tests (end-to-end delay D plus 60 to 100 ms; a 30-minute capture ran clean).
- M21 part A (`d94e148`, `ef4be4b`).
- Owner bug round 1 fixed (`946c97f`): device dropdowns, fader lag, the drop crash. The crash was a test killing the owner's app; `999de50` makes tests stop only the app copies they launched (`STEM_TEST_MARKER`).
- Benchmarks (`hardware-benchmarks.md`):

  | Machine | Speed |
  |---|---|
  | Mac Studio | 42x |
  | Air M4 | 10.3x |
  | iMac i7-7700K | 3.4x (scratch build only) |

## What's Next

1. **M21 owner sign-off (the real pause).** The owner tests in the app. Hand them:
   - the start command for the prebuilt bundle;
   - the checklist, including the "Carried from M15" and "Carried from M14" items;
   - the three bug-fix checks;
   - a Review block with absolute paths.

   The M15 carried items are: switching the output device, a denied permission, the prompt wording, and whether the app gets its own row in Settings.
2. **M23 (Opus):** tester benchmarks, Intel and Sonoma.
   - Help > "Run Benchmark…" window with "Email Results" (`mailto:` to the `BenchmarkReportEmail` build setting) and "Copy Results". The report holds only hardware and timing.
   - Intel `osx-x64` build.
   - A Sonoma model export trial.
   - Re-benchmark the Air and the iMac with full cleanup. Both must be on and plugged in, and remote writes need the owner's confirmation first.
3. **M22 (Sonnet):** docs and blueprint.
   - Include M19's README MCP section from `processed/worker-summary-m19-mcp-server.md`.
   - Reflect the three machines benchmarked.

## Planning Docs

- `stem-splitter-native-plan.md`: native app plan (M1 to M23, tracker, progress log). Only the orchestrator edits it.
- `stem-player-v1-plan.md`: web version v1 (complete).

## Key File Paths

```
stem_splitter/                 web version (engine, server, web UI)
native/
  dotnet.sh, gate.sh           .NET wrapper; test gate (fast / slow lanes)
  src/StemSplitter.Core/       player, live pipeline, recording, commands
  src/StemSplitter.Platform/Mac/Capture/   capture provider (P/Invoke to libstemcapture)
  src/StemSplitter.App/        Avalonia UI
  src/StemSplitter.Cli/        stem-splitter CLI and MCP server
  shim/stemmodel-mac/          Core ML Swift shim
  shim/stemcapture-mac/        Core Audio process tap shim
  artifacts/Stem Splitter.app  built, signed bundle
  artifacts/stemcapture/tapctl lists and reaps leftover taps (tapctl list; tapctl reap net.iadev)
live-capture-results.md        M15 to M20 capture and delay measurements
hardware-benchmarks.md         Air, iMac and Studio benchmark results
BACKLOG.md                     post-v1 items
.orchestrator/stem-splitter-native-plan/   orchestrator state, prompts, summaries
```

## Recent Git Log

```
999de50 Hardware tests only ever stop the app copy they launched
6e5056a Record M20 part B in the native plan
5b5a6be Measure the live delay end to end on the Mac Studio, and fix system capture on a duplex output
450d383 Log the owner's first-round bug fixes
946c97f Fix the device selectors, fader lag and drop crash path in the native app
dff8673 Move M23 to Opus
0e2f0c0 Record M17 part B in the native plan
56f7aa9 Add libstemcapture and the real macOS capture provider
```

## Any Other Notes

- **The repo is public on GitHub.** Never push without the owner's say-so. Commit freely on `develop`, with no AI attribution.
- **Sound:**
  - Never play audio while the owner is away or asleep.
  - Keep the Mac muted. Check with `osascript -e 'get volume settings'`.
  - Don't change the output device.
- **Process taps:**
  - A force-killed public tap muted the whole Mac during M15. The app now uses private, `CATapMutedWhenTapped` taps and reaps leftovers at startup.
  - If sound goes missing, run `tapctl reap net.iadev`.
- **Old web player:** a `stem-player` started this session may still be running on port 8377 (old pre-M3 code). Don't stop it or use its cache (`~/Library/Caches/stem-splitter/`) without asking.
- **Tests that launch the app** use `open -n -g --env STEM_DATA_DIR=… --env STEM_CACHE_DIR=… --env STEM_TEST_MARKER=…` and only signal pids whose `ps eww` shows the marker.
- **Crash log:** `~/Library/Application Support/stem-splitter/logs/crash.log`.
- **Remote machines** (Air, iMac):
  - Confirm before writing anything on them.
  - Clean up everything afterwards, including Core ML caches: `~/Library/Caches/stem-splitter`, `~/Library/Caches/Cmp` and `NSIRD_stem-splitter_*`.
