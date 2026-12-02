# Live Capture Results

Measurements and evaluations for live capture on the Mac Studio (Apple M3 Ultra, macOS 27.2.1). Nothing here has been measured on any other machine.

<!-- Room for M15's sections (the capture spike) above "Measurements". -->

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

### Real capture (not measured yet)

The real-capture measurements follow from M15 (the capture spike) and M20 part B: capture of `afplay` by app and by system, the end-to-end delay over at least 50 clicks compared with the session's `D`, a 30 minute capture (drift corrections, queue fill, underruns, CPU and GPU load), the monitor round trip as the device reports it and through a loopback cable, and the recording's alignment with input and output on separate devices. Until then, the live delay in the app is the computed `D` (the window plus twice the window p99 plus half a second), not a measured end-to-end figure, and the repository's other mentions of the delay are estimates.

## Delayed window mirror (evaluation)

The idea: show the captured app's own window (a lyric display, a video) held back by the same `D` as the audio, so picture and stems line up. Evaluated only; nothing is built. Everything below that was not tried on this machine is marked as such.

**ScreenCaptureKit window filter.** `SCContentFilter` can be built for one window (the independent-window form) and an `SCStream` then delivers that window's frames as `CMSampleBuffer`s with IOSurface-backed pixel buffers, at a chosen size and frame rate, whether or not the window is covered by others (a minimized window is not captured). The app would pick the window of the source app that the audio capture is following (by process id and window title), hold each frame for `D`, then draw it in its own borderless window. Two consequences. The original window is still on screen, live and eight seconds ahead of the sound, so the user has to hide or move it (the app cannot hide another app's window without a second permission, Accessibility), or watch the mirror on a second display. And the delay must be the audio's real end to end delay, which M20 part B measures; a mirror built on the computed `D` would sit several milliseconds to tens of milliseconds off. Not tried here.

**Screen Recording permission.** Capturing another app's window needs the Screen Recording permission, a second permission on top of the system-audio one the process tap already needs. The plan records (source S11) that granting it needs administrator approval on macOS, and an Apple forums thread from the Big Sur beta says a standard user cannot add or approve an app for Screen Recording without admin credentials ([thread 651579](https://developer.apple.com/forums/thread/651579)); that is old and secondhand and was not verified on this Mac. The daily account here is a standard user, so the owner would need the admin account, `macadmin`, to approve it, at least on first run and probably again whenever the app's signature identity changes (an ad-hoc signature loses the grant on every rebuild, S12; recent macOS versions may also ask again from time to time whether the grant is still wanted; not checked here). The process tap needs none of this, so the mirror would be the only feature that does. A system content picker exists that lets the user choose one window per session without the standing permission; whether it works for a stream held open for hours, and what it shows the user, were not tried.

**Protected video appears black.** Windows showing DRM-protected video (the major streaming services' players, in Safari with FairPlay in particular) are captured as black by the screen capture APIs, and the audio of the same app is captured by the process tap regardless. So for exactly the sources a user most wants to mirror, the mirror would show a black rectangle with sound. This is widely documented and was not tested here (no protected player was opened, and none should be as part of an automated measurement). Lyric displays and local players would work.

**Memory for `D` seconds of frames.** At `D` = 8.5 s (the computed delay with the native engine on this machine), 30 frames per second, and 4 bytes per pixel, the frames held are about 255. Raw, that is 8.3 MB per frame at 1920 by 1080 (about 2.1 GB), 20.7 MB at a typical Retina window of 2880 by 1800 (about 5.3 GB) and 33 MB at 3840 by 2160 (about 8.5 GB); 60 frames per second doubles each figure. That is affordable on a 512 GB Mac Studio and not on a 16 GB laptop, and the IOSurface buffers count against graphics memory that the model is also using. Compressed with the hardware encoder (HEVC or H.264 at 10 to 20 Mbit/s) the same 8.5 s is about 11 to 21 MB, decoded again at display time, which costs an encoder and a decoder session and a little latency jitter; reducing the capture to half size and 15 frames per second brings the raw cost down by about 8 times. These are arithmetic, not measurements.

**Recommendation.** Do not build it for v1. It needs a second, admin-gated permission for a feature whose best case (a visible lyric display) is narrow, it fails silently black on the protected players that matter most, it leaves the live window on screen beside the mirror, and its alignment depends on the measured end-to-end delay that does not exist until M20 part B. If the karaoke product in Later Phases wants it, build it then as an optional feature behind its own permission request, compressed frames, a lowered frame rate, and an honest "this window cannot be mirrored" notice when the stream returns black; first measure the real delay and the capture's variation (part B), so the mirror can be held to the same few milliseconds as the stems.
