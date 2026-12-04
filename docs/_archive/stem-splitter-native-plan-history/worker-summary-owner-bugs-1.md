# Worker Summary: Owner Bugs, Round 1

**Status:** done. Commit `946c97f` on `develop` (not pushed).

**Started:** 2026-12-02 01:13 EST. **Ended:** 01:47 EST.

## Bug 3: fader lag (root cause found and fixed)

**Cause:** every fader move sent a `stem.gain` command without waiting, and every player change posted a full snapshot `Apply` to the UI thread. That `Apply` wrote the player's gain back into the strip. While a move was still in flight, the player's gain was older than the fader's, so the cap jumped back under the pointer until the next move. That is the visible trailing. The master and input faders had the same path.

**Fix:**

- `ViewModels/Commands/LatestValueSender.cs`: one command in flight, then only the latest value, at most once every 25 ms. The last value is always sent.
- Strip, master and input view models send gain through it, and ignore the player's gain while a send is pending.
- `FaderControl`: while the cap is held, it follows only the pointer. A value changed from outside during the drag is taken up when the cap is released.

## Bug 1: device dropdowns show nothing (not reproduced; selectors rebuilt and hardened)

**Root cause not confirmed.** I built a separate bundle and injected real `NSEvent` clicks in-process, so the owner's cursor was never moved. I tried the real host and the mock, with the window active and inactive, clicking the centre, the text, the chevron, and dragging 3 px and 8 px. Every time, the native popup opened, drew all devices and stayed open (log: `scratchpad/owner-bugs-1/run*/probe.txt`).

Two things were wrong and are fixed:

- **Esc with a list open** closed the settings sheet as well as the list. Number keys pressed with the list open muted strips. The window's key handler only checked whether the focused element was the `ComboBox`, but focus sits on the item inside the list.
- **The look:** Fluent's default control was used.

**Fix:**

- Own `ComboBox` and `ComboBoxItem` themes in `Theme/Controls.axaml`:
  - Closed: a recessed well with a chevron key that turns when the list opens.
  - Open: a drawer-style list with 40 px rows and a green lamp on the chosen row.
- The list draws in the window's overlay layer, not a separate OS window. This removes the native-popup paths (display and Space placement, window ordering, activation) that I could not test with the owner's real mouse.
- A selector inside a flyout takes the class `inpopup` and keeps a native list, because a flyout has no window overlay. Only the mock switches use this.
- Checked in a real window on the fixcheck bundle: the list opens in the window, picking a device saves it, and clicking outside closes the list.

## Bug 2: quit on first drop (not reproduced; root cause not confirmed)

**Evidence:**

- Unhandled managed exceptions from this app do produce `.ips` reports. There are two from Dec 1 19:36 in `~/Library/Logs/DiagnosticReports/Retired`.
- The owner's quit left none, which points to a signal or a clean exit rather than an exception.
- **Strong candidate, not in my files:** M20 part B's `AppBundle.StartAsync` (`CaptureHardwareTests.cs`) finds its app with `pgrep -f "Stem Splitter.app/Contents/MacOS/StemSplitter.App"` and takes the first new pid. Later it sends that pid SIGTERM.
  - If the owner starts the same bundle while a test is starting, the test can take the owner's pid and quit their app cleanly, with no report.
  - Two copies from that bundle were running at 01:17 (the owner's, pid 61186, and a test's).
  - The bundle was also rebuilt at 01:08:56 while the owner's copy was running from it.
  - Recommend matching on the test's own `STEM_DATA_DIR`, or the pid `open` reports, instead.

**Hardening:**

- **Crash log** `<data>/logs/crash.log` (`App/CrashLog.cs`, path in `native/README.md`). It records:
  - UI-thread exceptions. These are also shown in the alert bar, and the app keeps running.
  - Exceptions on other threads.
  - Tasks that failed with nothing waiting for them.
  - The event loop stopping on an exception.
  - SIGTERM, SIGINT, SIGQUIT and SIGHUP. Checked on the real bundle: `kill -TERM` wrote "Asked to quit by SIGTERM".
- **Drop handler:** reading a dropped item that throws is caught, shown in one sentence, and logged. Drop and seek tasks now report their failures.
- **First-load path:** `StatusViewModel` indexed an empty chunk list for a track whose flags had not arrived yet (status Ready, Paused or Playing). That is an `ArgumentOutOfRange` on the UI thread, which would have ended the app.
- The waveform and rewind-bar clamps could invert on a bar narrower than the hover readout, which throws during render.

## Tests added

All new tests fail before the fix, except where noted.

- `ViewModels.Tests/FaderSendTests.cs`:
  - Coalescing.
  - Spacing between sends (does not fail before; there was no sender).
  - The player's older gain does not pull a strip back.
  - The player's gain is shown again once idle.
  - Master and input hold their value the same way.
  - Empty chunk list.
- `App.Tests/InteractionTests.A_held_fader_cap_stays_under_the_pointer_when_an_older_gain_arrives`.
- `App.Tests/SelectorAndDropTests.cs`:
  - Output selector opens the app's list and saves a pick (the theme assertions fail before).
  - Esc and digits with a list open.
  - Input strip selector.
  - Unreadable drop.
  - Good drop after a bad one.
- `App.Tests/CrashLogTests.cs`: what an entry contains, de-duplication, never throws, an unobserved task is written down.

## Gate

`native/gate.sh fast` was green in 30 s under the merge lock: 1065 .NET tests passed and 0 failed, plus the Python and JS lane (46 JS tests passed).

## Other changes

- `make-app.sh` accepts `STEM_APP_DIR`, which builds a second bundle with its own publish folder. The fixcheck bundle is `native/artifacts/fixcheck/Stem Splitter.app`.
- `MainWindowViewModel` and the strip view models take an optional `gainInterval`. Synchronous tests pass zero.
- `CrashLog` lives in the App head, because Core is outside my files. It could move to Core later.

## How the owner checks each fix (after M21 part B rebuilds the bundle)

1. **Faders:** drag any fader, master or input quickly while playing. The cap stays under the pointer, with no trailing or jumping back.
2. **Selectors:** open Settings and click Output, then Input. A dark list opens in place with a green lamp on the current device, and picking one changes it. Press Esc with a list open: the list closes and Settings stays. The input strip's selector behaves the same.
3. **Crash:** if the app ever quits unexpectedly, open `~/Library/Application Support/stem-splitter/logs/crash.log`.
   - An exception entry gives the cause.
   - "Asked to quit by SIGTERM" means another program ended it.
   - No entry means a normal quit or a SIGKILL.
