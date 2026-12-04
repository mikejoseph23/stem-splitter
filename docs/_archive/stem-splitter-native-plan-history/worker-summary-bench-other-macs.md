# Worker summary: benchmark the MacBook Air and the iMac

Status: done. Start 2026-12-01 23:49, end 2026-12-02 00:12. Commit: `570ab94` (only `hardware-benchmarks.md`, not pushed).

## MacBook Air M4 (24 GB, macOS 27.2.1, fanless)

- Power: AC Power, battery 40% and charging. Not idle: load average about 5.5 to 5.9 (22 earlier), so the numbers are floors.
- Engine `coreml`, default `cpuAndGPU` units. Three default runs: load 0.59 s, cold 0.71 s, warm 10 s chunk 0.69 s, 10.3x realtime, window p50 / p99 0.340 / 0.348 s, peak 712 to 713 MB, tier GPU.
- Live delay D from calibration (p99 0.347 s): 7.80 + 0.69 + 0.5 = 8.99 s. It works.
- Heat test (20 back to back 120 s runs, 5.5 min): 10.2x falls to 7.6x to 8.0x (about 25%), warm chunk 0.68 to 0.89 s, p99 0.34 to 0.50 s. Hot D would be 9.30 s; the 1.19 s budget still covers a 0.50 s window, so live keeps up with less margin. Other load on the Air confounds part of the drop; `pmset -g therm` showed no warning.
- No signing or quarantine step needed (rsync leaves no quarantine flag). `bench` does not use ffmpeg. The Air does have ffmpeg at `/opt/homebrew/bin` (the SSH PATH hides it), contrary to the task note.

## iMac 2017 (i7-7700K, Radeon Pro 580, 32 GB, macOS 15.7.4)

- **The shipped code refuses it**: `NativeWindowModelFactory.PlatformProblem()` (`native/src/StemSplitter.Engine.Native/NativeWindowModelFactory.cs:44`) rejects any non-arm64 process, and the Python sidecar cannot run (no Intel torch 2.6 wheel, no Python engine). A stock `osx-x64` build says "the engine could not start" and `bench` errors.
- Row comes from a scratch copy with that one check disabled (`false && ...`); nothing in the repo changed.
- Three default runs: load 4.8 s, cold 2.15 s, warm 2.06 to 2.07 s, 3.4x to 3.5x, p50 / p99 1.02 / 1.03 s, peak 1525 to 1692 MB, tier GPU (just over the 3x line). A 180 s run measured 3.0x but was sampled over SSH at the same time. Load average about 2.
- Compute units: default `cpuAndGPU`; the two Radeon accelerators in `ioreg` read 90 to 99% utilisation during bench (0 to 4% idle), so it runs on the GPU.
- Correctness: one 7.8 s real-music window vs the Mac Studio, 122 dB SNR overall (116.7 to 129.5 dB per stem, max sample diff 4.4e-6). Air vs Studio: 125 dB.
- D from calibration (p99 1.026 s): 7.80 + 2.05 + 0.5 = 10.35 s. Technically workable at 3.4x, but a long delay with thin headroom.

## Intel build changes needed

1. `native/shim/stemmodel-mac/build.sh`: hardcodes `osx-arm64` and exits 0 on non-arm64. Needs an `osx-x64` mode: `swiftc -O -emit-library -module-name StemModel -target x86_64-apple-macos15.0 -Xlinker -install_name -Xlinker @rpath/libstemmodel.dylib` into `build/osx-x64/` (compiles unchanged on Apple Silicon host).
2. `NativeWindowModelFactory.PlatformProblem()`: drop or relax the Arm64 check (the engine works on Intel with a Radeon).
3. `native/src/StemSplitter.Platform` and `StemSplitter.Engine.Native` csproj: the RID defaults to the SDK's RID, so an `osx-x64` publish silently ships the arm64 `libstemaudio.dylib` unless `-p:StemAudioRid=osx-x64` (and `StemModelRid`) is passed. Make them follow `RuntimeIdentifier`.
4. `install-cli.sh` and `native/gate.sh` are arm64 only.
5. `build.sh osx-x64` for `libstemaudio` worked unchanged. It writes into `native/src/StemSplitter.Platform/runtimes/osx-x64/` (gitignored); I deleted that folder afterwards.

## Cleanup (both Macs, verified 2026-12-02 00:15)

I created no start marker, so "created by my runs" was decided by birth time after 23:49 on 2026-12-01 plus the names (`stem-splitter`, `Cmp`). Each item below was born during my runs.

Removed on the MacBook Air:

- `~/stem-bench-tmp/` (build, 210 MB model archive, unpacked model, data and bench reports, cmp tool).
- `~/Library/Caches/stem-splitter/` (200 MB Core ML e5 bundle cache, born 23:56:36, written by the CLI runs; it held nothing else).
- `~/Library/Caches/Cmp/` (200 MB Core ML cache from the single-window comparison tool, born 00:09).
- `$TMPDIR/TemporaryItems/NSIRD_stem-splitter_euRQIL` (empty macOS temp folder).

Removed on the iMac:

- `~/stem-bench-tmp/`.
- `~/Library/Caches/stem-splitter/` (200 MB, born 00:03:47) and `~/Library/Caches/Cmp/` (200 MB, born 00:08).
- Six empty `$TMPDIR/TemporaryItems/NSIRD_stem-splitter_*` folders.

Proof after removal, same commands on both machines: `ls -d ~/stem-bench-tmp ~/Library/Caches/Cmp ~/Library/Caches/stem-splitter` reports "No such file or directory" for all three; a `find` of `~/Library/Caches`, `~/Library/Application Support`, `$TMPDIR` and `/tmp` for `stem-splitter`, `Cmp`, `stem-bench`, `StemModel*` and `*mlmodelc*` finds nothing of mine (the Air lists one Apple-owned `com.apple.VisualIntelligenceCore/e5-models/...mlmodelc`, not mine); `ps` shows no process of mine. A `find ~ -newermt "2026-12-01 23:49"` outside `~/Library` and `~/Pictures` returns nothing on the iMac. On the Air it returns only the owner's own activity (`.zsh_history`, three `.dmg` files in `~/Downloads`), none created by me. Nothing was installed on either machine; `~/.dotnet`, `~/.nuget` and `~/Library/Application Support/dotnet` were not modified.

The self-contained single-file builds (no native library self-extract) wrote nothing to `~/.net`. The Core ML cache folders are the one place my runs wrote outside `~/stem-bench-tmp/`; setting `TMPDIR` would not have moved them.

Local (Mac Studio): scratch builds remain in `/private/tmp/claude-503/-Users-michaeljosephwork-git-stem-splitter/6927a9bc-8e38-492f-aa92-7e7eb200dc2c/scratchpad/bench-macs/`. A mistyped local rsync briefly created stray host-named folders under `native/`; removed. Repo status shows only the M15 worker's `native/spikes/capture/`.
