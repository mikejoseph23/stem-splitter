# Stem Splitter — Resume Prompt

## Project Overview

Stem Splitter is a practice player: Demucs (`htdemucs`) separates a track into drums, bass, vocals and other, and the stems play with faders, mute and solo while separation stays ahead of playback. Two versions share one library on disk (`library-format.md`): the **web version** (`stem_splitter/`, Python, PyTorch 2.6.0 on MPS, FastAPI plus vanilla JS) and the **native app** (`native/`, v1.0.0: .NET 10, Avalonia 12, Core ML through a Swift shim, miniaudio, Core Audio process taps, a `stem-splitter` CLI and an MCP server from one command catalog; two builds, osx-arm64 and osx-x64, macOS 14.2+). The current project is distribution: notarized DMGs, Sparkle auto-update, and on-device model building from a weightless template ("option 3"), driven by `distribution-plan.md` through the `/iadev:orchestrator` skill.

## Current Status

**Distribution plan: D1 to D5, D7 and D8 complete; D9 done except the owner's hands-on check; D6 is next.**

- 1.0.0 is live at https://www.iadev.net/stem-splitter/ (built before the updater and model download merged; testers reinstall once by hand).
- Everything is committed on `develop`, nothing pushed. Fast gate green (31 s); slow gate green in D9 (17 min, 75 tests).
- **Waiting on the owner:**
  1. D9 hands-on: walk the consent flow (commands and checks below).
  2. Confirm the control-socket contract change D9 made in `stem-splitter-native-plan.md` (fallback socket now one per data root: `$TMPDIR/stem-splitter-<uid>/ctl-<12 hex of SHA-256 of the data root>.sock`).
  3. Create the EdDSA key before D10: `generate_keys --account stem-splitter`, back up with `-x` into the password manager, pin the public key in `native/build/sparkle-public-ed-key.txt` and commit.
- The orchestrator session `distribution-plan` is still registered in `.orchestrator/active-sessions.json`; state in `.orchestrator/distribution-plan/state.json`.

## What's Done

- **D1** release pipeline (`package.sh`, notarize with `mikedown-notary`, styled DMG, LymeDeploy `stem-splitter-downloads`). **D2** hardened Developer ID app passes slow and hardware lanes.
- **D3** (`fe1dcaf`): Sparkle 2.10.1 pinned by `native/build/fetch-sparkle.sh`; `native/shim/stemupdater-mac` (`libstemupdater`, ABI 1).
- **D7** (`2d40aa5`): `scripts/make_template.py` builds reproducible weightless templates; C# `TemplateFiller` streams the fill (0.35 s, 98 MB); manifest format 2 `build` entry; `ModelStore` install with consent. Tree hashes re-pinned (owner accepted): `833d36cc…` macOS 15, `8d9ec45f…` macOS 14.
- **D4** (`fa76495`): `IUpdateService` plus `MacSparkleUpdates`; "Check for Updates…" menu item and Settings toggle; dev builds use `net.iadev.stem-splitter.dev` with no feed.
- **D8** (`0c58e67`): consent and setup UI (first-run sheet and Settings), `models.install {id?, accept?, rebuild?}` for CLI and MCP, `install-cli.sh` copies templates; Meta's 403 now means "source gone". Owner approved the screenshots.
- **D5** (`0f85a38`): Sparkle embedded in release bundles, two appcasts (`native/build/appcast.py`), release checks, `verify-published.sh`; dry run for both RIDs notarized with a throwaway key. The DMG `.app` extension item was closed (Finder already hides it; the owner's account shows all extensions).
- **D9** (`8fbc91d`, fix `973f94d`): `[Slow]` `ModelDeliverySlowTests` against Meta's real checkpoint, both macOS targets; failure paths over a loopback server; fixed the shared fallback control socket that let a CLI on one data root run inside another app (it recorded consent without a click).
- `pyproject.toml` limits setuptools to `stem_splitter` (`7bb671c`), so fresh clones and worktrees build `.venv`.

## What's Next

1. **D9 owner hands-on** (output muted; from the repo root; no `stem-splitter` commands against these folders from other sessions during the walk). App is built from `973f94d` at `native/artifacts/Stem Splitter.app`.
   - Decline: `open -n --env STEM_DATA_DIR=/private/tmp/claude-503/-Users-michaeljosephwork-git-stem-splitter/045a4f8f-177d-4193-86cd-01ce134e38d3/scratchpad/owner2-decline/data --env STEM_CACHE_DIR=/private/tmp/claude-503/-Users-michaeljosephwork-git-stem-splitter/045a4f8f-177d-4193-86cd-01ce134e38d3/scratchpad/owner2-decline/cache --env STEM_PYTHON=/nonexistent "native/artifacts/Stem Splitter.app"`. Check wording (84 MB from Meta, Défossez quote, "The file is Meta's, not ours"), press "Not now": app usable, clear "no model" state.
   - Accept: same command with `owner2-accept`. Press "Agree and download": four steps, ready in about 5 s, Settings shows coreml and the consent date; a dropped track plays and reaches "Fully separated".
   - The scratchpad can be cleared by a reboot; if the folders are gone, make two fresh empty `data`/`cache` pairs with `mktemp -d`.
   - Then mark D9 complete in `distribution-plan.md` (check the "Owner hands-on" box, tracker row, Progress Log).
2. **D6 Testing: updater** (Sonnet): unit tests for the appcast writer, slow-lane local-feed update N to N+1 (interactive and silent), tampered signature rejected, hardware lane live session during update, **real Intel update on `Mikes-iMac.local` (confirm with the owner before touching it)**. Runs the slow lane: not alongside anything else.
3. **D10 First tester release** (Opus): needs the EdDSA key, `BenchmarkReportEmail` (FU1), page wording (FU3), notary profile (FU5); bump to 0.4.0 or later; every publish waits for the owner's go; re-apply `deploy/deploy.yaml` first and purge both feeds after.
4. **D11** docs and wrap-up. **D12** Windows/Linux engine spike (later). **G1** licence gate blocks any sale.

To resume orchestration: `/iadev:orchestrator distribution-plan.md`.

## Planning Docs

- `distribution-plan.md`: the active plan (D1 to D12, G1), tracker, Progress Log, owner decisions.
- `stem-splitter-native-plan.md`: native app M1 to M23, complete; its Contracts section still governs (D7 and D9 edited the Model Manifest and control-socket rows).
- `stem-player-v1-plan.md`: web version v1, complete.
- Spikes: `updater-spike.md`, `model-template-spike.md`.

## Key File Paths

```
distribution-plan.md                 active plan
native/
  dotnet.sh, gate.sh                 .NET wrapper (always); gate fast | slow | hardware
  build/make-app.sh                  app bundle (STEM_RELEASE=1 for Developer ID, Sparkle, feeds, templates)
  build/package.sh, stage-release.sh, pack-for-lymedeploy.sh, verify-published.sh, appcast.py
  build/fetch-sparkle.sh             pinned Sparkle 2.10.1
  build/install-cli.sh               CLI plus templates (links ~/.local/bin/stem-splitter)
  shim/stemupdater-mac/              Sparkle shim (ABI 1)
  src/StemSplitter.Core/Models/      TemplateMapping, TemplateFiller, ModelStore, ModelConsent, ModelSetupNotice
  src/StemSplitter.Platform/Mac/Updates/   MacSparkleUpdates, StemUpdaterNative
  src/StemSplitter.Platform/AppPaths.cs    control socket path (per-data-root fallback)
  golden/model-template/             synthetic golden fill files
  artifacts/model-templates/         generated templates (gitignored; regenerate with scripts/make_template.py)
scripts/make_template.py             release step for templates (export venv native/spikes/engine/.venv-export)
deploy/deploy.yaml                   LymeDeploy project, feeds in publishLast
.orchestrator/distribution-plan/     orchestrator state, prompts, processed summaries, review-d8/ screenshots
```

## Recent Git Log

```
2983614 Record D9: model delivery tested against Meta's checkpoint, control socket fix
973f94d Give each data root its own fallback control socket
8fbc91d Test model delivery: real checkpoint end to end, both macOS targets, failure paths over HTTP
482f38d Close the DMG extension item and mark D9 in progress
6456c63 Record D5: the release pipeline builds both feeds in a dry run
0f85a38 Add the updater to the release pipeline: Sparkle in the bundle, two appcasts, release checks
f527226 Record D8: the model consent and setup flow in the app, CLI and MCP
0c58e67 Add the model consent and setup flow to the app, the CLI and MCP
```

## Any Other Notes

- **Worktree workers can't write to the main repo path** (sandbox): they leave summaries inside their worktree; copy them to `.orchestrator/distribution-plan/` before removing the worktree. Others commit to `develop` concurrently: cherry-pick worker branches rather than assuming fast-forward.
- **D5's worktree is still present** (`.claude/worktrees/agent-adabc9af504664c7b`, branch `worktree-agent-adabc9af504664c7b`, locked). Its commit is merged as `0f85a38`; it holds the dry-run DMGs, appcasts and `.nupkg` under `native/artifacts/release/`. Remove with `git worktree remove --force` and `git branch -D` once those aren't needed.
- **Open small items:** no "About Stem Splitter" menu item (D4 declared the app menu, removing "About Avalonia"); the drop alert with no model still hints the CLI command instead of the setup sheet; the CLI has no templates unless installed with `install-cli.sh`; a release machine needs the export venv to generate templates.
- `~/.local/bin/stem-splitter` currently runs the current CLI build (D9 republished `native/artifacts/cli/`).
- **Workers must not drive the UI with `cliclick`** (a click landed on System Settings' Wallpaper pane in D8). Use the control socket or CLI.
- System output may be muted or unmuted by sessions; check before any slow or hardware lane, never unmute.
- Long `STEM_DATA_DIR` paths (all scratchpad paths) use the fallback socket; since `973f94d` it is per data root, so parallel apps and CLIs on different roots no longer cross.
