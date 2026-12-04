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

**1.1.0 is live for Mac and Windows. Linux is built and tested but not published. The app and the page are translated into five languages as drafts, awaiting your decisions.**

- **Live:** https://www.iadev.net/stem-splitter/ (LymeDeploy `stem-splitter-downloads`, release 1.1.0.1). Testers only; the URL isn't published anywhere.
- **GitHub:** `origin/develop` is at `4d00c8f`. About 20 later commits are local only:
  - modes section, Practice spelling
  - L1 to L3, I1, I2, plan records
  - push on the owner's say-so
- **Decided (2026-12-03): Spanish is Latin American (es-419) with usted, in every product.** Stem Splitter's Spanish is still Spain's with tú and must be redrafted (step 2 of What's Next).
- **In flight:** a Sonnet worker is updating `/iadev:localize` in `~/git/claude-shared-settings` with lessons from the three runs: a scope guard on `L update`, per-agent scratch folders, punctuation-only keys, the SwiftPM `xcstringstool sync` recipe, `extra_files`, a pseudo-locale clash warning, shared register defaults. Check `git log` there for its commits.
- **Sibling repos:** MikeDown and MikeDirStat were localized the same way today, committed locally and not pushed. See their `RESUME.md`.
- **Waiting on the owner:**
  1. Push and release for each product. MikeDown needs a new minor npm version (0.5.0) and a new minor extension version for the new core API; MikeDirStat ships the languages in 1.0.1.
  2. **I3, the localized release:** ship the unreviewed drafts now, or wait for native review? (Recommended: ship.)
  3. **Publish as LymeDeploy release `1.1.0.2`.** It would include the page's modes section, "Practice", and possibly Linux and the languages.
  4. **L4:** reuse the Sparkle `stem-splitter` key to sign Linux updates (recommended yes). Add a "Check for Updates" button in Settings, because the native menu doesn't show on X11.
  5. **Contract confirmations (all additive):**
     - `settings.get/set` `language` (I1)
     - the Linux manifest entry and `ICaptureThroughAudioEngine` (L1)
     - manifest format 3 (W2)
     - doctor `compute`/`engine` fields (W1)
     - the Windows pipe name and ACL (W4)
  6. **D13:** the Mac first-run permissions notice (Sonnet, not started).
- **Owner chores:**
  - Purge Cloudflare after each publish (page, appcasts, `latest-*.json`, both hosts).
  - Check SmartScreen from a real browser download.
  - Move `~/Desktop/stem-splitter-eddsa.key` into the password manager.

## What's Done

- **D1 to D10:** Mac distribution, with 1.1.0 build 3 published (Sparkle EdDSA key in the keychain, account `stem-splitter`). D6 and the N to N+1 update test were skipped by the owner.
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

1. **Shared register defaults.** Once the skill worker has committed, write `~/.claude/localization-defaults.json` in the format its README documents: es-419, usted, French vous, German Sie, Japanese です・ます, Chinese 你.
2. **Redraft Stem Splitter's Spanish** to es-419 with usted:
   - update the `## Terms (es)` table in `localization-glossary.md` (computador or equipo, not ordenador; Configuración, not Ajustes; en vivo, not en directo) and reload it with `L terms es`
   - a Sonnet subagent per surface runs `L apply --lang es --redraft`
   - `L check`, `L review export es`, `native/gate.sh fast`, commit
3. **Check the siblings' Spanish** for Spain-only words (ordenador, vale, vosotros forms, Ajustes) and fix them with `--redraft`:
   - MikeDown is already usted
   - MikeDirStat's register is unknown
   - commit locally in each repo
4. **MikeDirStat Chinese:** use 访达 for Finder, as Stem Splitter does (take Finder off its never-translate list).
5. **I3 and L4** as one LymeDeploy publish (`1.1.0.2`) on the owner's go:
   - rebuild the AppImage from the release commit with the real key
   - re-apply `deploy/deploy.yaml` (it may need the `<lang>/index.html` folders)
   - run `verify-published.sh`
   - the owner purges Cloudflare
6. **Look at the mixer, live view and library per language** with a song open. Ask before playing sound and keep the output muted.
7. **Review loop:** native speakers edit `localization/review/<locale>.csv`. Then `L review import <locale>` (dry run), `--write`, re-export, commit.
8. **Push to GitHub** when the owner says so.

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
1545d61 Record I2: drafts in five languages, awaiting review
6e9cadb Shorten translations that did not fit and size the drawing labels for French and Japanese
fbf8653 Translate the app and the download page into French, German, Spanish, Japanese and Simplified Chinese
f11a806 Set up the localization manifest and glossary for five languages
d1a0142 Record I1: resx catalogs, language setting and the page template
7a00884 Take every string the app shows from resx catalogs, English only
e6f784e Render the download page from a template and an English strings file
975112a Record L3: the Linux lane and a shippable AppImage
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
- **LymeDeploy:** release versions are never reused (1.1.0 and 1.1.0.1 are taken).
- **Never commit:** weights, models, MSIs, AppImages, DMGs, keys, `test-tracks/`.
- **Never run** `pkill` or `killall`.
