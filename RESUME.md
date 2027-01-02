# Stem Splitter — Resume Prompt

## Project Overview

Stem Splitter is a practice player: Demucs (`htdemucs`) separates a song into drums, bass, vocals and other, and the stems play with faders, mute and solo while separation stays ahead of playback. Two versions share one library on disk (`docs/library-format.md`):

- **Web version:** `stem_splitter/` (Python, PyTorch 2.6.0 on MPS, FastAPI plus vanilla JS).
- **Native app:** `native/` (.NET 10, Avalonia 12), with a `stem-splitter` CLI and an MCP server built from one command catalog. Shims: `libstemaudio` (miniaudio, Signalsmith Stretch, OS decoders and now the OS M4A encoder), `libstemcapture` (Core Audio process taps, now app icons), `libstemmodel` (Core ML).

It ships on Mac (Core ML, Sparkle), Windows (ONNX plus DirectML, MSI) and Linux (CPU, AppImage) from https://www.iadev.net/stem-splitter/ via LymeDeploy. The repo is public at github.com/mikejoseph23/stem-splitter.

## Current Status

**2.4.1 (build 12) is published and verified (2026-12-31). Tag v2.4.1, `develop` and `main` are pushed. Nothing is in flight.**

- Fast, Windows and Linux lanes were green. The slow and hardware lanes were not run for this release (the owner doesn't want long tests; the hardware lane plays sound).
- The page's demo with one mixed file and MP3 went live with 2.4.1. The repo's copy differs from the live one only in the version in its first comment, so nothing waits to be published.
- The screen reader changes in 2.4.1 were tested through the accessibility properties and the focus, never with a real screen reader. The beta user on Windows who was stuck has not tried it yet.
- Owed by the owner, none blocking users: the Cloudflare purge by prefix, the in-app update from 2.4.0 on each OS, listen to an MP3 export, look at the page in Safari (never tested there), the 2.1.0 hands-on pass (`.orchestrator/beat-loops-plan/review-B10/hands-on-checklist.md`), the open checks in `shared-library-plan.md`.
- All translations (app and page, five languages) are drafts; review sheets in `localization/review/<locale>.csv`.
- **Open question:** the freeze of 2026-12-31 after a split asked for by Play Music Online is not explained (`BACKLOG.md`, Next). Don't call it fixed.

## What's Done

- **2.0.x** (2026-12-05/06): loop, speed, transpose, count-in, soft solo, optional ffmpeg, Live audio, Export stems (WAV or M4A, Linux WAV only), four-pane Settings, online guide (`deploy/guide/`, English only).
- **2.1.x** (2026-12-07/17): beat grid and tempo per song, loops that snap, speed trainer.
- **2.2.0** (2026-12-25): Keep, the library space line and review, sharing songs with Play Music Online when turned on, the local API (`docs/local-api.md`).
- **2.3.0** (2026-12-31):
  - "One mixed file" in the Export sheet: the ticked stems as one file, such as `Song (no vocals).wav`. Faders, speed and key are not applied. CLI and MCP: `export --mix`, `--except <stem>`.
  - Download page: working, silent demos of the window in both tabs (Live first), in six languages. The old video clips are gone.
  - `mockups/`: the window as a working HTML drawing, for trying UI ideas; also the source of the page's demo.
  - `CHANGELOG.md`, started from the published release notes.
  - The Linux lane now sends LibraryProbe, so the library move tests run there.
- **2.4.0** (2026-12-31):
  - MP3 in the Export sheet through the user's ffmpeg, on all three systems, with an install guide when it is missing.
  - `<data>/logs/app.log` and a watchdog that notes when the window hangs.
  - `MiniAudioEngine.ReadLevels` and `Clock` no longer take the engine's lock, so a stalled Core Audio call can't freeze the window (`StalledDeviceTests`). Device calls go through `IStemAudioDevice`, which tests replace.
  - `GatedCommandBus` runs every command on the thread pool.
  - Mockups: concept 01 is part of the design (`shared/export-mixed.*`), MP3 is `shared/export-mp3.js`; the demo shows both.
- **2.4.1** (2026-12-31):
  - A song, an unfinished library song or live audio asked for before the model is there opens Settings at its setup, with a plain message (`Engine.ModelNotSetUp`). Nothing is downloaded without a yes.
  - The setup has headings, spoken step names and announced progress; Settings takes the focus and gives it back (`ModelSetupAccessTests`).

## What's Next

1. **Hear from the beta user on Windows** whether the setup in 2.4.1 works with their screen reader, and try it with Narrator or NVDA. Not released yet: splitting a song is now said too (`SplitAnnouncer`, `SpokenRegion`); also never heard with a real screen reader.
2. **If the app freezes again:** read `<data>/logs/app.log` before anything else.
3. **Sound in the page demo:** waiting for the owner to name a 20 to 30 second song with vocals that may be published. The kit's `player` option is ready for it.
4. **Small fixes in `BACKLOG.md`:** older translation errors, and the CLI's "Stems saved to" after a mixed export.
5. **Windows and Linux menu bar** (`BACKLOG.md`, Next): File, Practice and Help are invisible there. Mock it up first.
6. **Tempo accuracy (FU9):** the owner picks about ten songs, then run the detector trials (`beat-loops-plan.md`, B2/B4).

AI ideas are parked outside the repo in `~/Desktop/stem-splitter-ai-ideas.md`.

## Planning Docs

- `shared-library-plan.md` (and `shared-library-windows-experiments.md`): shared library and local API, shipped in 2.2.0; the Play Music Online side is done from that repo, and owner checks remain.
- `beat-loops-plan.md`: 2.1.0, complete; owner gates and the hands-on list remain unchecked on purpose.
- `six-stem-plan.md`, `six-stem-spike.md`: parked optional 6-stem model.
- `distribution-plan.md`: release plan; D10 owner checks, D13 and G1 remain.
- `docs/stem-splitter-native-plan.md`: native M1 to M23 complete; its Contracts section governs.

## Key File Paths

```text
CLAUDE.md                                   rules, incl. Keep the Interface Simple
native/README.md                            working guide: gate, releasing, languages, demo mode
native/src/StemSplitter.Core/Commands/      command catalog, StemExporter.cs, MixFileName.cs
native/src/StemSplitter.App/Views/          windows and sheets (ExportSheet.axaml)
native/src/StemSplitter.ViewModels/         view models (ExportViewModel.cs)
mockups/                                    UI mockups; index.html is the launcher
scripts/build-web-demo.mjs                  writes deploy/demo-window.js and .css (never edit those by hand)
deploy/index.html, deploy/i18n/*.json       download page and its words
deploy/guide/                               online guide
deploy/deploy.yaml                          LymeDeploy project; re-apply when it changes
deploy/release-notes-<version>.html         also add each version to CHANGELOG.md
localization.json, localization/            translation manifest, state and review sheets
```

## Recent Git Log

```text
4ebefbd Feeds for 2.4.1 (build 12) as published
d86607f Version 2.4.1, build 12
a29800d Open the model's setup when a split needs it, and make the setup work with a screen reader
586ed79 Docs: 2.4.0 released
9a84e3c Download page demo: show 2.4.0, with one mixed file and MP3 in the Export sheet
a1e8fa8 Feeds for 2.4.0 (build 11) as published
0422f80 Version 2.4.0, build 11
80d6eeb Changelog, README, guide and mockups for MP3 export and the log
41e1e51 Every window command leaves the UI thread
```

## Any Other Notes

- **Release order:** build-msi → build-appimage → make-feed → `package.sh --build N` (all need a clean tree; ~20 min total) → `stage-release.sh --notes` → `lymedeploy apply -f deploy/deploy.yaml` if changed → `pack-for-lymedeploy.sh` (dry run, then real) → commit feeds, tag, push develop and main. Page-only republish: `--package-version X.Y.Z.N --release-version X.Y.Z.N`.
- **Faster release:** the slow lane, the remote lanes plus MSI and AppImage, and `package.sh` ran side by side in separate git worktrees of the version commit (copy `native/artifacts/{model-templates,sparkle,appimage-tools}` in, copy the installers back to `native/artifacts/release/`). The slow lane takes about 22 minutes, the rest less. For 2.4.1 (no slow lane) the lanes, MSI and AppImage took 5 minutes in one worktree while `package.sh` ran in the main checkout.
- **`lymedeploy` is an Intel program:** it cannot load `libhostfxr.dylib` in the usual shell; run it and `pack-for-lymedeploy.sh` with `DOTNET_ROOT` unset and `DOTNET_ROOT_X64=/usr/local/share/dotnet/x64`.
- **Between the version bump and the feeds commit** one test is red on purpose: `test_the_published_windows_feed_in_deploy_names_the_live_msi`.
- **The fast gate skips the JS tests when a Python test is red** (`pytest && node`), as it is between the version bump and the feeds commit: run `node --test tests/js/*.test.js` yourself then.
- **Cloudflare:** after publish, compare served sizes with `curl`; the owner clicks Purge (Custom Purge > Prefix: `www.iadev.net/stem-splitter`, `iadev.net/stem-splitter`). Never click it for them.
- **Screenshots:** copy the app, change the bundle id to `net.iadev.stem-splitter.shots`, remove `SUFeedURL`, sign ad hoc; start it with `open -n --env STEM_DEMO=1` plus temp `STEM_DATA_DIR`, `STEM_CACHE_DIR` and `STEM_RECORDINGS_DIR=<temp>/Music/Stem Splitter`; load the song with `stem-splitter load` under the same variables; `screencapture -x -o -l <window id>`; scale with `sips`. Never activate the app with osascript. Launching takes focus: warn the owner. RenderTimer error -6661 at launch means the display is off.
- **Driving the window without a mouse:** menu items and buttons answer to the accessibility API (`AXPress`) by their names; the File menu exists only while the app is in front. `STEM_FFMPEG=<no such file>` shows the ffmpeg guide without uninstalling anything. Take screenshots on the 2x display: on the AirPlay one they come out at half size.
- **Run `native/gate.sh linux` for every release:** it had not run for 2.2.0's new tests and was red until 2.3.0.
- **Commit hook:** it blocks a whole shell command that contains AI attribution words, even in a file name or a search. Keep such text out of the command that commits.
- **Release worker stalls:** after a background lane finishes, a subagent may sit idle; watch for no running processes and nudge it.
- **Scratchpad gets wiped** (it happened overnight): keep anything needed across sessions in the repo or `native/artifacts/`.
- **Always** `native/dotnet.sh`, lanes only via `native/gate.sh`, temp `STEM_DATA_DIR`/`STEM_CACHE_DIR`; never `pkill`/`killall`; never commit weights, installers, keys or `test-tracks/`.
- **Machines:** BEAST `ssh michaeljoseph@192.168.50.39` (MSI and AppImage builds, Windows and Linux lanes).
