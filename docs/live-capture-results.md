# Live Capture Results

Measurements and evaluations for live capture on the Mac Studio (Apple M3 Ultra, macOS 27.2.1). Nothing here has been measured on any other machine.

## Capture spike (M15)

Run on 2026-12-02 (UTC) on the owner's non-admin account. The probe and the scripts are in `native/spikes/capture/` (see its README). **The gate passes.** A third listening session settled whole-system silencing and crash cleanup by ear. Not tested, and left for the M21 sign-off: changing the output device, a denied permission, and the prompts' exact wording.

### Gate result

| Gate part | Result |
|---|---|
| One app (afplay) into .NET, correct audio | **Pass.** Exactly -20.00 dBFS, 440 Hz, no gaps (below). |
| One app, original silenced (owner listening) | **Pass.** Silent while tapped, back after a normal stop. |
| Whole system into .NET, correct audio, own playback excluded | **Pass.** The source arrives at -20 dBFS; the probe's own 660 Hz beeps are absent (-127.5 dB). They are present (-50 dB) when not excluded. |
| Whole system, original silenced (owner listening) | **Pass** (session 3, no leftover taps beforehand). With `CATapMuted` and the probe beeping: "beeps only". The tone came back after a normal stop. `CATapMutedWhenTapped` also silenced it while read. The capture held the tone at -20 dBFS with no gaps and no beeps. |
| Non-admin account | **Pass.** The owner approved both prompts without a password. |
| Safe on a crash | **Pass with the recommended settings.** A `CATapMutedWhenTapped` tap left by a killed probe (app or whole system) stops muting, and a private `CATapMuted` tap goes away with its creator. A public `CATapMuted` tap keeps muting after a kill (in session 1 a whole-system one muted every app on the Mac) until any other process destroys it. |

### What works, with the exact calls

1. `CATapDescription`. Either `initStereoMixdownOfProcesses:` (one app, Core Audio process objects) or `initStereoGlobalTapButExcludeProcesses:` (the whole system, with our own process object in the list). Set `muteBehavior`, `privateTap = NO`, and a name.
2. `AudioHardwareCreateProcessTap(desc, &tapID)`: about 7 ms. It works before any permission is granted. `kAudioTapPropertyFormat` and `kAudioTapPropertyUID` can be read at once.
3. `AudioHardwareCreateAggregateDevice` with:
   - `kAudioAggregateDeviceIsPrivateKey = YES`, `IsStacked = NO`, `TapAutoStart = YES`
   - `kAudioAggregateDeviceTapListKey = [{ uid: tapUID, drift: YES }]`
   - main sub-device and sub-device list = the default system output's UID.

   About 17 ms. Leaving the sub-device out also worked.
4. `AudioDeviceCreateIOProcID(agg, ioProc)`, then `AudioDeviceStart`. The tap arrives as the aggregate's input: one interleaved buffer.
5. Stop: `AudioDeviceStop`, `AudioDeviceDestroyIOProcID`, `AudioHardwareDestroyAggregateDevice`, `AudioHardwareDestroyProcessTap`. Together about 20 ms.
6. Retargeting a running tap: set `kAudioTapPropertyDescription` to a description with a new `processes` list. It takes effect at once, with no rebuild and no break in the callbacks (tested by following a restarted afplay).

Process lookup: `kAudioHardwarePropertyProcessObjectList`, then per object `kAudioProcessPropertyPID`, `BundleID` and `IsRunningOutput`. A pid only has a process object once it has opened audio. `kAudioHardwarePropertyTranslatePIDToProcessObject` maps a pid to its object.

### Permission

- **Prompt wording:** not captured (the owner clicked Allow before reading it out). The microphone prompt also appeared and was allowed; its wording wasn't captured either.
- **Who can approve:** the non-admin account, alone, with no password.
- **Where it shows in Settings:** Privacy & Security > Screen & System Audio Recording, in the lower section "System Audio Recording Only" ("Allow the applications below to access and record your system audio."). It is not in the screen recording list. A second entry is under Microphone. Both are listed as "Stem Splitter Probe.app", the bundle's file name.
- **When the prompt appears:** not at tap or aggregate creation. While the prompt waited, `AudioDeviceCreateIOProcID` blocked for 60.0 s and then returned `noErr`, and `AudioDeviceStart` blocked for 30.0 s and then returned `noErr`. After that there were **no IO callbacks at all**. Callbacks began in the same process the moment the owner clicked Allow, with no relaunch. So the product must never call these on the UI thread, and must show "waiting for permission" while no callbacks arrive.
- **Rebuilds:** the grant survived four rebuilds signed with the same Apple Development identity and bundle id (new code hashes each time); capture started in about 4 ms with no prompt. A copy of the probe renamed `Stem Splitter.app`, in another folder, was also granted with no prompt. So the real app should inherit the grant. It was not launched (orchestrator rule). Whether Settings would then show one row or two was not checked.
- **Checking the state:** there is no public API. The private `TCCAccessPreflight("kTCCServiceAudioCapture")` (loaded with `dlopen`, read only) returned 2 before the grant and 0 in every process started after it. The granting process itself still read 2, so the value is cached per process. It is a usable hint but private.
- **Denied delivers silence: not verified.** The owner's attempt to switch the permission off did not take effect: the preflight still read 0 and capture still delivered audio. The owner then found that the switch would not turn back on. That is unexplained and should be looked at in the sign-off. Recommended detection: IO started but no callbacks for more than 2 s means waiting for or blocked by permission. Callbacks whose samples are all exactly 0.0 while a tapped process reports `kAudioProcessPropertyIsRunningOutput = 1` for more than 3 s raise `SilenceSuspected` ("the permission may be off, or the source is silent"). Optionally add the private preflight.

### One app: afplay

A 440 Hz, -20 dBFS stereo tone (10 s, after 1.5 s of silence) was tapped by afplay's pid and muted. The capture was peak -20.00 dBFS and RMS -23.01 dBFS on both channels. Frequency by zero crossings was 439.93 Hz. All 989 blocks of 10 ms were between -23.09 and -22.92 dBFS, with no zero runs in the tone, a largest sample step 1.003 times what a clean sine gives, and 0 ring overruns. The tap takes the audio **before the system volume**: the level matches the file whatever the volume is.

### Browser helper processes (Chrome)

A separate Chrome instance (temporary profile, closed afterwards) played a tone. Results:

- The main process has **no** Core Audio process object. Audio comes from one helper, "Google Chrome Helper (Aperitif)", bundle id `com.google.Chrome.helper`. Tapping the helper's pid captured the tone exactly (-40 dBFS).
- Tapping by `bundleIDs` (macOS 26 and later) with `com.google.Chrome` or `com.google.Chrome.helper` started without error but delivered **no IO callbacks**. That held with or without process restore and with or without a sub-device. The same `bundleIDs` tap worked for a simple test app.
- Other users' processes (Fast User Switching) appear in the process list with the same bundle ids.

So the product resolves an app to its process objects itself: bundle id equal to the app's, or starting with the app's id plus ".", owned by the current user. It taps that list and retargets when `kAudioHardwarePropertyProcessObjectList` changes. Safari was not tested (WebKit plays from its own helper processes).

### Whole system

A global tap excluding the probe's own process object, muted. afplay played 440 Hz and the probe played 660 Hz beeps. The capture had 440 Hz at -20 dBFS and no 660 Hz (-127.5 dB). With the probe not excluded, the beeps were captured (-50 dB, beeps at a 30 % duty cycle). Whole-system capture also includes every other app with audio open, other users' sessions included. A muted global tap silenced Windows App audio during the tests.

### Silencing (the owner listening)

**Session 3** started with no public taps (checked with `tapctl list` before each test) and reaped after every kill. Every answer is valid:

| Test | Heard |
|---|---|
| No tap | yes |
| System tap excluding the probe, `CATapMuted`, read, probe beeping | **beeps only** (source silenced, own playback audible) |
| ...after a normal stop | **yes** |
| System tap, `CATapMutedWhenTapped`, read | **no** |
| App tap, `CATapMutedWhenTapped`, probe SIGKILLed (the tap stays listed with mute 2) | **yes**: a leftover muted-when-tapped tap mutes nothing |
| App tap, private, `CATapMuted`, probe SIGKILLed (not in the public list) | **yes**: a private tap does not outlive its creator's mute |
| App tap, public, `CATapMuted`, probe SIGKILLed | **no** (still muted) |
| ...after another process destroyed the tap (`tapctl reap`) | **yes** |
| System tap, `CATapMutedWhenTapped`, probe SIGKILLed (left listed with an empty exclusion list) | **yes** |
| ...after the reap | yes |

**Session 1** played a steady tone from afplay, about a quarter volume.

| Test | Heard | Valid |
|---|---|---|
| No tap | yes | yes |
| App tap, unmuted, read | yes | yes |
| App tap, `CATapMuted`, read | **no** | yes |
| ...after a normal stop and destroy | **yes** | yes |
| App tap, `CATapMuted`, created but not read | **no** | yes |
| App tap, `CATapMutedWhenTapped`, read | **no** | yes |
| ...after a normal stop | **yes** | yes |
| App tap, `CATapMutedWhenTapped`, created but not read | **yes** | yes |
| App tap, muted, probe killed with SIGKILL | **no** (still silent) | yes: the tap outlived the probe |
| System tap excluding the probe, muted, probe beeping | beeps only | own playback not muted: yes. Source silenced: confounded (already muted by the leftover tap) |
| System tap, muted, before and after a kill; system tap muted-when-tapped | no | no (everything was muted by leftover taps) |

`CATapMuted` silences as soon as the tap exists. `CATapMutedWhenTapped` silences only while a client reads the tap, and both release on a normal destroy.

### Taps outlive a killed process (pitfall)

After a SIGKILL, the public tap stayed in `kAudioHardwarePropertyTapList` with its mute on. That held even after the tapped process quit and its process list became empty. The probe's private aggregate device did go away. That held in session 3 as well. The worst case was a global tap whose only excluded process was the dead probe: it was left excluding nothing and **muted every app on the Mac**. That happened to the owner's machine for about two minutes. Any other process can destroy such a tap with `AudioHardwareDestroyProcessTap`, with no permission needed (`native/spikes/capture/probe/tapctl.m`, `tapctl reap`). After the reap the owner heard the source again (session 3). A private tap is invisible to other processes, and a killed creator's private `CATapMuted` tap stopped muting at once. A leftover `CATapMutedWhenTapped` tap, public, app or whole system, stays listed but mutes nothing, because nothing reads it.

### Format and device change

On the Mac Studio Speakers at 48 kHz the tap was 48000 Hz, 2 channels, 32-bit float, interleaved and packed (`flags 0x9`, 8 bytes per frame). The aggregate reported a 512-frame buffer, input latency 8 frames and safety offset 24 frames. A change of output device mid-capture was **not measured**. In session 1 no default-output change reached Core Audio (no listener event), and session 2 was stopped before its step.

### Source quits and restarts

- An app with a bundle id (the test tone app), killed mid-capture and started again 2 s later: on macOS 27.2.1 **every variant followed the new instance**, whether tapped by pid, by `bundleIDs`, by `bundleIDs` with `processRestoreEnabled`, or by pid with restore. The tap raised a description-changed event naming the new process object. Callbacks never stopped, with about 1 s of exact zeros in the gap.
- afplay, with no bundle id, was **not** followed: the tap kept delivering zeros. Retargeting the running tap (step 6 above) to the new pid brought it back with no gap in callbacks.

The pid-only tap following a restart is undocumented, so the shim should not rely on it.

### Input device

`libstemaudio` (`sa_open` with an input id, the input tap, `sa_read_input`) captured from the Scarlett 2i2 inside the same probe bundle. The microphone prompt appeared and was allowed, and the input delivered non-zero audio at once (noise floor about -55 dBFS, nothing plugged in). Open plus start took 3.1 s while the prompt was up. A denied microphone was not tested.

### Callback size and latency

- Callbacks were always 512 frames at 48 kHz: interval p50 10.67 ms, p99 10.75 ms.
- From the IO callback to the .NET read (1 ms polling): p50 0.6 ms, max 1.2 ms.
- Clicks played by the probe and tapped (80 clicks):

| From | To | p50 | p95 | max |
|---|---|---|---|---|
| Source's render callback | Tap callback | 21.4 ms | 32.1 ms | 32.1 ms |
| Source's render callback | .NET read | 22.2 ms | 33.0 ms | 33.3 ms |

- The tap's input time stamp equals the source buffer's output time stamp plus a constant 0.604 ms. So the capture can be timed against the output clock exactly; the input time stamp arrives 11.3 ms before its callback.

### Recommended shim design for M17 part B (`libstemcapture`)

- **One flat C ABI in Objective-C**, as the probe has (`scp_*` renamed `sc_*`):
  - `sc_list_processes`
  - `sc_tap_create(processes or global-exclude, mute, name)`, which never blocks
  - `sc_tap_start`, called from a worker thread because it can block for up to 90 s on the prompt
  - `sc_tap_read` from a lock-free ring (4 s), plus `sc_tap_read_timing` (one record per callback: first frame, frames, input host time, callback host time, an all-zero flag)
  - `sc_tap_set_processes`, `sc_poll_event`, `sc_tap_destroy`, `sc_reap(prefix, pid)`.

  Build with `clang -fobjc-arc`, frameworks Foundation, CoreAudio and AudioToolbox, minimum macOS 14.2.
- **Mute with `CATapMutedWhenTapped`**, not `CATapMuted`. It silences while the app reads, for one app and for the whole system, and it stops silencing the moment the reader dies, including on a SIGKILL. The owner confirmed all of these by ear. Make the taps private as well: a killed private `CATapMuted` tap also stopped muting, so the two settings protect each other.
- **Clean up taps whatever happens.**
  - Name every tap `net.iadev.stem-splitter capture <pid>`, public.
  - At startup, destroy listed taps with that prefix whose pid is dead.
  - With muted-when-tapped plus private taps, a crash no longer leaves the Mac silent, so a guard process is optional. The startup reaper keeps the tap list tidy if a public tap is ever used.
  - Never leave a global `CATapMuted` tap whose exclusion list could become empty.
- **App targets:** resolve process objects by bundle id (the app's id, or the id plus "."), owned by the current user. Listen to `kAudioHardwarePropertyProcessObjectList` and retarget the running tap with `kAudioTapPropertyDescription`. This covers helpers that start later, browsers, and restarts with or without a bundle id. Don't use `bundleIDs` taps (no IO for Chrome).
- **System target:** a global tap excluding the app's own process object and the guard's.
- **Aggregate device:** private, not stacked, `TapAutoStart`, drift compensation on, the default system output as the main sub-device.
- **Format:** read it from `kAudioTapPropertyFormat`; the core resamples to 44.1 kHz.
- **Events:**
  - tap format, aggregate alive or rate, default output changed: the device-change behavior is still unmeasured, so rebuild the tap on any of these until M17 measures otherwise
  - process list changed
  - tap description changed
  - no callbacks for 2 s: permission pending
  - all-zero callbacks while the target reports running output: `SilenceSuspected`.
- **Permission state:**
  - not determined: unknown until the first start
  - waiting: no callbacks
  - granted: non-zero samples, or the private preflight, if it is acceptable
  - possibly denied: `SilenceSuspected`.

  The capture permission belongs to the bundle, so the host for a real capture is the app launched with `open`.
- **Minimum macOS:** 14.2 for process taps. Nothing recommended needs macOS 26 (`bundleIDs` and process restore are not used). The product's floor stays at 15 because of Core ML.

### Still open (M17 or M20 part B, with the owner)

- Changing the output device mid-capture.
- A denied permission giving silence, and what switching it off in Settings does to a running app.
- The two prompts' exact wording.
- Whether the real `Stem Splitter.app` shows a second row in Settings.

### M17 notes (what part B found while building `libstemcapture`)

The shim is `native/shim/stemcapture-mac/`; the provider is `MacCaptureProvider` in `StemSplitter.Platform/Mac/`. The design above held. What changed or was added:

- **A whole-system tap cannot exclude this app until this app is a Core Audio client.** A process only has a process object once it has opened audio, and the capture is created before the player opens the output. So the tap is created with an empty exclusion list and retargeted (`sc_tap_set_processes`) as soon as the start returns and whenever the process list changes. Until then nothing of this app is playing, so nothing of it can be captured.
- **Input devices do not go through the shim.** `MacCaptureProvider` reads them from the audio engine's input tap (stereo, 44.1 kHz). The capture controller asks the player to hold that device open (`StemPlayer.HoldInput(true, deviceId)`) so the engine opens it with the output when the player goes live, and releases it when the capture stops. The saved monitoring device is not touched.
- **Programs without a bundle id are apps too.** `afplay` has none; the shim groups by owning `.app`, and otherwise by executable name (`afplay`). A restarted `afplay` is followed through the process-list event.
- **Events use only the four existing kinds.** The UI reads them by name, so no kind was added. A permission prompt that is still up, no callbacks at all, and sustained silence are `SilenceSuspected` with their own sentences; "the app is playing again" and "audio is arriving again" are `FormatChanged` (a neutral notice).
- **A rebuilt tap keeps the session's rate.** After an output device change the tap is rebuilt (after the events settle for 300 ms); if the new device runs at another rate the stream converts to the rate the session started with by linear interpolation, because the session cannot be told. Not measured on hardware: the Mac Studio has one output; the fast tests cover the logic.
- **Permission request.** There is no request call for system audio. `MacPermissions.RequestAsync` starts a throwaway unmuted tap on a worker thread (which is what raises the prompt) and reads the outcome: callbacks mean granted, a start that returns with none means refused, a start still blocked after two minutes means not answered. Not exercised against a real prompt (the grant already existed); the denied case is still open.

## Measurements

### Simulated capture, ten minutes, real engine (M20 part A)

Test: `LiveTenMinuteSlowTests` (slow lane, `native/tests/StemSplitter.Cli.Tests/Integration/`). `stem-splitter capture start --simulate` on an 11 minute file (test tracks 1 and 3 joined), the native Core ML engine, a temporary library and data root, the fake audio device kept in real time (no device opened, no permission asked), stems not kept. The host ran in the test process, so the figures include the model, the library and the test's own overhead. The machine was shared: its load average stayed between 4 and 9 throughout (other work on the Mac). Run on 2026-12-01 (UTC 2026-12-02).

| Measurement | Result |
|---|---|
| Captured, at real time | 600.3 s in 600.3 s of wall time |
| Live delay `D` | 8.464 s (7.800 s window + 2 x 0.082 s calibration p99 + 0.5 s), basis: the tier calibration |
| Windows run | 102 |
| Window inference p50 / p99 / max | 0.114 s / 0.137 s / 0.141 s |
| Late windows | 0 |
| Output underruns | 0 |
| Drift corrections | 0 (the capture and the output share one clock in a simulation, so this is not a drift measurement) |
| Worst queue fill error | 3.2 ms |
| Managed heap after a full GC, 90 s to 600 s | 404.0 MB to 404.0 MB (+0.0 MB) |
| Working set, 90 s to 600 s | 1167 MB to 1172 MB (+5 MB, 0.47 MB/min) |

Reading the numbers:

- **No late windows and no underruns in ten minutes.** The budget in `D` for inference jitter is 2 x 0.082 + 0.5 = 0.664 s, and the slowest window took 0.141 s.
- **The window time inside a live session is longer than the calibration's.** The calibration (and `stem-splitter bench`, p50 0.081 s, p99 0.082 s, see `hardware-benchmarks.md`) runs windows back to back on a quiet pipeline; inside a session the same windows took p50 0.114 s and p99 0.137 s, about 1.4 to 1.7 times as long, with the capture pump, the player feeder and a busy machine running beside the model. `D` uses the calibration's p99 and is still safe by a factor of four, but the calibration is an optimistic stand-in for the live figure. Whether to calibrate under a simulated session is a decision for the orchestrator; it would raise `D` by only about 0.1 s.
- **Memory is flat once the first minute has passed.** A first run of the same test showed the managed heap growing from 436 MB to 660 MB and the working set from 1408 MB to 1615 MB (21 MB a minute, which is the audio rate of 44.1 kHz stereo float). That was the test's fake audio device keeping everything it played in its record tap, which nothing read; the real engine's taps are fixed rings. With the tap emptied as a recording would, the growth is gone (the table). The test empties it so a regression in the product shows.
- The first minute is not flat (the model's first compile and caches); the slope is taken from 90 s on.

### Real capture, end to end delay (M20 part B)

**Method.** The app bundle (`open`, never the binary), driven through the CLI, captures `afplay` playing a click track. The session writes an opt-in timing trace (`STEM_LIVE_TRACE=<file>`, `Core/Live/LiveTrace.cs`; one null check per call when off): the host clock at every capture read with how many frames the tap had delivered, at every playhead report from the player (every 15 ms), and the frame of every click that arrived. `LiveTraceAnalysis` (`native/tests/StemSplitter.Core.Tests/Live/`, itself tested on synthetic traces whose delay is known to 0.1 ms) turns that into one delay per click:

- **Entered the tap:** the capture's frames over its rate plus the lowest value of (read time minus frames over rate) within 10 s each side. A read can never be earlier than the frames arriving, so that lowest value is the arrival offset (to well under 1 ms with reads every 5 ms). Less the tap's own offset: the tap stamps a buffer's last frame 0.63 ms before the callback that delivers it (M15).
- **Left the output:** the same envelope on the playhead reports (the playhead is the anchor plus frames the device has taken from the queue), plus the output latency the audio shim reports for the device (`PlaybackClock.OutputLatencySeconds`, the player's own definition of the time from a frame leaving the queue to sounding). Each playback run (a start, or a rejoin of the live edge) gets its own envelope.
- **Not measured:** the sound itself. There is no loopback cable (see below), so nothing here was heard or recorded at the speaker. The output side rests on the shim's latency figure, so every delay carries the uncertainty of that figure and of the 10 ms device buffer, about plus or minus 5 ms. That is the same for every run, so differences between runs (the rejoin lag) are much tighter than the absolute delay.

Quiet and safe: master at -45 dB (-40 dB for the system run), clicks at -4 dBFS before it, capture by app for everything over 30 s, the whole-system capture 26 s, every run ended with `capture stop`, the app quit and `tapctl list` showing 0 taps. The tier was measured (not forced), so `D` is the one the owner's app states. `D` is what `capture start` returned.

| Run | Output device (reported latency) | Clicks played | `D` stated | Mean delay | Delay minus `D` | Spread (sd, min to max) |
|---|---|---|---|---|---|---|
| By app, start | Mac Studio Speakers (17.3 ms) | 56 | 8.464 s | 8.5455 s | **+81.5 ms** | 0.03 ms, 0.12 ms |
| By app, start | Scarlett 2i2 USB (11.3 ms) | 56 | 8.476 s | 8.5553 s | **+79.3 ms** | 0.02 ms, 0.05 ms |
| By system, start | Scarlett 2i2 USB (11.3 ms) | 71 | 8.470 s | 8.5326 s | **+62.6 ms** | under 0.01 ms |
| Monitor session, start | Mac Studio Speakers (17.3 ms) | 13 | 8.472 s | 8.5743 s | +102.3 ms | 0.02 ms, 0.1 ms |

(The default output moved from the Speakers to the Scarlett between the first and second by-app runs, which is why both are listed; the owner's change, not the tests'.) **The end to end delay is `D` plus 60 to 100 ms at the start of a session: 8.53 to 8.57 s against a stated 8.46 to 8.48 s.** `D` is not wrong as a budget (no late window in any run), but it undercounts the delay by about 1%.

**The spread is not a measurement of jitter.** Within a run every click shows the same delay to 0.03 ms, because the capture is a fixed-length queue of samples: a sample's delay can change only through drift correction, an underrun or a rejoin, and none happened inside a run. The absolute figure is good to about 5 ms for the reasons above; the within-run spread says the pipeline adds no jitter of its own, not that the figure is accurate to 0.03 ms.

#### The extra lag after rejoining the live edge

Every rejoin (the first start, a `pause` then `play`, a `seek` past the live edge, which is what `GoLive` does, and a monitor toggle that reopens the audio) restarts playback at `CapturedSamples - D`. Measured as the delay of the clicks played in each run, minus `D`:

| How playback restarted | Mac Studio Speakers | Scarlett 2i2 | Monitor session (Speakers out) |
|---|---|---|---|
| The first start | +81.5 ms | +79.3 ms (system: +62.6 ms) | +102.3 ms |
| `pause`, then `play` | +41.0 ms | +34.8 ms | |
| `seek` to the live edge (`GoLive`) | +24.4 ms | +18.2 ms | |
| Monitor on (reopens the audio) | | | +46.7 ms |
| Monitor off (reopens the audio) | | | +29.3 ms |

Part A expected `D` plus 5 to 10 ms from what the resampler holds. **What the resampler holds is not the cause.** From the trace, at the moment of a read the capture's count trails the tap by 5.1 ms on average (2.1 to 10.3 ms), of which the resampler's hold is only 1.5 ms and the rest is the tap's 10.7 ms buffering and the 5 ms pump interval. The rest of the lag, 15 to 100 ms, is the time between the player reading the live edge and the device taking its first frame: flushing, refilling the queue, and starting the stream (about 15 to 35 ms with the device already open, about 30 to 50 ms when the audio is reopened, 60 to 100 ms on the first start, which opens the device). The capture keeps running through all of that, so each restart plays that much later than `D` says. That time lives in `StemPlayer.BeginLiveRunLocked`, not in `Core/Live`.

**Decision: do not compensate.** The extra delay is 0.2% to 1.2% of `D`, is not fixed (it differs by kind of restart and by run), harms nothing (the original is silenced, so nothing plays against it, and no late window appeared in any run), and a fix in `Core/Live` could only be a guess: the session cannot see the player's restart time, and skipping a learned amount on rejoin would misplace the playhead for a rewound, kept session. If an exact figure is ever needed (the delayed window mirror, a recording against a screen), the clean fix is in the player: read the live edge after the device has started instead of before. Until then the figure to quote is **"`D` plus up to about 0.1 s"**: 8.46 to 8.58 s on the Mac Studio.

#### A capture bug this found (fixed)

With the default output set to a duplex device (the Scarlett 2i2: output and input), a whole-system capture produced garbage at 1.76 times the real rate (46.2 s of audio in 26 s). `libstemcapture` makes the default output the main sub-device of its private aggregate device, so the aggregate's input is that device's own input streams followed by the tap. The IO callback took buffer 0, which by every sign (twice the frames, as if two buffers were planar channels) was **the interface's microphone inputs**, not the tap; this was inferred from the frame count and the fix, not by listening. On the speakers (no inputs) buffer 0 is the tap, which is why every M15 and M17 run passed. The callback now reads the trailing buffer (the tap comes last), or the last channels of one wide interleaved buffer. After the fix a system capture on the Scarlett measured as above.

### Monitor, recording and the device (M20 part B)

All through the app bundle, input `Scarlett 2i2 USB` (microphone permission already granted, no prompt), output set in the test's own data root to the `Mac Studio Speakers`, so input and output are two devices. Monitor at -20 dB behind a master at -45 dB.

| What | Result |
|---|---|
| Monitoring switched on in the middle of a live session, then off | Playback restarted at the live edge each time (+46.7 ms and +29.3 ms, table above), the capture carried on: 0 late windows, 0 underruns, status `Playing` throughout |
| Input reaching the monitor path while live | Peak 0.0002 at -20 dB, which is the interface's -60 dBFS noise floor (0.001) with nothing plugged in; the path is alive |
| **Monitor round trip as the device reports it** | **27.3 ms**: the shim's output latency 17.3 ms plus the input device's buffer period 10.0 ms (this is the `shiftMs` the recorder used; the shim reports no input latency, so the figure is a lower bound, and M18's own caveat about it was shown in the result) |
| Monitor round trip through a loopback cable | **Not measured: no loopback cable is connected.** Checked by playing 12 clicks at -30 dBFS out of the Scarlett while its input was monitored: input peak 0.00102 before, 0.00103 during, 0.00050 after, so the input does not hear the output. Every number above is the device-reported latency only. |
| Recording during the live session, monitor on, separate devices | 19.4 s recorded, `aligned` true, stems shifted 27.3 ms, and the warning M18 promised (input on a different device than the output: the stems can hold a faint copy of the playing, the shift counts the input buffer only). 19 clicks in the file, mean spacing within 0.2% of the track's one a second (single onsets move 17 ms with where the model's window fell), so nothing missing or doubled across the live feed |
| Do the clicks in the stems line up with the clicks in the monitor input | **Not measured: needs the loopback cable** (there is no click in the input to compare). The shift applied is the device-reported one; whether it is exact on separate devices remains open. |

#### Thirty minutes by app

Test: `LiveDelayHardwareTests.Thirty_minutes_by_app_drift_queue_fill_underruns_and_load` (hardware lane, runs only with `STEM_LONG_RUN=1`; about 33 minutes with set-up). `afplay` plays a click every 5 s; the app captures it by app with the master at -45 dB; every 10 s the test reads the app's CPU time and memory (`ps`), the GPU's utilization (`ioreg`), the player's underruns and the live block. Run twice on 2026-12-02 (UTC), the machine shared as before (load average 4 to 6):

| | One clock: the app plays on the Scarlett, the tap's own device | Two clocks: the app plays on the Mac Studio Speakers, the tap follows the Scarlett |
|---|---|---|
| Captured | 1800.7 s | 1800.7 s |
| `D` stated | 8.473 s | 8.465 s |
| Clicks played | 358 | 357 |
| Late windows / underruns | 0 / 0 | 0 / 0 |
| Windows run (trace) | 307 | 307 |
| **Drift corrections** | **0** (the two clocks are one) | **0** (the queue drifted 12.9 ppm, which is 21 ms in 30 minutes, under the 100 ms threshold; it would take about 2.2 hours to cross it) |
| Capture ratio | 1.00000000 throughout | 1.00000000 throughout |
| Queue fill (captured minus played, minute by minute) | 8.542 to 8.543 s | 8.515 to 8.536 s (falling about 0.77 ms a minute, one 11 ms step) |
| Delay, first 60 clicks / last 60 clicks | 8.5596 / 8.5595 s (no change) | 8.5590 / 8.5382 s (21 ms shorter) |
| Delay minus `D` | +86.5 ms | +79.0 ms at the start |
| App CPU | mean 71%, max 79% of one core (of 32 cores) | mean 70%, max 79% |
| GPU device utilization (whole GPU, every 10 s) | mean 78%, max 100% | mean 58%, max 85% |
| App memory (resident) | 813 to 876 MB (846 to 859 MB by 5 minutes, then under 1 MB a minute) | 754 to 811 MB |

- **The queue never needed a correction.** `D` held to within 21 ms for half an hour on two clocks, so the drift controller's 100 ms threshold and its learned trim were not exercised on hardware; the controller itself is covered by its simulated-hour tests. A session of several hours on two devices would eventually correct, once.
- **The delay was the same at the end as at the start** on one clock (to 0.01 ms) and 21 ms shorter on two, which is the drift above.
- **The GPU figure is high.** (Explained in M21 part B: the cause is the UI, not the model; see the note after this list.)
- **(Original note, kept for the record.)** The accelerator's utilization read 0 to 9% on the idle machine and 0 to 8% with the app open and idle, and 58% to 78% on average during a live session, although the model runs one 0.1 s window every 5.8 s (under 2% of the time). Something else the live session does keeps the GPU busy (the meters and waveform drawing in the app, or the Core ML graph's own scheduling are the candidates); it was not broken down, and the reading counts every process, not only the app. M21's hands-on pass should look at it with the app visible.
- CPU is a steady 70% of one core in both runs; the model's windows are a small part of it.

**The GPU use, explained (M21 part B, 2026-12-02).** Per-process GPU time (`accumulatedGPUTime` in `ioreg -c IOAccelerator`) put it all in `StemSplitter.App`'s own rendering (WindowServer 8 to 10%), and it was the same with a live session as with a plain file playing, so the model is not it (about 80% of the GPU either way, under 1% when paused). Taking pieces out of the window one at a time: no frame updates 0.2%, no level updates 10%, no position updates 31%, the six meters removed from the tree 7%. Not the meters' own drawing (drawing nothing cost the same) and not the compositor animation clock alone: each meter update repaints what is behind it, the recessed well and the bay with their inset blurred box shadows, and that is the cost (all shadows behind the meters removed: 14%; removing only the wells' or only the bay's: no change). The fix kept the look: the meters are plain controls updated at 30 a second and only when a lit segment moves. About 80% became about 40% on the owner's busy desktop (52% to 22% in a clean test window). The shadows are the rest; see `BACKLOG.md`.


## Delayed window mirror (evaluation)

The idea: show the captured app's own window (a lyric display, a video) held back by the same `D` as the audio, so picture and stems line up. Evaluated only; nothing is built. Everything below that was not tried on this machine is marked as such.

**ScreenCaptureKit window filter.** `SCContentFilter` can be built for one window (the independent-window form) and an `SCStream` then delivers that window's frames as `CMSampleBuffer`s with IOSurface-backed pixel buffers, at a chosen size and frame rate, whether or not the window is covered by others (a minimized window is not captured). The app would pick the window of the source app that the audio capture is following (by process id and window title), hold each frame for `D`, then draw it in its own borderless window. Two consequences. The original window is still on screen, live and eight seconds ahead of the sound, so the user has to hide or move it (the app cannot hide another app's window without a second permission, Accessibility), or watch the mirror on a second display. And the delay must be the audio's real end to end delay, which M20 part B measures; a mirror built on the computed `D` would sit several milliseconds to tens of milliseconds off. Not tried here.

**Screen Recording permission.** Capturing another app's window needs the Screen Recording permission, a second permission on top of the system-audio one the process tap already needs. The plan records (source S11) that granting it needs administrator approval on macOS, and an Apple forums thread from the Big Sur beta says a standard user cannot add or approve an app for Screen Recording without admin credentials ([thread 651579](https://developer.apple.com/forums/thread/651579)); that is old and secondhand and was not verified on this Mac. The daily account here is a standard user, so the owner would need the admin account, `macadmin`, to approve it, at least on first run and probably again whenever the app's signature identity changes (an ad-hoc signature loses the grant on every rebuild, S12; recent macOS versions may also ask again from time to time whether the grant is still wanted; not checked here). The process tap needs none of this, so the mirror would be the only feature that does. A system content picker exists that lets the user choose one window per session without the standing permission; whether it works for a stream held open for hours, and what it shows the user, were not tried.

**Protected video appears black.** Windows showing DRM-protected video (the major streaming services' players, in Safari with FairPlay in particular) are captured as black by the screen capture APIs, and the audio of the same app is captured by the process tap regardless. So for exactly the sources a user most wants to mirror, the mirror would show a black rectangle with sound. This is widely documented and was not tested here (no protected player was opened, and none should be as part of an automated measurement). Lyric displays and local players would work.

**Memory for `D` seconds of frames.** At `D` = 8.5 s (the computed delay with the native engine on this machine), 30 frames per second, and 4 bytes per pixel, the frames held are about 255. Raw, that is 8.3 MB per frame at 1920 by 1080 (about 2.1 GB), 20.7 MB at a typical Retina window of 2880 by 1800 (about 5.3 GB) and 33 MB at 3840 by 2160 (about 8.5 GB); 60 frames per second doubles each figure. That is affordable on a 512 GB Mac Studio and not on a 16 GB laptop, and the IOSurface buffers count against graphics memory that the model is also using. Compressed with the hardware encoder (HEVC or H.264 at 10 to 20 Mbit/s) the same 8.5 s is about 11 to 21 MB, decoded again at display time, which costs an encoder and a decoder session and a little latency jitter; reducing the capture to half size and 15 frames per second brings the raw cost down by about 8 times. These are arithmetic, not measurements.

**Recommendation.** Do not build it for v1. It needs a second, admin-gated permission for a feature whose best case (a visible lyric display) is narrow, it fails silently black on the protected players that matter most, it leaves the live window on screen beside the mirror, and its alignment depends on the measured end-to-end delay that does not exist until M20 part B. If the karaoke product in Later Phases wants it, build it then as an optional feature behind its own permission request, compressed frames, a lowered frame rate, and an honest "this window cannot be mirrored" notice when the stream returns black; first measure the real delay and the capture's variation (part B), so the mirror can be held to the same few milliseconds as the stems.
