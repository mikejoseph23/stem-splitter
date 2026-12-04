// libstemupdater: a small C ABI over Sparkle 2, for the Avalonia app, which owns NSApplication.
//
// The production form of the updater spike's shim (native/spikes/sparkle/shim/StemUpdater.swift; docs/updater-spike.md).
// Sparkle's standard UI (SPUStandardUpdaterController) is created in code once Avalonia has started NSApplication.
//
// Threads: every function can be called from any thread. Work that touches Sparkle hops to the main queue itself
// (DispatchQueue.main.async, or directly when already on the main thread), so a caller never blocks on the main
// thread. The getters answer from a mirror that the main thread keeps current (Sparkle's properties are KVO
// compliant), so they never wait either. Events reach the callback on the main thread.
//
// Errors: a function that can fail at once writes one readable sentence into err (NUL-terminated, at most errLen bytes)
// and returns non-zero. A failure that happens later, on the main queue, arrives as an `aborted` event.
//
// Build: native/shim/stemupdater-mac/build.sh <rid>. Bump abiVersion here and StemUpdaterNative.AbiVersion in
// StemSplitter.Platform together whenever a signature, an event number or a flag changes.

import AppKit
import Foundation
import Sparkle

private let abiVersion: Int32 = 1

/// Events sent to C#: (kind, text). The text is UTF-8, may be null, and is valid only for the duration of the call.
public typealias SsuEventCallback = @convention(c) (Int32, UnsafePointer<CChar>?) -> Void

private enum Event: Int32 {
    case foundUpdate = 1      // text: display version
    case noUpdate = 2         // text: reason, if any
    case aborted = 3          // text: error (also: the updater could not start)
    case willInstall = 4      // text: display version
    case willRelaunch = 5
    case finishedCycle = 6    // text: error, if any
    case downloaded = 7       // text: display version
}

/// Options for ssu_start.
private struct StartFlags: OptionSet {
    let rawValue: Int32
    /// For automated update tests: download silently and install at once (immediateInstallationBlock), then relaunch.
    /// The app never sets it: there an automatic download installs on quit, so a practice session is not interrupted.
    static let installImmediately = StartFlags(rawValue: 1)
}

/// What the getters answer with, kept current by the main thread. Guarded by a lock, because getters run on any thread.
private final class Mirror {
    private let lock = NSLock()
    private var _started = false
    private var _canCheck = false
    private var _automaticChecks = false
    private var _automaticDownloads = false

    func read<T>(_ body: (Mirror) -> T) -> T { lock.lock(); defer { lock.unlock() }; return body(self) }
    func write(_ body: (Mirror) -> Void) { lock.lock(); body(self); lock.unlock() }

    var started: Bool { get { _started } set { _started = newValue } }
    var canCheck: Bool { get { _canCheck } set { _canCheck = newValue } }
    var automaticChecks: Bool { get { _automaticChecks } set { _automaticChecks = newValue } }
    var automaticDownloads: Bool { get { _automaticDownloads } set { _automaticDownloads = newValue } }
}

private final class Bridge: NSObject, SPUUpdaterDelegate {
    var callback: SsuEventCallback?
    var feedURL: String?
    var flags: StartFlags = []
    var controller: SPUStandardUpdaterController?
    var observations: [NSKeyValueObservation] = []
    /// Settings made before the updater exists (main thread only), applied once it has started.
    var pendingAutomaticChecks: Bool?
    var pendingAutomaticDownloads: Bool?
    let mirror = Mirror()

    func emit(_ event: Event, _ text: String? = nil) {
        guard let callback else { return }
        if let text { text.withCString { callback(event.rawValue, $0) } } else { callback(event.rawValue, nil) }
    }

    /// Main thread only: copies Sparkle's state into the mirror.
    func refreshMirror() {
        guard let updater = controller?.updater else { return }
        let canCheck = updater.canCheckForUpdates
        let checks = updater.automaticallyChecksForUpdates
        let downloads = updater.automaticallyDownloadsUpdates
        mirror.write { $0.canCheck = canCheck; $0.automaticChecks = checks; $0.automaticDownloads = downloads }
    }

    // The feed can come from C# (per architecture, per channel) instead of SUFeedURL in Info.plist.
    func feedURLString(for updater: SPUUpdater) -> String? { feedURL }

    func updater(_ updater: SPUUpdater, didFindValidUpdate item: SUAppcastItem) {
        emit(.foundUpdate, item.displayVersionString)
    }

    func updaterDidNotFindUpdate(_ updater: SPUUpdater, error: Error) {
        let reason = (error as NSError).userInfo[SPUNoUpdateFoundReasonKey].map { "\($0)" } ?? error.localizedDescription
        emit(.noUpdate, reason)
    }

    func updater(_ updater: SPUUpdater, didDownloadUpdate item: SUAppcastItem) {
        emit(.downloaded, item.displayVersionString)
    }

    func updater(_ updater: SPUUpdater, didAbortWithError error: Error) {
        emit(.aborted, error.localizedDescription)
    }

    func updater(_ updater: SPUUpdater, willInstallUpdate item: SUAppcastItem) {
        emit(.willInstall, item.displayVersionString)
    }

    func updater(_ updater: SPUUpdater, willInstallUpdateOnQuit item: SUAppcastItem,
                 immediateInstallationBlock immediateInstallHandler: @escaping () -> Void) -> Bool {
        guard flags.contains(.installImmediately) else { return false }
        immediateInstallHandler()
        return true
    }

    func updaterWillRelaunchApplication(_ updater: SPUUpdater) {
        emit(.willRelaunch)
    }

    func updater(_ updater: SPUUpdater, didFinishUpdateCycleFor updateCheck: SPUUpdateCheck, error: Error?) {
        emit(.finishedCycle, error?.localizedDescription)
    }
}

private let bridge = Bridge()

/// Runs body on the main thread: at once when already there, else queued (never waited for).
private func onMain(_ body: @escaping () -> Void) {
    if Thread.isMainThread { body() } else { DispatchQueue.main.async(execute: body) }
}

private func fail(_ message: String, _ err: UnsafeMutablePointer<CChar>?, _ errLen: Int32) {
    guard let err, errLen > 0 else { return }
    let bytes = Array(message.utf8.prefix(Int(errLen) - 1))
    for (i, b) in bytes.enumerated() { err[i] = CChar(bitPattern: b) }
    err[bytes.count] = 0
}

@_cdecl("ssu_abi_version")
public func ssu_abi_version() -> Int32 { abiVersion }

/// Creates and starts the updater on the main queue. Call once, after NSApplication has started (Avalonia's
/// OnFrameworkInitializationCompleted or later). feedUrl may be null to use SUFeedURL from Info.plist. The callback must
/// stay alive for the life of the process (C# keeps its delegate in a static or a long-lived field). Returns 0 when the
/// start was queued; Sparkle's own failure to start arrives as an `aborted` event.
@_cdecl("ssu_start")
public func ssu_start(_ feedUrl: UnsafePointer<CChar>?, _ flags: Int32, _ callback: SsuEventCallback?,
                      _ err: UnsafeMutablePointer<CChar>?, _ errLen: Int32) -> Int32 {
    let alreadyStarted = bridge.mirror.read { m -> Bool in
        if m.started { return true }
        m.started = true
        return false
    }
    if alreadyStarted {
        fail("The updater has already been started.", err, errLen)
        return 2
    }
    let feed = feedUrl.map { String(cString: $0) }
    let startFlags = StartFlags(rawValue: flags)
    onMain {
        bridge.callback = callback
        bridge.feedURL = feed
        bridge.flags = startFlags
        let controller = SPUStandardUpdaterController(startingUpdater: false, updaterDelegate: bridge, userDriverDelegate: nil)
        bridge.controller = controller
        do {
            try controller.updater.start()
        } catch {
            bridge.controller = nil
            bridge.mirror.write { $0.started = false }   // so a later ssu_start may try again
            bridge.emit(.aborted, "Sparkle could not start: \(error.localizedDescription)")
            return
        }
        if let value = bridge.pendingAutomaticChecks { controller.updater.automaticallyChecksForUpdates = value }
        if let value = bridge.pendingAutomaticDownloads { controller.updater.automaticallyDownloadsUpdates = value }
        bridge.pendingAutomaticChecks = nil
        bridge.pendingAutomaticDownloads = nil
        if startFlags.contains(.installImmediately) {
            // Sparkle downloads silently only when automatic checks are on as well (found by the spike: with checks off,
            // a background check that finds an update shows the standard alert instead).
            controller.updater.automaticallyChecksForUpdates = true
            controller.updater.automaticallyDownloadsUpdates = true
        }
        let updater = controller.updater
        bridge.observations = [
            updater.observe(\.canCheckForUpdates) { _, _ in bridge.refreshMirror() },
            updater.observe(\.automaticallyChecksForUpdates) { _, _ in bridge.refreshMirror() },
            updater.observe(\.automaticallyDownloadsUpdates) { _, _ in bridge.refreshMirror() },
        ]
        bridge.refreshMirror()
    }
    return 0
}

/// "Check for Updates…": Sparkle's own windows show progress, the release notes and the install button.
/// Returns 1 when the updater has not been started.
@_cdecl("ssu_check_for_updates")
public func ssu_check_for_updates() -> Int32 {
    guard bridge.mirror.read({ $0.started }) else { return 1 }
    onMain { bridge.controller?.checkForUpdates(nil) }
    return 0
}

/// A quiet check that Sparkle drives: UI only when an update is found (or a silent download, when automatic downloads
/// are on). Returns 1 when the updater has not been started.
@_cdecl("ssu_check_in_background")
public func ssu_check_in_background() -> Int32 {
    guard bridge.mirror.read({ $0.started }) else { return 1 }
    onMain { bridge.controller?.updater.checkForUpdatesInBackground() }
    return 0
}

/// A probe with no UI at all (SPUUpdater.checkForUpdateInformation): answers through the callback with `foundUpdate`
/// or `noUpdate`, then `finishedCycle`. Never downloads or installs. Returns 1 when the updater has not been started.
@_cdecl("ssu_probe")
public func ssu_probe() -> Int32 {
    guard bridge.mirror.read({ $0.started }) else { return 1 }
    onMain { bridge.controller?.updater.checkForUpdateInformation() }
    return 0
}

/// Whether a user-initiated check can start now (false before the start and while a check is running). Binds to the
/// menu item's enabled state.
@_cdecl("ssu_can_check")
public func ssu_can_check() -> Int32 {
    bridge.mirror.read { $0.canCheck } ? 1 : 0
}

/// Sparkle keeps this in the app's user defaults (SUEnableAutomaticChecks), so it survives a restart. A value set before
/// the start is applied when the updater starts.
@_cdecl("ssu_set_automatic_checks")
public func ssu_set_automatic_checks(_ on: Int32) {
    let value = on != 0
    bridge.mirror.write { $0.automaticChecks = value }
    onMain {
        if let updater = bridge.controller?.updater { updater.automaticallyChecksForUpdates = value }
        else { bridge.pendingAutomaticChecks = value }
    }
}

@_cdecl("ssu_get_automatic_checks")
public func ssu_get_automatic_checks() -> Int32 {
    bridge.mirror.read { $0.automaticChecks } ? 1 : 0
}

/// Silent downloads (SUAutomaticallyUpdate). Takes effect only while automatic checks are on as well.
@_cdecl("ssu_set_automatic_downloads")
public func ssu_set_automatic_downloads(_ on: Int32) {
    let value = on != 0
    bridge.mirror.write { $0.automaticDownloads = value }
    onMain {
        if let updater = bridge.controller?.updater { updater.automaticallyDownloadsUpdates = value }
        else { bridge.pendingAutomaticDownloads = value }
    }
}

@_cdecl("ssu_get_automatic_downloads")
public func ssu_get_automatic_downloads() -> Int32 {
    bridge.mirror.read { $0.automaticDownloads } ? 1 : 0
}
