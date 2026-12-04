# Native Benchmark Results (M8)

End to end through the C# core: decode with ffmpeg, separate chunk by chunk through the `JobManager`, store in the library. Measured 2026-12-01 on the Mac Studio (Apple M3 Ultra, 512 GB, macOS 27.2.1, .NET 10.0.201 arm64), on `test-tracks/1.m4a` (339.0 s, 34 chunks of 10 s), with the engines installed on this machine: `coreml` (the native engine, model installed into a temp data root by the model store) and `python` (the sidecar). Both are driven by the same code (`EngineChecks.BenchmarkWholeSong`, in `native/tests/StemSplitter.Core.Tests/Conformance/Support/`); the library is a fresh temp folder every run, so every run is a cache miss.

## What is measured

- **Realtime factor:** audio seconds divided by the wall time from the call to `JobManager.Submit` until the `done` event. That includes ffmpeg decoding the whole file, the waveform peaks, normalization, the window grid and blend, int16 conversion and the memory-mapped writes, and the per-chunk events. The model is loaded and warmed before the clock starts (load times below).
- **Time to first chunk:** from the call to `Submit` until the first `chunk_ready`. This is what the player waits for before it can start: decode of the whole file (0.8 to 1.1 s of it), peaks, and one 10 s chunk.
- **Not comparable with** the whole-file figures in `benchmark-results.md` and `native-engine-spike.md` (51x and 68x): those separate the whole track in one pass with no decode and no storage. Chunking runs the windows that straddle a chunk boundary in both chunks: 101 model windows for this file against 58 for one pass (1.7x), which alone takes 68x down to about 39x before decode and storage.

## Results, C# end to end

Each configuration was run twice, one process per run. **All of these runs were taken under contention:** other workers were building and testing on the machine (and the Mac has about 10 of load of its own: Spotlight, a virtual machine), so the load average (1, 5 and 15 minutes) at the end of each run is listed. Expect a quiet machine to be faster; the Release figures are the closest to what the app will do.

| Engine | Build | Total (s) | Realtime | First chunk (s) | Load average |
|---|---|---|---|---|---|
| native (`coreml`) | Release | 9.76 | **34.8x** | **1.10** | 17.4, 13.3, 11.6 |
| native (`coreml`) | Release | 10.24 | 33.1x | 1.16 | 18.2, 13.9, 11.9 |
| native (`coreml`) | Debug | 12.39 | 27.4x | 1.49 | 18.7, 14.6, 12.2 |
| native (`coreml`) | Debug | 12.36 | 27.4x | 1.45 | 17.0, 14.7, 12.3 |
| python sidecar | Release | 14.70 | 23.1x | 1.23 | 21.2, 13.7, 11.7 |
| python sidecar | Release | 15.04 | 22.5x | 1.19 | 20.8, 14.2, 12.0 |
| python sidecar | Debug | 17.64 | 19.2x | 1.70 | 21.3, 14.9, 12.3 |
| python sidecar | Debug | 17.32 | 19.6x | 1.63 | 19.7, 15.0, 12.4 |

The slow gate itself ran the Debug case twice more while the load average was 29 to 37: native 24.0x and 24.6x (first chunk 1.77 s, 1.74 s), python 14.1x and 15.9x (1.91 s, 1.77 s). All 16 runs pass the tier gate (at least 3x realtime and a first chunk well under 3 s). The raw numbers are in `native/artifacts/bench/m8-*.json` (gitignored; each file also records the load average and the time).

## Beside the Python figures

| Measure | Python, web version | Native engine in C# | Python engine in C# |
|---|---|---|---|
| Whole-file separation, `1.m4a`, no decode or storage (`benchmark-results.md`, 2026-12-01 morning) | 51.0x (6.6 s) | 68.3x to 69.1x Release, 55.8x to 56.1x Debug (M6, `BenchmarkRunner`, `native-engine-spike.md`) | not measured |
| Same, re-run today (`scripts/benchmark.py --model htdemucs --device mps`, load 7 to 8) | **50.2x** (6.75 s) | | |
| Warm 10 s chunk | 0.35 s (today 0.347 s) | 0.17 s Release, 0.20 s Debug | |
| Cold first chunk after load | 1.40 s (today 1.34 s) | | |
| Model load | 0.28 s (today 0.30 s); 2.0 s to 2.2 s for the whole `DemucsSeparator` including warm-up | 0.37 to 0.41 s with a compiled cache (M6); first-ever compile 1.1 s | sidecar start and `hello`, a few seconds |
| **End to end** (decode, chunked separation, peaks, library writes), `1.m4a` | **24.5x and 26.1x**, first chunk 1.15 s and 1.14 s (13.8 s and 13.0 s; `library_peer.py split`, load average 10 to 19) | **33.1x to 34.8x** Release, 27.4x Debug, first chunk 1.10 to 1.16 s | 22.5x to 23.1x Release, 19.2x to 19.6x Debug, first chunk 1.19 to 1.23 s |

Reading it:

- The native engine in C# is about 1.35x faster than Python end to end, with the first chunk the same to within 0.1 s. The whole-file gap is much larger (68x against 51x) because the window model itself is faster (0.17 s against 0.35 s per chunk) and the C# code adds little around it.
- The Python engine behind the C# sidecar is slower than Python itself (22 to 23x against 25 to 26x): every window crosses a pipe as 2.7 MB in and 11 MB out, and the sidecar runs one window at a time.
- The Debug build costs the native engine about 20 percent, the Python engine about 15 percent; the shipping configuration is Release.
- All three first-chunk times are 1.1 to 1.2 s Release: more than half of it is ffmpeg decoding the whole 339 s file before anything can be separated. A long file starts later than a short one; that is the same in the web version.
- Quiet-machine speeds will be higher than every figure in the contended table. The repeatable numbers for the model alone are the M6 ones above, taken at a load of 6 to 7.

## Same checks on three real songs (first 60 s of each, 6 chunks)

Debug build, load average 12 to 18 (the first complete runs of the slow tests):

| Engine | Track | 60 s separated in | Realtime | First chunk | Stems summed against the original | Second submit |
|---|---|---|---|---|---|---|
| native | 1, 2, 3 | 2.09, 2.09, 2.08 s | 28.7x, 28.8x, 28.8x | 0.50 to 0.51 s | 30.7, 33.8, 32.4 dB SNR | 9 to 19 ms, no decode, no separation |
| python | 1, 2, 3 | 2.87, 2.85, 2.85 s | 20.9x, 21.0x, 21.0x | 0.55 to 0.61 s | 30.7, 33.8, 32.4 dB SNR | 10 to 19 ms, no decode, no separation |

Resume across languages (Python separates chunks 0 to 2 of the first minute of `1.m4a` with the real model, C# finishes chunks 3 to 5 from the stored source): with the Python engine the finished `stems.i16` differs from an all-Python run by 0 int16 steps (the limit is 1); with the native engine every stem is at least 91.6 dB against the Python reference on the chunks it computed (the M1 gate is 40 dB): drums 91.6, bass 98.9, other 93.3, vocals 99.4. Python's three chunks are byte for byte unchanged.

## Test lanes at the time of M8

| Lane | Result | Time |
|---|---|---|
| `native/gate.sh fast` | .NET 779 tests (776 pass; the 3 failures are in tests of M11 and M16 work in progress, none in M8's), Python and JS green | 27 s |
| `native/gate.sh slow` | green: .NET 56 slow tests, Python 34 slow tests | 233 s (the gate runs the .NET slow tests twice: once in `require_ran` to check the filter, once for real, about 88 s each, then 53 s of pytest) |

## Reproduce

```bash
native/dotnet.sh build native/tests/StemSplitter.Core.Tests native/tests/StemSplitter.Engine.Native.Tests -c Release
native/artifacts/bin/StemSplitter.Engine.Native.Tests/release/StemSplitter.Engine.Native.Tests -showLiveOutput \
  -method StemSplitter.Engine.Native.Tests.NativeEngineEndToEndTests.A_whole_song_runs_at_the_player_tier_or_better
native/artifacts/bin/StemSplitter.Core.Tests/release/StemSplitter.Core.Tests -showLiveOutput \
  -method StemSplitter.Core.Tests.Conformance.PythonEngineEndToEndTests.A_whole_song_runs_at_the_player_tier_or_better
.venv/bin/python scripts/benchmark.py --model htdemucs --device mps
.venv/bin/python native/tests/tools/library_peer.py split --root /tmp/some-empty-folder --source test-tracks/1.m4a
```

Each run writes a JSON record to `native/artifacts/bench/`. Use `debug` in place of `release` for the other build. The test tracks are not in git; the model for the native engine is exported once per machine by the slow lane (see `native-engine-spike.md`).
