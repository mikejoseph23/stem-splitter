# Stem Splitter — Resume Prompt

## Project Overview

Stem Splitter is a practice player: Demucs (`htdemucs`) separates a track into drums, bass, vocals and other, and the stems play with faders, mute and solo while separation stays ahead of playback. Two versions share one library on disk (`docs/library-format.md`):

- **Web version:** `stem_splitter/` (Python, PyTorch 2.6.0 on MPS, FastAPI plus vanilla JS).
- **Native app:** `native/`, v1.1.0. .NET 10 and Avalonia 12, with a `stem-splitter` CLI and an MCP server built from one command catalog.

The native app runs on three platforms:

- **Mac:** Core ML, Sparkle updates, notarized DMGs.
- **Windows:** ONNX Runtime with DirectML, a signed per-user MSI, its own updater.
- **Linux:** ONNX on the CPU, an AppImage.

The model is built on the user's machine from a weightless template ("option 3"). The repo is public at github.com/mikejoseph23/stem-splitter. Work runs from `distribution-plan.md` through `/iadev:orchestrator` (session `distribution-plan`).

## Current Status

**1.2.0 (build 4) is live in six languages (en, fr, de, es, ja, zh-Hans) on Mac, Windows and Linux. LymeDeploy release 1.2.0, Cloudflare purged by prefix, tagged `v1.2.0`, `develop` and `main` pushed.** I3 is complete (2026-12-04).

- **Live:** https://www.iadev.net/stem-splitter/ plus `/fr/ /de/ /es/ /ja/ /zh-hans/`, for testers only. Each language page has its own screenshot (`deploy/screenshot-<lang>.png`).
- **Translations** are machine drafts still marked needs review (`localization/review/<locale>.csv`).
- **Fixed in 1.2.0:** strip names (Input, Master, stems) sit in a down-only `Viewbox` so German, French and Spanish no longer clip (`StripLabelFitTests`).
- **Not verified:** a real 1.1.0 to 1.2.0 auto-update on a tester machine; the Settings language picker; fr, es and zh-Hans app windows by eye; Windows and Linux UIs in any language; mixer, live and library views in any language.
- **Waiting on the owner:**
  1. **D10 hands-on:** the microphone prompt on the notarized build shows our text and a relaunch doesn't re-ask; Gatekeeper on the MacBook Air from the download page; send the friend the link and record their machine and first benchmark.
  2. **Contract confirmations (all additive):** `settings.get/set` `language` (I1); the Linux manifest entry and `ICaptureThroughAudioEngine` (L1); manifest format 3 (W2); doctor `compute`/`engine` fields (W1); the Windows pipe name and ACL (W4).
  3. **D13:** the Mac first-run permissions notice (Sonnet, not started).
  4. **G1:** licence gate before any sale.
- **Owner chores:** check SmartScreen from a real browser download; move `~/Desktop/stem-splitter-eddsa.key` into the password manager.

## What's Done

- **D1 to D10 (Mac), D12 and W1 to W7 (Windows), L1 to L4 (Linux), I1 to I3 (localization):** see the Progress Log in `distribution-plan.md`.
- **D11 docs wrap-up:** done (`035e9d8`): the Releasing section of `native/README.md`, the CLAUDE.md Engine Decision, BACKLOG cleanup. Slow lane green.

## What's Next

1. D10 owner checks (above). 1.2.0 gives any 1.1.0 install a real update to observe.
2. Native review loop: speakers edit `localization/review/<locale>.csv`, then `L review import <locale>` (dry run), `--write`, re-export, commit.
3. Look at the mixer, live view and library per language with a song open (ask before playing sound; keep output muted).
4. Backlog: the "Choose a device" placeholder is cut off in every language.

To resume orchestration: `/iadev:orchestrator distribution-plan.md`.

## Planning Docs

- `distribution-plan.md`: the active plan, with a tracker, a Progress Log and owner decisions:
  - D1 to D13 and G1 (licence gate before any sale)
  - Windows W1 to W7, Linux L1 to L4, Localization I1 to I3
- `docs/stem-splitter-native-plan.md`: native app M1 to M23, complete. Its Contracts section still governs.
- `docs/stem-player-v1-plan.md`: web version v1, complete.

## Key File Paths

```text
distribution-plan.md                  active plan and Progress Log
localization.json                     surfaces and languages for /iadev:localize
localization-glossary.md              never-translate list, per-language terms
localization/review/<locale>.csv      review sheets (770 rows each); state in localization/state/
native/src/StemSplitter.Core/Localization/CoreStrings*.resx
native/src/StemSplitter.ViewModels/Localization/UiStrings*.resx
native/src/StemSplitter.App/Localization/ViewStrings*.resx
deploy/index.html                     page template; copy in deploy/i18n/<lang>.json, languages.json
deploy/deploy.yaml                    LymeDeploy project stem-splitter-downloads
native/build/stage-release.sh         stage (--mac-published), release_staging.py, pack-for-lymedeploy.sh, verify-published.sh
native/build/windows/                 MSI pipeline (BEAST, signing task)
native/build/linux/                   AppImage build
native/gate.sh                        fast | slow | hardware | windows | linux
.orchestrator/distribution-plan/      state.json, prompts/, processed/ summaries
```

## Recent Git Log

```text
Record D11 and update the resume prompt and backlog (this commit)
d6f0eb2 Pin the release staging test to the live 1.2.0 Windows feed
035e9d8 Document the full release sequence and update the backlog for 1.2.0
596f905 Record the 1.2.0 Cloudflare purge
4c6d745 Record the 1.2.0 localized publish
08a9b68 Keep the published update feeds from release 1.2.0
e8dd0ba Record the strip label fix and the 1.2.0 rebuild
caaaebe Retake the 1.2.0 page screenshots with whole strip names
67a5631 Shrink strip names to fit instead of cutting them short
```

## Any Other Notes

- **Running things:** always `native/dotnet.sh`; lanes only through `native/gate.sh`.
- **Temp folders:** set `STEM_DATA_DIR` and `STEM_CACHE_DIR` for every experiment.
- **See the app in a language:** run `native/build/make-app.sh`, then:

  ```bash
  open -n --env STEM_LANGUAGE=de --env STEM_DATA_DIR=<tmp> --env STEM_CACHE_DIR=<tmp> "native/artifacts/Stem Splitter.app"
  ```

  Add `--env STEM_SHOW=settings|picker|library` to open a sheet.
- **Skill helper:** `L() { python3 -I ~/.claude/skills/iadev/skills/localize/scripts/localize.py "$@"; }`. Parallel runs must pass both `--lang` and `--surface`.
- **Machines:**
  - BEAST: `ssh michaeljoseph@192.168.50.39`, a shared server with WSL Ubuntu
  - DevBox1: `ssh michaeljoseph-work@192.168.50.42`, no GPU or audio
  - SSH lands in cmd.exe, so use PowerShell `-EncodedCommand`
- **Publishing:** the full sequence is in `native/README.md` "Releasing". Purge Cloudflare by Prefix in the dashboard (the token is not on the LymeDeploy server). `build-msi.sh` and `build-appimage.sh` refuse a dirty tree.
- **LymeDeploy:** release versions are never reused (1.1.0 through 1.1.0.3 and 1.2.0 are taken). Probing a not-yet-published installer URL makes Cloudflare cache the 404 for 30 days; don't do it.
- **Never commit:** weights, models, MSIs, AppImages, DMGs, keys, `test-tracks/`.
- **Never run** `pkill` or `killall`.
