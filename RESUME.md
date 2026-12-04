# Stem Splitter — Resume Prompt

## Project Overview

Stem Splitter is a practice player: Demucs (`htdemucs`) separates a track into drums, bass, vocals and other, and the stems play with faders, mute and solo while separation stays ahead of playback. Two versions share one library on disk (`library-format.md`):

- **Web version:** `stem_splitter/` (Python, PyTorch 2.6.0 on MPS, FastAPI plus vanilla JS).
- **Native app:** `native/`, v1.1.0. .NET 10 and Avalonia 12, with a `stem-splitter` CLI and an MCP server built from one command catalog.

The native app runs on three platforms:

- **Mac:** Core ML, Sparkle updates, notarized DMGs.
- **Windows:** ONNX Runtime with DirectML, a signed per-user MSI, its own updater.
- **Linux:** ONNX on the CPU, an AppImage.

The model is built on the user's machine from a weightless template ("option 3"). The repo is public at github.com/mikejoseph23/stem-splitter. Work runs from `distribution-plan.md` through `/iadev:orchestrator` (session `distribution-plan`).

## Current Status

**1.1.0 is live for Mac, Windows and Linux on one English page (LymeDeploy release 1.1.0.3). The five-language drafts are committed but not released.**

- **Live:** https://www.iadev.net/stem-splitter/, for testers only (the URL isn't published anywhere).
  - `1.1.0.2`: the "Two ways to get music in" modes section and "Practice"
  - `1.1.0.3`: the Linux AppImage plus the signed `latest-linux-x64.json`
  - Mac and Windows files are unchanged since 1.1.0.1
  - Cloudflare was purged
- **Languages:** fr, de, es (Latin American, usted), ja and zh-Hans are drafted for the app and the page, all marked needs review. The shipped builds are English-only, and the page is published in English only (`--languages en`).
- **GitHub:** `develop` and `main` are pushed through `e59325d`. Later commits (L4, the publishes) are local, so push both on the owner's say-so.
- **Siblings:** MikeDown, MikeDirStat and `claude-shared-settings` (the `/iadev:localize` skill) are localized and pushed.
- **Waiting on the owner:**
  1. **Next release with languages (I3):** a new app version, for example 1.2.0. Rebuild the Mac DMGs, the MSI and the AppImage, then publish the page in six languages. Ship the unreviewed drafts, or wait for native review? (Recommended: ship.)
  2. **Contract confirmations (all additive):**
     - `settings.get/set` `language` (I1)
     - the Linux manifest entry and `ICaptureThroughAudioEngine` (L1)
     - manifest format 3 (W2)
     - doctor `compute`/`engine` fields (W1)
     - the Windows pipe name and ACL (W4)
  3. **D13:** the Mac first-run permissions notice (Sonnet, not started).
  4. **Linux testers:** L4 is "done when" a tester runs the AppImage and the model builds on their machine.
- **Owner chores:**
  - Check SmartScreen from a real browser download.
  - Move `~/Desktop/stem-splitter-eddsa.key` into the password manager.

## What's Done

- **D1 to D10:** Mac distribution, with 1.1.0 build 3 published (Sparkle EdDSA key in the keychain, account `stem-splitter`). D6 and the N to N+1 update test were skipped by the owner.
- **L4 (Linux release):** published as 1.1.0.3, with a "Check for updates now" button in Settings. The FUSE note on the page says `fuse3`.
- **D12, W1 to W7 (Windows):**
  - ONNX engine with DirectML (`ep.dml.disable_graph_fusion=1`, a self-check at load, CPU fallback)
  - seams, a WiX MSI built on BEAST and signed with Azure Artifact Signing (`StemSplitterRemoteMsiBuild` task)
  - updater feed `latest-win-x64.json`, published
- **L1 to L3 (Linux):**
  - Platform/Linux, `libstemaudio.so`
  - an AppImage that bundles both native libraries and rebuilds byte for byte
  - `gate.sh linux` (WSL on BEAST)
  - `native/build/lane-lock.sh` stops remote lanes from colliding
  - WSL ends every process 10 to 30 s after the last `wsl.exe` session detaches, so walks keep a session open
- **Open source:**
  - the README rewritten
  - a source code link on the page
  - a Fable "Two ways to get music in" modes section
- **I1:** every UI string comes from `.resx`:
  - `CoreStrings` 385, `UiStrings` 160, `ViewStrings` 150 (`{l:Tr Key}`)
  - the page renders from `deploy/i18n/<lang>.json`
  - CLI, MCP and logs stay English; the GUI translates core sentences by matching English templates (`SentenceTranslator`)
  - pseudo-locale `qps-ploc`
- **I2:** fr, de, es, ja and zh-Hans drafted by a Fable session with 20 subagents using the new `/iadev:localize` skill (in `~/git/claude-shared-settings`). All strings need review.
- **Not checked visually:** mixer strips, the live view and the library in any language; the fr, es and zh-Hans app windows.

## What's Next

1. **I3, the localized release**, on the owner's go:
   - Translate the strings L4 added first (the Linux page copy and the "Check for updates now" button): `L update --work <scratch>` per language (pass `--lang` and `--surface`), draft, `L apply`, `L check`.
   - Bump the version in `native/Directory.Build.props` and `pyproject.toml`.
   - Run `package.sh`, then `windows/build-msi.sh`, then `linux/build-appimage.sh` and `make-feed.sh`.
   - Run `stage-release.sh` without `--languages en`, so all six pages are staged.
   - Add the language smoke tests and purge URLs to `deploy.yaml` (see its header), then re-apply it.
   - Pack and verify, then the owner purges Cloudflare.
2. **Look at the mixer, live view and library per language** with a song open. Also check that the Spanish "behind live" hover label fits. Ask before playing sound and keep the output muted.
3. **Review loop:** native speakers edit `localization/review/<locale>.csv`. Then `L review import <locale>` (dry run), `--write`, re-export, commit.
4. **Push** `develop` and `main` when the owner says so.

To resume orchestration: `/iadev:orchestrator distribution-plan.md`.

## Planning Docs

- `distribution-plan.md`: the active plan, with a tracker, a Progress Log and owner decisions:
  - D1 to D13 and G1 (licence gate before any sale)
  - Windows W1 to W7, Linux L1 to L4, Localization I1 to I3
- `stem-splitter-native-plan.md`: native app M1 to M23, complete. Its Contracts section still governs.
- `stem-player-v1-plan.md`: web version v1, complete.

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
f647dd6 Record the 1.1.0.3 Linux publish
982a298 Keep the published update feeds from release 1.1.0.3
9cbc11c Record L4: the Linux release is ready to publish
6c4f3ce Move the Linux release to 1.1.0.3 and keep the live Windows feed
8213d1a Offer the Linux AppImage on the download page and in the README
cf0ef0d Stage, pack and verify the Linux AppImage and its feed
c5889d2 Record the 1.1.0.2 page publish
e1a0f18 Add a Check for updates now button to Settings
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
- **LymeDeploy:** release versions are never reused (1.1.0 through 1.1.0.3 are taken). Probing a not-yet-published installer URL makes Cloudflare cache the 404 for 30 days; don't do it.
- **Never commit:** weights, models, MSIs, AppImages, DMGs, keys, `test-tracks/`.
- **Never run** `pkill` or `killall`.
