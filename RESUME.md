# Stem Splitter — Resume Prompt

## Project Overview

Stem Splitter is a practice player: Demucs (`htdemucs`) separates a song into drums, bass, vocals and other, and the stems play with faders, mute and solo while separation stays ahead of playback. Two versions share one library on disk (`docs/library-format.md`):

- **Web version:** `stem_splitter/` (Python, PyTorch 2.6.0 on MPS, FastAPI plus vanilla JS).
- **Native app:** `native/` (.NET 10, Avalonia 12), with a `stem-splitter` CLI and an MCP server built from one command catalog. Shims: `libstemaudio` (miniaudio, Signalsmith Stretch, OS decoders and now the OS M4A encoder), `libstemcapture` (Core Audio process taps, now app icons), `libstemmodel` (Core ML).

It ships on Mac (Core ML, Sparkle), Windows (ONNX plus DirectML, MSI) and Linux (CPU, AppImage) from https://www.iadev.net/stem-splitter/ via LymeDeploy. The repo is public at github.com/mikejoseph23/stem-splitter.

## Current Status

**2.3.0 (build 10) is published and verified (2026-12-31); tag v2.3.0; `develop` and `main` pushed.** Every page and feed was already served fresh through Cloudflare right after the publish.

- 2.3.0 adds "One mixed file" to the Export sheet (a song without the stems you untick), `export --mix` and `--except` in the CLI and MCP, and working demos of the window in both tabs of the download page.
- `mockups/` is new: the window as a working HTML drawing, for trying UI ideas before building them, and the source of the page's demo (`mockups/README.md`).
- `CHANGELOG.md` is new; add each version's notes there and in `deploy/release-notes-<version>.html`.
- Still owed by the owner (none block users): a listen to a real one-file export, the in-app update on each OS, a look at the page in Safari, the 2.1.0 hands-on pass (`.orchestrator/beat-loops-plan/review-B10/hands-on-checklist.md`), and the FU9 tempo test songs.
- CLAUDE.md has a **Keep the Interface Simple** rule. Show the owner a mockup before changing the main window.
- All translations (app and page, five languages) are drafts marked needs review; review sheets in `localization/review/<locale>.csv`.

## What's Done

- **2.0.0** (2026-12-05): practice tools (loop, speed, transpose), count-in on the detected beat, soft solo, Reset all, optional ffmpeg, live attach to an idle app.
- **2.0.0.1** (page only): simplified download page; Live/File switch with 8 s looping silent clips (`deploy/demo-*.mp4`).
- **Demo mode** for screenshots: `STEM_DEMO=1`, `STEM_DEMO_AUDIO=<file>` (silent device on real time, fake sources Google Chrome/Safari/Music, granted permissions). macOS Debug menu with `STEM_DEVELOPER=1` or `"developer": true` in settings.json.
- **2.0.1** (2026-12-06): "Listen live" renamed **Live audio**; app icons in the source drawer and beside "Listening to"; quiet live-delay line; bottom shortcut bar replaced by a device line (input → output) plus "? Shortcuts"; shortcuts sheet (`?`); **Export stems** (File > Export Stems… ⌘E, library right-click; WAV or M4A via the OS encoder; Linux WAV only); Settings in four panes (General, Audio, Live audio, Model and songs), no Done button; Help > Stem Splitter Guide.
- **2.1.0** (2026-12-07): beat grid and tempo per track (`tempo.tracks` in settings, `countIn.tempos` migrated), loops that snap (I/O, Shift-drag, "Loop N bars", shift and scale), speed trainer, page pitch "Practice along with any song, stream or app", guide sections, release notes `deploy/release-notes-2.1.0.html`.
- **Online guide** at `/stem-splitter/guide/` (`deploy/guide/`, English only), linked from the app, the page's version line and its small print.
- **2.2.0** (2026-12-25): Keep, the space line and its review, sharing songs with Play Music Online when turned on, the local API (`docs/local-api.md`).
- **2.3.0** (2026-12-31): one-file export, page demos, mockups kit, changelog. The Linux test lane now sends the library probe, so the move and sharing tests run there.

## What's Next

1. **Page demo for 2.3.0** (BACKLOG): fold concept 01 into the kit, set `RELEASED`, rebuild.
2. **Sound in the page demo,** if the owner has a song with vocals that may be published.
3. **Windows/Linux menu bar** (BACKLOG Next): File, Practice and Help are invisible there.
4. **FU9 tempo accuracy corpus:** the owner picks about ten songs; then run the detector trials (`beat-loops-plan.md`, B2/B4).
5. AI ideas parked outside the repo: `~/Desktop/stem-splitter-ai-ideas.md`.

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
- **Faster release:** the slow lane, the remote lanes plus MSI and AppImage, and `package.sh` ran side by side in separate git worktrees of the version commit (copy `native/artifacts/{model-templates,sparkle,appimage-tools}` in, copy the installers back to `native/artifacts/release/`). About 25 minutes in all.
- **`lymedeploy` is an Intel program:** if it cannot load `libhostfxr.dylib`, run it with `DOTNET_ROOT` unset and `DOTNET_ROOT_X64=/usr/local/share/dotnet/x64`.
- **Between the version bump and the feeds commit** one test is red on purpose: `test_the_published_windows_feed_in_deploy_names_the_live_msi`.
- **Cloudflare:** after publish, compare served sizes with `curl`; the owner clicks Purge (Custom Purge > Prefix: `www.iadev.net/stem-splitter`, `iadev.net/stem-splitter`). Never click it for them.
- **Screenshots:** isolated app copy (bundle id `net.iadev.stem-splitter.shots`, SUFeedURL removed, ad hoc signed), temp data/cache, `STEM_DEMO=1`, `screencapture -l <windowid>`, `sips -z 1500 2400`. Never activate the app with osascript. Launches still take focus: warn the owner. Avalonia RenderTimer error -6661 at launch means the display is off.
- **Release worker stalls:** after a background lane finishes, a subagent may sit idle; watch for no running processes and nudge it.
- **Scratchpad gets wiped** (it happened overnight): keep anything needed across sessions in the repo or `native/artifacts/`.
- **Always** `native/dotnet.sh`, lanes only via `native/gate.sh`, temp `STEM_DATA_DIR`/`STEM_CACHE_DIR`; never `pkill`/`killall`; never commit weights, installers, keys or `test-tracks/`.
- **Machines:** BEAST `ssh michaeljoseph@192.168.50.39` (MSI and AppImage builds, Windows lane).
