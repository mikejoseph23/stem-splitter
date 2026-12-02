# Stem Splitter — Resume Prompt

## Project Overview

Stem Splitter is a player for practicing along with music. It uses Demucs (`htdemucs`) to separate a track into drums, bass, vocals and other, and plays the stems with faders, mute and solo while separation stays ahead of playback. There are two versions, and they share one library on disk (`library-format.md`):

- **Web version (`stem_splitter/`):** Python, PyTorch 2.6.0 on MPS, and FastAPI with a vanilla JS UI (`stem-player`, port 8377).
- **Native app (`native/`, v0.3.0):**
  - .NET 10 and Avalonia 12.
  - Core ML engine through a Swift shim.
  - miniaudio audio shim.
  - Core Audio process taps for live capture.
  - A `stem-splitter` CLI and an MCP server, all driven by one command catalog.
  - Two builds, `osx-arm64` and `osx-x64`; runs on macOS 14.2 or later.

## Current Status

**The native plan is complete: M1 to M23 are all done and signed off. The next project is distribution and auto-update.**

- Everything is committed on `develop` and nothing is pushed. The fast lane is green (1107 .NET, 254 Python and 46 JS tests, about 30 s).
- **Open: the final slow lane** (`native/gate.sh slow`, about 16 min) hasn't run since M23's changes. Some of its tests play sound, so mute the output first.
- The orchestrator session for the native plan is finished. Remove its entry from `.orchestrator/active-sessions.json` when convenient.

## What's Done

- Web version v1 (`stem-player-v1-plan.md`).
- Native M1 to M23:
  - **Engine:** Core ML, 42x to 69x on the Mac Studio.
  - **Core features:** library format, jobs, player, CLI and control socket, MCP server, UI.
  - **Live capture:** delay D about 8.5 s; monitoring and recording.
  - **Owner sign-offs:** file player and live (M21, 2026-12-02).
  - **M21 GPU fix:** the meters' GPU use roughly halved.
  - **M23:** a tester benchmark window (Help > Run Benchmark…, Email Results / Copy Results), Intel builds, and a macOS 14 model.
  - **M22:** docs, including `README.md`, `CLAUDE.md` and `native-foundation-blueprint.md`.
- Benchmarks in `hardware-benchmarks.md`:

  | Machine | Speed |
  |---|---|
  | Mac Studio | 42x |
  | Air M4 | 10.7x |
  | iMac i7 Intel | 3.4x |

## What's Next

**Get the native app into distribution with working auto-update.** Start by writing a planning doc (`/iadev:make-planning-document`).

The starting points are in `BACKLOG.md`: the "Native app auto-update" entry and the "Licensing and a signed installer" entry.

- **Seams already in place, all no-op today:**
  - `IUpdateService` (`NoUpdates`)
  - `ILicenseService`
  - `native/build/package.sh` (a stub)
- **Updater choice:**
  - The backlog leans toward NetSparkleUpdater: a .NET port of Sparkle with an Avalonia UI package that uses the same appcast and EdDSA signatures, so `/iadev:ship-it` (Paddle desktop mode) carries over.
  - Velopack is the alternative.
  - Both notes were written from memory, so verify them first.
- **Signing:**
  - `make-app.sh` signs with an "Apple Development" identity today, or `STEM_CODESIGN_IDENTITY`.
  - Distribution needs Developer ID signing, notarization and a DMG (`/iadev:macos-dmg-notarize`).
  - Mind the hardened runtime and the entitlements for microphone and system audio capture (`NSMicrophoneUsageDescription`, `NSAudioCaptureUsageDescription`).
- **Two builds:** arm64 and x64 each need their own appcast entry, or a feed chosen by architecture.
- **Open questions:**
  - **Model weights:** the Demucs weights have no clear license and aren't distributed. Testers currently have to convert the model themselves. Decide how a tester gets a model, and where the manifest and archives are hosted.
  - **Licensing:** does it ship now (backend `~/git/licensing-server`) or later?
  - **Benchmark report address:** `BenchmarkReportEmail` is empty. Set it in `native/Directory.Build.props` for tester builds.
- **Housekeeping:** run the slow lane once with the output muted.

## Planning Docs

- `stem-splitter-native-plan.md`: native app plan, M1 to M23, all complete. Candidate for `/iadev:repo-markdown-cleanup`.
- `stem-player-v1-plan.md`: web version v1, complete.

## Key File Paths

```
native/
  dotnet.sh, gate.sh           .NET wrapper (always use it); test gate (fast / slow / hardware)
  Directory.Build.props        version 0.3.0, BenchmarkReportEmail, RID flow
  build/make-app.sh            builds and signs "Stem Splitter.app" (STEM_APP_RID=osx-x64 for Intel)
  build/install-cli.sh         links ~/.local/bin/stem-splitter (--rid osx-x64)
  build/package.sh             installer stub (distribution work goes here)
  src/StemSplitter.Core/       logic, commands, update and license seams
  src/StemSplitter.Hosting/    the one composition root (register an updater here)
  src/StemSplitter.App/        Avalonia UI
  shim/                        stemaudio (C), stemmodel-mac (Swift), stemcapture-mac (ObjC)
  artifacts/Stem Splitter.app  current signed bundle
scripts/export_native_model.py model export (--macos 14 for the Sonoma model)
native-foundation-blueprint.md how the core is structured for a second product
hardware-benchmarks.md         measured machines, "How to send a benchmark"
BACKLOG.md                     later phases, including auto-update and licensing
```

## Recent Git Log

```
c351cd9 Record M22 in the native plan
c81b5e7 Write the native docs and blueprint, complete the notices and bump to 0.3.0
e18d2d8 Start M22 in the native plan
8f04ce3 Record M23 in the native plan
aea30a3 Add the tester benchmark window, Intel builds and a macOS 14 model
326f7f0 Record the M21 sign-off and start M23 in the native plan
fb1094d Record M21 part B in the native plan
5a3e841 Explain the live GPU use and record the remaining UI and live-edge follow-ups
```

## Any Other Notes

- **The repo is public on GitHub.** Never push without the owner's say-so. Commit freely on `develop`, with no AI attribution.
- **Never kill processes by pattern** (`pkill`, `killall`). On 2026-12-02 a worker's `pkill -f "x"` restarted dozens of the owner's processes. Kill only pids you started.
- **Sound:** don't play audio or unmute without the owner's OK, and don't change the output device. The hardware and slow lanes play sound.
- **Experiments:** set `STEM_DATA_DIR` and `STEM_CACHE_DIR` to temp folders; the defaults are the owner's real library.
- **Tests that launch the app** use `open -n --env STEM_TEST_MARKER=…` and only signal pids whose `ps eww` shows the marker.
- **Process taps:** if sound goes missing, run `native/artifacts/stemcapture/tapctl reap net.iadev`.
- **Crash log:** `~/Library/Application Support/stem-splitter/logs/crash.log`.
- **Remote machines** (`Mikes-iMac.local`, `Macs-MacBook-Air.local`, via SSH): confirm with the owner before writing anything there. Clean up afterwards, including `~/Library/Caches/stem-splitter` and `$TMPDIR/TemporaryItems/NSIRD_stem-splitter_*`.
- **Workers:** keep experiments time-boxed; an open-ended rebuild-and-play loop annoyed the owner on 2026-12-02.
