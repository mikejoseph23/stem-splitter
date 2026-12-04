# Stem Splitter — Resume Prompt

## Project Overview

Stem Splitter is a practice player: Demucs (`htdemucs`) separates a track into drums, bass, vocals and other, and the stems play with faders, mute and solo while separation stays ahead of playback. Two versions share one library on disk (`docs/library-format.md`):

- **Web version:** `stem_splitter/` (Python, PyTorch 2.6.0 on MPS, FastAPI plus vanilla JS).
- **Native app:** `native/`, released 1.2.0. .NET 10 and Avalonia 12, with a `stem-splitter` CLI and an MCP server built from one command catalog. Shims: `libstemaudio` (C over miniaudio, now with Signalsmith Stretch), `libstemcapture` (Core Audio process taps), `libstemmodel` (Swift over Core ML).

It ships on Mac (Core ML, Sparkle), Windows (ONNX plus DirectML, MSI) and Linux (ONNX on the CPU, AppImage). The model is built on the user's machine from a weightless template. The repo is public at github.com/mikejoseph23/stem-splitter.

## Current Status

**1.2.0 is live in six languages. Since then `develop` gained the practice features (A/B loop, slow down, count-in with tap tempo, transpose) and live attach to an idle app. All lanes are green; nothing is released yet.**

- **Unpushed:** the 4 transpose commits on `develop` (71fe3bb to 0fb5a31), plus c097c50 and earlier docs commits since the last push. `main` was not fast-forwarded (27 commits behind `develop`).
- **Waiting on the owner:**
  1. Confirm the **transpose contract** (marked "pending owner confirmation" in `docs/stem-splitter-native-plan.md` Contracts): snapshot `"transpose"` (int, −6..+6, 0 live), `IPlayer.SetTranspose(int)`, `playback.transpose [semitones]`, `IAudioEngine.SetTranspose(double)`, audio shim ABI 3. Then drop the "pending" marker.
  2. Give the go to push `develop` (and say whether to fast-forward `main`).
  3. **Hands-on, by ear:** loop (I, O, R, Shift+R, shift-drag the waveform); speed (`-` five times to 75%); count-in (`T` taps, `C`, Space, loop restart); transpose (`[` `]`, quality at ±6, no click on or off at 100%); live attach with Firefox (pick it while idle, then press play). The output device can't be software-muted, so agents never play sound.
  4. D10 checks from `distribution-plan.md`: the microphone prompt, Gatekeeper on the MacBook Air, the friend's link.
- **Contracts already confirmed (2026-12-04):** loop, speed, count-in, idle capture targets (capture shim ABI 2).

## What's Done

- Distribution plan D1 to D12, W1 to W7, L1 to L4, I1 to I3; 1.2.0 released (see `distribution-plan.md`).
- 2026-12-04:
  - Fixed all backlog bugs: device placeholder fit, live GPU use (about 34% to 19%), live edge restart, `.live-*` leftovers, and web player latency.
  - Root markdown cleanup.
  - A/B loop, slow down (Signalsmith Stretch), count-in, live attach, transpose.
  - The six-stem spike and plan.

## What's Next

1. Owner confirmations and the push (above).
2. Draft translations for the 5 live-attach strings (`Capture.WaitingForApp`, `Capture.AppStartedPlaying`, `Live.HintAppIdle`, `SourcePicker.AppsOpen`, the CLI "not playing" line) in fr, de, es, ja, zh-Hans.
3. Release 1.3.0 once the hands-on checks pass: version bump, all three builds, LymeDeploy (`native/README.md` "Releasing"; versions are never reused).
4. Backlog "Next" (`BACKLOG.md`): record yourself over the mix, drop `ffmpeg`, Family Hub. **Six-stem is parked** (large; the owner may run it at the end of the week with spare tokens). Start it with `/iadev:orchestrator six-stem-plan.md`: S1 (contract proposal, owner gate) and S2 (templates) can run in parallel.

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
native/shim/stemaudio/                    miniaudio + signalsmith/ (stretch, transpose), ABI 3
native/shim/stemcapture-mac/              process taps, idle app watcher, ABI 2
native/src/StemSplitter.Core/Player/      StemPlayer.*.cs (Loop, CountIn, Transport, Engine), PlaybackSpeed
native/src/StemSplitter.App/MainWindow.axaml   transport (speed and key stack below 1240 px)
native/gate.sh                            fast | slow | hardware | windows | linux
localization/review/<locale>.csv          translation review sheets
```

## Recent Git Log

```text
0fb5a31 Draft the transpose strings in German, Spanish, French, Japanese and Chinese
4981a77 Add a transpose control and bracket shortcuts beside the speed control
56202d8 Add a transpose to the player and a playback.transpose command
71fe3bb Transpose the stem mix in the audio shim on the same stretcher as the speed
c097c50 Point the backlog at the six-stem plan
c9bdf71 Fold the follow-up answers into the six-stem plan as decisions
bc713df Plan the six-stem model option: contracts gate, templates, manifest, N-stem engine and mixer, release
148cfa9 Record the six-stem model spike: speed, memory, export, quality and disk for htdemucs_6s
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
