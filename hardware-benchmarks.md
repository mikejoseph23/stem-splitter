# Hardware Benchmarks

What `stem-splitter bench` measured on real machines. **Only three machines have been measured (a Mac Studio, a MacBook Air and a 2017 iMac).** Nothing here says what any other Mac, PC or laptop can do, and no hardware requirement should be published from it. To add a row, run `stem-splitter bench` on the machine (see the end of this file) and copy the numbers in.

## Results

| Machine | OS | Engine | Model | Load | Cold 10 s chunk | Warm 10 s chunk | Speed (60 s synthetic clip) | Window p50 / p99 | Peak memory | Tier | Measured |
|---|---|---|---|---|---|---|---|---|---|---|---|
| Mac Studio, Apple M3 Ultra, 32 cores, 512 GB | macOS 27.2.1 | `coreml` (native) | `htdemucs` | 0.37 s | 0.19 s | 0.17 s | 42.3x to 42.5x | 0.081 / 0.082 s | 735 to 957 MB | GPU | 2026-12-02 |
| MacBook Air, Apple M4, 10 cores, 24 GB (fanless) | macOS 27.2.1 | `coreml` (native) | `htdemucs` | 0.59 s | 0.71 s | 0.69 s | 10.3x | 0.340 / 0.348 s | 712 to 713 MB | GPU | 2026-12-02 |
| iMac 2017, Intel Core i7-7700K (4 cores), Radeon Pro 580, 32 GB | macOS 15.7.4 | `coreml` (native, patched build, see below) | `htdemucs` | 4.8 s | 2.15 s | 2.06 to 2.07 s | 3.4x to 3.5x | 1.02 / 1.03 s | 1525 to 1692 MB | GPU (just over the line) | 2026-12-02 |

Three consecutive default runs (`bench`, no options), Release build, on temporary library and data roots with the native model installed from the slow-lane fixture. The machine was not idle: its load average was about 7 throughout (other work running on the Mac), so the speed is a floor and not a best case. Earlier figures on this machine are higher because they were taken on other clips or under other conditions: 68x to 69x for the engine alone on a whole real track (`native-benchmark-results.md`, M6), and about 33x to 35x end to end with decode and storage (M8).

### MacBook Air M4

Same method as the Mac Studio (three consecutive default runs, Release self-contained build, temp library and data roots under `~/stem-bench-tmp`, native model installed from the slow-lane archive through `models install`). It was on mains power (`pmset`: AC Power, battery 40% and charging) but **not idle**: load average 5.4 to 5.9 (it had been 22 minutes earlier), so these are floors. No signing or quarantine step was needed (files copied with rsync carry no quarantine flag). `bench` does not use ffmpeg.

Heat test: back to back `bench --seconds 120` runs for 5.5 minutes (20 runs). The speed fell as the fanless Air warmed, then levelled:

| Time into the test | Speed | Warm 10 s chunk | Window p50 / p99 |
|---|---|---|---|
| 0 to 1.5 min | 10.2x | 0.68 s | 0.334 / 0.341 s |
| 2 to 3 min | 9.1x to 9.9x | 0.69 to 0.75 s | 0.36 / 0.40 s |
| 3.5 to 5.5 min | 7.6x to 8.0x | 0.82 to 0.89 s | 0.43 / 0.48 to 0.50 s |

That is about a 25% drop, with the window p99 rising from 0.34 s to 0.50 s. The load average (other work) stayed at 5 to 6 throughout, so some of the drop may be that and not heat; `pmset -g therm` reported no thermal warning. The live delay the tier calibration stored is D = 7.80 s window + 2 x 0.347 s p99 + 0.5 s = 8.99 s. The hot p99 of 0.50 s would give 9.30 s, and the compute budget (1.19 s) still covers a 0.50 s window, so live mode keeps up on the Air at 7.6x or better; it just ran with less margin than the cool figure suggests.

### iMac 2017 (Intel)

**The shipped code refuses this machine.** `NativeWindowModelFactory.PlatformProblem()` returns "The Core ML engine needs an Apple Silicon Mac" on any non-arm64 process, and the Python sidecar cannot run here (torch 2.6 has no Intel macOS wheels, and there is no Python engine installed), so a stock build reports "the engine could not start" and `bench` fails. The row is from a **scratch build with that one architecture check disabled** (not committed, not in the product). Everything else is unmodified: the self-contained `osx-x64` CLI, `libstemaudio` built with `build.sh osx-x64`, and `libstemmodel` built for `x86_64-apple-macos15.0` by hand (its `build.sh` hardcodes arm64 and exits on non-arm64). Two build gotchas: the `osx-x64` publish picks up the **arm64** `libstemaudio.dylib` unless `-p:StemAudioRid=osx-x64` is passed (and `StemModelRid` has the same default), and `StemModel.swift` compiles for x86_64 without changes.

What it measured: Core ML ran the model with the default `cpuAndGPU` compute units. During a bench run the two Radeon accelerator entries in `ioreg` sat at 90% to 99% device utilisation (0% to 4% idle), so the work is on the Radeon Pro 580 and not only on the CPU. Output is correct: one 7.8 s window of real music (`test-tracks/1.m4a`, 40 s in) separated on the iMac matches the Mac Studio's output at 122 dB SNR overall (116.7 to 129.5 dB per stem, largest sample difference 4.4e-6; the Air is 125 dB against the Studio).

Speed is just over the GPU tier line (3x and a 3 s warm chunk): 3.4x to 3.5x on three runs, and a single 180 s run measured 3.0x, though that run was being sampled with `top` and `ioreg` over SSH. The iMac was lightly loaded (load average 2). Live delay stored by calibration: D = 7.80 + 2 x 1.026 + 0.5 = 10.35 s. That would work technically (about 3.4x realtime is well above the 1x live needs), but the delay is long and the headroom over the tier threshold is thin. Cold load plus first compile took 4.8 s on each run. Peak memory is the whole process (1.5 to 2.0 GB).

The tier rule (GPU tier needs at least 3x realtime and a warm 10 s chunk in 3 s or less) classified the Mac Studio and the Air as GPU with a wide margin and the iMac with a thin one; it says nothing about where other machines fall.

## Live capture on the Mac Studio (M20 part B)

Only the Mac Studio has run a live session. Details, method and every table are in `live-capture-results.md`.

| Measure | Result |
|---|---|
| Live delay `D` the app states | 8.46 to 8.48 s (window 7.8 s + 2 x 0.083 s window p99 + 0.5 s) |
| Delay measured end to end (tap to output) | `D` plus 60 to 100 ms at the start of a session (8.53 to 8.57 s), `D` plus 18 to 47 ms after a rejoin of the live edge. Good to about 5 ms; no loopback cable was connected, so it was not heard at the speaker. |
| Model windows inside a live session | p50 0.114 s, p99 0.137 s (10 minute simulated capture); late windows 0 in every run, 30 minutes included |
| 30 minute capture by app | 0 underruns, 0 drift corrections, queue fill within 21 ms of where it started; the app used about 70% of one of 32 cores and 750 to 880 MB |
| Monitor round trip, as the device reports it | 27.3 ms (output 17.3 ms + input buffer 10.0 ms) on the Mac Studio Speakers with the Scarlett 2i2 as the input; not checked through a loopback |

No other machine has run a live session: the MacBook Air and the iMac were benchmarked with `stem-splitter bench` only, so their live delay is the figure their calibration would compute, not a measurement.

## How to add a row

```text
stem-splitter models install htdemucs     # once, if the model is not installed
stem-splitter bench                       # prints the table and writes a JSON report to the data folder's bench folder
stem-splitter bench --json -o report.json # the same, machine readable
```

Run it with the machine otherwise idle and note its load. Keep the JSON report next to the row if it is worth keeping; the report records the CPU, core count, memory, OS, engine and the per-run chunk times.

## Not measured

- Any Mac other than the three above (M3 Ultra, M4, Intel i7-7700K). No M1, M2 or M3 chip, no Pro or Max chip other than the Ultra, no battery-powered run.
- Any Intel Mac with the shipped build: it refuses to start the engine (see the iMac notes), so the iMac row needs a code change before it is a supported configuration.
- The CPU-only tier on any machine (live capture is refused there by design; the file player splits first and then plays).
- Windows and Linux (no native engine for them yet; the ONNX Runtime CPU route measured 12x in the engine spike, on this Mac, not on other hardware).
