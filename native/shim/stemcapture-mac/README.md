# libstemcapture (macOS capture)

Core Audio process taps behind a flat C ABI (`sc_*`), for `StemSplitter.Platform`'s `MacCaptureProvider`. The design is the one
M15 recommended (`docs/live-capture-results.md`, "Capture spike (M15)"); the probe it grew from is in `native/spikes/capture/probe/`.

```bash
native/shim/stemcapture-mac/build.sh          # libstemcapture.dylib into StemSplitter.Platform/runtimes/osx-arm64/native/, and tapctl
```

Both outputs are gitignored. `native/gate.sh` builds the shim on every run (a no-op when it is up to date), and
`native/build/make-app.sh` copies the library into the app bundle.

## What it does

| Call | Notes |
|---|---|
| `sc_list_processes` | Core Audio process objects with pid, owner, output state, and the app each belongs to (the owning `.app` found from the executable's path, so a browser's helpers group under the browser; WebKit's helpers under the app that launched them). |
| `sc_list_apps` | The user's running apps whether or not they have opened audio (each outermost `.app` bundle's own executable; agents, background-only apps and system services left out), with the same app ids as `sc_list_processes`, so an idle app can be picked. |
| `sc_watch_create`, `sc_watch_pids`, `sc_watch_poll`, `sc_watch_destroy` | With no tap: a listener on the process list and exit sources on the chosen app's processes, read as flags. How a capture waits for an idle app to open audio, and notices it quitting. |
| `sc_app_icon` | An app's icon (the running app's, else the installed bundle's) drawn into premultiplied BGRA pixels, for the Live audio drawer. Links AppKit for `NSWorkspace` and `NSRunningApplication`; needs no run loop. |
| `sc_default_output_rate` | The rate a tap made later will run at, so a capture that starts by waiting gets the right format. |
| `sc_tap_create(global, objects, n, mute, ...)` | A **private** tap and a private aggregate device. `mute` means `CATapMutedWhenTapped`. Never blocks. Always stereo. |
| `sc_tap_start` | Blocks while the permission prompt is up (up to about 90 s). Call it from a worker thread, never the UI thread. |
| `sc_tap_set_processes` | Retargets a running tap with no rebuild: the tapped processes of an app tap, the excluded ones of a whole-system tap. |
| `sc_tap_read`, `sc_tap_stats` | Lock-free ring filled by the IO callback; counters including when the last non-zero sample arrived. |
| `sc_tap_poll_event` | Default output changed, tap format changed, aggregate dead or re-rated, process list changed. |
| `sc_tap_destroy` | Destroys the aggregate device and the tap (this releases the mute). Safe while `sc_tap_start` is blocked on another thread. |
| `sc_tcc_system_audio`, `sc_mic_status`, `sc_mic_request` | Permission state. System audio has no public check: the private `TCCAccessPreflight` is read, loaded at run time, and the process caches its answer. The microphone uses AVFoundation. |
| `sc_reap`, `sc_count_public_taps` | Destroys public taps named `net.iadev.stem-splitter capture <pid>` whose creator is dead. Private taps need none. |

## Why a crash cannot leave the Mac silent

The tap is private (it dies with its creator) and mutes only while it is read (`CATapMutedWhenTapped`), so a crash or a
`SIGKILL` stops the muting at once. A public `CATapMuted` tap did not: it muted every app on the Mac until another process
destroyed it (M15). `tapctl list` shows public taps; `tapctl reap net.iadev` destroys them. `native/gate.sh hardware` runs
`tapctl reap net.iadev` before and after the capture tests.

## Permissions

The grant belongs to the bundle id `net.iadev.stem-splitter`, so a real capture only works from `Stem Splitter.app` started
with `open`. A terminal or a test process would raise (or inherit) the prompt for itself.
