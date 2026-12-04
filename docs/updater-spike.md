# Updater Spike: Sparkle 2 in the Avalonia Mac App

Spike run 2026-12-02 on the Mac Studio (macOS 27.2, Apple Silicon), Sparkle 2.10.1 (latest stable, 2026-10-25), .NET 10, Avalonia 12.1.6. Code: `native/spikes/sparkle/` (README there). Throwaway bundles, keys and feeds lived in a temp folder and are not in the repo.

## Verdict

**Go: Sparkle 2 through a small Swift shim works inside the Avalonia app with no workarounds.**

- Sparkle's own standard UI (`SPUStandardUpdaterController`) runs in a process where Avalonia owns `NSApplication`, created in code after Avalonia starts. No custom user driver is needed.
- A bundle built the `make-app.sh` way, with no Xcode, went from 0.3.0 to 0.3.1 and relaunched in about 3.5 s. This was proven end to end both ways:
  - through Sparkle's windows (buttons clicked by the spike);
  - silently (automatic download plus immediate install).
- Avalonia handles Sparkle's quit cleanly: `ShutdownRequested`, then `Exit`, then the relaunch.
- **Two findings change the build:**
  - .NET under the hardened runtime needs `com.apple.security.cs.allow-jit`.
  - A microphone grant survives an update only when the signing identity stays the same.
- **Recommendation:** two appcasts, one per architecture, chosen at build time.
- **Alternatives:** neither NetSparkleUpdater nor Velopack beats this.

## 1. Sparkle Inside an Avalonia App

- **Standard UI works.** The shim creates `SPUStandardUpdaterController(startingUpdater: false, …)` and calls `updater.start()`. It does this on the main thread from Avalonia's `OnFrameworkInitializationCompleted` (Avalonia's UI thread on macOS is the main thread).
  - Sparkle's "Software Update" alert, its progress window and its "Install and Relaunch" button all appeared and worked beside Avalonia's `AvnWindow`.
  - This matches Sparkle's documented programmatic setup for non-AppKit toolkits (their Qt example).
- **No custom user driver is needed.** `SPUUpdater` with our own driver would only be worth it to draw the update UI in Avalonia. That isn't needed for testers, and Sparkle's UI is what a Mac user expects.
- **The full cycle works on a `make-app.sh`-style bundle:** check, download, EdDSA check, install, relaunch.
  - Sparkle's `Autoupdate` helper replaces the bundle in place.
  - Sparkle calls `NSApp.terminate`, and Avalonia turns that into `ShutdownRequested` (not cancelled) and `Exit`.
  - The new copy started 0.5 s later.
  - The real app has no `ShutdownRequested` handler that cancels, so nothing blocks the quit today.
- **Silent mode needs one extra setting.** `automaticallyDownloadsUpdates` only takes effect when `automaticallyChecksForUpdates` is also on. With checks off, a background check that finds an update shows the standard alert instead.
- **XPC services aren't needed.** An update with `XPCServices/` deleted from the framework worked the same way. They exist for sandboxed apps, and this app isn't sandboxed.
  - Remove them: two fewer nested bundles to sign and notarize.
  - `Autoupdate` and `Updater.app` stay. They are the installer and its progress UI.
- **Security checks behaved:**
  - A tampered `sparkle:edSignature` was rejected ("The update is improperly signed…") and the app stayed on 0.3.0.
  - A plain `http://127.0.0.1` feed was accepted for the test. Production must use https.

## 2. Prototype

`native/spikes/sparkle/`:

- `shim/StemUpdater.swift`: `libstemupdater.dylib`, a C ABI (`ssu_*`) over Sparkle. Spike-only debug calls list Sparkle's windows and click a button by title, so no person is needed.
- `SpikeApp/`: a throwaway Avalonia app with three scenarios.
  - `standard`: a user-initiated check, then clicks "Install Update" and "Install and Relaunch".
  - `auto`: a silent download and immediate install.
  - No scenario: what the relaunched copy runs. It logs its version and the microphone permission, then quits.
- `build.sh`: builds and signs N (0.3.0) and N+1 (0.3.1) with the hardened runtime, embeds `Sparkle.framework`, makes the N+1 DMG, signs it with `sign_update`, and writes the appcast.
  - Generates the EdDSA key with `openssl` into the temp folder.
  - Sparkle's `generate_keys` always writes the login keychain, which already holds LymeScribe's key, so the spike doesn't use it.
- `run.sh`: serves the feed on localhost, installs a fresh copy of N, launches it with `open -n`, and waits for N+1 to report in.

| Run | Result |
|---|---|
| `standard` (Sparkle's UI) | 0.3.0 → 0.3.1, relaunched, 3.5 s |
| `auto` (silent, immediate install) | 0.3.0 → 0.3.1, relaunched, 3 s |
| XPC services removed | updated |
| Tampered EdDSA signature | rejected, stayed on 0.3.0 |
| N Apple Development → N+1 Developer ID (same team) | updated |
| x64 build under Rosetta, item marked `arm64` | updated (see question 4) |
| Hardened runtime without `allow-jit` | app doesn't start: "Failed to create CoreCLR, HRESULT: 0x80070008" |
| Real bundle id, same identity, mic granted | `authorized` before and after the update |
| Real bundle id, Apple Development → Developer ID | `authorized` before, `not determined` after |

The two real-bundle-id runs only read the permission and never asked for it. They left no defaults or Launch Services entries behind.

## 3. Signing and the Hardened Runtime

**Order (inside out, never `--deep`).** Every step is `codesign --force --options runtime --timestamp`, with the Developer ID identity:

1. Sparkle's `Versions/B/Autoupdate`, then `Versions/B/Updater.app`, then `Sparkle.framework` (XPC services deleted first).
2. Every `.dylib` in `Contents/MacOS`, then the main executable. Order matters: codesign refuses an executable whose unsigned dylib sits beside it.
   - The spike hit this on the x64 build.
   - `make-app.sh` signs in `find` order and has been lucky.
3. The app with its entitlements.

**Entitlements:**

| Key | Why |
|---|---|
| `com.apple.security.cs.allow-jit` | **Required.** CoreCLR can't start under the hardened runtime without it (verified). |
| `com.apple.security.device.audio-input` | Microphone under the hardened runtime (LymeScribe ships it). |
| None for Sparkle | Not sandboxed. Sparkle's docs list no entitlements for this case. |

There is no entitlement for Core Audio process taps. `NSAudioCaptureUsageDescription` is enough on paper, but **live capture under the hardened runtime is untested** (see Risks).

**Notarization pitfalls:**

- Every Mach-O needs `--options runtime` and a secure timestamp. `make-app.sh` uses `--timestamp=none` today.
- Staple the app before it goes into the DMG, then sign, notarize and staple the DMG. Sparkle copies the app out of the DMG, and the DMG's ticket doesn't travel with it (LymeScribe learned this).
- The DMG must be signed before it is submitted.
- Two notarizations per architecture means four per release.
- Single-file publish with `IncludeNativeLibrariesForSelfExtract=false` is right: nothing is extracted at run time, so library validation sees only signed files.
- Gatekeeper's real test is `spctl -a -t exec` on the app inside the mounted DMG, then a download on another Mac (`/iadev:macos-dmg-notarize`, Step 5).

**Permissions across updates (measured):**

- macOS ties a grant to the bundle id plus the designated requirement.
- Updates signed by the same identity keep the microphone grant. Developer ID to Developer ID keeps it, because the requirement is the team id.
- Moving from Apple Development to Developer ID loses it once. Today's requirement names the "Apple Development: Michael Joseph" leaf.
  - Testers start on Developer ID, so this only affects the owner's machine.
  - Local `make-app.sh` builds (Apple Development) and an installed tester build (Developer ID) with the same bundle id will keep taking the grant from each other.
  - Give dev builds their own bundle id (`net.iadev.stem-splitter.dev`), or sign them with Developer ID too.
- System audio capture uses the same mechanism. It was not measured, because there is no API to read it without asking.

## 4. Two Architectures

**Recommendation: two feeds, chosen at build time.** `make-app.sh` writes `SUFeedURL` per RID: `…/stem-splitter/appcast-osx-arm64.xml` and `…/appcast-osx-x64.xml`.

- **`sparkle:hardwareRequirements` exists** (Sparkle 2.9+). `arm64` is its only value, and it hides an item from Intel Macs.
  - There is no way to mark an item Intel-only.
  - **Measured:** an x64 build running under Rosetta passes the `arm64` requirement.
  - So in one shared feed, an Apple Silicon Mac sees both the arm64 and the x64 item for the same version. Which one wins on a tie isn't documented.
- With two feeds, each build only ever sees its own architecture. Nothing depends on undocumented tie-breaking.
- **Possible later use:** the x64 feed could carry an `arm64` item to move someone who installed the Intel build on Apple Silicon onto the native build. That needs a test of the tie first. It's not worth it for testers.
- The `feedURLStringForUpdater:` delegate (already in the shim) can override the feed from C# for a beta channel later. Sparkle's channels (`allowedChannelsForUpdater:`) are the other route.

## 5. What Carries Over From LymeScribe

Read only. Nothing in `~/git/lymescribe` was changed.

| Piece | Reuse |
|---|---|
| `deploy/build-mac-dmg.sh` | The pipeline shape: helpers first, notarize and staple the app, then the DMG. Swap `xcodebuild` for `make-app.sh`, and build per RID instead of universal. |
| `deploy/make-dmg.sh` and `deploy/assets/dmg/` | The laid-out DMG step, nearly as is (needs a logged-in GUI session). |
| `deploy/update-hashes.sh`, `stage-release.sh` checks | The release check: hash, `sign_update` signature equals `sparkle:edSignature`, and the size equals `length`. Keep the DMG as the enclosure (LymeScribe proved it end to end). |
| Hosting | IIS at `iadev.net/<product>/` behind Cloudflare, deployed with LymeDeploy `publish-files` (`publishLast: [appcast*.xml]`), plus a `web.config` with a `.dmg` mimeMap. **Purge Cloudflare after each appcast change.** A truncated cached DMG once showed up as Sparkle's "error occurred while extracting the archive". |
| Keys | Same pattern: `SUPublicEDKey` in Info.plist, private key in the login keychain. **Use a separate key per product:** `generate_keys --account stem-splitter`, because LymeScribe's key sits in the default account. Back it up with `-x` into the password manager. |
| Notary | A `stem-splitter-notary` notarytool profile (one-time owner step, per `/iadev:macos-dmg-notarize`). |
| `/iadev:ship-it` (`references/modes/paddle-desktop.md`) | Found in `claude-shared-settings/skills/iadev/private/skills/ship-it`. Its Mac checklist (Sparkle key, feed per product, triple check, versioned file names, split-release flags) applies as written. Its Paddle and licensing half doesn't apply yet (licensing is deferred). |

What doesn't carry over: LymeScribe gets Sparkle from SPM through Xcode, and its `sign_update` comes from DerivedData. Here, the build fetches the release tarball with a pinned SHA-256 instead.

## 6. Alternatives (Checked Against Current Docs)

Nothing beats the decision. In brief:

- **NetSparkleUpdater:**
  - 3.1.0 is stable but on Avalonia 11. Only the 4.0 previews target Avalonia 12.
  - On macOS a DMG or pkg is just handed to `open`, with no relaunch.
  - A zip is replaced by a shell script.
  - There's no notarization or Gatekeeper handling.
- **Velopack** (1.2.161, active):
  - Works, but takes over packaging (`vpk pack` makes the `.app`, a `.pkg` and a zip; no DMG).
  - Deep-signs by default.
  - May need an AppleScript admin prompt to replace an app in `/Applications`.
  - It would replace the DMG and signing pipeline the other products share.

## Design Sketch

### Shim (`native/shim/stemupdater-mac`, Swift)

The production form of the spike shim. It is built like `stemmodel-mac` (`build.sh <rid>`, `swiftc -F <Sparkle> -framework Sparkle`, rpath `@executable_path/../Frameworks`). One change: every call hops to the main queue itself (`DispatchQueue.main.async`), so C# can call from any thread, and Sparkle's callbacks arrive on the main thread.

```c
int  ssu_abi_version(void);
int  ssu_start(const char *feedUrlOrNull, int flags, void (*cb)(int kind, const char *text), char *err, int errLen);
int  ssu_check_for_updates(void);       // "Check for Updates…": Sparkle's windows do the rest
int  ssu_probe(void);                    // no UI: SPUUpdater.checkForUpdateInformation, answers through cb
int  ssu_can_check(void);
void ssu_set_automatic_checks(int on);   int ssu_get_automatic_checks(void);
void ssu_set_automatic_downloads(int on); int ssu_get_automatic_downloads(void);
// cb kinds: found(version), none(reason), downloaded, will-install, will-relaunch, error(text)
```

### Seam

`IUpdateService` grows from "check and return" into a check plus an install handed to the platform. The macOS installer is Sparkle; a Linux installer (`latest.json` plus AppImage) comes later behind the same interface.

```csharp
public interface IUpdateService
{
    Capability Availability { get; }                          // No("This build has no update feed.") for dev builds
    Task<UpdateInfo?> CheckAsync(CancellationToken ct = default); // quiet probe (ssu_probe); usable by a command
    bool CanCheckInteractively { get; }
    void CheckInteractively();                                 // the menu item; the platform's UI owns the flow
    bool AutomaticChecks { get; set; }
    event EventHandler<UpdateStatus>? StatusChanged;
}
```

- `MacSparkleUpdates` goes in `StemSplitter.Platform` (macOS). It is registered in `StemSplitterHost` for the app only.
- The CLI and MCP get `NoUpdates("Updates come through the app.")`, because they have no `NSApplication` loop.
- It is started from the App head once Avalonia is up, through a small lifecycle hook, so `App` holds no logic.
- The App adds "Check for Updates…" to the application menu.
- The settings screen gets one "Check automatically" toggle. Sparkle's own alert already offers "Automatically download and install".
- Recommended defaults:
  - `SUEnableAutomaticChecks = true` (no "may we check?" prompt on the second launch), 1-day interval.
  - Automatic downloads left to the user. When on, an update installs on quit and never interrupts a practice session.

### Release Build (`package.sh`, per RID)

1. `make-app.sh` in release mode:
   - Developer ID, `--options runtime --timestamp`, the entitlements above.
   - `Sparkle.framework` (no XPC) in `Contents/Frameworks`.
   - `SUFeedURL` for the RID, `SUPublicEDKey`.
   - A rising `CFBundleVersion` build number. Sparkle compares it; `CFBundleShortVersionString` is shown.
2. Notarize the app (`ditto` zip, `notarytool submit --wait --keychain-profile stem-splitter-notary`), then staple and validate.
3. Lay out the DMG (`make-dmg.sh`), sign it, notarize it, staple it. Then check with `spctl` on the mounted copy.
4. `sign_update --account stem-splitter <dmg>`. Write the item into `appcast-<rid>.xml` (version, `minimumSystemVersion` 14.2, notes, enclosure). Run the hash, signature and size check.
5. Upload the versioned DMGs, then the appcasts last. Purge Cloudflare.

The same Mac builds both RIDs: the shims and .NET cross-compile, and Sparkle's framework is universal (2.9 MB).

## Risks and Concerns

- **Live capture and Core ML under the hardened runtime are unverified.** The spike's app only proved .NET and Avalonia start with `allow-jit`.
  - The real bundle loads three shims, uses Core Audio process taps and records the microphone.
  - The first implementation step: build the real app hardened and Developer ID signed, then run the slow and hardware lanes against it.
- **Quitting mid-session.** "Install and Relaunch" quits the app through the normal path, so a running live session must tear down its tap there. That's the existing quit path; it's worth one hardware-lane check. A left-behind muting tap is the bad case.
- **Dev builds and tester builds share a bundle id** and will keep taking the permission grants from each other (question 3). Decide before the first tester build.
- **`make-app.sh` signs in `find` order** (question 3). It works today by luck, and `package.sh` should sign dylibs first.
- **Cloudflare caching** of the appcast and DMG (LymeScribe's truncated-download incident). Purge every release, and keep the DMG as the enclosure.
- **Model weights stay outside the update.** Sparkle updates the app, not the user-converted model, so nothing changes there. Testers still need a model, which is the open question in `RESUME.md`.
- **Sparkle's tarball is a binary dependency, not a NuGet package.** Pin the version and SHA-256 in the fetch script, add Sparkle (MIT) to `THIRD-PARTY-NOTICES.md`, and never commit the framework.
- **Intel end to end.** The x64 spike ran under Rosetta, not on an Intel Mac. The iMac should do one real update before testers do.

## Effort Estimate

About 4 to 5 days of agent work, plus a few owner steps:

| Piece | Effort |
|---|---|
| Production shim plus the Sparkle fetch script (pinned hash), cross-built | 0.5 day |
| `IUpdateService` reshape, `MacSparkleUpdates`, registration, menu item, toggle, tests with a fake | 1 day |
| `make-app.sh`: Sparkle embed, hardened runtime, entitlements, plist keys, build number, sign order, dev bundle id | 0.5 day |
| `package.sh`: notarize, DMG, `sign_update`, two appcasts, release checks (from LymeScribe) | 1 day |
| Real app hardened: slow and hardware lanes, capture, Intel build on the iMac | 0.5 to 1 day |
| Hosting (`iadev.net/stem-splitter/`, `web.config`), first release, a real N to N+1 on a second Mac | 0.5 day |

**Owner steps:**

- Create the notary profile.
- Run `generate_keys --account stem-splitter` and back up the key.
- Set up the IIS folder and the Cloudflare purge.
- Re-grant the microphone and capture permissions once on the Mac Studio after moving to Developer ID.
