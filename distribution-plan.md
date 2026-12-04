# Stem Splitter Distribution Plan

<a id="top"></a>

## Summary

**Goal:** get the native app (`native/`, v0.3.0) onto other people's Macs as a notarized download that updates itself, and gets its model without us ever hosting Meta's weights. The first round is the Mac only, for testers (a friend first). Windows and Linux follow as a later phase that starts with an engine spike. Selling anything waits behind an explicit licence gate on the Demucs weights.

**Key objectives, in delivery order:**

1. A release pipeline that builds, signs, notarizes and publishes two DMGs (osx-arm64 and osx-x64, not universal) to `https://www.iadev.net/stem-splitter/` through LymeDeploy. **Done** ([D1](#d1-release-pipeline-v1)); the owner's one-time hosting steps remain.
2. Auto-update with Sparkle 2 through a Swift shim, one appcast per architecture, behind one `IUpdateService` that a Linux installer can later sit behind too.
3. Model delivery by "option 3": the app ships a weightless Core ML template plus a mapping file, downloads Meta's `htdemucs` checkpoint itself after the user consents, fills the template in C# and compiles it on the device.
4. A first tester release that a friend installs from the download page and that updates from N to N+1 on its own.
5. A Windows and Linux engine spike that decides whether those builds are worth shipping.

**Critical success factors:**

- The real app (three shims, Core ML, process taps, microphone) works under the hardened runtime with Developer ID signing. This is untested today and is checked first ([D2](#d2-hardened-app-check)).
- An update never interrupts or breaks a live session: Sparkle's quit tears the session down cleanly and leaves no muting tap behind.
- Permission grants (microphone, system audio) survive every update, which means one signing identity per bundle id.
- No Meta weight is ever bundled, committed, mirrored or hosted by us. The app fetches the checkpoint from Meta's URL, pinned by SHA-256, only after the user agrees.
- **No sale and no customer release before the [licence gate](#g1-customer-release-gate-licence) passes.**

**In scope:** the Mac tester round (both architectures, macOS 14.2 or later), auto-update, model delivery by option 3, the Windows and Linux engine spike.

**Out of scope (deferred):** licensing (`ILicenseService`, `~/git/licensing-server`), paid distribution, a Linux build (Windows is now in scope: [W1 to W7](#windows-build-w1-to-w7)), a native Mac app (it will reuse this plan's feed and keys), a benchmark upload endpoint (`BACKLOG.md`).

### Decisions (2026-12-02, by the owner)

| Area | Decision | Source |
|---|---|---|
| First round | Mac only, testers (a friend first); two builds, two DMGs, not universal | this plan |
| Release pipeline | MikeDirStat's shape: local scripts on the Mac, LymeDeploy "downloads file-drop" (project `stem-splitter-downloads`); Developer ID, `mikedown-notary`; done in `bd40aad`, `aa4c996`, icon `f81572e` | `native/README.md` "Releasing", `deploy/deploy.yaml` |
| Updater | Sparkle 2 via a Swift shim (spike GO, `eebf777`); one `IUpdateService` with an installer per platform (the LymeScribe pattern); two appcasts; EdDSA key account `stem-splitter`; XPC services dropped; silent download only with automatic checks on | `docs/updater-spike.md` |
| Model | Option 3: bundled weightless template (about 3.1 MB per macOS target) plus mapping, app downloads Meta's `.th` and fills it in C# (BCL only, SHA-256 pinned); manifest `build` entry, notice wording and a consent step approved in principle | `docs/model-template-spike.md` |
| Licence gate | Testers may use option 3 with consent. Before selling: a legal opinion on the Demucs weights, or weights with a clear licence | [G1](#g1-customer-release-gate-licence) |
| Licensing | Deferred. The Avalonia app (the one that also runs on Linux) is the product the owner would sell | `BACKLOG.md` |
| Model tree hashes | D7's reproducible template build re-pins the filled trees: `833d36cc375522a0bd6e7f4fe5b529191bde91f8866be6995a863b7cac107422` (macOS 15), `8d9ec45ffd7926ae452dadba36b261d9b19b11f1655671508029dff1a6257123` (macOS 14), replacing the spike's `0a958e9f…` and `b67ef7f3…`. Cause: the spike's export stamped a per-run date in `model.mlmodel` and random item ids in `Manifest.json`; the filled `weight.bin` is identical to the spike's and GPU outputs are bit-identical | [D7](#d7-model-build-from-template) |
| Windows and Linux | Later phase, starting with an ONNX Runtime engine spike; a native Windows app is planned later, so the spike decides whether an Avalonia Windows build is worth shipping meanwhile | [D12](#d12-windows-and-linux-engine-spike) |

### Milestone Progress Tracker

| Milestone | Model | Status | Duration (min) | Notes |
|---|---|---|---|---|
| D1 Release pipeline v1 | Opus | ✅ Complete | — | `bd40aad`, `aa4c996`, icon `f81572e`; owner hosting steps open |
| D2 Hardened app check | Opus (unknown runtime behavior, crash triage) | ✅ Complete | — | Lanes green on the hardened Developer ID bundle; owner saw the system-audio prompt (mic prompt not checked hands-on) |
| D3 Sparkle shim and fetch | Opus | ✅ Complete | 37 | `fe1dcaf`; Sparkle 2.10.1 pinned; ABI 1 |
| D4 Update service, menu and settings | Opus (seam reshape plus UI) | ✅ Complete | 23 | `fa76495`; local-feed Sparkle alert and install-on-quit verified |
| D5 Release pipeline with appcasts | Opus | ✅ Complete | 22 | `0f85a38`; dry run with a throwaway key; real `stem-splitter` key is an owner step |
| D6 Testing: updater | Sonnet | ⏭️ Skipped (owner) | — | Dogfooding instead; D10's real N to N+1 update is the check |
| D7 Model build from template | Opus (byte-exact numerics, contract change) | ✅ Complete | 34 | `2d40aa5`; tree hashes re-pinned (`833d36cc…` 15, `8d9ec45f…` 14) |
| D8 Model consent and setup UI | Opus (UI design) | ✅ Complete | 36 | `0c58e67`; UI and CLI walks against Meta's real checkpoint |
| D9 Testing: model delivery | Sonnet | ✅ Complete (hands-on skipped) | 43 | `8fbc91d`, fix `973f94d`; slow lane green |
| D10 First tester release | Opus (owner pauses, live publish) | 🔄 In Progress | — | Owner says go before any publish |
| D11 Docs and wrap-up | Sonnet | ✅ Complete | 2026-12-04 | `035e9d8` |
| G1 Customer release gate (licence) | Owner | ⬜ Open | — | Blocks any sale or customer release |
| D12 Windows and Linux engine spike | Opus (go/no-go spike) | ✅ Complete | — | `4ea9154`, `docs/onnx-engine-spike.md`: Windows go (DirectML 52x), Linux skipped (owner) |
| W1 ONNX engine | Opus | ✅ Complete | 46 | `87925f5`; BEAST 62.4x, DevBox1 2.8x; `doctor`/`status` additions (owner to confirm) |
| W2 ONNX model template | Opus | ✅ Complete | 33 | `0e401e4`; tree `55662470…`, template 397 KB; manifest format 3 (owner to confirm) |
| W3 Windows audio output | Sonnet | ✅ Complete | 21 | `cda1566`; MSVC on BEAST via `build-win.sh`; 0 dropouts, -6 ppm |
| W4 Windows seams and capture | Opus | ✅ Complete | 56 | `e8436f3`; hardware lane green on BEAST; pipe per user and data root (owner to confirm) |
| W5 Windows installer, signing, updates | Opus | ✅ Complete | 25 | `f46061e`; own `latest.json` updater; unsigned MSI installs and updates on DevBox1 |
| W6 Windows testing | Sonnet | ✅ Complete | — | Windows lane, DevBox1 clean install |
| W7 Windows tester release | Opus (owner pauses) | ✅ Complete | — | One link, both platforms |
| L1 Linux seams and audio | Opus | ✅ Complete | 42 | `b04b9ba`; WSLg: model built, 3:03 played with 0 underruns; 2.6x CPU |
| L2 AppImage and updates | Opus | ✅ Complete | 40 | `0efb54f`; reproducible AppImage, signed feed (key reuse: owner to decide) |
| L3 Linux testing | Sonnet | ✅ Complete | 48 | `f7e4790`, `9939358`, `b48f8ed`, `43b0687`; `gate.sh linux` green; shippable AppImage |
| L4 Linux release | Opus (owner go) | ✅ Complete | — | |
| I1 Internationalization plumbing | Opus | ✅ Complete | 32 | `e6f784e`, `7a00884`; 695 resx keys in 3 catalogs, page JSON |
| I2 Translations | Fable fan-out | ✅ Complete | — | `f11a806`, `fbf8653`, `6e9cadb`; drafts, needs review |
| I3 Localized release | Opus (owner go) | ✅ Complete | 40 | 1.2.0 build 4 live in six languages (release `1.2.0`); built from `67a5631`; drafts unreviewed |

**Estimates (agent days):** updater (D3 to D6 plus its share of D2) 4 to 5; model delivery (D7 to D9) 3 to 4.

## Table of Contents

- [Summary](#summary)
- [What Is Verified and What Is Not](#what-is-verified-and-what-is-not)
- [Contracts](#contracts)
- [Shared Worker Rules](#shared-worker-rules)
- [D1 Release Pipeline v1](#d1-release-pipeline-v1)
- [D2 Hardened App Check](#d2-hardened-app-check)
- [D3 Sparkle Shim and Fetch](#d3-sparkle-shim-and-fetch)
- [D4 Update Service, Menu and Settings](#d4-update-service-menu-and-settings)
- [D5 Release Pipeline with Appcasts](#d5-release-pipeline-with-appcasts)
- [D6 Testing: Updater](#d6-testing-updater)
- [D7 Model Build from Template](#d7-model-build-from-template)
- [D8 Model Consent and Setup UI](#d8-model-consent-and-setup-ui)
- [D9 Testing: Model Delivery](#d9-testing-model-delivery)
- [D10 First Tester Release](#d10-first-tester-release)
- [D11 Docs and Wrap-Up](#d11-docs-and-wrap-up)
- [G1 Customer Release Gate (Licence)](#g1-customer-release-gate-licence)
- [D12 Windows and Linux Engine Spike](#d12-windows-and-linux-engine-spike)
- [Windows Build (W1 to W7)](#windows-build-w1-to-w7)
- [Linux Build (L1 to L4)](#linux-build-l1-to-l4)
- [Localization (I1 to I3)](#localization-i1-to-i3)
- [Parallel Development Recommendations](#parallel-development-recommendations)
- [Sources](#sources)
- [Follow Ups](#follow-ups)
- [Progress Log / Notes](#progress-log--notes)

## What Is Verified and What Is Not

| Claim | State | Where |
|---|---|---|
| Sparkle's standard UI runs inside the Avalonia app; N to N+1 with relaunch in about 3.5 s, both interactive and silent | Verified (spike bundle, not the real app) | `docs/updater-spike.md` §1, §2 |
| .NET under the hardened runtime needs `allow-jit` | Verified | `docs/updater-spike.md` §3 |
| A mic grant survives an update only with the same signing identity | Verified | `docs/updater-spike.md` §3 |
| The real app (Core ML, process taps, mic) under the hardened runtime | Verified (slow and hardware lanes, Developer ID bundle) | [D2](#d2-hardened-app-check) |
| A live session shuts down cleanly when the app is quit normally (the quit Sparkle uses) | Verified (hardware-lane test); a real Sparkle relaunch is still [D6](#d6-testing-updater) | [D2](#d2-hardened-app-check) |
| An Intel update on a real Intel Mac | **Not verified** (Rosetta only) | [D6](#d6-testing-updater) |
| A filled template is byte-identical to today's export (macOS 14 and 15); C# fill in 0.6 s, BCL only | Verified (prototype) | `docs/model-template-spike.md` §3, §4 |
| A notarized DMG built by `package.sh` installs through Gatekeeper on another Mac | **Not verified** (needs the hosting steps) | [D10](#d10-first-tester-release) |

[Return to Top](#top)

## Contracts

Fixed once written. A change is reported and decided, not made in passing. The native plan's contracts (`docs/stem-splitter-native-plan.md`, Contracts) still hold; this section adds to them.

### Update Feed

- **Feeds:** one per architecture, chosen at build time through `SUFeedURL`: `https://www.iadev.net/stem-splitter/appcast-osx-arm64.xml` and `https://www.iadev.net/stem-splitter/appcast-osx-x64.xml` (`docs/updater-spike.md` §4). https only. A future native Mac app reuses these feeds and the same key, so the URLs never change once published.
- **Item:** `CFBundleShortVersionString` shown, `CFBundleVersion` (`<StemBuildNumber>`) compared and always rising, `minimumSystemVersion` 14.2, `sparkle:edSignature` and `length` of the enclosure. The enclosure is the versioned DMG (`StemSplitter-<version>-arm64.dmg` / `-x64.dmg`), never reused under the same name.
- **Key:** EdDSA, `generate_keys --account stem-splitter` (never the default account, which holds LymeScribe's key). `SUPublicEDKey` in Info.plist; the private key stays in the owner's login keychain and a backup in the password manager. No worker ever exports, prints or commits it.
- **Publish order:** DMGs first, appcasts after them, `index.html` last (`publishLast`), then a Cloudflare purge of the appcasts and the page.

### Update Seam

`IUpdateService` grows as in `docs/updater-spike.md`, Design Sketch: `Availability`, a quiet `CheckAsync`, `CanCheckInteractively` and `CheckInteractively()`, an `AutomaticChecks` setting, and a `StatusChanged` event. `MacSparkleUpdates` (Platform, macOS) is registered for the app only; the CLI and MCP keep `NoUpdates("Updates come through the app.")`. A Linux installer (`latest.json` plus AppImage) later sits behind the same interface. The shim ABI is the spike's `ssu_*` set, with every call hopping to the main queue itself.

### Signing and Bundle Identity

- Release: bundle id `net.iadev.stem-splitter`, Developer ID Application, `--options runtime --timestamp`, entitlements `allow-jit` and `audio-input` (`native/build/StemSplitter.entitlements`), signed inside out (Sparkle's helpers, then dylibs, then the executable, then the app), never `--deep`. Sparkle's XPC services are removed before signing.
- Dev builds: a separate identity or bundle id so they stop taking the permission grants from installed tester builds. Default `net.iadev.stem-splitter.dev` ([FU4](#follow-ups)).

### Model Manifest: `build` Entry

Approved in principle; D7 writes the final shape into the native plan's Model Manifest contract. A `coreml` file entry may carry `build` instead of a plain download: `checkpoint` (Meta's URL, SHA-256, size), `template` and `mapping` (a `bundle:` source inside the app, each with its SHA-256), and `tree_sha256` of the finished model, supplied by the publisher. Every input is hashed before use; a mismatch fails safely. Sketch and install steps: `docs/model-template-spike.md` §5. `license_note` and `THIRD-PARTY-NOTICES.md` change from "the user converts the weights" to "the app downloads Meta's official checkpoint on your Mac and builds the model there"; "never bundled, committed or hosted" stays true for the weights.

### Consent

The app never fetches the checkpoint without an explicit yes in a step that names the source (Meta's server), quotes the author's statement on the weights (not MIT, scientific purposes only) and says the file is not ours. The yes is saved with a UTC timestamp so it is asked once per data root.

[Return to Top](#top)

## Shared Worker Rules

Every milestone prompt includes these, plus the native plan's [Shared Worker Rules](docs/stem-splitter-native-plan.md#shared-worker-rules) (branch, commits with no AI attribution, no admin, `native/dotnet.sh`, where code goes, injection, capabilities, licences, never commit, test lanes, docs, finish steps). Workers must complete ALL items in their milestone. Workers should not skip an item because it looks low priority or slightly out of scope; if an item should be removed or deferred, say so in the summary for the orchestrator to decide, and still attempt it unless truly blocked.

- **Nothing public without the owner's say-so:** no `git push`, no `lymedeploy apply`, no `pack-for-lymedeploy.sh` without `--dry-run`, no release creation, no Cloudflare purge. Notarization submissions to Apple are allowed.
- **Keys and profiles:** the owner creates and holds the EdDSA key and any notary profile. Workers use them through the keychain and never read, print, export or commit a private key.
- **Sound:** mute the output before the slow or hardware lane, and never unmute or change the output device. Ask before playing anything.
- **Processes:** never `pkill` or `killall`. Kill only a pid you started. Launch the app with `open` (or `open -n --env STEM_TEST_MARKER=…` in tests).
- **Data:** set `STEM_DATA_DIR` and `STEM_CACHE_DIR` to temp folders for every experiment, including update tests. A test install goes to a temp folder, never over `/Applications/Stem Splitter.app`, unless the milestone says so.
- **DMG builds need a logged-in GUI session** (Finder AppleScript in `make-dmg.sh`). A worker without one builds with `--skip-notarize` checks only and reports it.
- **Downloads:** Sparkle's release tarball and Meta's checkpoint go to gitignored folders, pinned by SHA-256. Neither is ever committed.
- **Remote Macs** (`Mikes-iMac.local`, `Macs-MacBook-Air.local`): confirm with the owner before writing anything there, and clean up after (`~/Library/Caches/stem-splitter`, `$TMPDIR/TemporaryItems/NSIRD_stem-splitter_*`, test installs, Sparkle's caches).
- **Gate budget:** the fast lane stays under 3 minutes (about 30 s today). Anything that signs, notarizes, downloads or updates goes in the slow or hardware lane.

[Return to Top](#top)

## D1 Release Pipeline v1

**Model:** Opus. **Status:** complete (`bd40aad`, `aa4c996`; icon `f81572e`). **Files:** `native/build/*`, `deploy/*`.

Built and committed: `package.sh` drives `make-app.sh` with `STEM_RELEASE=1` (hardened runtime, `allow-jit` and `audio-input`), Developer ID signing, notarization with `mikedown-notary`, a styled DMG from `make-dmg.sh`, `stage-release.sh`, `pack-for-lymedeploy.sh` and `verify-published.sh`. How to run it: `native/README.md`, "Releasing".

- [x] Release scripts, entitlements, DMG styling, LymeDeploy project file.
- [x] App icon.
- [x] **Owner:** one-time IIS folder and `/stem-splitter` virtual directory on iadev-prod (steps at the top of `deploy/deploy.yaml`).
- [x] **Owner:** `lymedeploy apply -f deploy/deploy.yaml` (after `--dry-run`), then `lymedeploy doctor --project stem-splitter-downloads`.
- [x] **Owner:** first `pack-for-lymedeploy.sh` run: 0.3.0 published 2026-12-02 (no updater, no model download yet). Tag `v0.3.0` not yet created.

[Return to Top](#top)

## D2 Hardened App Check

**Model:** Opus (unknown runtime behavior under the hardened runtime, crash triage). **Depends on:** nothing. **Blocks:** D6, D10. **Files:** fixes only, wherever they land. Findings go in the worker summary and the [Progress Log](#progress-log--notes).

Prove the real app works signed and hardened the way testers will get it, before anything is built on top. Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] Investigate `~/Library/Logs/DiagnosticReports/StemSplitter.App-2026-12-02-034409.ips`: faulting thread, exception, which build (bundle path and version). Fix it if it is ours, or record why it is not (for example a worker's kill).
- [x] Build the real app hardened and Developer ID signed: `STEM_RELEASE=1 native/build/make-app.sh` for `osx-arm64`, then check `codesign -dv --entitlements -` shows the two entitlements and the runtime flag.
- [x] With the output muted, run `native/gate.sh slow` and `native/gate.sh hardware` against that bundle (Core ML load and compile, process-tap capture, microphone input, recording). Fix or report every failure that differs from the Apple Development build.
- [x] Live session on quit: start a live session in the hardened bundle, quit through the normal app quit path (what Sparkle's relaunch uses), and confirm the session tears down and no tap is left (`native/artifacts/stemcapture/tapctl` lists none). Add a hardware-lane test for this.
- [x] Notarized build: `native/build/package.sh --rid osx-arm64 --build <N>` (needs a GUI session), mount the DMG, `spctl -a -t exec -vv` on the app inside. (The existing `StemSplitter-0.3.0-arm64.dmg` from `aa4c996`, build 1: D2 changed no app code, so no rebuild.)
- [x] **Owner hands-on (output muted), on the notarized build.** (System audio checked; the microphone prompt was not, see the Progress Log.) Start: mount `native/artifacts/release/StemSplitter-<version>-arm64.dmg`, drag to a temp folder (not `/Applications`), `open` it with `STEM_DATA_DIR` and `STEM_CACHE_DIR` pointing at temp folders. Check:
  - the first live capture from an app shows the system-audio prompt with our usage text, and approving it starts capture;
  - the first input-device capture shows the microphone prompt with our usage text;
  - quitting and reopening does not ask again.
- [x] Record results (what passed, what changed) in the Progress Log.

**Done when:** the slow and hardware lanes pass on the hardened Developer ID bundle, the crash report is explained, and the owner has seen both prompts on the notarized build.

[Return to Top](#top)

## D3 Sparkle Shim and Fetch

**Model:** Opus. **Depends on:** nothing. **Blocks:** D4, D5. **Files:** `native/shim/stemupdater-mac/**`, a Sparkle fetch script under `native/build/`, `.gitignore`, `THIRD-PARTY-NOTICES.md`, `native/gate.sh` (shim build only).

Turn the spike shim (`native/spikes/sparkle/shim/StemUpdater.swift`) into a production shim built like `stemmodel-mac`. Workers must complete ALL items.

- [x] Fetch script: download Sparkle's release tarball at a pinned version (2.10.1 or newer stable, re-checked) and SHA-256 into a gitignored folder; fail on a hash mismatch. Expose `Sparkle.framework` and `sign_update` to the build.
- [x] `native/shim/stemupdater-mac/build.sh <rid>`: `swiftc -F <Sparkle> -framework Sparkle`, rpath `@executable_path/../Frameworks`, both RIDs.
- [x] The `ssu_*` ABI from the [Update Seam](#update-seam) contract, every call hopping to the main queue; remove the spike-only window-clicking calls (keep them only in the spike).
- [x] `ssu_abi_version` checked by the C# side at load.
- [x] The fast gate builds the shim for both RIDs without needing a network after the first fetch (cache the tarball).
- [x] Sparkle (MIT) in `THIRD-PARTY-NOTICES.md`; the framework and tarball never committed.

**Done when:** the shim builds for both RIDs from a clean checkout through the gate, and loads in a test host that calls `ssu_abi_version`.

[Return to Top](#top)

## D4 Update Service, Menu and Settings

**Model:** Opus (seam reshape plus UI). **Depends on:** D3. **Blocks:** D5, D6. **Files:** `Core/Platform/IUpdateService.cs`, `Platform` (macOS `MacSparkleUpdates`, stubs for Windows and Linux), `Hosting/StemSplitterHost.*.cs`, `ViewModels`, `App` (menu item, settings toggle, the lifecycle hook), `native/build/make-app.sh` (dev bundle id only).

Workers must complete ALL items. UI work follows the existing app's look (the M13 design): the menu item and toggle should feel native to the app and to macOS, not bolted on.

- [x] Reshape `IUpdateService` per the [Update Seam](#update-seam) contract; `NoUpdates` keeps working for the CLI, MCP and dev builds.
- [x] `MacSparkleUpdates` in Platform over the shim; Windows and Linux return `Capability(false, "one sentence")`.
- [x] Register it for the app only, in the Hosting registration files; start it once Avalonia is up through a small lifecycle hook, so `App` holds no logic.
- [x] "Check for Updates…" in the application menu; disabled with the capability's sentence when updates are unavailable.
- [x] One "Check for updates automatically" toggle in `SettingsSheet`. Defaults: `SUEnableAutomaticChecks` true, 1-day interval; automatic download left to Sparkle's own alert. Silent download only takes effect when automatic checks are on: make the UI say so if download is on and checks are off.
- [x] Install happens on quit when automatic download is on, so a practice session is never interrupted. If the user picks "Install and Relaunch" during a live session, the normal quit path tears it down (proved in D2).
- [x] Dev builds: `make-app.sh` without `STEM_RELEASE=1` uses `net.iadev.stem-splitter.dev` and has no `SUFeedURL`, so `Availability` reports "This build has no update feed." (default per [FU4](#follow-ups)).
- [x] Tests with a fake updater: availability, menu enablement, toggle round trip, status events reaching the view model.

**Done when:** a dev build shows the menu item disabled with its reason, a release-mode build with a local feed shows Sparkle's alert, and the fast lane is green.

[Return to Top](#top)

## D5 Release Pipeline with Appcasts

**Model:** Opus. **Depends on:** D3, D4. **Blocks:** D6, D10. **Files:** `native/build/make-app.sh`, `package.sh`, `stage-release.sh`, `release-common.sh`, `verify-published.sh`, `make-dmg.sh`, `pack-for-lymedeploy.sh`, `deploy/deploy.yaml`, `deploy/index.html`.

Add the updater to the pipeline D1 built, following LymeScribe's release checks (`docs/updater-spike.md` §5). Workers must complete ALL items.

- [x] `make-app.sh` (release mode): embed `Sparkle.framework` in `Contents/Frameworks` with XPC services removed; `SUFeedURL` per RID; `SUPublicEDKey`; `SUEnableAutomaticChecks`; sign inside out per the [Signing](#signing-and-bundle-identity) contract (dylibs before the executable, not `find` order).
- [x] `package.sh` checks: Sparkle's helpers signed with the runtime flag, no `XPCServices/`, feed URL matches the RID.
- [x] `stage-release.sh`: `sign_update --account stem-splitter` on each DMG; write or append the item in `appcast-osx-<arch>.xml` (keep earlier items); check that the hash, signature and size in the appcast match the staged DMG.
- [x] `deploy/deploy.yaml`: both appcasts in `publishLast` ahead of `index.html`, a smoke test for each, both in the purge list.
- [x] `verify-published.sh`: fetch each published appcast, check the newest item's URL, length and signature against the staged DMG.
- [x] **Closed by the owner 2026-12-03, no change needed** (Finder already hides it; see the D5 log entry). `make-dmg.sh`: hide the `.app` extension in the DMG window. Tried in the 1.0.0 release: Finder's `extension hidden` does not stick on a bundle in the read-write image, and writing the hidden-extension flag into the app's `com.apple.FinderInfo` makes `codesign --verify --strict` fail ("Finder information ... not allowed"). Left undone; a Finder that shows all extensions shows `.app`, the default one hides it. **D5 needs another approach**: set it on the DMG's Finder layout (the window's `.DS_Store`), never on the bundle, and keep `codesign --verify --strict` passing.
- [x] Owner step written into the script's gate message: `generate_keys --account stem-splitter`, back up with `-x` into the password manager.
- [x] Dry run end to end: `package.sh --build <N>`, `stage-release.sh`, `pack-for-lymedeploy.sh --dry-run`.

**Done when:** a dry run produces both DMGs, both appcasts and a `.nupkg` whose contents pass the release checks, with nothing published.

[Return to Top](#top)

## D6 Testing: Updater

**Model:** Sonnet. **Depends on:** D2, D4, D5. **Modes:** unit (release-check logic, appcast writing), slow lane (local-feed update), hardware lane (live session during update), hands-on on the iMac. **Files:** tests, `native/spikes/sparkle/run.sh` ideas moved into a slow-lane test.

Workers must complete ALL items.

- [ ] Unit tests: appcast writer (append keeps earlier items, versions rise), the hash, signature and size check rejects each kind of mismatch.
- [ ] Slow lane: build N and N+1 in release mode with a throwaway key and a localhost feed, install N to a temp folder, check, update and relaunch; N+1 reports its version. Both interactive (Sparkle's UI) and silent paths.
- [ ] Slow lane: a tampered `sparkle:edSignature` is rejected and the app stays on N.
- [ ] Hardware lane (output muted): a live session running when the update installs ends cleanly, no tap is left, and the mic grant is still `authorized` after the relaunch.
- [ ] Real Intel update on the iMac (confirm with the owner first): install an x64 N, update to N+1 from a local feed, check the version and clean up.
- [ ] Fast lane still under 3 minutes; record its time.

**Done when:** all of the above pass, and the iMac result is in the Progress Log.

[Return to Top](#top)

## D7 Model Build from Template

**Model:** Opus (byte-exact fill, streaming writes, a contract change). **Depends on:** nothing. **Blocks:** D8, D9. **Files:** `scripts/make_template.py` (from `native/spikes/model-template/`), `Core/Models/**`, `native/build/make-app.sh` (bundling the templates), `THIRD-PARTY-NOTICES.md`, `DefaultManifest.cs`, the Model Manifest contract in `docs/stem-splitter-native-plan.md` (the `build` entry only).

Implement option 3 as in `docs/model-template-spike.md` §5. Workers must complete ALL items.

- [x] Release step `scripts/make_template.py`: build `HTDemucs` from its architecture kwargs stored in the repo (never loading Meta's weights), seeded random weights, write the template zip and `mapping.<15|14>.json` with their hashes; pinned to torch 2.6.0, demucs 4.0.1, coremltools 9.0; keep `--real` and `--compare` as its gate.
- [x] Core filler: mapping types, the four region kinds (identity, slice, the `freq_emb` fold, inline floats), streaming `weight.bin` region by region (no 300 MB in memory), BCL only.
- [x] Golden tests on a tiny synthetic template, mapping and checkpoint, committed under `native/golden/` (no Meta data).
- [x] Manifest `build` entry: parser and rejection rules (every input has a 64-hex SHA-256; `bundle:` sources only resolve inside the app bundle).
- [x] `ModelStore` install flow: download the `.th` with resume, verify hash and size, verify template and mapping, fill into staging, check `tree_sha256`, move into place, write `<name>.tree.sha256`. Delete the `.th` after success by default.
- [x] Fetching only happens after recorded consent (the [Consent](#consent) contract); without it the store reports why.
- [x] `make-app.sh` bundles both templates and mappings (macOS 14 and 15) for both RIDs; `package.sh` still fails if any weights are in the bundle.
- [x] Update `license_note`, `THIRD-PARTY-NOTICES.md` (the template's provenance: our export of MIT model code with random weights, coremltools BSD-3) and the native plan's Model Manifest contract.

**Done when:** the fast lane covers the filler and the manifest rules, and a local fill from the real checkpoint (cached in a gitignored folder) matches the pinned tree hashes (`833d36cc…` for macOS 15, `8d9ec45f…` for macOS 14; re-pinned from the spike's `0a958e9f…` and `b67ef7f3…`, see Decisions).

[Return to Top](#top)

## D8 Model Consent and Setup UI

**Model:** Opus (UI design). **Depends on:** D7. **Blocks:** D9. **Files:** `ViewModels`, `App` (the first-run sheet), `Core/Commands` if the CLI gets a matching command.

A first-run step that sets up the model. Apply real design craft: spacing, hierarchy, calm wording, a progress state that feels like the rest of the app. Workers must complete ALL items.

- [x] Extend the existing first-run sheet: explain what will be downloaded (about 84 MB from Meta's server), quote the author's statement on the weights, link the source, and ask for a yes.
- [x] Progress for download, check, build and compile; cancel and resume; plain-language errors (no network, hash mismatch, Meta's URL gone, disk full).
- [x] A catalog command for the same flow (with an explicit `--accept` style flag) so the CLI and MCP can set up a model; a test asserts the CLI verb and MCP tool match.
- [x] Settings shows the installed model and its source, and can rebuild it.
- [x] CLI install: `install-cli.sh` copies the model templates and mappings next to the CLI so `stem-splitter models install` works from the CLI (today it reports `TemplateMissing`).
- [x] View-model tests for each state and the consent record.

**Done when:** a fresh data root walks from the consent step to a playable model through the UI, and the fast lane is green.

[Return to Top](#top)

## D9 Testing: Model Delivery

**Model:** Sonnet. **Depends on:** D8. **Modes:** unit, slow lane, hands-on. **Files:** tests only, plus fixes.

Workers must complete ALL items.

- [x] Slow lane: end to end against Meta's real checkpoint into a temp data root; tree hash equals the manifest's; the model separates a golden clip within the existing quality bar.
- [x] Slow lane: the macOS 14 entry builds and matches its tree hash.
- [x] Failure paths with a fake server: truncated download resumes, wrong hash fails safely, 404 gives the "source gone" message.
- [x] Peak memory and disk during the fill recorded in the Progress Log.
- [ ] **Skipped by the owner 2026-12-03 (dogfooding instead).** **Owner hands-on.** Start: `native/build/make-app.sh`, then `open -n --env STEM_DATA_DIR=<temp> --env STEM_CACHE_DIR=<temp> "native/artifacts/Stem Splitter.app"` from the repo root (the worker creates the temp folders and hands over the exact command). Check: the consent wording reads right, declining leaves the app usable with a clear "no model" state, accepting builds the model and a dropped track plays.

**Done when:** the slow tests pass and the owner signs off the consent flow.

[Return to Top](#top)

## D10 First Tester Release

**Model:** Opus (owner pauses, live publish). **Depends on:** D1 owner steps, D2, D5, D8 (D6 and D9's hands-on skipped by the owner). **Files:** `native/Directory.Build.props` (version, build number, `BenchmarkReportEmail`), `deploy/index.html`.

Workers must complete ALL items. Every publishing step waits for the owner's go.

- [x] Owner decisions recorded: benchmark report address ([FU1](#follow-ups)), download page wording about the model ([FU3](#follow-ups)), notary profile ([FU5](#follow-ups)).
- [x] Set `BenchmarkReportEmail`, bump to 1.1.0 (owner), `package.sh --build <N>` (GUI session), `stage-release.sh`, `pack-for-lymedeploy.sh --dry-run`.
- [x] **Owner go**, then `pack-for-lymedeploy.sh`; `verify-published.sh` passes; Cloudflare purged (by hand: the `CloudflareToken` secret is still unset).
- [ ] **Owner hands-on (output muted):** the microphone prompt shows our usage text on the notarized build, and a relaunch does not ask again (deferred from [D2](#d2-hardened-app-check)).
- [ ] Gatekeeper on another Mac: download from the page on the Air, open, no warnings beyond the normal first-open prompt.
- [ ] **Skipped by the owner 2026-12-03 (private link, testers report issues).** Real N to N+1 through the hosted feed: publish 1.1.1 (owner go), confirm the Air updates and keeps its permission grants.
- [ ] Owner sends the friend the link. Record the friend's architecture, macOS version and first benchmark report.

**Done when:** the friend has the app running with a model and has received one update.

[Return to Top](#top)

## D11 Docs and Wrap-Up

**Model:** Sonnet. **Depends on:** D10. **Files:** `native/README.md` (Releasing), `README.md`, `CLAUDE.md`, `RESUME.md`, `BACKLOG.md`, `THIRD-PARTY-NOTICES.md`, this plan.

- [x] "Releasing" covers the appcast step, the key, the purge and the update test.
- [x] README and CLAUDE.md describe model setup by option 3 and auto-update; the Engine Decision text in CLAUDE.md drops "user-converted".
- [x] BACKLOG: remove the done auto-update and installer items; keep licensing and the licence gate.
- [x] Fast lane green; slow lane green with the output muted.

[Return to Top](#top)

## G1 Customer Release Gate (Licence)

**Owner gate, not a worker milestone.** Testers may use option 3 with the consent step. **Nothing is sold and no customer release ships until one of these is true:**

- [ ] A legal opinion says distributing an app that fetches the Demucs weights on the user's machine is acceptable for a paid product, or
- [ ] The app ships weights with a clear licence (our own training, or another model).

Why: the author says the weights are "not covered by the MIT license" and are "provided only for scientific purposes" (`docs/model-template-spike.md` §1). Meta's URL has no permanence promise (the repo was archived in January 2025) and we cannot mirror the file, so the feature can also stop without notice. Licensing (`ILicenseService`, `~/git/licensing-server`) is planned only after this gate.

[Return to Top](#top)

## D12 Windows and Linux Engine Spike

**Model:** Opus (go/no-go spike). **Depends on:** nothing (lowest priority; start after D10 unless the owner says otherwise). **Files:** `native/spikes/onnx/**`, a results doc `docs/onnx-engine-spike.md`.

Decide whether Avalonia Windows and Linux builds are worth shipping, given a native Windows app is planned later.

- [x] ONNX Runtime with DirectML on Windows and CPU on Linux, network only (STFT in C#), checked against `native/golden/` at the same quality bar as the Core ML engine. (Checked against the M1 Python reference set, the same clips and method as the Core ML gate.)
- [x] Measure speed (realtime factor, warm chunk) on the Windows box and a Linux machine (or WSL, noting it); compare with `hardware-benchmarks.md`.
- [x] Check that option 3 carries over: an ONNX template plus mapping filled from the same checkpoint.
- [x] Recommendation: ship an Avalonia Windows build before the native Windows app, or not; same for Linux.

[Return to Top](#top)

## Windows Build (W1 to W7)

Decided 2026-12-03 from [D12](#d12-windows-and-linux-engine-spike) (`docs/onnx-engine-spike.md`): an Avalonia Windows build (win-x64) on ONNX Runtime with DirectML, the CPU provider as fallback. Linux is skipped for now. The owner wants one private link that serves Mac and Windows testers; the download page grows a Windows button in W7. Machines: build and GPU tests on BEAST (bare metal, RTX 4070 Ti Super, `michaeljoseph@`), CPU and install tests on DevBox1 (VM, `michaeljoseph-work@`). BEAST is a shared server: one work folder per worker, nothing installed system-wide without asking, remove large files when done, never kill a process you did not start.

### W1 ONNX Engine

**Model:** Opus (numerics, provider behavior). **Depends on:** D12. **Files:** new `native/src/StemSplitter.Engine.Onnx/`, Hosting engine registration, `Directory.Packages.props`, `THIRD-PARTY-NOTICES.md`.

- [x] `IWindowModel` on ONNX Runtime, network only, reusing the core's STFT, normalization and window grid (lift what the spike's harness proves into the product shape; engine kind id `onnx`).
- [x] DirectML with `ep.dml.disable_graph_fusion=1`, pinned to `Microsoft.ML.OnnxRuntime.DirectML` 1.24.4; CPU provider fallback with the memory arena off (3.8 GB peak instead of 7.8 GB).
- [x] Self-check at load: run one known window, compare against a pinned reference, fall back to CPU with a one-sentence reason when it fails (other GPUs are untested). The chosen provider shows in `doctor` and `status`.
- [x] Golden checks for the engine on win-x64 in a new Windows lane (run on BEAST over SSH); the slow lane's repeat-and-quality test covers DirectML.

**Done when:** the engine passes the M1 gate items on BEAST (DirectML) and DevBox1 (CPU) through the product code, not the spike harness.

### W2 ONNX Model Template (Option 3)

**Model:** Opus (byte-exact contract change). **Depends on:** D12. **Files:** `scripts/make_template.py`, `Core/Models/TemplateMapping.cs`, `TemplateFiller.cs`, `DefaultManifest.cs`, `native/golden/model-template/`.

- [x] Export `htdemucs.net.onnx` with all initializers in one external weights file; template plus mapping generated, hashed and pinned together (as on the Mac).
- [x] `TemplateMapping` gains the strided gather without multipliers (transpose); golden files and tests for it. Contract change reported in the plan's Contracts section.
- [x] Manifest entry per platform: macOS keeps Core ML, Windows gets ONNX; consent flow unchanged.

**Done when:** a filled template is byte-identical to the export and the slow lane builds the Windows model from Meta's real checkpoint.

### W3 Windows Audio Output

**Model:** Sonnet. **Depends on:** nothing. **Files:** `native/shim/stemaudio/` (Windows build), `Platform/Windows/`.

- [x] Build `libstemaudio` (miniaudio, WASAPI backend) as `stemaudio.dll` for win-x64; `WindowsAudioEngine` replaces the stub with the shared miniaudio engine.
- [x] Device list, output selection, device-lost status, the player's drift and underrun numbers on real hardware (BEAST; DevBox1 has no real audio device).

**Done when:** a track plays while it separates on BEAST with no dropouts over a full song.

### W4 Windows Platform Seams and Capture

**Model:** Opus (WASAPI process loopback). **Depends on:** W3. **Files:** `Platform/Windows/`, new `native/shim/stemcapture-win/` if needed.

- [x] Paths (`%LOCALAPPDATA%`), the control channel on the named pipe, `ffmpeg` located without assuming the shell's PATH, shell integration (open in Explorer).
- [x] Capture: WASAPI process loopback for app capture, system loopback, microphone input; `WindowsPermissions` reports the microphone privacy setting as a `Capability`.
- [x] CLI and MCP work on Windows (`stem-splitter.exe`, `host`, `mcp`).

**Done when:** the hardware-lane scenarios that apply run on BEAST (app capture, system capture, mic, recording).

### W5 Windows Installer, Signing and Updates

**Model:** Opus. **Depends on:** W1. **Files:** `native/build/windows/`, `Platform/Windows/Updates`.

- [x] MSI built on BEAST from an exact commit, the LymeScribe shape (`~/git/LymeScribe/deploy/remote-build-msi.sh`, a scheduled task for the signing logon), signed with Azure Artifact Signing (`sign-artifact.ps1`); the returned MSI is verified signed before it is accepted.
- [x] `IUpdateService` for Windows against a signed `latest.json` feed (or Velopack if simpler; worker recommends with reasons before building).
- [x] Templates bundled, no weights; per-user install, no admin prompt.

**Done when:** a signed MSI installs on DevBox1 with no SmartScreen block beyond the normal reputation prompt, and an N to N+1 update works through a local feed.

### W6 Windows Testing

**Model:** Sonnet. **Depends on:** W1 to W5. **Files:** tests only.

- [x] Fast gate stays green on the Mac; a Windows lane (`gate.sh windows`, over SSH to BEAST) runs the engine, library and player tests that apply.
- [x] Clean-install walk on DevBox1: install, consent, model build from Meta's checkpoint, drop a track, play, quit, uninstall.

**Done when:** both lanes are green and the walk is recorded in the Progress Log.

### W7 Windows Tester Release

**Model:** Opus (owner pauses, live publish). **Depends on:** W6. **Files:** `deploy/index.html`, `deploy/deploy.yaml`, release scripts.

- [x] Download page offers the Mac DMGs and the Windows MSI from one link (platform detected, both always listed).
- [x] `stage-release.sh`, `pack-for-lymedeploy.sh` and `verify-published.sh` cover the MSI and the Windows feed.
- [x] **Owner go** before publishing; `verify-published.sh` passes.

**Done when:** a Windows tester installs from the page and the model builds on their machine.

[Return to Top](#top)

## Linux Build (L1 to L4)

Decided 2026-12-03: a CPU-only Linux x64 build, tested under WSL on BEAST (Ubuntu 24.04, WSLg gives a desktop and a PulseAudio server) plus tester reports; no real Linux desktop is available. The ONNX engine (W1) and its template (W2) carry over unchanged (CPU provider measured 6.2x in D12). No `sudo` in the WSL distro: any `apt install` is an owner step. Docker on the Mac Studio can also run headless linux/amd64 tests.

### L1 Linux Platform Seams and Audio

**Model:** Opus. **Depends on:** W1, W2. **Files:** `Platform/Linux/`, `native/shim/stemaudio/` (Linux build), Hosting engine registration for Linux, `DefaultManifest.cs` (a `linux` entry), Core and ViewModels strings.

- [x] Paths (XDG data, cache and config dirs), the control socket (Unix socket as on macOS), `ffmpeg` located without assuming the shell's PATH, shell integration (`xdg-open`).
- [x] `libstemaudio.so` (miniaudio over PulseAudio, ALSA fallback) built for linux-x64 reproducibly; `LinuxAudioEngine` on the shared miniaudio engine.
- [x] The ONNX engine on Linux, CPU provider; the manifest gains a `linux` entry for the same ONNX template; consent and model build work.
- [x] Capture: system capture from the PulseAudio/PipeWire monitor source and input devices; app capture returns `Capability(false, ...)` unless it is cheap and reliable.
- [x] CLI and MCP work on Linux.

**Done when:** under WSL on BEAST the app starts in WSLg, builds the model from Meta's checkpoint, and a track plays while it separates (silently) with no dropouts.

### L2 AppImage and Updates

**Model:** Opus. **Depends on:** W5. **Files:** `native/build/linux/`, `Platform/Linux/Updates/`, `Hosting/StemSplitterHost.Updates.cs`, `THIRD-PARTY-NOTICES.md`.

- [x] An x86_64 AppImage built reproducibly (on the Mac in Docker or under WSL), bundling the app, `libstemaudio.so`, the ONNX template and mapping; no weights.
- [x] `IUpdateService` for Linux against `latest-linux-x64.json`: HTTPS, SHA-256 and size from the feed, plus a signature the app checks (the worker recommends; no long-lived key created by a worker).
- [x] Desktop integration: icon and `.desktop` file on first run or by a documented step.

**Done when:** the AppImage starts under WSLg and an N to N+1 update works through a local feed.

### L3 Linux Testing

**Model:** Sonnet. **Depends on:** L1, L2. **Files:** tests, `native/gate.sh`.

- [x] `gate.sh linux` runs the tests that apply (WSL on BEAST, or Docker on the Mac for headless ones).
- [x] Clean walk under WSLg: download the AppImage, run, consent, model build, open a track, play, update check, remove.

**Done when:** the lane is green and the walk is recorded.

### L4 Linux Release

**Model:** Opus (owner go before publishing). **Depends on:** L3. **Files:** `deploy/`, release scripts, `README.md`.

- [x] The download page and README offer the AppImage beside the Mac and Windows downloads.
- [x] `stage-release.sh`, `pack-for-lymedeploy.sh` and `verify-published.sh` cover the AppImage and the Linux feed.
- [x] **Owner go**, then publish; `verify-published.sh` passes.

**Done when:** a Linux tester runs the AppImage and the model builds on their machine.

[Return to Top](#top)

## Localization (I1 to I3)

Decided 2026-12-03: the app and the download page in French, German, Spanish, Japanese and Simplified Chinese, the same set as Rando plus Spanish. The CLI, MCP and logs stay English. Translations are drafted with a new generic skill, `/iadev:localize` (built in `~/git/claude-shared-settings` from `/rando:localize`), with Stem Splitter as its first customer; review is one CSV per language in this repo (no spreadsheets on Drive). Drafts ship marked unreviewed unless the owner says otherwise (open).

### I1 Internationalization Plumbing (English only)

**Model:** Opus. **Files:** App views, ViewModels, Core user-facing sentences, a resource catalog, Settings, `deploy/index.html` and a strings file, release staging.

- [x] Every string the app shows (views, view models, Core sentences a user reads: capabilities, errors, setup, permissions, notices) comes from `.resx` catalogs with comments for translators; CLI, MCP and logs stay English.
- [x] Culture follows the system language, with a Settings override (System, English, and the five targets); a pseudo-locale for testing.
- [x] Layouts tolerate longer text (German) and CJK fonts render.
- [x] The download page becomes a template plus `deploy/i18n/en.json`; staging can render a page per language at `/stem-splitter/<lang>/` with hreflang links and a language switcher (English only until I3).

### I2 Translations

**Model:** Opus. **Depends on:** I1 and `/iadev:localize`.

- [x] `/iadev:localize` set up on this repo; drafts for fr, de, es, ja, zh-Hans of the app and the page; pseudo-locale check clean; review CSVs exported.

### I3 Localized Release

**Model:** Opus (owner go). **Depends on:** I2.

- [x] A release with the six languages in the Mac, Windows and Linux builds and on the download page; owner go before publishing.

[Return to Top](#top)

## Parallel Development Recommendations

**Sequential blockers:** D3 blocks D4 and D5; D7 blocks D8; D2, D5 and D8 block D10 (D6 skipped); D10 pauses for the owner before every publish; D11 runs last. G1 blocks any sale.

| Group | Milestones | Starts after | Notes |
|---|---|---|---|
| A | D2, D3, D7 | now | Disjoint: fixes from the hardened run, `native/shim/stemupdater-mac`, `Core/Models` and `scripts/`. D2 and D7 may both touch `make-app.sh`; merge in order. |
| B | D4, D8 | D4: D3. D8: D7 | Both touch `SettingsSheet` and Hosting registration; keep changes in separate regions and merge in order. |
| C | D5 | D3, D4 | Release scripts and `deploy/`. |
| D | D6, D9 | D6: D2, D4, D5. D9: D8 | Both run the slow lane; run serially (one slow lane at a time, output muted). |
| E | D10, then D11 | D10: D1 owner steps, D5, D8 | Owner pauses. |
| W-A | W1, W2, W3 | now | Disjoint: `Engine.Onnx`, `Core/Models` and `scripts/`, the audio shim. W1 and W2 both touch Hosting registration; merge in order. |
| W-B | W4, W5 | W4: W3. W5: W1 | Both touch `Platform/Windows/`; separate files. |
| W-C | W6, then W7 | W1 to W5 | W7 pauses for the owner. |

Shared files to watch: `native/build/make-app.sh` (D2, D4, D5, D7), `THIRD-PARTY-NOTICES.md`, `Directory.Packages.props`, Hosting registration.

**Gap-filling prompts.** When a milestone comes back with items skipped or partly done, the follow-up prompt follows the original structure (header, mission, a reference to this plan, the shared worker rules), is labeled "Worker Context: D? Name - Gap Fill", states what was done and which files changed, lists other active workers and their files, and ends with: commit first, write `.orchestrator/worker-summary-[milestone-slug]-gap.md`, then prompt the user to close or clear the context.

**Orchestrator context management.** If dispatching several prompts fills the orchestrator's context, it asks the user to run `/compact` while workers are busy, and resumes from `.orchestrator/state.json`.

[Return to Top](#top)

## Sources

- `docs/updater-spike.md`: Sparkle verdict, signing order, entitlements, permissions across updates, two feeds, LymeScribe reuse, design sketch, risks, estimate.
- `docs/model-template-spike.md`: checkpoint facts, mapping, C# fill, manifest sketch, licence statements, risks, estimate.
- `native/README.md`, "Releasing": the v1 pipeline as built.
- `deploy/deploy.yaml`: hosting, one-time IIS steps, where the appcast goes.
- `BACKLOG.md`: "Native app auto-update", "Licensing and a signed installer", "Model licensing and hosting".
- `docs/stem-splitter-native-plan.md`: contracts and shared worker rules this plan builds on.

[Return to Top](#top)

## Follow Ups

Questions not settled yet. The plan is written on the defaults.

- **FU1. Benchmark report address (`BenchmarkReportEmail`).** **DECIDED 2026-12-03:** empty. Matters for D10. **Default:** left empty until the owner names one; D10 cannot finish without it. **Alternatives:** a dedicated mailbox; the owner's own address.
- **FU2. How does the first friend get a model before option 3 ships?** Converting it themselves needs Python and the export venv. Matters for D10's timing. **Default:** the friend's release waits for D9 (3 to 4 agent days). **Alternatives:** the friend converts it with the owner's help (`scripts/export_native_model.py`); release the app with the updater first so option 3 arrives as an update.
- **FU3. Download page wording about the model.** **DECIDED 2026-12-03:** the default. Matters for D10 and `deploy/index.html`. **Default:** one short paragraph: the app downloads Meta's research model on first run after asking, it is not ours and not covered by our licence. **Alternative:** the owner's own wording, or a link to a separate page.
- **FU4. Dev versus tester identity. DECIDED 2026-12-02:** dev builds use `net.iadev.stem-splitter.dev` (done in D4).
- **FU5. Notary profile.** **DECIDED 2026-12-03:** keep `mikedown-notary`. Matters for D10. **Default:** keep `mikedown-notary`. **Alternative:** a profile of the app's own (`stem-splitter-notary`, one owner step).

[Return to Top](#top)

## Progress Log / Notes

**2026-12-04 01:35** - **1.2.0 (build 4) is live** in six languages at https://www.iadev.net/stem-splitter/ (LymeDeploy release `1.2.0`, owner's go): Mac DMGs and appcasts, signed MSI and `latest-win-x64.json`, AppImage and signed `latest-linux-x64.json`, root English page plus `fr/ de/ es/ ja/ zh-hans/` with localized screenshots. `deploy.yaml` re-applied (10 created, 2 updated). `verify-published.sh` passed every check (pages, hreflang, images, installer SHA-256s, feeds and signatures, apex). Feeds committed to `deploy/`. Cloudflare purged by prefix (`www.iadev.net/stem-splitter`, `iadev.net/stem-splitter`) from the dashboard; all four feeds and the language pages serve 1.2.0 (apex redirects to www). Left for the owner: tag `v1.2.0` and push. The translations still ship marked needs review.

**2026-12-04 02:30** - `v1.2.0` tagged and `develop`, `main` and the tag pushed. **D11 complete** (`035e9d8`): `native/README.md` Releasing covers the full sequence (the appcast is written by `stage-release.sh`; `lymedeploy apply` is a manual step), CLAUDE.md Engine Decision drops "user-converted" and mentions updates, BACKLOG drops done items and adds the clipped "Choose a device" placeholder. README and THIRD-PARTY-NOTICES were already correct. Slow lane green (1218 s). The fast lane was red on one stale test pinning the 1.1.0 Windows feed, fixed in a follow-up commit. D10 owner checks remain open.

**2026-12-04 01:20** - Owner: fix the clipped Input header before publishing. Strip names now sit in a down-only `Viewbox` (`67a5631`): "Eingang", "Entrée", "Entrada" whole, English unchanged; the same fix covers es "Batería" and ja "ボーカル" at the minimum window size; new `StripLabelFitTests` (7 cultures, 2 sizes). Still cut, not changed: the device list placeholder "Choose a device" in every language. Rebuilt 1.2.0 build 4 on all three platforms from `67a5631` (DMGs notarized, MSI signed, AppImage feed signed; appcasts hold 1.1.0 build 3 plus the new build 4 only), full `stage-release.sh` with six languages, screenshots retaken (`caaaebe`). Fast 40 s, windows 50 s, linux 36 s, release tests 103 passed; dry run and local verify green. `deploy.yaml` (changed in `3373d93` and `a5ffcb4`) has not been applied yet.

**2026-12-04 01:00** - I3 follow-up (owner request): the download page shows a screenshot of the app in each page's language (`a5ffcb4`). Six 2400x1500 captures from the 1.2.0 arm64 app, isolated copy, owner's library entry cloned into temp roots, nothing played; `screenshot.png` stays English, `screenshot-<lang>.png` beside it; staging, `deploy.yaml` (5 smoke tests, 10 more purge URLs) and `verify-published.sh` cover them. Re-staged page only (installers and feeds byte-identical); dry run green, 35 local checks ok. **Found:** the Input strip header clips in de, fr, es ("Eing…", "Entr…"); not fixed.

**2026-12-04 00:25** - I3 ready to publish (`81c444f`, `ec51034`, `3373d93`); dry run green, nothing published. Owner decisions: 1.2.0 build 4, drafts ship unreviewed. Drift was 16 keys per language (L4's Linux page copy, the update button, 4 stale page keys), all drafted; `L check` clean. All three platforms built from `ec51034`: both DMGs notarized, MSI signed (Interapp Development, 1.2.0.4), AppImage with signed feed; 15 satellite resource assemblies in each build. Six pages staged (root plus `fr/ de/ es/ ja/ zh-hans/`, hreflang, switcher); `verify-published.sh` now checks each served language page; `deploy.yaml` gains per-language smoke tests and a 40-URL purge list and must be re-applied. Lanes: fast 43 s, windows 52 s, linux 38 s, release tests 100 passed. MSI and AppImage built from a clean worktree because the uncommitted plan edit made the main tree dirty. Not checked: the language picker itself, fr/es/zh-Hans app windows, Windows and Linux UIs in a language. System output was found unmuted and left muted.

Newest first. Format: `**YYYY-MM-DD HH:MM** - entry`.

**2026-12-03 03:00** - D12 complete (`docs/onnx-engine-spike.md`, harness in `native/spikes/onnx/`). **Windows: go** on DirectML with the CPU provider as fallback. On BEAST's RTX 4070 Ti Super, DirectML passes the M1 gate: 52.4x whole file, warm chunk 0.33 s, load plus first chunk 1.5 s, worst stem 106.9 dB, 0 of 300 repeated windows differ under GPU contention. It needs `ep.dml.disable_graph_fusion=1`: with defaults DirectML gives wrong (but repeatable) output at −98.7 dB. CPU provider: 6.1x to 6.4x on BEAST, about 3.1x on DevBox1 (4 vCPU), worst stem 69.3 dB, repeatable; peak memory 6 to 8 GB unless the CPU arena is off (3.8 GB). **Linux: not now**: CPU only, 6.2x under WSL on BEAST, no GPU provider tried. **Option 3 carries over**: 533 of 533 tensors in 537 regions, filled weights byte-identical, template 0.4 MB zipped; `TemplateMapping` needs one rule for strided gathers without multipliers. Only one GPU tested. **Owner decisions:** accept `DirectML.dll`'s Microsoft license (redistributable, not permissive) or ship CPU only; DirectML is in sustained engineering (last package 1.24.4); Linux skip or CPU only. Remote work folders deleted.

**2026-12-03 20:50** - Published LymeDeploy release `1.1.0.3` (owner's go): Linux AppImage and `latest-linux-x64.json` added; Mac and Windows files byte-identical; English page with the Linux card. `deploy.yaml` re-applied; `verify-published.sh` passed (AppImage HEAD and SHA-256, signed Linux feed). Feeds committed to `deploy/`. Owner purged Cloudflare (14 URLs); the AppImage serves 200 on both hosts. L4's "done when" (a Linux tester runs it and the model builds) waits on testers.

**2026-12-03 20:35** - L4 ready up to the publish (`e1a0f18` Settings "Check for updates now" button, `cf0ef0d` stage/pack/verify for Linux, `8213d1a` page and README, `6c4f3ce` release 1.1.0.3 keeps the live Windows feed). AppImage 1.1.0 build 3 from `e1a0f18`, 53,033,464 bytes, `e65e3685…`, signed with the Sparkle key (no keychain prompt), feed verified under the pinned key. New staging options `--win-published` and `--languages en`. FUSE note says `fuse3` (the pinned runtime does not use `libfuse2`) or `--appimage-extract-and-run`. Gates fast, Windows, Linux and release tests green; dry run as `1.1.0.3` passes. **Cloudflare cached a 404 for the AppImage URL** (the worker probed it): purge `/stem-splitter/StemSplitter-1.1.0-x86_64.AppImage` on www right after the deploy. `deploy.yaml` must be re-applied. Waiting for the owner's go.

**2026-12-03 20:25** - Published LymeDeploy release `1.1.0.2` (owner's go): the page's "Two ways to get music in" modes section and "Practice", English only, from a clean worktree at `e59325d` with `languages.json` cut to English for staging (not committed). Mac DMGs, appcasts and the MSI byte-identical to 1.1.0.1; `latest-win-x64.json` differs only in `published`. `deploy.yaml` re-applied (adds `*/index.html` to `publishLast`). `verify-published.sh` passed. L4 moves to `1.1.0.3`. Cloudflare purge by hand still the owner's.

**2026-12-03 20:10** - Owner decisions: Spanish in every product is Latin American (es-419) with usted (Stem Splitter redrafted, `204be04`; MikeDown and MikeDirStat too); Linux updates are signed with the Sparkle `stem-splitter` key. L4 started (Opus, main tree): rebuild and sign the AppImage, Linux on the page and README, a "Check for updates now" button in Settings, staging and verify for Linux, dry run as LymeDeploy `1.1.0.2`. That release publishes only the English page: the localized pages wait for a release where every platform has the languages. `develop` pushed to GitHub (`16e0f0e`).

**2026-12-03 19:30** - I2 complete (`f11a806` manifest and glossary, `fbf8653` translations, `6e9cadb` fit fixes), run by an owner-started Fable session with 20 subagents. All 770 strings (three app catalogs and the page) drafted in fr, de, es, ja, zh-Hans, every one needs review; review sheets in `localization/review/<locale>.csv`. Choices: French vous, German Sie, Spanish from Spain with tú, Japanese です・ます, Chinese 你. `L check` and `check-i18n` clean; `gate.sh fast` green (43 s). German and Japanese main window, Settings and picker checked for clipping; page drawings checked in all five (one CSS rule for ja and fr labels). App surfaces have `pseudo: false` (the app keeps its own run-time pseudo-locale). Not checked: mixer strips, live view and library in any language; fr, es, zh-Hans app windows; Windows and Linux builds; OS setting names were written from memory. Staging now renders six pages; I3 needs the owner's go.

**2026-12-03 18:30** - I1 complete (`e6f784e` page, `7a00884` app). Catalogs: `Core/Localization/CoreStrings.resx` (385 keys), `ViewModels/Localization/UiStrings.resx` (160), `App/Localization/ViewStrings.resx` (150, `{l:Tr Key}` markup); page `deploy/i18n/en.json` plus `languages.json`, rendered per language by `release_staging.py` (`check-i18n` validates). CLI, MCP, socket and logs stay English (`CoreText` reads neutral resources, invariant culture); the GUI translates core sentences by matching their English templates (`SentenceTranslator`), so no command shape gained a message key. Plurals are `.One`/`.Other` pairs. Pseudo-locale `qps-ploc` found no hard-coded text. Gates: fast 29 s, release pytest 72, Windows lane 60 s. **Contract change (additive, owner to confirm):** `settings.get/set` gain `language` (`ui.language`: en, fr, de, es, ja, zh-Hans, system, qps-ploc). Test-only env vars `STEM_LANGUAGE`, `STEM_DEVELOPER`, `STEM_SHOW`. The `/iadev:localize` skill passed a Fable review (`6f260ea`, `a0e0741` in claude-shared-settings: parallel-writer lock, VS Code adapter, tighter placeholder checks); I2 runs as an owner-started Fable fan-out.

**2026-12-03 17:45** - L3 complete (`f7e4790`, `9939358`, `b48f8ed`, `43b0687`). `native/gate.sh linux` (WSL on BEAST) green on fast, hardware and slow; `native/build/lane-lock.sh` gives each remote lane a per-machine lock (proved by running the Windows and Linux lanes 20 s apart). The AppImage now rebuilds and bundles `libstemaudio.so` and `libonnxruntime.so` and is shippable apart from the real signing key: `StemSplitter-1.1.0-x86_64.AppImage`, 50 MB, `755a96a1…`, reproducible; L4 rebuilds from the release commit. **Self-exit explained:** WSL ends every process 10 to 30 s after the last `wsl.exe` session detaches (not an app bug); walks hold a session open. Walk under WSLg: desktop entry and icon (and `STEM_NO_DESKTOP_ENTRY`), consent, model build, readable no-ffmpeg message, split on CPU (2.9x, so live capture is refused by the speed gate with a sentence), system-capture refusal on WSLg's single sink, update 1.1.0 to 1.1.1 through a local signed feed, 404 message while the public Linux feed is missing. Not verified: the welcome sheet's Start button (WSLg's 1024x768 screen clamps clicks; Esc works). The Linux UI has no "Check for Updates" trigger (the native menu does not show on plain X11). **Rule slip:** the worker ran `pkill -x sleep` in WSL during cleanup; its own markers were already gone, so most likely nothing was hit.

**2026-12-03 17:40** - Owner decisions: localize the app and page into fr, de, es, ja, zh-Hans; build a generic `/iadev:localize` skill in `claude-shared-settings` from `/rando:localize` first and use Stem Splitter as its first customer (then playmusiconline); review is a CSV per language in the repo. Planned as I1 to I3; I1 and the skill started in parallel. Earlier today: "Practise" changed to "Practice" on the page (`d463ddf`).

**2026-12-03 17:20** - L1 complete (`b04b9ba`, cherry-picked; fast gate GREEN in 32 s; worker's Windows lane green on an idle BEAST). XDG paths, Unix control socket, `ffmpeg` lookup, `xdg-open`/`gio`; `libstemaudio.so` over PulseAudio (ALSA fallback); the ONNX engine registered on Linux on the CPU (`libonnxruntime.so` in linux-x64 builds only); system capture from the default sink's monitor (refused with a sentence when Stem Splitter plays to that same sink), input devices; app capture is `Capability(false)` with a workaround sentence. Under WSLg on BEAST: model built from Meta's checkpoint in 12 s; the app measured 2.6x on CPU (tier `cpu`: split first, then play); with `STEM_TIER=gpu` a 3:03 track played while separating, silent, 0 underruns. **Contract changes, owner to confirm:** a `linux` manifest entry (same ONNX template as Windows, `"os": "linux"`; Mac and Windows byte-identical); additive `ICaptureThroughAudioEngine`; `capture start --system` help mentions Linux. **Owner step for WSL:** `sudo apt install libice6 libsm6` (Avalonia's X11 backend aborts without libICE; desktops have it), optional `xdg-utils`. For L2's packaging: bundle `libstemaudio.so` and `libonnxruntime.so`.

**2026-12-03 17:10** - L2 complete (`0efb54f`, cherry-picked; fast gate GREEN in 32 s). AppImage packed under WSL on BEAST with pinned appimagetool 1.9.1 and type2 runtime (`fetch-appimage-tools.sh`, SHA-256 pinned, gitignored cache); reproducible (two builds, same SHA-256), about 43 MB; NOT-SHIPPABLE until L1's `libstemaudio.so` and `libonnxruntime.so` are bundled. `.desktop` file and icon written on first start (`STEM_NO_DESKTOP_ENTRY=1` turns it off). Linux updater: `latest-linux-x64.json`, file replaced in place on quit keeping permissions, then relaunch; 1.1.0 to 1.1.1 through a local signed feed passed under WSLg. **Owner decision:** the worker recommends signing with the existing Sparkle `stem-splitter` Ed25519 key (no new key or package; a leaked key would expose Mac and Linux updates together). Noted for L3: the app closed by itself twice early under WSLg, not in 21 later runs. **Lane clash:** L1 and L2 ran `gate.sh windows` on BEAST at the same time in the same shared folder and BEAST failed (DevBox1 green); the lane needs a lock.

**2026-12-03 16:20** - Owner decision: build Linux now, CPU only, tested under WSL on BEAST plus tester reports (no Linux desktop available). Planned as L1 to L4; L1 and L2 started.

**2026-12-03 16:05** - **Windows is live.** Owner's go ("as soon as it's ready"); `deploy.yaml` re-applied, `stage-release.sh --mac-published`, `pack-for-lymedeploy.sh` release and package `1.1.0.1`: https://www.iadev.net/stem-splitter/ serves both Mac DMGs (unchanged), the signed MSI (`6143266c…`) and `latest-win-x64.json`; `verify-published.sh` passed all checks. Code, README and the page's GitHub link pushed to the public repo. Cloudflare purge by hand (no `CloudflareToken` on the server yet). Left: a Windows tester installs and the model builds on their machine (W7's done-when); the owner's real-download SmartScreen check.

**2026-12-03 15:55** - W6 complete (`7b00aa6`, `2024026`, `516533e`, `d803dbf`, `f91b918`, `c710aad`; gap fill `88f29c1` after the first worker was cut off by a session restart). `native/gate.sh windows` (BEAST default, `--machine devbox1`) and the Mac fast gate are green. Fixed: startup recovery could delete a new live session's folder (the DevBox1 `capture.stop` failures), two slow-machine timing bugs, per-OS test expectations, recordings follow `STEM_DATA_DIR` or `STEM_RECORDINGS_DIR`, `build-win.sh` backslash scp, `stemcapturewin.dll` shipped in the MSI, the old `WindowsUpdates` stub removed, one flaky fast-gate test. **Walk on DevBox1** with the signed MSI (`6143266c…`): download Security Warning names Interapp Development, Inc. as verified publisher and SmartScreen showed no reputation page; per-user install with no UAC; first-run consent; model built from Meta's checkpoint and loaded; without ffmpeg a readable message; with ffmpeg a 45 s track split at 2.2x on CPU; play without an audio device gives a readable banner, no crash; update check says "The update feed answered 404 Not Found" (accurate until the feed is published); uninstall keeps library and settings byte for byte. Quirk: the Add/Remove Programs entry lands in HKLM though the install is per user. Owner: open the MSI from a real browser download once; hear playback on a PC with audio.

**2026-12-03 15:40** - W7 prepared (`fd0d1ec`, cherry-picked): the page lists the Mac DMGs and the Windows MSI (platform detection only highlights; all links work without JavaScript), Windows install steps and the SmartScreen note; `stage-release.sh --mac-published` restages the live Mac 1.1.0 byte-identical plus whatever MSI `build-msi.sh` left, writes and checks `latest-win-x64.json`; `deploy.yaml` publishes the MSI and the feed; `verify-published.sh` checks both. LymeDeploy package and release `1.1.0.1` (app 1.1.0 build 3). Dry run GREEN; fast gate GREEN in 42 s; release tests 49 passed. Every release now ships the MSI (no Mac-only mode). Publish waits for W6. Also: the owner asked to make the repo fully open source: `develop`, `main` (fast-forward) and `v1.1.0` pushed to the public GitHub repo, description and homepage set, a Source code section on the page, README rewritten for public readers (`8744b79`).

**2026-12-03 15:05** - W4 complete (`e8436f3`, cherry-picked; fast gate GREEN in 32 s). On BEAST the hardware lane passes (Platform 16, 0 failed): app capture (WASAPI process loopback, follows the app across restarts), system capture, mic (privacy setting as a `Capability`), recording; CLI, `host`, the pipe and `mcp` work; the GUI opened and split a song on DirectML (screenshot `.orchestrator/distribution-plan/review-w4/app-windows-opened.png`), GUI playback unseen (RDP session has no output device). `%LOCALAPPDATA%` paths with backslashes (the 4 `AppPathsTests` pass), `ffmpeg` lookup, open in Explorer, "this computer" wording on Windows. **Unmuted source:** Windows cannot silence an app for everyone but the capture, so a captured app is turned down 60 dB and the capture raised to match; the level is restored on stop or on the next run after a crash (`<data>\capture-volumes.json`); system capture leaves the original playing. **Contract changes, owner to confirm:** the Windows pipe is `stem-splitter-ctl-<12 hex of SHA-256 of SID and data root>` (one per user and data root, like D9 on macOS), secured by the user's SID instead of `CurrentUserOnly` (which blocked an SSH or admin terminal); additive `ICaptureMuting`. **For W6:** ship `stemcapturewin.dll` in the MSI (W5's build predates it); fix 2 Hosting tests on Windows (`UpdatesRegistrationTests` Sparkle expectation, `UiShapeTests` expects `coreml`); 3 live-session tests fail only on DevBox1 (likely timing on a 4 vCPU VM); recordings ignore `STEM_DATA_DIR` (a test recording landed in BEAST's `Music`, deleted); `build-win.sh` scp fails when `STEM_WIN_BUILD_DIR` has a backslash; the unused `WindowsUpdates` stub. Lane script: `native/build/windows-seams-lane.sh`.

**2026-12-03 14:40** - Owner registered `StemSplitterRemoteMsiBuild` on BEAST and copied the signing metadata. First signed build: `StemSplitter-1.1.0-x64.msi` (71 MB, ProductVersion 1.1.0.3, Authenticode Valid by Interapp Development, Inc., per-user, SHA-256 `03c6017a…`). Built before W4 merged, so it is a signing proof, not the tester build; SmartScreen still unchecked (W6).

**2026-12-03 14:10** - W5 complete except signing (`f46061e`, cherry-picked; fast gate GREEN in 31 s). `native/build/windows/build-msi.sh` (Mac driver) builds from a clean tree at an exact commit: `stemaudio.dll` with MSVC on BEAST, the app published for win-x64 on the Mac, WiX 5.0.2 on BEAST; per-user MSI to `%LOCALAPPDATA%\Programs\Stem Splitter`, one Start menu shortcut, uninstall keeps the library. **Updater:** own `latest.json` (not Velopack: Velopack wants its own Setup.exe and an unsigned feed); trust is HTTPS plus SHA-256 and size from the feed plus Authenticode with the signer name pinned (Artifact Signing certificates rotate daily); no new key. Unsigned NOT-SHIPPABLE MSIs installed on DevBox1 and an N to N+1 update through a local feed completed with no prompt. **Signing not run:** BEAST has the env vars, the Artifact Signing dlib and signtool, but the `StemSplitterRemoteMsiBuild` scheduled task is not registered (owner step: RDP to BEAST, `schtasks /create ... /rp *`, copy `sign-metadata.json`); `build-msi.sh` stops with exit 10 and prints it. `AuthenticodeTrust` accepts LymeScribe's signed MSI and refuses ours. Not checked: SmartScreen (needs a signed MSI), a non-elevated first install (SSH installs elevated; W6 from an interactive session). Notices: ONNX template provenance and the WiX build-tool table. `doctor`'s no-GPU note is now informational. The old `WindowsUpdates` stub in `WindowsSeams.cs` is unused (W4's file).

**2026-12-03 13:15** - W1 complete (`87925f5`, cherry-picked with one `native/README.md` conflict resolved; fast gate GREEN in 31 s). `StemSplitter.Engine.Onnx` (engine kind `onnx`, registered on Windows; `HostOptions.OnnxEngineOnEveryOS` for tests), DirectML 1.24.4 with fusion off, CPU fallback with the arena off, `native/build/windows-lane.sh` runs the engine tests on BEAST or DevBox1. It loads the single `.onnx` graph in the model folder, which matches W2's `htdemucs.net.onnxpackage`. **Through the product code:** BEAST DirectML 62.4x, warm 10 s chunk 0.186 s; DevBox1 CPU 2.8x, 4.2 s per chunk; worst stem 50 dB or better against Python on both; repeat identical. **Self-check threshold 45 dB** (not 60): BEAST's DirectML against CPU is 63.4 dB at worst, while the fusion bug measures -160 dB. On a machine with no usable GPU (DevBox1, any VM) `doctor` says the CPU separates instead; W5 may make that quieter. **Contract change, owner to confirm:** `doctor` gains `compute` and `computeNote`, `status` gains an `engine` block (additive, optional). Outside its files: a `.gitignore` exception (`*.onnx` hid the `Engine.Onnx` folder on a case-insensitive file system) and two notes in `native/README.md`. W2's leftover `THIRD-PARTY-NOTICES.md` line for the ONNX template goes to W5.

**2026-12-03 12:55** - W2 complete (`0e401e4`, cherry-picked; fast gate GREEN in 32 s; worker's slow lane GREEN in 1054 s, 76 tests). The Windows model `htdemucs.net.onnxpackage` (`htdemucs.net.onnx` plus `htdemucs.net.weights`) is built from a 397 KB weightless template; filled weights byte-identical to a real export; tree hash `55662470…` pinned. `TemplateMapping` gains `transpose` (mapping stays format 1); `scripts/make_template.py` builds all three targets (`--target onnx` for one). Manifest format 3 adds an optional per-entry `"os"`; the Mac default is byte-identical (format 2, same pins `833d36cc…`, `8d9ec45f…`). The worker edited the Model Manifest Contracts row in `docs/stem-splitter-native-plan.md`: **owner to confirm.** Shared file: one line in `ModelSetupViewModel.cs` (`onnx` reads "ONNX Runtime"). **Left:** a `THIRD-PARTY-NOTICES.md` line for the ONNX template (W1 owns the file); setup and notice strings that say "Mac" (W4/W6); W5 bundles the template and mapping into `templates/` beside the program.

**2026-12-03 12:35** - W3 complete (`cda1566`, cherry-picked; fast gate GREEN in 32 s). `stemaudio.dll` built with MSVC on BEAST, driven from the Mac by `native/shim/stemaudio/build-win.sh` (no toolchain installed); `WindowsAudioEngine` uses the shared miniaudio engine. A 210 s synthetic song played through the real player on BEAST's WASAPI device while a stand-in model separated it: 0 dropouts, -6 ppm drift, silent (master meter 0). 7 Windows hardware tests pass on BEAST. Device-lost is covered only offline (triggering it would disable one of BEAST's endpoints). **Shared fix:** `sa_start` now snaps gain ramps to their targets when no callback runs, so a muted stem or a fader at the bottom was audible for the first 15 ms; this changes the Mac engine too (shim rebuilt in the main tree). The worker's first two Mac test runs played one click each on the Mac Studio before that fix. **For W4/W6:** 4 `AppPathsTests` fail on Windows (they expect `/` from `Path.Combine`).

**2026-12-03 06:40** - D12 complete (`4ea9154`): Windows go on DirectML (BEAST 52.4x, 106.9 dB, repeatable once `ep.dml.disable_graph_fusion=1` is set), CPU fallback 3x to 6x, option 3 carries over. Owner decisions: accept DirectML's Microsoft licence as a named exception to the permissive-only rule (Windows build only); pin ONNX Runtime DirectML 1.24.4 and revisit Windows ML for the native Windows app; skip Linux for now. The base Stem Splitter is going open source (MIT, `LICENSE`); G1 still blocks any sale. Windows build planned as W1 to W7; the owner wants one private link for Mac and Windows testers.

**2026-12-03 02:00** - **1.1.0 (build 3) is live** at https://www.iadev.net/stem-splitter/ with both appcasts; `verify-published.sh` passed every check (page, images, DMG SHA-256s, feeds with matching EdDSA signatures). Fixed on the way: `make-app.sh` exited silently under `set -e` when signing with the real key (`f4cec40`; D5's dry run only took the test-key path). `sign_update` needs the owner to click "Always Allow" on the keychain prompt once. `deploy.yaml` re-applied; the `CloudflareToken` secret is still not on the server, so the purge step fails closed and the owner purges by hand. Published feeds copied into `deploy/`. No tester has a link yet (owner, 2026-12-03), so nobody is on 1.0.0 or 0.3.0 and no one needs a manual reinstall: 1.1.0 is the first build anyone gets. Left in D10: the microphone prompt check, Gatekeeper on the Air, the real 1.1.0 to 1.1.1 update, the friend.

**2026-12-03 01:30** - D10 started. Owner decisions: [FU1](#follow-ups) `BenchmarkReportEmail` stays empty (testers fill in the To: line); [FU3](#follow-ups) default wording on `deploy/index.html`; [FU5](#follow-ups) keep `mikedown-notary`; the release is 1.1.0 (not 0.4.0, since 1.0.0 is live), build 3. The owner accepted D9's control-socket contract change (one fallback socket per data root). The `stem-splitter` EdDSA key now exists in the login keychain; its public key `4AaiNjYt38sFNbeGItOs6L4F2TnrfyfR1+HZ1dJdQDA=` is pinned in `native/build/sparkle-public-ed-key.txt`, and the owner holds the `-x` backup.

**2026-12-03 01:00** - Owner decision: skip the remaining testing (open-source pet project; the owner and users report issues while dogfooding). D6 skipped entirely; D9's owner hands-on skipped and D9 closed on its automated results. D10 now depends on D5 and D8; its own real N to N+1 update through the hosted feed is the one updater check left before testers rely on auto-update.

**2026-12-03 00:30** - D9 work complete, owner hands-on pending (`8fbc91d`; fix `973f94d`). Fast gate GREEN (31 s on develop); slow gate GREEN in 17 min (75 tests, 3 new). New `[Slow]` `ModelDeliverySlowTests`: Meta's real checkpoint into a temp root matches its pinned size and SHA-256, the tree hash equals `833d36cc…` (macOS 15) and `8d9ec45f…` (macOS 14), and the delivered model separates the golden clips at 91.6 dB or better per stem against the 40 dB bar. Fast tests over a loopback server: a download cut twice resumes, a server that drops range support gives a clean fresh download, a wrong checkpoint fails with nothing left behind, and 403, 404 and 410 give source gone. **Peak memory and disk:** download, check and fill 142 MB RSS, 294 MB on disk; the full `models install` with the Core ML compile 790 MB RSS (1.57 GB footprint), 419 MB on disk afterwards. **Bug found and fixed (`973f94d`):** consent was recorded in the worker's walk app without a click. Cause: when `<data>/ctl.sock` exceeds 100 bytes, every data root fell back to one fixed socket per user, so a CLI run with a different `STEM_DATA_DIR` executed in whichever app held it (reproduced: `models list` on root Y printed root X's manifest), and a `models install --accept` elsewhere consented in the running app's root. The fallback is now `$TMPDIR/stem-splitter-<uid>/ctl-<12 hex of SHA-256 of the data root>.sock`; `AppPathsTests` cover it; after the fix a fresh app left untouched for 60 s recorded no consent. **Contract change, made by the worker, for the owner to confirm:** the control-socket row in `docs/stem-splitter-native-plan.md` (Windows' named pipe is still one per user). D9's measurements republished `native/artifacts/cli/`, so `~/.local/bin/stem-splitter` runs the current build.

**2026-12-03 00:45** - D5 complete (`0f85a38`, cherry-picked; fast gate GREEN in 31 s, with 20 new tests for `native/build/appcast.py`). Release `make-app.sh` embeds `Sparkle.framework` (no XPC services) and the shim, sets `SUFeedURL` per RID and `SUPublicEDKey`, signs inside out; `package.sh` checks Sparkle's helpers, no `XPCServices/`, feed per RID; `stage-release.sh` signs each DMG and writes the appcast from `deploy/appcast-osx-<arch>.xml` (earlier items) into `upload/`, checking hash, signature and size; `deploy.yaml` publishes both feeds before `index.html` with smoke tests and purge entries; `verify-published.sh` checks the newest item of each live feed. **Dry run, both RIDs:** both DMGs built and notarized (4 accepted submissions), both appcasts written and verified with Sparkle's `sign_update --verify`, `.nupkg` passes the pack checks; nothing published. **Key:** the `stem-splitter` EdDSA key does not exist yet, so the dry run used a throwaway key (deleted); `pack-for-lymedeploy.sh` refuses anything signed with it. `package.sh` and `stage-release.sh` stop with the owner step: `generate_keys --account stem-splitter`, back up with `-x`, and pin the public key in `native/build/sparkle-public-ed-key.txt` (new: committed so a build cannot switch keys silently). **DMG `.app` extension:** the worker found Finder already marks it hidden; the owner's account shows `.app` only because "Show all filename extensions" is on (Safari and Calculator show it too), and no `.DS_Store` setting overrides that. `make-dmg.sh` now only reports the value. Item left open for the owner to close. **For D10:** re-apply `deploy/deploy.yaml` before the first release with feeds; purge both feeds after (Cloudflare purge still off); after a real publish, `pack-for-lymedeploy.sh` copies the live feeds into `deploy/` for the owner to commit. The release app was not launched (it would write Sparkle defaults into the owner's real preferences); D6 runs it first.

**2026-12-03 00:20** - D8 complete (`0c58e67`, cherry-picked onto develop after D4 with no conflicts; fast gate GREEN in 31 s). `ModelSetupView` replaces the old model row in the first-run sheet and Settings: consent step with the source URL and size, Défossez's statement quoted word for word with a link to issue #327, "The file is Meta's, not ours", "Not now" / "Agree and download"; four-step progress (Download, Check, Build, Compile) with cancel and resume from the `.part`; plain errors for no network, source gone, hash mismatch, disk full, template missing, build failed. Settings shows the model, engine, build and consent dates and source, and rebuilds without losing the working model. Catalog command `models.install {id?, accept?, rebuild?}`; without a recorded yes or `--accept` it returns `consentRequired` with the notice; a test asserts the CLI verb and MCP tool `models_install` match. `install-cli.sh` copies and checks the four templates into `artifacts/cli/templates/`. **Fix to D7:** Meta's server answers 403 (not 404) for a missing file; the store now reports source gone. **Verified:** real app on a fresh temp data root with no Python fallback walked consent to a ready Core ML model and a clip showed "Fully separated" (output muted, nothing played); CLI `models install --accept` built in about 4 s and `split` gave 4 non-silent stems; `~/.local/bin/stem-splitter` untouched. Screenshots in `.orchestrator/distribution-plan/review-d8/`. **For D9:** states Unknown, AskConsent, Declined, NotInstalled, Working, Paused, Failed, Installed; a process that started on the Python fallback ends with `restartNeeded`. Open: the drop alert with no model still hints the CLI command instead of the sheet. The worker's click-driving brought System Settings forward and one click landed on the Wallpaper pane (nothing changed, as far as it could tell); system output left muted.

**2026-12-03 00:05** - D4 complete (`fa76495`, fast-forwarded; fast gate GREEN in 31 s). `IUpdateService` reshaped per the Update Seam (plus a read-only `AutomaticDownloads`); `MacSparkleUpdates` in Platform over the D3 shim, Windows and Linux return a capability sentence; registered in `Hosting/StemSplitterHost.Updates.cs` for the app only (`HostOptions.App`), CLI, MCP and headless host keep `NoUpdates`; `AppHost.StartWithUi()` starts every `IStartsWithUi`, called in one line from `App.OnFrameworkInitializationCompleted`. `UpdatesViewModel` drives the "Check for Updates…" app-menu item and the Settings toggle (says when silent download waits for automatic checks). Dev builds use `net.iadev.stem-splitter.dev` with no feed: menu item disabled, tooltip "This build has no update feed." **Verified by hand** with a throwaway release-style bundle, localhost feed and an openssl-made EdDSA key (login keychain untouched): Sparkle's alert for 1.0.1 at first launch; with automatic download on, the update downloaded silently and installed on quit (window close and Cmd-Q), no relaunch; all test material cleaned up. **Changes to note:** the app menu is now declared in `App.axaml`, so "About Avalonia" is gone and there is no "About Stem Splitter" yet; `make-app.sh` writes the update defaults (checks on, 1-day interval) into Info.plist for both build kinds. **For D5:** embed the shim and `Sparkle.framework` (no XPC services), `SUFeedURL`, `SUPublicEDKey`. **For D6:** the app has no path to the install-immediately flag, by design.

**2026-12-02 23:30** - Owner decisions: D7's re-pinned tree hashes accepted (recorded in Decisions; D7's done-when updated). `pyproject.toml` now lists only `stem_splitter` for setuptools (`7bb671c`), so fresh clones and worktrees build their `.venv` (verified in a temp clone; pytest 257 passed). D8 gains the CLI templates item. D4 and D8 dispatched in parallel on Opus, separate worktrees, D4 merges first. The merged D3 and D7 worktrees and branches removed.

**2026-12-02 23:20** - **1.0.0 is live** at https://www.iadev.net/stem-splitter/ (`f162431` bump to 1.0.0 build 2, `a313fb6` download page with hero, screenshot and feature overview). Built before D3 and D7 merged: no updater and no model download in it, so testers on 0.3.0 or 1.0.0 reinstall once by hand when updates ship. The DMG's `.app` extension stays visible: Finder's hidden-extension flag on the bundle breaks `codesign --verify --strict`; the [D5](#d5-release-pipeline-with-appcasts) item stays open for an approach on the DMG's Finder layout.

**2026-12-02 23:05** - D7 complete (`2d40aa5`, cherry-picked onto develop; fast gate GREEN in 29 s, 1189 tests). `scripts/make_template.py` builds `HTDemucs` from `scripts/htdemucs_architecture.json` with seeded random weights, pinned to torch 2.6.0, demucs 4.0.1, coremltools 9.0, and now writes reproducible output (fixed ids, date, zip times); `--real --compare` passes for both targets. C# `TemplateMapping` and `TemplateFiller` stream `weight.bin` in 1 MB chunks (BCL only); a fill from Meta's checkpoint takes 0.35 s per target at 98 MB peak RSS (full store install 0.48 s). Golden files in `native/golden/model-template/` (synthetic, about 28 KB). Manifest format 2 with the `build` entry; `ModelStore` downloads with resume, verifies, fills into staging, checks `tree_sha256`, deletes the `.th`; `ModelConsentStore` writes `<data>/model-consent.json` and install refuses with `ConsentRequired` before any request. `make-app.sh` bundles the four pinned template files into `Contents/Resources/templates/` (generated, not committed); `package.sh` checks them. **Tree hashes differ from the spike** (`833d36cc…` macOS 15, `8d9ec45f…` macOS 14 instead of `0a958e9f…`, `b67ef7f3…`): the spike's export carried a per-run date and random item ids; the filled `weight.bin` is identical to the spike's and GPU outputs are bit-identical, so the new reproducible hashes are pinned. Mapping files are named `<package>.mapping.json`. **For D8/D9:** consent API `HasConsentAsync`/`RecordAsync`/`RevokeAsync`; error kinds `ConsentRequired`, `Network`, `SourceGone`, `HashMismatch`, `DiskFull`, `TemplateMissing`, `BuildFailed`; stages `Downloading`, `Verifying`, `Building`, `Finishing`. **Gaps:** the CLI install has no templates (`models install` reports `TemplateMissing` until `install-cli.sh` copies them); a release needs the export venv to generate templates before `make-app.sh`.

**2026-12-02 22:45** - D3 complete (`fe1dcaf`, cherry-picked onto develop after the 1.0.0 bump). `native/build/fetch-sparkle.sh` pins Sparkle 2.10.1 (still the latest stable) by SHA-256 into a gitignored cache; `native/shim/stemupdater-mac/build.sh` builds `libstemupdater` for both RIDs; ABI 1 is the design sketch's `ssu_*` set plus `ssu_check_in_background`, every call safe from any thread. `StemUpdaterNative` (Platform, `Mac/Updates/`) has the P/Invoke surface and `Probe()` returning a `Capability`; tests load the real shim and check `ssu_abi_version`. Fast gate GREEN in 31 s on develop (offline rerun 29 s in the worktree). **For D5:** the shim is built outside `Platform/runtimes` (the CLI never ships it), so `make-app.sh` must copy it and `Sparkle.framework` into the bundle, plus Sparkle's `LICENSE` (the framework carries none). Start flag 1 (install immediately) is for D6's automated test only. **Existing bug found:** a fresh clone cannot build its `.venv` because setuptools auto-discovers `native/` and `deploy/` as packages; fix is `[tool.setuptools] packages = ["stem_splitter"]` in `pyproject.toml`.

**2026-12-02 17:00** - **0.3.0 is live** at https://www.iadev.net/stem-splitter/ (both DMGs; `verify-published.sh` passed, SHA-256 matches). IIS folder and vdir created on iadev-prod, LymeDeploy project `stem-splitter-downloads` applied (the `CloudflareToken` secret is not set on the server yet; the purge step stays off). 0.3.0 has no updater, so testers reinstall once by hand when updates ship. Owner decisions: [FU4](#follow-ups) settled on `net.iadev.stem-splitter.dev`; the D2 microphone-prompt check moves to [D10](#d10-first-tester-release).

**2026-12-02 16:20** - D2 complete. **Crash report** `StemSplitter.App-2026-12-02-034409.ips`: not ours and not hardening. An Apple Development build (no runtime flag, version `0.3.0+999de50`) was launched by the M21 worker's session at 03:44, 18 minutes after the display turned off (`pmset` log, 03:25). Avalonia.Native could not create its display link (`CVReturn -6661`, `kCVReturnInvalidArgument`) and threw out of `Main`; the app's crash.log in that session's scratchpad holds the stack. Only an app started with every display asleep hits this. **Hardened bundle:** `STEM_RELEASE=1 make-app.sh` signs every Mach-O with `flags=0x10000(runtime)`, a timestamp, and `allow-jit` plus `audio-input` on the program and bundle. Core ML compiles from scratch inside it (fresh data root, `.mlmodelc` written, `doctor` ok). **Lanes:** `gate.sh slow` GREEN (72 .NET tests, 34 Python, 17 min; these run in test hosts, not the bundle). `STEM_RELEASE=1 gate.sh hardware` GREEN against the Developer ID bundle (19 passed, the 30 minute run skipped as usual): app capture, system capture, Scarlett input, recording, file separation. No failure differed from the Apple Development build. **Quit:** new hardware test `Quitting_the_app_normally_during_a_live_capture_writes_out_the_session_and_leaves_no_tap`. It sends a quit Apple Event to the launched pid (`NSRunningApplication.terminate` through `osascript -l JavaScript`; no Automation prompt), which AppKit delivers as `[NSApp terminate:]`, the call Sparkle makes in process. The app was gone in 0.55 s, the kept session (6.5 s) was a complete track with no `writer.lock`, nothing in crash.log, no tap left. **Notarized build:** the existing `StemSplitter-0.3.0-arm64.dmg` (`aa4c996`, build 1) used as is, since D2 changed no app code: `spctl` accepts the DMG and the app inside (Notarized Developer ID), stapled, starts cleanly from a temp copy and quits with no crash.log entry. **Owner hands-on:** grants reset first (`tccutil reset Microphone|AudioCapture net.iadev.stem-splitter`, which also cleared the dev build's grants). The owner saw the system-audio prompt and capture worked ("works fine for v1"). The microphone prompt and the no-second-prompt relaunch were not reported; the hardware lane covered mic capture on the hardened bundle. `gate.sh` now prints which identity signed the lane's bundle and documents `STEM_RELEASE=1`. **Follow-ups:** (1) running the hardware lane with and without `STEM_RELEASE=1` swaps the mic and system-audio grants each time (same bundle id, different requirement), which strengthens [FU4](#follow-ups); (2) a startup with no active display still aborts (Avalonia); worth a look in D6 only if a Sparkle relaunch can happen with the display asleep.

**2026-12-02 14:30** - Plan written from the owner's decisions of today, `docs/updater-spike.md`, `docs/model-template-spike.md`, `native/README.md` "Releasing", `BACKLOG.md` and `RESUME.md`. [D1](#d1-release-pipeline-v1) recorded as complete (`bd40aad`, `aa4c996`, icon `f81572e`) with the owner's hosting steps open. Next: group A ([D2](#d2-hardened-app-check), [D3](#d3-sparkle-shim-and-fetch), [D7](#d7-model-build-from-template)). Crash report to look at in D2: `StemSplitter.App-2026-12-02-034409.ips`.

[Return to Top](#top)
