# Six-Stem Model Plan

<a id="top"></a>

## Summary

**Purpose:** offer Meta's six-stem Demucs model (`htdemucs_6s`: drums, bass, other, vocals, guitar, piano) beside today's four-stem `htdemucs` in the native app on Mac, Windows and Linux. The user picks 4 or 6 as a default in Settings, and can re-split any one song with the other model. **4 stays the default.** The owner plays bass and is happy on 4 most of the time; 6 is for songs with real guitar.

**Key objectives, in delivery order:**

1. A written, owner-approved contract for a song split by both models: library layout, track ids, manifest, player state, commands, settings and the web version's part ([S1](#s1-contract-decision)).
2. A model manifest and registry that hold two models, with 6s templates for Core ML (macOS 14 and 15) and ONNX (Windows DirectML, Linux CPU), each behind its gate.
3. The 6s checkpoint downloads only when the user first picks 6, after consent, and is built on the user's machine like `htdemucs` today.
4. The engine, library, jobs, player, CLI and MCP handle any stem count, checked by 6-source golden files.
5. A six-strip mixer that fits the 980x660 minimum window, with guitar and piano colors and keys 1 to 6, in all six languages.
6. A release (1.3.0) on all three platforms through the existing pipeline.

**Critical success factors:**

- Nothing changes for a user who never picks 6: same first run, same download, same library, same speed.
- The weights are never bundled, committed or hosted. The 6s checkpoint comes from Meta's URL, pinned by SHA-256 and size, after a recorded yes, and is built from a weightless template behind a manifest entry with a mandatory `tree_sha256`.
- Contracts change only through S1 and the owner's sign-off. `docs/library-format.md` is shared with the Python web version.
- The C# path with S = 6 stays checked against Python by golden files on every merge (the spike measured 128.8 dB against PyTorch).
- The fast lane stays inside its 3 minute budget (about 30 s today). Real-model and wall-clock tests go in the slow lane.

**Starting point:** `six-stem-spike.md` (commit `148cfa9`). 6s runs at 44x realtime on MPS and 48x on Core ML (4s: 48x and 50x); disk is 63.5 MB per minute against 42.3 MB; the graph is different enough (384-wide transformer, no channel samplers, 27.4 M parameters) to need its own templates; `make_template.py` already builds them and the `macos15` and `onnx` gates pass; `macos14` was not built; piano is weak and 6s bass picks up a little guitar on one song.

**Decided by the owner on 2026-12-04** (the former follow ups FU1 to FU8, recorded in [Follow Ups](#follow-ups)):

1. Live mode always uses 4 stems.
2. A song split both ways is two independent track folders, each with its own source. The UI shows one song; eviction and delete treat each folder alone. No library format change for storage.
3. The Python web version lists and plays 6s tracks but never writes, splits or resumes them.
4. 6 stems ship on Mac, Windows and Linux at launch.
5. 6 stems are offered on Intel Macs.
6. A "4 | 6" switch by the track title, plus "Open with 4 stems" and "Open with 6 stems" on the library row. The other version opens at the same position and splits while playing.
7. A second short consent names the 55 MB file and is recorded per model.
8. Mixer settings are restored by stem name across 4 and 6; guitar and piano start at 0 dB.

**Out of scope:** live capture with 6 stems, a 6s split or resume in the Python web version, any new stem model beyond `htdemucs_6s`, a shared-source library format.

### Milestone Progress Tracker

| Milestone | Model | Status | Duration (min) | Notes |
|---|---|---|---|---|
| S1 Contract decision | Opus (contract design across both versions) | ⬜ Not Started | — | Records FU1 to FU8 as decided; ends at the owner approval gate on the contract shapes |
| S2 6s templates and gates | Opus (byte-exact template build, three targets) | ⬜ Not Started | — | Scripts only; may run beside S1 |
| S3 Manifest and model registry with two models | Opus (contract change, upgrade of saved manifests) | ⬜ Not Started | — | After S1 sign-off and S2 pins |
| S4 On-demand setup of the second model | Opus (UI design plus store flow) | ⬜ Not Started | — | |
| S5 Testing: model delivery | Sonnet | ⬜ Not Started | — | Slow, Windows and Linux lanes; Intel Mac if the owner allows |
| S6 Golden files for six sources | Sonnet (tightly specified generator additions) | ⬜ Not Started | — | |
| S7 Engine, library and jobs for N stems | Opus (per-model tracks, pairs, eviction) | ⬜ Not Started | — | |
| S8 Commands, CLI and MCP | Sonnet (catalog additions on a fixed pattern) | ⬜ Not Started | — | |
| S9 Live mode stays four stems | Sonnet (small, fully specified) | ⬜ Not Started | — | Decided: live stays on 4 stems |
| S10 Testing: engine, library and commands | Sonnet | ⬜ Not Started | — | |
| S11 Six-strip mixer | Opus (layout is the deliverable) | ⬜ Not Started | — | |
| S12 Settings default and per-song choice | Opus (UI design) | ⬜ Not Started | — | |
| S13 Localization drafts | Sonnet (`/iadev:localize`, small string set) | ⬜ Not Started | — | |
| S14 Testing: UI and hands-on | Sonnet | ⬜ Not Started | — | Up to 3 screenshots; Intel Mac walk if the owner allows |
| S15 Docs | Sonnet | ⬜ Not Started | — | |
| S16 Release 1.3.0 | Opus (owner pauses, live publish) | ⬜ Not Started | — | Owner says go before any publish |

## Table of Contents

- [Summary](#summary)
- [Decisions Already Made](#decisions-already-made)
- [What Is Verified and What Is Not](#what-is-verified-and-what-is-not)
- [Shared Worker Rules](#shared-worker-rules)
- [S1 Contract Decision](#s1-contract-decision)
- [S2 6s Templates and Gates](#s2-6s-templates-and-gates)
- [S3 Manifest and Model Registry with Two Models](#s3-manifest-and-model-registry-with-two-models)
- [S4 On-Demand Setup of the Second Model](#s4-on-demand-setup-of-the-second-model)
- [S5 Testing: Model Delivery](#s5-testing-model-delivery)
- [S6 Golden Files for Six Sources](#s6-golden-files-for-six-sources)
- [S7 Engine, Library and Jobs for N Stems](#s7-engine-library-and-jobs-for-n-stems)
- [S8 Commands, CLI and MCP](#s8-commands-cli-and-mcp)
- [S9 Live Mode Stays Four Stems](#s9-live-mode-stays-four-stems)
- [S10 Testing: Engine, Library and Commands](#s10-testing-engine-library-and-commands)
- [S11 Six-Strip Mixer](#s11-six-strip-mixer)
- [S12 Settings Default and Per-Song Choice](#s12-settings-default-and-per-song-choice)
- [S13 Localization Drafts](#s13-localization-drafts)
- [S14 Testing: UI and Hands-On](#s14-testing-ui-and-hands-on)
- [S15 Docs](#s15-docs)
- [S16 Release 1.3.0](#s16-release-130)
- [Parallel Development Recommendations](#parallel-development-recommendations)
- [Gap-Filling Prompts](#gap-filling-prompts)
- [Follow Ups](#follow-ups)
- [Progress Log / Notes](#progress-log--notes)

## Decisions Already Made

| Area | Decision | Source |
|---|---|---|
| Default | 4 stems (`htdemucs`) stays the default everywhere | owner |
| Choice | A default in Settings, and a per-song re-split with the other model | owner |
| Platforms | Native app on Mac, Windows and Linux | owner |
| Model id | `htdemucs_6s`, Demucs' own name; the track id suffix and the manifest id | `docs/library-format.md` (ids end in the model id) |
| Engine | Same window contract as 4s: input `mix` [1, 2, 343980] and `spec` [1, 4, 2048, 336]; outputs `spec_out` [1, 6, 4, 2048, 336] and `wave_out` [1, 6, 2, 343980]. STFT, grid and normalization unchanged | `six-stem-spike.md` |
| Delivery | Option 3, as for 4s: consent, Meta's checkpoint (`5c90dfd2-34c22ccb.th`, 55 MB), fill a bundled weightless template, check `tree_sha256` | `CLAUDE.md` Engine Decision |
| Templates | Their own template and mapping per target (`macos15`, `macos14`, `onnx`), recorded from a committed `htdemucs_6s_architecture.json` | `six-stem-spike.md` |
| Live mode (FU1) | Live capture always uses 4 stems (`htdemucs`), whatever the Settings default | owner, 2026-12-04 |
| Both versions of a song (FU2) | Two independent track folders (`<hash>-htdemucs`, `<hash>-htdemucs_6s`), each with its own source; one song in the UI; evicted and deleted independently; no storage format change | owner, 2026-12-04 |
| Web version (FU3) | Lists and plays 6s tracks; never writes, splits or resumes them | owner, 2026-12-04 |
| Platforms at launch (FU4) | 6 stems on Mac, Windows and Linux | owner, 2026-12-04 |
| Intel Macs (FU5) | 6 stems offered | owner, 2026-12-04 |
| Per-song switch (FU6) | "4 \| 6" switch by the track title, plus "Open with 4/6 stems" on the library row; the other version opens at the same position and splits while playing | owner, 2026-12-04 |
| Consent (FU7) | A second short consent naming the 55 MB file, recorded per model | owner, 2026-12-04 |
| Mixer memory (FU8) | Restored by stem name across 4 and 6; guitar and piano start at 0 dB | owner, 2026-12-04 |

[Return to Top](#top)

## What Is Verified and What Is Not

| Claim | State |
|---|---|
| 6s speed on the Mac Studio (Core ML 48.3x, MPS 44.2x) | Measured, under some contention |
| C# STFT, Core ML network, C# iSTFT with S = 6 against PyTorch | Measured: 128.8 dB, 0 of 50 repeats differ |
| ONNX network on CPU against PyTorch | Measured: 83.5 dB |
| `macos15` and `onnx` 6s templates fill to the real export | Measured in a scratch copy: bit identical |
| `macos14` 6s template | Not built |
| Windows DirectML with S = 6 | Not run |
| Linux CPU (WSL) with S = 6 | Not run |
| Intel Mac with S = 6 | Not run |
| The audio shim with 6 stems plus the click channel | Not run; `SA_MAX_STEMS` is 16 in `native/shim/stemaudio/stemaudio.c` |
| `StemLibrary`, `NativeWindowModel` and `StemPalette` with S = 6 | Code reads `Sources.Count` and names `guitar` and `piano`; no test with S = 6 |
| Six strips at 980x660 | Not built |
| The web version reading a 6s track | Not run |

[Return to Top](#top)

## Shared Worker Rules

Every milestone prompt includes these, plus the native plan's [Shared Worker Rules](docs/stem-splitter-native-plan.md#shared-worker-rules), which still hold in full.

- **Complete every item.** Workers finish ALL items in their milestone. Do not skip one because it looks low priority or slightly out of scope. If an item should be removed or deferred, say so in the summary for the orchestrator to decide, and still attempt it unless it is truly blocked.
- **Branch:** work on `develop`. No feature branches. Parallel workers use git worktrees; the orchestrator cherry-picks their commits onto `develop`. Do not push.
- **Commits:** commit completed work without asking. Write messages as a human developer would: no AI attribution, no co-author trailers, no "Generated with".
- **.NET:** always `native/dotnet.sh`, never a bare `dotnet`. Package versions only in `native/Directory.Packages.props`, plus a line in `THIRD-PARTY-NOTICES.md`.
- **Lanes:** only through `native/gate.sh fast|slow|hardware|windows|linux`, never hand-written test filters. Run targeted tests while working and the full fast lane once before committing, under the orchestrator's merge lock when workers run in parallel. One slow, Windows or Linux lane at a time per machine.
- **Data:** set `STEM_DATA_DIR` and `STEM_CACHE_DIR` to temp folders for every experiment. The defaults are the owner's real library and settings.
- **Never commit:** model weights, converted or filled models, built templates and mappings (they live in `native/artifacts/model-templates/`), anything from `test-tracks/`, built shim binaries, installers, signing or update keys.
- **Processes:** never `pkill` or `killall`. Kill only a pid you started. Launch the app with `open`, never the binary inside the bundle.
- **Sound and screenshots:** mute the output before the slow or hardware lane and never unmute it or change the device. Take screenshots with playback paused.
- **Flaky tests:** fix it or move it to the slow lane in the milestone that finds it, and say so in the summary. No standing "known flaky" list.
- **Contracts:** the native plan's Contracts, `docs/library-format.md`, `native/golden/README.md` and `six-stem-contracts.md` (once approved) are fixed. A needed change is reported and decided, not made in passing.
- **Where code goes:** logic in Core; views, controls, converters and theme in App; OS code in Platform or a shim; registration only in `Hosting/StemSplitterHost.*.cs`. A new user action is a catalog command.
- **Nothing public without the owner:** no `git push`, no `lymedeploy apply`, no release, no Cloudflare purge, no probing installer URLs that are not published.
- **Finish:** commit, then write `.orchestrator/worker-summary-<milestone-slug>.md`, then prompt the user to close or clear the context.

[Return to Top](#top)

## S1 Contract Decision

**Model:** Opus (contract design across the native and web versions). **Depends on:** nothing. **Blocks:** every milestone except S2. **Files:** `six-stem-contracts.md` (new, repo root). No code.

Write the proposal the rest of the plan builds on. Read `six-stem-spike.md`, `docs/library-format.md`, the Contracts section of `docs/stem-splitter-native-plan.md`, `distribution-plan.md` (Consent, Model Manifest), `stem_splitter/cache.py`, `stem_splitter/jobs.py` and `stem_splitter/server.py`. For each item give the current rule, the proposed rule, whether it is an addition or a format change, and what each version must do. The owner decided FU1 to FU8 on 2026-12-04 (see [Follow Ups](#follow-ups)); the file records them as decided. What it proposes is the exact contract shapes: field names, commands, the manifest format, the manifest upgrade from 1.2.0, how count-in tempos are shared between the two versions, and the web `JobManager` guard. Workers must complete ALL items.

- [ ] **Library, one song in both versions (FU2, decided).** Two independent track folders as today (`<hash>-htdemucs` and `<hash>-htdemucs_6s`), each with its own `source.<ext>`; no format bump. State how a reader finds the other version (same 16-hex prefix, different model suffix), that eviction and delete treat each folder alone, and the disk cost (106 MB per minute plus two source copies).
- [ ] **Track id and `meta.json`.** Confirm the id rule needs no change (`<hash>-<model id>`, model ids contain no `/` or whitespace) and that `model` and `sources` already describe a 6s track. State any new optional key, or that none is needed.
- [ ] **Who may write a track of another model (FU3, decided).** A process MUST NOT take `writer.lock` on or resume a track whose `model` it cannot run (the web server runs one model; its `JobManager` would otherwise resume a 6s track with a 4s separator). Propose the exact sentence for `library-format.md`, and the guard in the web `JobManager`.
- [ ] **Multi-model manifest.** The shape of `DefaultManifest` with two ids: per model its checkpoint (URL, SHA-256, size), `sources`, built packages per target with pins and `tree_sha256`, and `license_note`. First run sets up `htdemucs` only. Define how a manifest written by 1.2.0's first run (one id) is recognised and replaced so existing users see 6s; a hand-edited manifest without `htdemucs_6s` is left alone and `models.list` warns.
- [ ] **Consent (FU7, decided).** The recorded yes in `<data>/model-consent.json` does not cover the second checkpoint: a short second consent names the 55 MB file, is recorded per model id, and uses the same wording about the weights. Propose the file's shape and how a 1.2.0 record is read.
- [ ] **Player state.** `stems` holds N entries in `track.sources` order (it already does). Propose the addition that lets the UI find the other version, for example `track.versions: [{model, id, complete}]`. Confirm the click channel stays at index S.
- [ ] **Settings.** The default-model key: `models.default`, values `htdemucs` or `htdemucs_6s`, missing means `htdemucs`. Count-in tempos (`countIn.tempos`, keyed by track id today) are shared between the two versions of a song: keyed by the 16-hex hash, with a read of old track-id keys. The mixer memory restores by stem name across 4 and 6, and guitar and piano start at 0 dB (FU8, decided).
- [ ] **Catalog commands and flags (FU6, decided).** `load --model <id>` (with a path: split with that model; with `--id`: open the other version of that song at the same position, creating it if missing), `split --model` accepting either installed id, `models.install htdemucs_6s --accept`, `settings.set --default-model`, `library.list` and `library.info` showing `model` and the other version. State the exact arg and result records and the CLI and MCP names they generate.
- [ ] **Web version (FU3, decided).** It lists and plays 6s tracks the native app made (read only), never writes, splits or resumes them, and offers no 6s split; its HTTP contract in `docs/stem-player-v1-plan.md` does not change. Check `cache.py::list_tracks`, the server and `stem_splitter/web/app.js` against a 6s track and record what already works and what needs a fix.
- [ ] **Golden files.** List the additions: a 6-source blend in `native/golden/engine/`, a 6-source track in `native/golden/library/` (and its row in `library-format.md`), 6-stem mixer vectors in `native/golden/mixer/`.
- [ ] **Live mode (FU1, decided).** Live capture always uses `htdemucs`, whatever the Settings default; `capture.start` has no model flag; a kept session is a 4s track.
- [ ] Start the file with a **Decided** list of FU1 to FU8 (one line each, dated 2026-12-04). End it with a **Decisions for the owner** list: one line per contract shape that needs sign-off, with the proposal and a box for the owner's answer. FU1 to FU8 are not on it.
- [ ] Commit the proposal, update this plan's tracker, and stop.

**Owner approval gate.** The orchestrator shows the owner `six-stem-contracts.md` and waits. No milestone except S2 starts before the owner signs off. The worker or orchestrator then records the approval in the file's header (date, "approved by the owner") and in this plan's Progress Log.

**Done when:** `six-stem-contracts.md` is committed, FU1 to FU8 are recorded as decided, every contract shape has a proposal, and the owner has signed off.

[Return to Top](#top)

## S2 6s Templates and Gates

**Model:** Opus (byte-exact template build for three targets). **Depends on:** nothing (scripts and generated artifacts only; may run beside S1). **Blocks:** S3. **Files:** `scripts/make_template.py`, `scripts/htdemucs_6s_architecture.json` (new), `scripts/fill_template.py` only if needed, `tests/test_fill_template.py`, `native/build/make-app.sh`, `native/build/windows/build-msi.sh`, `native/build/linux/build-appimage.sh` (bundling lists only), `native/golden/model-template/` only if a new region kind appears.

Make the template release step take a model argument and produce 6s templates for every target (6 stems ship on Mac, Windows and Linux, and on Intel Macs, which use the same Core ML templates). Read `six-stem-spike.md` (Export and graph), `docs/model-template-spike.md` and `make_template.py`'s docstring. The export venv is `native/spikes/engine/.venv-export`. Workers must complete ALL items.

- [ ] `make_template.py --model htdemucs|htdemucs_6s` (default `htdemucs`, existing output byte for byte unchanged). The architecture file and the checkpoint URL come from the model, not hard-coded; fix `--record-architecture` writing the 4s URL for the 6s checkpoint. Take the 6s URL from demucs 4.0.1's remote file list and check it resolves to `5c90dfd2-34c22ccb.th`.
- [ ] Record and commit `scripts/htdemucs_6s_architecture.json` (architecture kwargs only, never weights).
- [ ] Build the three 6s targets into `native/artifacts/model-templates/`: `htdemucs_6s.net.mlpackage.zip` plus mapping (macOS 15), `htdemucs_6s.macos14.net.mlpackage.zip` plus mapping (macOS 14), `htdemucs_6s.net.onnxpackage.zip` plus mapping (ONNX). Names follow the 4s ones; record any deviation for S3.
- [ ] Run the gate (`--real --compare` against real 6s exports from `scripts/export_native_model.py --model htdemucs_6s`) for all three. Record per target: regions, checkpoint tensors covered (expect 525 of 525), kinds, "zeroed real equals template", "filled equals real export", template size and SHA-256, mapping SHA-256, `tree_sha256` of the filled model.
- [ ] Build each target twice and confirm the same bytes (reproducible).
- [ ] Confirm the 4s templates are byte for byte unchanged (same SHA-256 as the pins in `DefaultManifest.cs`).
- [ ] Add the 6s files to the bundling lists in `make-app.sh` (both RIDs), `build-msi.sh` and `build-appimage.sh`. A dev build without them warns; a release stops, as for 4s. `package.sh` still fails on any weights in a bundle.
- [ ] Python tests for the model argument in `tests/test_fill_template.py` (fast, no Meta data).
- [ ] Write the pins and gate results into the summary as a table S3 can copy.

**Done when:** all three 6s templates pass the gate, rebuild reproducibly, the 4s pins are unchanged, and the bundling scripts carry them.

[Return to Top](#top)

## S3 Manifest and Model Registry with Two Models

**Model:** Opus (a contract change and an upgrade path for saved manifests). **Depends on:** S1 sign-off, S2. **Blocks:** S4, S8. **Files:** `Core/Models/DefaultManifest.cs`, `ModelManifest.cs`, `ModelManifestParser.cs`, `ModelStore.cs`, `Core/Engine/WindowModelRegistry.cs`, `Hosting/StemSplitterHost.Engines.cs`, `Core/Settings/SettingsStore.cs` (the default-model key), their tests, the Model Manifest contract in `docs/stem-splitter-native-plan.md`.

Turn the one-model first-run manifest into a list, as approved in `six-stem-contracts.md`. Workers must complete ALL items.

- [ ] `DefaultManifest` describes `htdemucs` and `htdemucs_6s`: per model the checkpoint (URL, SHA-256, size), `sources`, built packages per macOS range and per OS with S2's pins and `tree_sha256`, and `license_note`. `DefaultModelId` stays `htdemucs`.
- [ ] The store writes the manifest for the running system with both ids (macOS: two ranges each; Windows and Linux: one `onnx` entry each), in the format the contract names.
- [ ] A manifest written by an earlier first run (1.2.0 and before) is recognised and replaced; a hand-edited one is left alone and `models.list` carries a warning that `htdemucs_6s` is not offered. Tests for both, using the exact bytes 1.2.0 writes.
- [ ] `ModelStore` installs, verifies and removes each id independently; installing one never touches the other's folder, archive or compile cache.
- [ ] `WindowModelRegistry` resolves a model by id (Core ML, ONNX, or the Python fallback with `--model htdemucs_6s`), and reports `Capability(false, sentence)` for a 6s that is not installed, naming how to set it up.
- [ ] The default-model setting from the contract, read by whatever starts a split; missing or unknown means `htdemucs`.
- [ ] Unit tests (fast lane): manifest round-trip with two ids per OS, rejection rules still hold per entry, the upgrade rule, registry selection, default-model fallback.
- [ ] Update the native plan's Model Manifest contract with the multi-model rules (an addition, as approved).

**Done when:** the fast lane covers the manifest, store and registry with two models, and a 1.2.0 data root upgrades to a manifest offering both.

[Return to Top](#top)

## S4 On-Demand Setup of the Second Model

**Model:** Opus (store flow plus UI design). **Depends on:** S3. **Blocks:** S5, S12. **Files:** `Core/Models/ModelConsent.cs`, `ModelSetupNotice.cs`, `ModelStore.cs`, `Core/Localization/CoreStrings.resx`, `ViewModels/ModelSetupViewModel.cs`, `ViewModels/Commands/ModelSetupShapes.cs`, `App/Views/ModelSetupView.axaml`, `ViewModels/Localization/UiStrings.resx`, `App/Localization/ViewStrings.resx`.

The first run stays exactly as it is: `htdemucs` only. The 6s checkpoint is fetched only when the user first asks for 6. Follow the front-end note below. Workers must complete ALL items.

**Front-end design quality:** hand-designed and consistent with the current model setup sheet and mixer: same spacing, type scale, colors and calm wording. Not a generic dialog.

- [ ] Consent (FU7, decided): a second consent, recorded per model. The second model's sheet names Meta's server, the file (`5c90dfd2-34c22ccb.th`, about 55 MB), quotes the same statement on the weights, and links the source. It is short. The yes is recorded with a UTC timestamp for that model id. A 1.2.0 consent record still reads as consent for `htdemucs`.
- [ ] `ModelSetupViewModel` takes a model id; the same states as today (download, check, build, compile, cancel, resume, plain errors: no network, hash mismatch, Meta's URL gone, disk full) work for 6s.
- [ ] One entry point the rest of the app calls when 6 is asked for and not installed: show the sheet, and on success continue with what the user asked (split with 6 or set the default). Cancelling leaves the default and the open song as they were.
- [ ] Without consent the store fetches nothing and reports `ConsentRequired` for that id, as for 4s.
- [ ] Settings' model section lists both models with their state and source, and can rebuild either.
- [ ] English strings with translator comments in the right catalog; nothing hard-coded (`LocalizationCatalogTests` passes).
- [ ] View-model tests for each state with a 6s id, the per-model consent record and reading a 1.2.0 record.

**Done when:** a temp data root that already has `htdemucs` walks from "6 stems" to a built 6s model through the sheet, and the fast lane is green.

[Return to Top](#top)

## S5 Testing: Model Delivery

**Model:** Sonnet. **Depends on:** S4. **Modes:** unit (fast lane), integration (slow lane, Windows lane, Linux lane), hands-on (one walk). **Files:** tests, plus fixes.

Workers must complete ALL items.

- [ ] Slow lane on the Mac: fill the macOS 15 6s template from Meta's real checkpoint (cached in a gitignored folder) and match S2's `tree_sha256`; the same for macOS 14 by forcing its range in the test.
- [ ] Slow lane: a built 6s Core ML model separates a 30 s clip through `GridSeparator`; every stem within 100 dB of the Python sidecar with `--model htdemucs_6s` (the spike saw 128.8 dB on a raw window).
- [ ] `native/gate.sh windows --slow`: the 6s ONNX template fills from the checkpoint and separates on DirectML and on the CPU provider on BEAST; record realtime factor and worst stem against the Python reference.
- [ ] `native/gate.sh linux --slow`: the same on the CPU provider under WSL.
- [ ] Intel Mac: build the 6s Core ML model from its template and separate a clip on `Mikes-iMac.local`; record the realtime factor. Only with the owner's permission to use that machine; otherwise skip and report.
- [ ] Upgrade check (slow lane): a temp data root with a 1.2.0 manifest, consent record and installed `htdemucs` gains `htdemucs_6s` in `models.list` after start, and `htdemucs` is not rebuilt.
- [ ] Hands-on, one walk: `native/build/make-app.sh`, then `open -n --env STEM_DATA_DIR=<tmp>/data --env STEM_CACHE_DIR=<tmp>/cache "native/artifacts/Stem Splitter.app"`; set up 4 stems at first run; then ask for 6 in Settings. **Expected:** a second sheet names the 55 MB file, the yes builds the model, Settings shows both installed. Skip and report if no person is available.
- [ ] Fast lane still under 3 minutes; report its time.

**Done when:** all three platforms build and run the 6s model from the template, the Intel Mac is measured or reported as skipped, the upgrade path holds, and the lanes are green.

[Return to Top](#top)

## S6 Golden Files for Six Sources

**Model:** Sonnet (tightly specified generator additions). **Depends on:** S1 sign-off. **Blocks:** S7. **Files:** `scripts/make_golden.py`, `scripts/make_golden_library.py`, `scripts/make_golden_mixer.mjs`, `native/golden/engine/`, `native/golden/library/`, `native/golden/mixer/`, `native/golden/README.md`, the Golden library table in `docs/library-format.md`, the Python and C# conformance tests that read them.

Add 6-source cases so the Python reference and the C# core stay checked with S = 6. Additions only; existing files stay byte for byte. Workers must complete ALL items.

- [ ] `make_golden.py --small`: a 6-source blend case with the fake model (every stem = mix / 6), at least one full and one short final window, committed as `blend-6s-<N>.*.f32` with entries in `blend.json` (or a sibling JSON the README names).
- [ ] `make_golden_library.py`: one complete 6-source track `<hash>-htdemucs_6s` with `sources` `["drums","bass","other","vocals","guitar","piano"]`, its `expected.json` entry, and `--check` passing. No sibling track is needed: each version is its own folder with its own source.
- [ ] `make_golden_mixer.mjs`: `audible-flags`, `resolve-gains` and `restore-mix` cases with six stems, including solo on guitar, mute plus solo on piano, and restoring a saved 4-stem mix onto 6 names (guitar and piano start at 0 dB).
- [ ] Python tests and C# tests load the new files and pass; the committed golden size grows by under 300 KB.
- [ ] `native/golden/README.md` and the Golden library table in `docs/library-format.md` describe the additions.

**Done when:** both implementations pass every 6-source golden case in the fast lane.

[Return to Top](#top)

## S7 Engine, Library and Jobs for N Stems

**Model:** Opus (per-model tracks, version pairs, job routing). **Depends on:** S1 sign-off, S6. **Blocks:** S8, S9, S11. **Files:** `Core/Library/**`, `Core/Jobs/**`, `Core/Player/**`, `Core/Engine/GridSeparator.cs`, `Core/Settings/SettingsStore.cs` (tempo keys), `Hosting/StemSplitterHost.Library.cs` and `.Player.cs`, their tests; `stem_splitter/jobs.py` and `cache.py` only for the "never write another model's track" rule.

Make every path below the UI run with any stem count and with a model chosen per song. Workers must complete ALL items.

- [ ] `JobManager` takes the model for each job (the explicit choice, else the default-model setting); the track id uses that model; a 6s job with no 6s model installed fails with the registry's sentence and creates no folder.
- [ ] A process never takes `writer.lock` on or resumes a track whose `model` it cannot run; it reads it only. Same rule in `stem_splitter/jobs.py`, with a Python test.
- [ ] `StemLibrary` finds the other version of a song (same hash, other model) and reports it with `complete`. Eviction and delete treat each version on its own (FU2, decided).
- [ ] `StemPlayer` opens a 6-stem track: the audio engine opens with 6 stems plus the click channel at index 6; meters, gains, mute and solo for six; `MixerLogic` restores the mix by stem name across 4 and 6, and guitar and piano start at 0 dB (FU8, decided).
- [ ] Switching the open song to its other version keeps the position, the loop and the speed, and splits while playing as any new load does.
- [ ] Count-in tempos are shared between the two versions of a song, keyed by the song's hash as the contract names, with old track-id keys still read.
- [ ] Player snapshot additions from the contract (the other version of the open song, for example `track.versions`).
- [ ] Unit tests with `FakeWindowModel` at S = 6: chunk write and read, jobs, follower, eviction of a pair, snapshot with six stems, switching versions, tempo sharing, the "other model's track" rule.

**Done when:** the fast lane covers a 6-stem track from job to player with the fake model, and every existing test still passes.

[Return to Top](#top)

## S8 Commands, CLI and MCP

**Model:** Sonnet (catalog additions on the existing pattern; shapes fixed by S1). **Depends on:** S3, S7. **Blocks:** S10, S12. **Files:** `Core/Commands/CommandCatalog.cs`, `CommandTypes.cs`, `Commands/Shapes/**`, the handlers, `Hosting/StemSplitterHost.Commands.cs`, `ViewModels/Commands/UiCommandShapes.cs` if the UI reads a changed shape, their tests, the Command Catalog contract in the native plan.

Add the commands and flags exactly as `six-stem-contracts.md` names them. CLI verbs and MCP tools follow from the catalog. Workers must complete ALL items.

- [ ] `split --model <id>`: either installed model; the `--model` help text no longer says "Only the installed default is available today"; 6s writes six files.
- [ ] `load --model <id>`, spelled as the contract names it: with a path, split with that model; with `--id`, open the other version of that song, creating it when missing.
- [ ] `models.install htdemucs_6s [--accept] [--rebuild]` uses the per-model consent; without `--accept` it prints what the user would agree to.
- [ ] `settings.set --default-model <id>` and `settings.get` showing it; an unknown id is refused with a sentence.
- [ ] `library.list` and `library.info` show `model` and the other version; `bench --model htdemucs_6s` and `doctor` report each installed model.
- [ ] `capture.start` gets no model flag (S9).
- [ ] The test that asserts CLI verbs and MCP tools match the catalog passes; handler tests for each new flag and each refusal.
- [ ] Update the native plan's Command Catalog contract (additions).

**Done when:** every new flag works through the CLI, the control socket and MCP, and the fast lane is green.

[Return to Top](#top)

## S9 Live Mode Stays Four Stems

**Model:** Sonnet (small and fully specified by the FU1 decision). **Depends on:** S7. **Files:** `Core/Live/LiveSessionFactory.cs`, `Core/Live/**` as needed, `Hosting/StemSplitterHost.Live.cs`, `Core/Localization/CoreStrings.resx`, tests.

Live stays on 4 stems (FU1, decided). Workers must complete ALL items.

- [ ] Live capture always resolves `htdemucs`, whatever the default-model setting; the saved live delay stays keyed by engine and model as today.
- [ ] A kept live session is a `live…-htdemucs` track.
- [ ] Starting live while a 6s song is open works and returns to that 6s song on stop.
- [ ] Unit tests: the default set to 6s still captures with 4 (live ignores the Settings default); return to a 6s track after stop.

**Done when:** live mode behaves as before with the 6s default set, and the fast lane is green.

[Return to Top](#top)

## S10 Testing: Engine, Library and Commands

**Model:** Sonnet. **Depends on:** S6, S7, S8, S9. **Modes:** unit (fast lane), integration (slow lane, Windows lane, Linux lane). **Files:** tests, plus fixes.

Workers must complete ALL items.

- [ ] Slow lane: `stem-splitter split --model htdemucs_6s` on a real fixture writes six files whose sum is within 60 dB of the mix; the same file with `htdemucs` gives a separate track folder with four.
- [ ] Slow lane: `load` a file with 6s and play 10 s through `FakeAudioEngine`; chunks arrive, six stems in the snapshot, first audio under 2 s.
- [ ] Slow lane: switch the open song from 4s to 6s at 30 s and back; position within one chunk, loop and speed kept.
- [ ] Python: `stem-player --fake` lists a 6s track the native app wrote and serves its chunks; it does not resume an incomplete one (FU3, decided).
- [ ] Hardware lane (output muted): the audio shim opens 7 channels (six stems plus clicks) and plays 30 s with 0 underruns.
- [ ] `native/gate.sh windows` and `native/gate.sh linux` (fast) green with the new tests.
- [ ] Fast lane under 3 minutes; report its time. Anything new that is wall-clock bound is tagged `[Slow]`.

**Done when:** the lanes above are green and the fast lane is in budget.

[Return to Top](#top)

## S11 Six-Strip Mixer

**Model:** Opus (the layout is the deliverable). **Depends on:** S7. **Blocks:** S12, S13. **Files:** `App/MainWindow.axaml`, `App/Controls/StripPanel.cs`, `App/Views/StripView.axaml`, `App/Theme/StemPalette.cs`, `ViewModels/StripViewModels.cs`, `ViewModels/Localization/UiStrings.resx` (stem names), `tests/StemSplitter.App.Tests/StripLabelFitTests.cs`, view-model tests.

Six stem strips beside the master (and the input strip when monitoring), the transport, the loop and the speed control. Use the `frontend-design` skill. Workers must complete ALL items.

**Front-end design quality:** hand-designed and consistent with the current mixer: the same strip anatomy, spacing rhythm, meters, color use and typography. Six strips should look planned, not squeezed.

- [ ] At the 980x660 minimum window, six stem strips, the master and the input strip all fit with no clipping or overlap; at 1440x900 they use the room well. Four-stem tracks look exactly as today.
- [ ] Guitar `#ff7d5c` and piano `#b39dff` from `StemPalette` (equal to the web version's colors); check each against the dark background and the other four for contrast and tell-apart, and report any change for the owner instead of making it.
- [ ] Stem names "Guitar" and "Piano" in the UI catalog with comments, as the other four are.
- [ ] Keys `1` to `6` mute strips 1 to 6 and Shift + number solos them (`MainWindow.axaml.cs` already maps `D0` to `D9`); `0` clears; the tooltips say so.
- [ ] `StripLabelFitTests` covers six strips at 980x660 and 1440x900 in all seven cultures (with `qps-ploc`); "Gitarre", "Guitare", "Guitarra", "ギター", "吉他" and the piano names fit.
- [ ] A track header or strip label shows "6 stems" or "4 stems" in a quiet way, consistent with the existing meta text.
- [ ] View-model tests for six strips: order from `track.sources`, colors by name, keys.

**Done when:** a 6-stem track (fake model) shows six strips that fit at the minimum window in every language, and the fast lane is green.

[Return to Top](#top)

## S12 Settings Default and Per-Song Choice

**Model:** Opus (UI design). **Depends on:** S4, S8, S11. **Blocks:** S13. **Files:** `App/Views/SettingsSheet.axaml`, `ViewModels/SettingsViewModel.cs`, `App/Views/LibraryDrawer.axaml`, `App/MainWindow.axaml`, the related view models, the UI catalogs, tests.

Workers must complete ALL items.

**Front-end design quality:** hand-designed and consistent with the Settings sheet, the library drawer and the transport. The choice reads as "4 stems / 6 stems", never a model id.

- [ ] Settings: a "Stems for new songs" choice, 4 or 6, default 4, with one line saying what 6 adds (guitar and piano) and costs (more disk, piano is rough). Picking 6 with no 6s model opens S4's sheet; cancelling keeps 4.
- [ ] Per song (FU6, decided): a small "4 | 6" switch by the track title. Picking the other count opens that version, creating and splitting it when missing, at the same position. It is disabled with a tooltip in live mode.
- [ ] The library drawer shows one row per song with both versions marked (for example "4 · 6"), opens the most recently used version, and offers "Open with 4 stems" or "Open with 6 stems" on the row.
- [ ] Delete from the drawer removes one version and says which; the other version stays (FU2, decided).
- [ ] View-model tests: default change, per-song switch with and without the model installed, cancel paths, drawer grouping.
- [ ] Every string in a catalog with a comment (`LocalizationCatalogTests` passes).

**Done when:** the default and the per-song switch work end to end with the fake engine, and the fast lane is green.

[Return to Top](#top)

## S13 Localization Drafts

**Model:** Sonnet (`/iadev:localize` on a small set of new strings). **Depends on:** S4, S11, S12 (strings final). **Files:** the `.fr`, `.de`, `.es`, `.ja`, `.zh-Hans` siblings of the three app catalogs, `localization/review/<locale>.csv`, `localization-glossary.md` if new terms.

Workers must complete ALL items.

- [ ] Add "guitar", "piano", "4 stems" and "6 stems" to `localization-glossary.md` with a choice per language, consistent with how the other stem names are translated.
- [ ] Run `/iadev:localize` drift: draft every new key in fr, de, es (Latin American, usted), ja, zh-Hans, following the glossary and the existing register (French vous, German Sie, Japanese です・ます, Chinese 你).
- [ ] `L check` clean, pseudo-locale check clean, review CSVs updated; drafts stay marked unreviewed.
- [ ] `StripLabelFitTests` and any fit test for the Settings and drawer text pass in every language; fix clipping in layout, not by shortening a translation's meaning.

**Done when:** no drift in any language and the fast lane is green.

[Return to Top](#top)

## S14 Testing: UI and Hands-On

**Model:** Sonnet. **Depends on:** S5, S10, S13. **Modes:** unit (fast lane), hands-on (interactive workflows), screenshots (the six-strip mixer only). No Playwright. **Files:** tests, fixes, three screenshots.

Workers must complete ALL items. Mute the output first; pause before every screenshot.

- [ ] Fast lane, Windows lane and Linux lane green; report times.
- [ ] Hands-on, Mac. Launch: `native/build/make-app.sh`, then `open -n --env STEM_DATA_DIR=<tmp>/data --env STEM_CACHE_DIR=<tmp>/cache "native/artifacts/Stem Splitter.app"`.
  1. First run: set up 4 stems. **Expected:** only the 4s consent and download, as in 1.2.0.
  2. Drop a song. **Expected:** four strips, split while playing.
  3. Press the "6" switch by the title. **Expected:** the 6s consent sheet; after yes and build, six strips at the same position, split while playing; guitar and piano at 0 dB, the other faders as they were; keys 5 and 6 mute guitar and piano.
  4. Press "4". **Expected:** back to the 4s version at once, no split.
  5. Settings: stems for new songs to 6; drop another song. **Expected:** six strips.
  6. Open the library drawer. **Expected:** the first song's row shows both versions.
  7. Start a live capture of an app. **Expected:** four strips; stop returns to the 6s song.
- [ ] Hands-on, Intel Mac (`Mikes-iMac.local`): steps 2 and 3 with an Intel build (`STEM_APP_RID=osx-x64`), only with the owner's permission to use that machine; otherwise skip and report.
- [ ] Hands-on, Windows (BEAST) and Linux (WSL on BEAST): steps 2, 3 and 5 through the installed build or the lane's app copy. Skip and report what could not be driven.
- [ ] Screenshots, 6-stem track open, paused, temp data roots, into `native/artifacts/six-stem-screenshots/`: `mixer-6-stems-980x660.png`, `mixer-6-stems-1440x900.png`, `mixer-6-stems-de-980x660.png` (German, the longest labels). If a state cannot be reached honestly, skip that file and report it; never fake a state.
- [ ] Record any bass bleed or piano artifacts heard during the walk for the owner (the spike flagged both); no fix is expected in this plan.

**Done when:** the walk passes on the Mac, the other platforms are run or reported, and the screenshots exist or are reported.

[Return to Top](#top)

## S15 Docs

**Model:** Sonnet. **Depends on:** S14. **Files:** `native/README.md`, `docs/stem-splitter-native-plan.md` (Contracts), `docs/library-format.md` (only what S1 approved), `THIRD-PARTY-NOTICES.md`, `CLAUDE.md`, `BACKLOG.md`, `six-stem-spike.md` (a pointer to this plan).

Workers must complete ALL items.

- [ ] `native/README.md`: the two models, building both templates (`make_template.py --model`), the per-song switch, the CLI flags.
- [ ] Native plan Contracts: Model Manifest, Player State, Command Catalog and Settings additions match the code.
- [ ] `docs/library-format.md`: the approved rules (another model's track, the golden 6s track); nothing else.
- [ ] `THIRD-PARTY-NOTICES.md`: the 6s checkpoint's provenance and statement (same as 4s), the 6s template's provenance (our export of MIT model code with random weights).
- [ ] `CLAUDE.md` Project Overview and Engine Decision mention the optional 6-stem model in one line each.
- [ ] `BACKLOG.md`: open items from S14 (piano quality, bass bleed).

**Done when:** a reader can build, run and release the 6s feature from the docs alone.

[Return to Top](#top)

## S16 Release 1.3.0

**Model:** Opus (owner pauses, live publish). **Depends on:** S15 and the owner's go. **Files:** `native/Directory.Build.props`, `pyproject.toml`, `deploy/` feeds, release notes.

Follow `native/README.md` "Releasing" step by step. Workers must complete ALL items.

- [ ] Bump `<Version>` to 1.3.0 and `<StemBuildNumber>` to the next number (1.2.0 was build 4) in `native/Directory.Build.props`, and `version` in `pyproject.toml`; commit.
- [ ] Build the 4s and 6s templates into `native/artifacts/model-templates/` and check every SHA-256 against `DefaultManifest.cs` before building installers.
- [ ] `native/gate.sh slow` green (output muted) on the release commit.
- [ ] Build both DMGs (`package.sh`), the MSI (`build-msi.sh`) and the AppImage (`build-appimage.sh`, `make-feed.sh`) from one clean commit; each bundle carries the six templates and mappings and no weights.
- [ ] Release notes: 6 stems as an option on Mac (Apple Silicon and Intel), Windows and Linux, 4 still the default, the extra download only when chosen.
- [ ] `stage-release.sh` and `pack-for-lymedeploy.sh --dry-run`. **Stop and ask the owner for a go.**
- [ ] After the go: publish with versions never reused (package and release `1.3.0`), run `verify-published.sh`, commit the feeds, ask the owner to purge Cloudflare, tag `v1.3.0`. Never probe an installer URL before it is published.
- [ ] Update test: an installed 1.2.0 offers 1.3.0, keeps its permissions and its built `htdemucs`, and offers 6 stems after the update.

**Done when:** 1.3.0 is live on all three platforms, `verify-published.sh` passes, and the update from 1.2.0 is checked.

[Return to Top](#top)

## Parallel Development Recommendations

**No milestone waits on an open question:** FU1 to FU8 are decided. S1's gate covers only the contract shapes.

**Sequential blockers:** S1 and its owner sign-off block everything except S2. S2 blocks S3; S3 blocks S4 and S8; S6 blocks S7; S7 blocks S8, S9 and S11; S4, S8 and S11 block S12; S12 blocks S13; S5, S10 and S13 block S14; S14 blocks S15; S15 and the owner's go block S16.

| Group | Milestones | Starts after | Notes |
|---|---|---|---|
| A | S1, S2 | now | Disjoint: a markdown file against `scripts/` and the bundling lists. |
| B | S3, S6 | S1 sign-off (S3 also S2) | Disjoint: `Core/Models` and `Core/Engine/WindowModelRegistry.cs` against `scripts/make_golden*` and `native/golden/`. |
| C | S4, S7 | S4: S3. S7: S6 | S4 owns `Core/Models` consent and the setup sheet; S7 owns Library, Jobs and Player. Both may touch Hosting registration: merge in order. |
| D | S5, S8, S9, S11 | S5: S4. S8: S3, S7. S9 and S11: S7 | S5 is lanes and fixes. S8 (commands) and S9 (live) both touch Hosting; merge in order. S11 owns the mixer views. |
| E | S10, S12 | S10: S6 to S9. S12: S4, S8, S11 | S10 runs the slow lane; one slow lane at a time, output muted. S12 shares `MainWindow.axaml` with S11: start after S11 merges. |
| F | S13, then S14 | S12; S5 and S10 | S14's hands-on needs a person. |
| G | S15, then S16 | S14 | S16 pauses for the owner. |

Shared files to watch: `Hosting/StemSplitterHost.*.cs`, `MainWindow.axaml`, `SettingsStore.cs`, the three `.resx` catalogs, `native/build/make-app.sh`, `THIRD-PARTY-NOTICES.md`.

**Orchestrator context management.** While workers are busy, the orchestrator asks the user to run `/compact` and resumes from `.orchestrator/state.json`.

[Return to Top](#top)

## Gap-Filling Prompts

When a milestone comes back with items skipped or partly done, the follow-up prompt:

- follows the milestone prompt's structure: header, mission, a link to this plan and the milestone, the [Shared Worker Rules](#shared-worker-rules);
- is labelled "Worker Context: S? Name - Gap Fill";
- states what is already done (commits, files changed, which boxes are ticked) and lists only the open items, each as a checkbox;
- lists the other active workers and the files they own, so the gap worker stays out of them;
- names the model, using the milestone's own recommendation unless the gap is mechanical;
- ends with: commit first, then write `.orchestrator/worker-summary-<milestone-slug>-gap.md`, then prompt the user to close or clear the context.

[Return to Top](#top)

## Follow Ups

None open. FU1 to FU8 were answered on 2026-12-04 and are folded into the plan.

1. **FU1. Live mode with 6s?** Live always uses 4 stems, whatever the Settings default.
2. **FU2. Storing both versions of one song?** Two independent track folders, each with its own source; one song in the UI; evicted and deleted independently; no format change.
3. **FU3. Web version support?** It lists and plays 6s tracks; it never writes, splits or resumes them.
4. **FU4. Windows and Linux at launch?** Yes, 6 stems on Mac, Windows and Linux.
5. **FU5. Intel Macs?** Offered; measure on `Mikes-iMac.local` if the owner allows, otherwise skip and report.
6. **FU6. How is the per-song re-split triggered?** A "4 | 6" switch by the track title plus "Open with 4/6 stems" on the library row; the other version opens at the same position and splits while playing.
7. **FU7. Consent for the second checkpoint?** A second short consent naming the 55 MB file, recorded per model.
8. **FU8. Mixer memory across models?** Restored by stem name across 4 and 6; guitar and piano start at 0 dB.

[Return to Top](#top)

## Progress Log / Notes

Newest first. Format: `**YYYY-MM-DD HH:MM** - entry`.

**2026-12-04 17:15** - Folded the FU1 to FU8 answers into the summary and milestones; Follow Ups now closed.

**2026-12-04 17:05** - The owner answered FU1 to FU8, keeping every default: live stays 4 stems, two folders per song, web plays 6s only, all three platforms, Intel offered, the 4 | 6 switch plus library actions, a second consent, mixer settings carried by stem name.

**2026-12-04 16:45** - Plan created from six-stem-spike.md (148cfa9).

[Return to Top](#top)
