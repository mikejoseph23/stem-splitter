# M12 Testing: Player, CLI and Control: summary

**Status:** Completed. **Commit:** `435663c`. **Start:** 2026-12-01 18:49. **End:** 2026-12-01 19:16.

## Items

1. **gate.sh slow ran the .NET slow tests twice: done.** `require_ran` is gone. `run_lane` runs the lane once, tees the output, and checks the same run's summary for `total: N` with N > 0 (a broken filter still fails). It also passes `--max-parallel-test-modules 1`, so slow and hardware projects run one at a time (wall-clock assertions are not measured under a sibling project's load). Used by both slow and hardware.
2. **Fast, in-process host with fakes, sample by sample: done.** `Hosting.Tests/Integration/PlaybackRenderTests.cs`. Distinct signal per stem and channel; load, play, mute, solo (mute wins over solo), mixer reset, stem gain, master gain, -60 dB, pause, play, seek, play to the end, all through the command bus. The expected mix is written from the plan's mixer rules and the library's own samples, compared to the `FakeAudioEngine` record tap at 1e-6, and `status.positionSamples` is checked after every step. Mutation-checked (ignoring mute makes it fail).
3. **Fast, subscribe: done.** `Integration/SubscribeTests.cs`, over the real socket. The client's received states equal the in-process `Changed` sequence, in order, for 8 commands; a late subscriber's first message equals the current state, then it receives only later changes; a client that never subscribed receives nothing. Ran 8 times in a row, no flake.
4. **Slow, real engine and real ffmpeg: done.** `Cli.Tests/Integration/CliBatchSlowTests.cs`, built `stem-splitter` as a process on the native (coreml) engine. `split 1.m4a` writes drums, bass, other, vocals, each a 44.1 kHz stereo WAV of the library's length (which is within 50 ms of ffprobe's duration); `export` matches the library int16 for int16 and the split's files byte for byte; `library list --json` matches the Python server's `GET /api/tracks` (started with `--fake` on a free port, same root, two tracks) in ids, order and every field the CLI sends. One difference is pinned, see below.
5. **Slow, `host` driven only through the CLI: done, with a deviation.** `Integration/HostScriptSlowTests.cs`: load, play 20 s, seek to 30 s before the end of an unseparated chunk, `Buffering` observed then `Playing`, 3 s more, pause; **0 underruns**. Deviations: (a) the host runs in the test process (`AppHost` plus the control socket) and the verbs run in-process through `CliApp`, reaching it over the socket, because underruns are not visible from outside a process (see Issues); (b) the audio device is a fake that keeps real time (`RealTimeDevice`), not the speaker, via the new `HostOptions.FakeAudioDevice`; (c) the file is an hour long (`native/artifacts/test-fixtures/m12/long-mix.mp3`, built once from the three tracks by ffmpeg), since the native engine finishes any of the three tracks in 7 to 15 s and nothing would be left to seek into. The test fails with a message if the target chunk was already separated. The `stem-splitter host` process itself is exercised in the hardware lane (item 6).
6. **Hardware: done.** `Integration/HostScriptHardwareTests.cs`, real `MacAudioEngine`, master -36 dB, and every check reads `levels` and fails if the master peak exceeds -30 dBFS. Same script on the long file: position vs wall clock over 60 s, then far seek. **Drift -1.2 ms and -1.5 ms in two runs (worst of the 5 s marks 2.7 and 8.4 ms), limit 20 ms; 0 underruns** (`StemPlayer.Underruns` and the engine clock). A third test starts `stem-splitter host` as a process and drives it with `stem-splitter` processes (load, play, seek, pause, levels). Hardware test is in `Cli.Tests/Integration`, not `Platform.Tests/Integration` (it needs the CLI, host and model fixture; Platform.Tests references only Core and Platform).
7. **Measurements: done**, below.
8. **Lanes: done.** Fast GREEN in **28 s** (883 .NET tests, plus 46 JS and the Python lane). Slow GREEN in **339 s** (66 .NET tests: 286 s .NET, 48 s `pytest -m slow`; previously about 88 s more). Hardware GREEN in **176 s** (8 tests).

## Measurements (Mac Studio, native Core ML engine; load averages 5 to 16 from other workers' builds)

Seconds from `load` to first audio, and whole-track separation (decode included, playing meanwhile, fake real-time device). Two runs each, library entry deleted between runs; the two runs agree within 0.2 s, and a repeat in the full slow gate matched.

| Track | Length | load returns | first audio | separated | speed |
|---|---|---|---|---|---|
| 1.m4a | 339.1 s | 0.84 s | 1.49 / 1.50 s | 12.24 / 12.23 s | 27.7x |
| 2.m4a | 183.2 s | 0.52 s | 0.99 / 0.98 s | 6.58 / 6.54 s | 27.9x |
| 3.m4a | 416.6 s | 0.68 s | 1.38 / 1.50 s | 14.40 / 14.63 s | 28.7x |

- Real audio engine, load to first audio (one run each): 1.51 s, 1.14 s, 1.76 s (1, 2, 3).
- `stem-splitter split 1.m4a` as a process, including start-up, ffmpeg, stem files: 13.3 to 13.6 s. `export` of the cached track: 0.8 s. `stem-splitter host` ready in about 1.0 s.
- Seek into an unseparated chunk (372 of 376 of the hour file): playing again after 0.6 s (fake device) and 0.46 to 0.65 s (real device).
- The 28x here is lower than M8's 51x because it includes decode and runs while another worker keeps the GPU busy; the engine-only figure is in `native-benchmark-results.md`.
- Raw lines with load averages: `native/artifacts/gate/m12-measurements.txt` (gitignored).

## Files

- Edited: `native/gate.sh`; `native/tests/StemSplitter.Cli.Tests/StemSplitter.Cli.Tests.csproj` (three `Compile Include` links to the Native.Tests fixture, `TestSupport.cs` and `GoldenFiles.cs`, the way M8 did for its helpers).
- Shared files, additive: `native/src/StemSplitter.Hosting/HostOptions.cs` (`FakeAudioDevice`) and `StemSplitterHost.cs` (`RegisterFakeAudioDevice`, 10 lines: with `UseFakes` off and the flag on, `IAudioEngine` is a `FakeAudioEngine` on its own `ManualClock`, everything else real). Three fast tests cover it. I committed only my hunk of `HostOptions.cs`; M18's `RecordingsRoot` hunk in the same file was left uncommitted for M18.
- New: `Hosting.Tests/Integration/{PlaybackRenderTests,SubscribeTests,FakeAudioDeviceTests}.cs`; `Cli.Tests/Integration/{IntegrationSupport,CliBatchSlowTests,HostScriptSlowTests,HostScriptHardwareTests}.cs`.

## Issues and notes for the orchestrator

- **`TrackWire` has no `channels`.** The web contract's `TrackInfo` (and the Python server) send `"channels": 2`; `library list --json`, `library info` and `status` do not. The batch slow test compares every field the CLI sends and pins the one known difference (`Assert.Equal(["channels"], missing)`), so it goes red the day `channels` is added, and again on any new difference. Fix is in `CommandTypes.cs` (`TrackWire`, `CommandWire.Track`), not mine; then drop the pin.
- **Underruns are not observable through the CLI, `status` or the control channel** (`StemPlayer.Underruns` exists but is not in the snapshot). Out-of-process tests cannot assert "no underruns". If M14 or M21 wants that, add it to the snapshot or to `doctor`.
- Slow and hardware hosts use `AppHostOptions.TierPolicy = Gpu` (and `STEM_TIER=gpu` for the process host) so a busy machine cannot turn the player into split-first. The tier calibration itself is M5's test, not repeated here.
- `native/gate.sh slow` now runs serially by project; the fast lane is unchanged and parallel.
- The shared `IntegrationEnvironment` collection fixture installs the M6 export into a temp data root once (about 2 s, then reused); it needs `native/artifacts/test-data` as for the Native.Tests slow lane.
- The hour-long fixture is generated on first use (about 15 s) and kept in `native/artifacts/test-fixtures/m12/`.
- Hardware tests play audio through the speakers at -36 dB master; the owner will hear faint music for about 3 minutes when `native/gate.sh hardware` runs.

## Review Materials

none
