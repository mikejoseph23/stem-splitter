# Stem Splitter — Resume Prompt

## Project Overview

Stem Splitter is a practice player: Demucs (`htdemucs`) separates a track into drums, bass, vocals and other, and the stems play with faders, mute and solo while separation stays ahead of playback. Two versions share one library on disk (`docs/library-format.md`):

- **Web version:** `stem_splitter/` (Python, PyTorch 2.6.0 on MPS, FastAPI plus vanilla JS).
- **Native app:** `native/`, released 1.2.0. .NET 10 and Avalonia 12, with a `stem-splitter` CLI and an MCP server built from one command catalog. Shims: `libstemaudio` (C over miniaudio, now with Signalsmith Stretch), `libstemcapture` (Core Audio process taps), `libstemmodel` (Swift over Core ML).

It ships on Mac (Core ML, Sparkle), Windows (ONNX plus DirectML, MSI) and Linux (ONNX on the CPU, AppImage). The model is built on the user's machine from a weightless template. The repo is public at github.com/mikejoseph23/stem-splitter.

## Current Status

**`develop` has the practice features, live attach to an idle app, transpose, an optional ffmpeg (built-in decoder) and, in flight, automatic tempo detection for the count-in. Nothing released or pushed since 1.2.0.**

- **In flight:** a background agent (`tempo`, Opus) is replacing tap-first count-in with beat detection from the drums stem (the owner rejected tapping a tempo first). Committed so far: b797638 to 61d754c (detector, count-in on the detected beat with a pre-roll fallback, UI showing detected or tapped, docs). It was still running lanes (fast, slow, windows, linux) and a paused screenshot to `/private/tmp/claude-503/s/718431166790/scratchpad/tempo/countin.png`. Check `git log` and the lanes before trusting it.
- **Dogfood build:** `native/artifacts/Stem Splitter.app` (dev bundle id `net.iadev.stem-splitter.dev`, no update feed, real library and settings), built from 678a268, before the tempo work. Rebuild with `native/build/make-app.sh` once the tempo agent is done.
- **Unpushed:** 21 commits on `develop`; `main` is 39 behind.
- **Waiting on the owner:**
  1. Confirm three contracts marked "pending owner confirmation" in `docs/stem-splitter-native-plan.md`:
     - **Transpose:** snapshot `"transpose"` (int, −6..+6, 0 live), `IPlayer.SetTranspose(int)`, `playback.transpose`, `IAudioEngine.SetTranspose(double)`, audio shim ABI 3.
     - **Decoder:** settings key `decoder` (`auto|builtin|ffmpeg`), doctor ffmpeg check optional, and a native-only per-track `decoder` file in the library folder (absent means ffmpeg; readers ignore unknown files).
     - **Detected tempo:** whatever the tempo agent added (read its paragraph).
  2. The go to push `develop`, and whether to fast-forward `main`.
  3. Hands-on, by ear: loop, speed, the new count-in, transpose, decoder with a real M4A, live attach with Firefox. D10 checks from `distribution-plan.md`.
- **Already confirmed (2026-12-04):** loop, speed, count-in (the original tap version), idle capture targets (capture shim ABI 2).

## What's Done

- Distribution plan D1 to D12, W1 to W7, L1 to L4, I1 to I3; 1.2.0 released.
- 2026-12-04: backlog bugs fixed, A/B loop, slow down (Signalsmith Stretch), count-in, live attach to idle apps, transpose (Key control, `[` `]`), six-stem spike and plan (parked).
- 2026-12-05: Decoder setting (Automatic, Built-in only, ffmpeg) using the OS decoder (ExtAudioFile on Mac, Media Foundation on Windows, miniaudio on Linux) with gapless handling (`GaplessInfo.cs`), and an ffmpeg install guide with "Check again". ffmpeg gives format coverage only, no speed gain.

## What's Next

1. When the tempo agent reports: review its numbers, lanes and screenshot, rebuild the dogfood app, and ask the owner to confirm the pending contracts and push.
2. Remove the "pending owner confirmation" markers once confirmed.
3. Draft translations for the 5 live-attach strings (`Capture.WaitingForApp`, `Capture.AppStartedPlaying`, `Live.HintAppIdle`, `SourcePicker.AppsOpen`, the CLI "not playing" line).
4. Release 1.3.0 after the hands-on checks: version bump, all three builds, LymeDeploy (`native/README.md` "Releasing"; versions never reused).
5. Backlog Next: record over the mix, Family Hub. The "drop ffmpeg" line in `BACKLOG.md` is now done and should come out. Six-stem stays parked (`/iadev:orchestrator six-stem-plan.md`).

## Planning Docs

- `six-stem-plan.md`: 16 milestones (S1 to S16, all not started) for an optional 6-stem `htdemucs_6s`; 4 stays the default. FU1 to FU8 were answered and folded in.
- `six-stem-spike.md`: the measurements behind it (6s about 4 to 8% slower, 1.5x disk, needs its own templates, piano weak).
- `distribution-plan.md`: release plan; D10 owner checks, D13 (Mac first-run permissions notice) and G1 (licence gate before any sale) remain.
- `docs/stem-splitter-native-plan.md`: native M1 to M23, complete. Its Contracts section governs.

## Key File Paths

```text
BACKLOG.md                                Now / Next / Later
six-stem-plan.md, six-stem-spike.md       parked six-stem work
docs/stem-splitter-native-plan.md         Contracts (player state, seams, catalog)
native/shim/stemaudio/                    miniaudio + signalsmith/ (stretch, transpose) + OS decoders, ABI 3
native/src/StemSplitter.Core/Audio/       FfmpegDecoder, GaplessInfo, decoder fallback
native/shim/stemcapture-mac/              process taps, idle app watcher, ABI 2
native/src/StemSplitter.Core/Player/      StemPlayer.*.cs (Loop, CountIn, Transport, Engine), PlaybackSpeed
native/src/StemSplitter.App/MainWindow.axaml   transport (speed and key stack below 1240 px)
native/gate.sh                            fast | slow | hardware | windows | linux
localization/review/<locale>.csv          translation review sheets
```

## Recent Git Log

```text
61d754c Document the detected tempo for the count-in, pending owner confirmation
750a2a4 Show the count-in tempo and whether it was detected or tapped
a18d0ae Count in on the song's detected beat, with a pre-roll when there is none
b797638 Detect the beat grid from the separated drums as the chunks arrive
678a268 Let STEM_SHOW=guide open a file the way a drop does, for screenshots of the ffmpeg guide
15def8a Add a Decoder choice to Settings and an ffmpeg install guide
78cb2bd Add a decoder setting so ffmpeg is optional in the native app
a0f29b6 Decode song files in the audio shim and expose them as a platform decoder
```

## Any Other Notes

- **Running things:** always `native/dotnet.sh`; lanes only through `native/gate.sh`.
- **Temp folders:** set `STEM_DATA_DIR` and `STEM_CACHE_DIR` for every experiment.
- **Parallel agents:** use git worktrees and cherry-pick onto `develop`; no feature branches.
  - Worktrees lack gitignored inputs (`.venv`, `test-tracks`), so agents symlink them.
  - Remove the symlinks (never their targets) before `git worktree remove`.
- **Known flakes to watch:** the ja 980x660 placeholder fit test and a count-in feeder-thread timeout (each seen once).
- **Follow-ups:**
  - `Shortcuts.All` is a static per-process list.
  - `.orchestrator/stem-splitter-native-plan` and `stem-player-v1-plan` can be deleted.
  - Offer a `docs/README.md` index.
- **Machines:**
  - BEAST: `ssh michaeljoseph@192.168.50.39`, WSL Ubuntu.
  - DevBox1: `ssh michaeljoseph-work@192.168.50.42`.
  - SSH lands in cmd.exe, so use PowerShell `-EncodedCommand`.
- **Publishing:** purge Cloudflare by prefix in the dashboard. Never probe a not-yet-published installer URL: Cloudflare caches the 404 for 30 days.
- **Never commit:** weights, models, MSIs, AppImages, DMGs, keys, `test-tracks/`. **Never run** `pkill` or `killall`.
