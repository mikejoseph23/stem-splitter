// libstemupdater (spike): a small C ABI over Sparkle 2, for an Avalonia app that owns NSApplication.
//
// The spike's answer to "can Sparkle run inside Avalonia": Sparkle's standard UI (SPUStandardUpdaterController) is
// created programmatically on the main thread after Avalonia has started NSApplication. Avalonia's UI thread on macOS
// is the main thread, so C# calls every function here from Dispatcher.UIThread.
//
// Build: native/spikes/sparkle/build.sh. Not production code: the debug functions at the bottom (window listing and
// clicking a button by title) exist only so the spike can drive Sparkle's own windows without a person.
//
// Every function that can fail writes one readable sentence into err (NUL-terminated, at most errLen bytes) and
// returns non-zero.

import AppKit
import AVFoundation
import Foundation
import Sparkle

private let abiVersion: Int32 = 1

/// Events sent to C#. The text is UTF-8 and valid only for the duration of the call.
public typealias SsuEventCallback = @convention(c) (Int32, UnsafePointer<CChar>?) -> Void

private enum Event: Int32 {
    case foundUpdate = 1      // text: display version
    case noUpdate = 2         // text: reason, if any
    case aborted = 3          // text: error
    case willInstall = 4      // text: display version
    case willRelaunch = 5
    case finishedCycle = 6    // text: error, if any
    case downloaded = 7       // text: display version
}

/// Options for ssu_start.
private struct StartFlags: OptionSet {
    let rawValue: Int32
    /// Spike only: download updates silently and install them at once (immediateInstallationBlock), then relaunch.
    static let installImmediately = StartFlags(rawValue: 1)
}

private final class Bridge: NSObject, SPUUpdaterDelegate {
    var callback: SsuEventCallback?
    var feedURL: String?
    var flags: StartFlags = []
    var controller: SPUStandardUpdaterController?

    func emit(_ event: Event, _ text: String? = nil) {
        guard let callback else { return }
        if let text { text.withCString { callback(event.rawValue, $0) } } else { callback(event.rawValue, nil) }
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

private func fail(_ message: String, _ err: UnsafeMutablePointer<CChar>?, _ errLen: Int32) {
    guard let err, errLen > 0 else { return }
    let bytes = Array(message.utf8.prefix(Int(errLen) - 1))
    for (i, b) in bytes.enumerated() { err[i] = CChar(bitPattern: b) }
    err[bytes.count] = 0
}

@_cdecl("ssu_abi_version")
public func ssu_abi_version() -> Int32 { abiVersion }

/// Creates and starts the updater. Main thread only, after NSApplication has started (Avalonia's
/// OnFrameworkInitializationCompleted or later). feedUrl may be null to use SUFeedURL from Info.plist.
@_cdecl("ssu_start")
public func ssu_start(_ feedUrl: UnsafePointer<CChar>?, _ flags: Int32, _ callback: SsuEventCallback?,
                      _ err: UnsafeMutablePointer<CChar>?, _ errLen: Int32) -> Int32 {
    guard Thread.isMainThread else {
        fail("The updater must be started on the main thread.", err, errLen)
        return 1
    }
    guard bridge.controller == nil else {
        fail("The updater has already been started.", err, errLen)
        return 2
    }
    bridge.callback = callback
    bridge.feedURL = feedUrl.map { String(cString: $0) }
    bridge.flags = StartFlags(rawValue: flags)
    let controller = SPUStandardUpdaterController(startingUpdater: false, updaterDelegate: bridge, userDriverDelegate: nil)
    do {
        try controller.updater.start()
    } catch {
        fail("Sparkle could not start: \(error.localizedDescription)", err, errLen)
        return 3
    }
    if bridge.flags.contains(.installImmediately) {
        // Sparkle downloads silently only when automatic checks are on as well (found by the spike: with checks off,
        // a background check that finds an update shows the standard alert instead).
        controller.updater.automaticallyChecksForUpdates = true
        controller.updater.automaticallyDownloadsUpdates = true
    }
    bridge.controller = controller
    return 0
}

/// "Check for Updates…": Sparkle's own windows show progress, the release notes and the install button.
@_cdecl("ssu_check_for_updates")
public func ssu_check_for_updates() -> Int32 {
    guard Thread.isMainThread, let c = bridge.controller else { return 1 }
    c.checkForUpdates(nil)
    return 0
}

/// A quiet check: Sparkle shows UI only when an update is found (or downloads it, when automatic downloads are on).
@_cdecl("ssu_check_in_background")
public func ssu_check_in_background() -> Int32 {
    guard Thread.isMainThread, let c = bridge.controller else { return 1 }
    c.updater.checkForUpdatesInBackground()
    return 0
}

/// Whether a user-initiated check can start now (false while one is running). Binds to the menu item's enabled state.
@_cdecl("ssu_can_check")
public func ssu_can_check() -> Int32 {
    guard let c = bridge.controller else { return 0 }
    return c.updater.canCheckForUpdates ? 1 : 0
}

@_cdecl("ssu_set_automatic_checks")
public func ssu_set_automatic_checks(_ on: Int32) {
    bridge.controller?.updater.automaticallyChecksForUpdates = on != 0
}

@_cdecl("ssu_get_automatic_checks")
public func ssu_get_automatic_checks() -> Int32 {
    (bridge.controller?.updater.automaticallyChecksForUpdates ?? false) ? 1 : 0
}

// MARK: - Spike only: drive Sparkle's windows without a person

/// Writes "class|title|visible" lines for every window and every button title into buf.
@_cdecl("ssu_debug_windows")
public func ssu_debug_windows(_ buf: UnsafeMutablePointer<CChar>?, _ len: Int32) {
    var lines: [String] = []
    for w in NSApp.windows {
        var buttons: [NSButton] = []
        collectButtons(w.contentView, into: &buttons)
        lines.append("\(type(of: w))|\(w.title)|\(w.isVisible ? "visible" : "hidden")|buttons=\(buttons.map { $0.title }.joined(separator: ","))")
    }
    fail(lines.joined(separator: "\n"), buf, len)
}

/// Clicks the first visible button with this title in any window. Returns 0 when one was clicked.
@_cdecl("ssu_debug_click")
public func ssu_debug_click(_ title: UnsafePointer<CChar>) -> Int32 {
    let wanted = String(cString: title)
    for w in NSApp.windows where w.isVisible {
        var buttons: [NSButton] = []
        collectButtons(w.contentView, into: &buttons)
        if let b = buttons.first(where: { $0.title == wanted && $0.isEnabled }) {
            b.performClick(nil)
            return 0
        }
    }
    return 1
}

/// A string from the main bundle's Info.plist (the spike keeps its log path there, so a relaunched copy finds it).
@_cdecl("ssu_debug_bundle_string")
public func ssu_debug_bundle_string(_ key: UnsafePointer<CChar>, _ buf: UnsafeMutablePointer<CChar>?, _ len: Int32) -> Int32 {
    guard let value = Bundle.main.object(forInfoDictionaryKey: String(cString: key)) as? String else { return 1 }
    fail(value, buf, len)
    return 0
}

/// The microphone permission as macOS reports it, without asking: 0 not determined, 1 restricted, 2 denied,
/// 3 authorized. Used to check a grant survives an update.
@_cdecl("ssu_debug_mic_status")
public func ssu_debug_mic_status() -> Int32 {
    Int32(AVCaptureDevice.authorizationStatus(for: .audio).rawValue)
}

private func collectButtons(_ view: NSView?, into out: inout [NSButton]) {
    guard let view else { return }
    if let b = view as? NSButton, !b.title.isEmpty { out.append(b) }
    for v in view.subviews { collectButtons(v, into: &out) }
}
