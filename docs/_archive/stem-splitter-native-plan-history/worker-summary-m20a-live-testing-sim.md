# Worker summary: M20 part A (Testing: Live, Monitor and Record, no real capture)

**Status:** Completed (part A). Part B items are left, listed below.
**Start / end:** 2026-12-01 21:20 / 2026-12-01 22:38 (local)
**Commit:** `96d361d` on `develop` (no push).

## Items

- **Flake watch: done.** `native/gate.sh fast` ran 10 times back to back before any change of mine: 10 of 10 green (29 to 30 s each). The M17 failure did not recur. With my new tests in, the first full gate run was RED once (Core.Tests); chasing it under load (24 busy processes, whole fast lane repeated) found two other timing races in older tests, both fixed here (edits to existing tests, flake fixes only):
  - `JobManagerTests.A_restart_carries_on_with_only_the_missing_chunks...`: stopping the worker from outside after "two chunks" raced it, which could finish all five. Now the separator fails at chunk 2, so exactly two chunks exist.
  - `PlayerBufferingTests` (two tests): the library flags a chunk before the manager raises its event, so `FlushEvents` can return before the player has seen it. Now waits for the player's snapshot first.
  After the fixes: 25 of 25 whole-fast-lane runs green under that load, then the committed gate.
- **Monitoring across live mode: done on fakes** (`Core.Tests/Live/MonitorAcrossLiveTests.cs`, 5 tests): on before the capture, on mid-session, off mid-session, leaving live with it on, gain set before. Sample-for-sample against the expected tap: the input is heard at frame 0, stems at frame D, no stem sample lost or repeated across the reopen, no late windows or underruns, D unchanged. Plus offline real-shim reopen (`Platform.Tests/Audio/ReopenRenderTests.cs`, 2 tests via `sa_test_render`: reopen with a new stem count starts empty and mixes the re-applied monitor; reopen without the input ends monitoring). **Left for part B:** the alignment on separate real devices.
- **Full simulated session through the host: done** (`Hosting.Tests/Integration/SimulatedSessionTests.cs`). Fast variant drives `capture.start` through the fake provider (the decoder is the real ffmpeg, so `--simulate` itself is in a `[Slow]` sibling with the same script). Steps: capture, master, monitor on mid-session, `record.start --latency-ms 10`, drum mute/unmute and a vocal fader move while it records, `record.stop`, `capture.stop`. The 24-bit file is compared with the closed-form expected mix over 551,250 frames plus the 441 frame alignment shift, tolerance 3e-6; a one-frame error in a mixer event time is caught (checked by mutation). 12 of 12 repeat runs green; 3.5 s.
- **10 minute real-engine capture: done** (`Cli.Tests/Integration/LiveTenMinuteSlowTests.cs`, slow). Core ML, `capture start --simulate`, real time, 600.3 s: **D 8.464 s; 102 windows; p50 0.114 s, p99 0.137 s, max 0.141 s; 0 late windows; 0 underruns; managed heap 404.0 to 404.0 MB after 90 s; working set 1167 to 1172 MB (0.47 MB/min).** Full table in `live-capture-results.md`. An earlier run showed 21 MB/min growth; it was the fake audio device's undrained record tap (the real engine's taps are rings), so the test now drains it.
- **`hardware-benchmarks.md`: done.** Mac Studio M3 Ultra row from `stem-splitter bench` (Release CLI, temp roots, native model installed from the fixture, three default runs): warm 10 s chunk 0.17 s, 42.3x to 42.5x, window p50/p99 0.081/0.082 s, peak 735 to 957 MB, GPU tier. States that no other hardware was measured. Machine load was about 7 throughout.
- **`live-capture-results.md`: done** ("Measurements" with the 10 minute numbers and the part B placeholder; "Delayed window mirror (evaluation)"; room at the top for M15). **Recommendation: do not build the mirror for v1** (second admin-gated Screen Recording permission, protected video captured black, live window stays visible, alignment needs part B's measured delay, 2 to 9 GB raw for 255 frames). Permission and protected-video claims are from the plan's S11 and one Apple forum thread plus general knowledge, not tested here.
- **Lanes: done.** Fast: GREEN, 991 tests, 30 s. Slow: GREEN in 994 s (71 .NET slow tests including the 10 minute test, which alone is 12.5 min of the Cli.Tests run in that run's wall time, plus 34 Python slow tests).

## Left for part B

`afplay` capture by app and by system; end-to-end delay over 50 clicks against `D`; 30 minute capture (drift corrections, queue fill, CPU and GPU); monitor round trip and loopback; recording alignment on separate devices; correcting delay figures elsewhere in the repo (the plan and docs still quote 8.495 s and "about 8.5 to 9 s"; the host's calibration gives 8.464 s here).

## Findings for the orchestrator

1. **Rejoining the live edge adds the capture lag.** Entering live, `GoLive`, a monitor toggle or any engine reopen restarts at `LiveEdge = CapturedSamples - D`. `CapturedSamples` trails the clock by what the resampler holds (210 frames, 4.8 ms, even at 44.1 kHz; up to about 450 in the host), so after a reopen the output repeats that much and the real delay becomes D plus about 5 to 10 ms. Not fixed (small, but it is a design call, and part B will measure it). The tests pin it as "within 10 ms".
2. **Window time inside a session is 1.4 to 1.7 times the calibration's.** Calibration p99 0.082 s, in-session p99 0.137 s (capture pump, feeder and a loaded machine running beside the model). `D` is still safe (budget 0.664 s, worst window 0.141 s). Optional: calibrate under a simulated session.
3. `Position` in live mode reads 0 until D has passed (it is clamped); tests use `LiveSession.LiveEdge` instead.
4. The fast `SimulatedSessionTests` steps the manual clock 100 ms at a time and waits for the pump, worker and feeder threads after each step (about 3.5 s); it asserts zero late windows and underruns first, so a slow machine fails loudly rather than comparing wrong samples.

## Files

Added: `native/tests/StemSplitter.Core.Tests/Live/MonitorAcrossLiveTests.cs`, `native/tests/StemSplitter.Platform.Tests/Audio/ReopenRenderTests.cs`, `native/tests/StemSplitter.Hosting.Tests/Integration/SimulatedSessionTests.cs`, `native/tests/StemSplitter.Cli.Tests/Integration/LiveTenMinuteSlowTests.cs`, `live-capture-results.md`, `hardware-benchmarks.md`. Edited (flake fixes): `native/tests/StemSplitter.Core.Tests/Jobs/JobManagerTests.cs`, `native/tests/StemSplitter.Core.Tests/Player/PlayerBufferingTests.cs`. No product code changed. No contract change needed.

## Plan text for the orchestrator

- Tracker/log: M20 part A done; D measured as 8.464 s with the host's own calibration (computed, not end to end); 10 minute simulated capture 0 late windows, no memory growth; mirror recommendation: not for v1.
- "What Is Verified": Live delay row can say "computed 8.464 s, simulated capture clean for 10 minutes; end to end not measured until part B".

Review Materials: `/Users/michaeljosephwork/git/stem-splitter/live-capture-results.md`, `/Users/michaeljosephwork/git/stem-splitter/hardware-benchmarks.md`
