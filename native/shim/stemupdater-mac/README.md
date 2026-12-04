# stemupdater-mac

The app's updater library: a small C ABI over [Sparkle 2](https://sparkle-project.org), written in Swift. `StemSplitter.Platform` (`Mac/Updates/StemUpdaterNative.cs`) P/Invokes it. It is the production form of the updater spike's shim (`native/spikes/sparkle/shim/`); `docs/updater-spike.md` has the findings and the reasons. Sparkle's standard UI (`SPUStandardUpdaterController`) runs beside Avalonia, created in code once Avalonia has started `NSApplication`.

## What it does

| Function | What it is |
|---|---|
| `ssu_abi_version` | The ABI number (1). The C# side refuses a library that does not match, with the command to rebuild it. |
| `ssu_start(feedUrlOrNull, flags, cb, err, errLen)` | Creates and starts the updater on the main queue. A null feed uses `SUFeedURL` from Info.plist. Returns 0 when queued; a second start fails at once; Sparkle's own failure arrives as an `aborted` event. Flag 1 (install immediately) is for automated update tests only. |
| `ssu_check_for_updates` | "Check for Updates…": Sparkle's windows do the rest. |
| `ssu_check_in_background` | A quiet check Sparkle drives (UI only when an update is found). |
| `ssu_probe` | No UI at all (`checkForUpdateInformation`): answers through the callback. |
| `ssu_can_check` | Whether a user check can start now (false before the start and during a check). |
| `ssu_set/get_automatic_checks`, `ssu_set/get_automatic_downloads` | Sparkle's two settings, kept in the app's user defaults. Silent download needs automatic checks on too. A value set before the start is applied at the start. |

Callback events, `(kind, utf8 text or null)`: 1 found (version), 2 none (reason), 3 aborted (error), 4 will install (version), 5 will relaunch, 6 cycle finished (error, if any), 7 downloaded (version).

**Threads:** every function may be called from any thread. Work that touches Sparkle hops to the main queue itself (`DispatchQueue.main.async`, or directly when already there), so nothing ever waits on the main thread. Getters answer from a mirror that the main thread keeps current through KVO. Events arrive on the main thread. The command functions return 1 before `ssu_start`.

The spike's window-listing and button-clicking calls are not here: they stay in the spike.

## Building

```bash
native/shim/stemupdater-mac/build.sh            # this Mac's architecture; incremental
native/shim/stemupdater-mac/build.sh osx-x64    # Intel, cross-compiled
native/shim/stemupdater-mac/build.sh --force    # rebuild anyway
```

`swiftc` from the Xcode command line tools, no admin rights. The script first runs `native/build/fetch-sparkle.sh`, which downloads Sparkle's release tarball once (pinned version and SHA-256, fails on a mismatch) into `native/artifacts/sparkle/<version>/` and needs no network afterwards. The library goes to `build/<rid>/libstemupdater.dylib` (gitignored). It links `@rpath/Sparkle.framework` with the rpath `@executable_path/../Frameworks`, so it loads only inside an app bundle that carries `Sparkle.framework` in `Contents/Frameworks` (the test host loads Sparkle by path first). `native/gate.sh fast` builds it for both RIDs. On Linux or Windows the script prints why it skipped and exits 0.

The library, the framework and the tarball are never committed. Sparkle is MIT (`THIRD-PARTY-NOTICES.md`).
