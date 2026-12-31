# Stem Splitter — Resume Prompt

## Project Overview

Stem Splitter is a practice player: Demucs (`htdemucs`) separates a song into drums, bass, vocals and other, and the stems play with faders, mute and solo while separation stays ahead of playback. Two versions share one library on disk (`docs/library-format.md`):

- **Web version:** `stem_splitter/` (Python, PyTorch 2.6.0 on MPS, FastAPI plus vanilla JS).
- **Native app:** `native/` (.NET 10, Avalonia 12), with a `stem-splitter` CLI and an MCP server built from one command catalog. Shims: `libstemaudio` (miniaudio, Signalsmith Stretch, OS decoders and now the OS M4A encoder), `libstemcapture` (Core Audio process taps, now app icons), `libstemmodel` (Core ML).

It ships on Mac (Core ML, Sparkle), Windows (ONNX plus DirectML, MSI) and Linux (CPU, AppImage) from https://www.iadev.net/stem-splitter/ via LymeDeploy. The repo is public at github.com/mikejoseph23/stem-splitter.

## Current Status

**2.3.0 (build 10) is published and verified (2026-12-31). Tag v2.3.0, `develop` and `main` are pushed. Nothing is in flight.**

- Fast, slow, Windows and Linux lanes were green. The hardware lane was not run for this release.
- Pages and update feeds were already current through Cloudflare right after the publish; the owner's purge is only a precaution.
- Owed by the owner, none blocking users: listen to a one-file export, try the in-app update from 2.2.0 on each OS, look at the page in Safari (never tested there), the 2.1.0 hands-on pass (`.orchestrator/beat-loops-plan/review-B10/hands-on-checklist.md`), the open checks in `shared-library-plan.md`.
- All translations (app and page, five languages) are drafts; review sheets in `localization/review/<locale>.csv`.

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

## What's Next

1. **Refresh the page demo to 2.3.0.** It still shows the 2.2.0 Export sheet. Follow "Approve a concept into the design" in `mockups/README.md` for `concept-01-export-one-file`, set `RELEASED` to 2.3.0 in `mockups/shared/app.js`, run `node scripts/build-web-demo.mjs`, look at the page, commit. It goes out with the next publish or as page-only 2.3.0.1.
2. **Sound in the page demo:** waiting for the owner to name a 20 to 30 second song with vocals that may be published. The kit's `player` option is ready for it.
3. **Small fixes in `BACKLOG.md`:** older translation errors, and the CLI's "Stems saved to" after a mixed export.
4. **Windows and Linux menu bar** (`BACKLOG.md`, Next): File, Practice and Help are invisible there. Mock it up first.
5. **Tempo accuracy (FU9):** the owner picks about ten songs, then run the detector trials (`beat-loops-plan.md`, B2/B4).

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
bbb8ea8 Docs: 2.3.0 released
d11d041 Feeds for 2.3.0 (build 10) as published
fdd9aec Linux lane: send the library probe with the tests, and skip the one that needs Python
29dbd1e Version 2.3.0, build 10
8473293 Changelog, README and guide for exporting a song as one mixed file
9fb7cbb Translate the one-file export words into five languages
a70e257 Download page: working demos in both tabs, with meters that move by themselves
ce3da72 Export a song as one mixed file
```

## Any Other Notes

- **Release order:** build-msi → build-appimage → make-feed → `package.sh --build N` (all need a clean tree; ~20 min total) → `stage-release.sh --notes` → `lymedeploy apply -f deploy/deploy.yaml` if changed → `pack-for-lymedeploy.sh` (dry run, then real) → commit feeds, tag, push develop and main. Page-only republish: `--package-version X.Y.Z.N --release-version X.Y.Z.N`.
- **Faster release:** the slow lane, the remote lanes plus MSI and AppImage, and `package.sh` ran side by side in separate git worktrees of the version commit (copy `native/artifacts/{model-templates,sparkle,appimage-tools}` in, copy the installers back to `native/artifacts/release/`). The slow lane takes about 22 minutes, the rest less.
- **`lymedeploy` is an Intel program:** if it cannot load `libhostfxr.dylib`, run it with `DOTNET_ROOT` unset and `DOTNET_ROOT_X64=/usr/local/share/dotnet/x64`.
- **Between the version bump and the feeds commit** one test is red on purpose: `test_the_published_windows_feed_in_deploy_names_the_live_msi`.
- **Cloudflare:** after publish, compare served sizes with `curl`; the owner clicks Purge (Custom Purge > Prefix: `www.iadev.net/stem-splitter`, `iadev.net/stem-splitter`). Never click it for them.
- **Screenshots:** copy the app, change the bundle id to `net.iadev.stem-splitter.shots`, remove `SUFeedURL`, sign ad hoc; start it with `open -n --env STEM_DEMO=1` plus temp `STEM_DATA_DIR`, `STEM_CACHE_DIR` and `STEM_RECORDINGS_DIR=<temp>/Music/Stem Splitter`; load the song with `stem-splitter load` under the same variables; `screencapture -x -o -l <window id>`; scale with `sips`. Never activate the app with osascript. Launching takes focus: warn the owner. RenderTimer error -6661 at launch means the display is off.
- **Run `native/gate.sh linux` for every release:** it had not run for 2.2.0's new tests and was red until 2.3.0.
- **Commit hook:** it blocks a whole shell command that contains AI attribution words, even in a file name or a search. Keep such text out of the command that commits.
- **Release worker stalls:** after a background lane finishes, a subagent may sit idle; watch for no running processes and nudge it.
- **Scratchpad gets wiped** (it happened overnight): keep anything needed across sessions in the repo or `native/artifacts/`.
- **Always** `native/dotnet.sh`, lanes only via `native/gate.sh`, temp `STEM_DATA_DIR`/`STEM_CACHE_DIR`; never `pkill`/`killall`; never commit weights, installers, keys or `test-tracks/`.
- **Machines:** BEAST `ssh michaeljoseph@192.168.50.39` (MSI and AppImage builds, Windows and Linux lanes).
