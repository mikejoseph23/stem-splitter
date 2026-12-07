# Stem Splitter — Resume Prompt

## Project Overview

Stem Splitter is a practice player: Demucs (`htdemucs`) separates a song into drums, bass, vocals and other, and the stems play with faders, mute and solo while separation stays ahead of playback. Two versions share one library on disk (`docs/library-format.md`):

- **Web version:** `stem_splitter/` (Python, PyTorch 2.6.0 on MPS, FastAPI plus vanilla JS).
- **Native app:** `native/` (.NET 10, Avalonia 12), with a `stem-splitter` CLI and an MCP server built from one command catalog. Shims: `libstemaudio` (miniaudio, Signalsmith Stretch, OS decoders and now the OS M4A encoder), `libstemcapture` (Core Audio process taps, now app icons), `libstemmodel` (Core ML).

It ships on Mac (Core ML, Sparkle), Windows (ONNX plus DirectML, MSI) and Linux (CPU, AppImage) from https://www.iadev.net/stem-splitter/ via LymeDeploy. The repo is public at github.com/mikejoseph23/stem-splitter.

## Current Status

**2.1.0 (build 7) is published and verified; tag v2.1.0 pushed; `develop`, `main` and `origin` at cf1fab0 (plus the docs commit after it). The owner still has to click the Cloudflare purge.**

- 2.1.0 adds a beat grid (BPM detection, half/double, nudge, tap), loops that snap to beats and bars, and a speed trainer. Plan: `beat-loops-plan.md` (B1 to B14 done).
- The owner skipped the human gates to ship. Still owed (none block users): the hands-on pass in `.orchestrator/beat-loops-plan/review-B10/hands-on-checklist.md`, a look at `native/artifacts/mockups-2.1.0/index.html`, the defaults chosen for the owner in the plan's Progress Log, the in-app update from 2.0.1 on each OS, and the FU9 tempo test songs (owner curates).
- CLAUDE.md has a **Keep the Interface Simple** rule. Show the owner a mockup before changing the main window.
- All translations (app and page, five languages) are drafts marked needs review; review sheets in `localization/review/<locale>.csv`. New for 2.1.0: French `{0} mes.` and Spanish `{0} comp.` abbreviations on the loop button.

## What's Done

- **2.0.0** (2026-12-05): practice tools (loop, speed, transpose), count-in on the detected beat, soft solo, Reset all, optional ffmpeg, live attach to an idle app.
- **2.0.0.1** (page only): simplified download page; Live/File switch with 8 s looping silent clips (`deploy/demo-*.mp4`).
- **Demo mode** for screenshots: `STEM_DEMO=1`, `STEM_DEMO_AUDIO=<file>` (silent device on real time, fake sources Google Chrome/Safari/Music, granted permissions). macOS Debug menu with `STEM_DEVELOPER=1` or `"developer": true` in settings.json.
- **2.0.1** (2026-12-06): "Listen live" renamed **Live audio**; app icons in the source drawer and beside "Listening to"; quiet live-delay line; bottom shortcut bar replaced by a device line (input → output) plus "? Shortcuts"; shortcuts sheet (`?`); **Export stems** (File > Export Stems… ⌘E, library right-click; WAV or M4A via the OS encoder; Linux WAV only); Settings in four panes (General, Audio, Live audio, Model and songs), no Done button; Help > Stem Splitter Guide.
- **2.1.0** (2026-12-07): beat grid and tempo per track (`tempo.tracks` in settings, `countIn.tempos` migrated), loops that snap (I/O, Shift-drag, "Loop N bars", shift and scale), speed trainer, page pitch "Practice along with any song, stream or app", guide sections, release notes `deploy/release-notes-2.1.0.html`.
- **Online guide** at `/stem-splitter/guide/` (`deploy/guide/`, English only), linked from the app, the page's version line and its small print.

## What's Next

1. **Owner review of 2.1.0** (see Current Status), then a gap-fill release for anything it finds.
2. **FU9 tempo accuracy corpus:** the owner picks about ten songs; then run the detector trials (plan, B2/B4).
3. **Windows/Linux menu bar** (BACKLOG Next): File, Practice and Help are invisible there.
4. Earlier candidates still open: Japanese Vocals header crowding, guide at phone width, CLI/MCP in the downloads, demo video.
5. AI ideas parked outside the repo: `~/Desktop/stem-splitter-ai-ideas.md` (chords lane, Whisper lyrics, then a coach with a local inference provider).

Backlog: `BACKLOG.md`. Six-stem remains parked (`six-stem-plan.md`).

## Planning Docs

- `beat-loops-plan.md`: 2.1.0, complete; owner gates and the hands-on list remain unchecked on purpose.
- `six-stem-plan.md`, `six-stem-spike.md`: parked optional 6-stem model.
- `distribution-plan.md`: release plan; D10 owner checks, D13 and G1 remain.
- `docs/stem-splitter-native-plan.md`: native M1 to M23 complete; its Contracts section governs.

## Key File Paths

```text
CLAUDE.md                                   rules incl. Keep the Interface Simple
native/README.md                            working guide; "Releasing" and "Languages" (demo mode, STEM_SHOW)
native/src/StemSplitter.Core/Platform/DemoSeams.cs     demo mode
native/src/StemSplitter.ViewModels/DebugViewModel.cs   Debug menu logic
native/src/StemSplitter.App/Views/SettingsSheet.axaml, ShortcutsSheet.axaml
deploy/index.html, deploy/i18n/*.json       download page (stamped by native/build/release_staging.py)
deploy/guide/                               online guide
deploy/deploy.yaml                          LymeDeploy project; re-apply when it changes
deploy/release-notes-<version>.html
native/artifacts/mockups-2.0.1/             approved UI mockups (gitignored)
localization/review/<locale>.csv            translation review sheets
```

## Recent Git Log

```text
cf1fab0 Feeds for 2.1.0 (build 7) as published
fde4b92 Remote lanes: send the slow data again when the work folder cleanup removed it
d0f056c Version 2.1.0, build 7
226ba21 Mock session: hand out the command log as a snapshot taken under the lock
654d793 Draft French, German, Spanish, Japanese and Chinese for the 2.1.0 beat grid, snapping loops and speed trainer
7aca823 Reword the download page intro: any song, stream or app, then live splitting or a file for loops, speed and transpose
```

## Any Other Notes

- **Release order:** build-msi → build-appimage → make-feed → `package.sh --build N` (all need a clean tree; ~20 min total) → `stage-release.sh --notes` → `lymedeploy apply -f deploy/deploy.yaml` if changed → `pack-for-lymedeploy.sh` (dry run, then real) → commit feeds, tag, push develop and main. Page-only republish: `--package-version X.Y.Z.N --release-version X.Y.Z.N`.
- **Cloudflare:** after publish, compare served sizes with `curl`; the owner clicks Purge (Custom Purge > Prefix: `www.iadev.net/stem-splitter`, `iadev.net/stem-splitter`). Never click it for them.
- **Screenshots:** isolated app copy (bundle id `net.iadev.stem-splitter.shots`, SUFeedURL removed, ad hoc signed), temp data/cache, `STEM_DEMO=1`, `screencapture -l <windowid>`, `sips -z 1500 2400`. Never activate the app with osascript. Launches still take focus: warn the owner. Avalonia RenderTimer error -6661 at launch means the display is off.
- **Release worker stalls:** after a background lane finishes, a subagent may sit idle; watch for no running processes and nudge it.
- **Scratchpad gets wiped** (it happened overnight): keep anything needed across sessions in the repo or `native/artifacts/`.
- **Always** `native/dotnet.sh`, lanes only via `native/gate.sh`, temp `STEM_DATA_DIR`/`STEM_CACHE_DIR`; never `pkill`/`killall`; never commit weights, installers, keys or `test-tracks/`.
- **Machines:** BEAST `ssh michaeljoseph@192.168.50.39` (MSI and AppImage builds, Windows lane).
