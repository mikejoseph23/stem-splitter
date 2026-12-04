# Worker Summary: M9 Audio I/O Shim

**Status:** Completed

**Start:** 2026-12-01 17:05. **End:** 2026-12-01 17:46.

**Commits:** `536a312` (shim, engine, tests), `ddb70c3` (hardware test allocator made app-like, README numbers), `5543e33` (HostTests asserts the device stays closed).

## Checklist

- [x] **miniaudio 0.11.26 vendored unmodified** (`native/shim/stemaudio/miniaudio.h`, sha256 `6b376c7f…3e0e`), README says how to update it. One C file, `stemaudio.c`, with a flat `sa_*` ABI covering the whole Audio Engine Seam (plus stats, test hooks and an ABI version check).
- [x] **`build.sh [rid]`** builds `libstemaudio.dylib` into `native/src/StemSplitter.Platform/runtimes/<rid>/native/` with `clang`, no admin. Incremental (no-op when up to date; full build about 2 s). `osx-arm64` built and tested; `win-x64` and `linux-x64` commands documented in the header, not run. Binaries gitignored (the existing `runtimes/` rule). `gate.sh` already runs it first.
- [x] **SPSC lock-free ring** of interleaved stem frames. Callback: per-stem gain with a 662-frame (15 ms) linear ramp, stereo sum, monitor input, master gain (ramped too), peak meters. Atomics only: no locks, allocation or system calls.
- [x] **Clock:** frames actually consumed, generation, underrun count (episodes), device output latency (Core Audio's own report plus resampler delay), published with a seqlock. `Flush` publishes a discard index plus new generation; the callback skips stale frames before playing anything.
- [x] **Input:** duplex when input and output ids match; otherwise a second capture device feeding a monitor ring read by a PI-controlled fractional reader (drift handled; integral reported as `DriftPpm`). Monitor path, raw input tap, post-master record tap are separate rings. Tested offline at +500 and -300 ppm: no underrun/overrun, estimate within 25 ppm.
- [x] **Devices:** enumeration with stable ids (Core Audio UID) and names; a null output id follows the system default (miniaudio reroutes; counted); a vanished device (unrequested stop or `DeviceIsAlive` false) sets `Lost`, makes `Output` `Capability(false, "The audio device was disconnected. Choose another output device.")` and makes `Start` throw that sentence. A vanished separate input device only sets `InputLost`.
- [x] **`sa_test_render`** runs the callback's own mix offline; `sa_test_push_input`, `sa_test_notify` and `sa_test_resample` cover the input, event and resampler paths.
- [x] **`MiniAudioEngine : IAudioEngine`** in `Platform/Audio/` with `DllImport` bindings. Missing or unloadable library gives `Capability(false, "audio library not built; run native/shim/stemaudio/build.sh")`; a stale one (ABI or record sizes differ) gives "audio library is out of date; …". Never crashes. `MacAudioEngine` now derives from it, so `StemSplitterHost.cs` needed no change.
- [x] **Resampler finding (in the shim README):** on macOS, miniaudio pins the Audio Unit to the device's nominal rate and converts 44.1 kHz itself with its linear resampler. Measured 44.1 to 48 kHz: -1.5 dB and residual -20 dB at 10 kHz, -3.4 dB at 15 kHz; raising the low-pass order (4 to 8) changes nothing. Neither plan option fixes that, so the devices use a windowed-sinc resampler (Kaiser, 32 zero crossings) through miniaudio's custom-resampler vtable (miniaudio unmodified): 0.00 dB, residual -91 to -116 dB, 0.7 ms delay. The speakers here run at 48 kHz, so this is always active.
- [x] **Fast tests through `sa_test_render`:** gains, ramp shape, mid-ramp retarget, mute to exact silence, stereo sum, meters (post-fader pre-master, reset on read), generation flush (including two flushes before the callback runs), underrun silence and episode counting, ring capacity, duplex monitor, record and input taps, drift, device events, probe failures, resampler quality.
- [x] **Hardware lane** on the default output (Mac Studio Speakers): enumeration, start/stop by id, 60 s four-stem playback at -30 dBFS with zero underruns while a managed thread allocates heavily. Measured: device 48 kHz, period 480 frames (10 ms), callbacks 441 frames at 44.1 kHz (473 on the first), **output latency 17.3 ms**, 147 forced compacting gen-2 collections (longest 7 ms), load average 326. Passed twice in a row.

## Tests

- `native/gate.sh fast`: **GREEN in 26 s**, 518 .NET tests, 0 failed, cross-builds and Python/JS lane green (final run before `ddb70c3`, under the merge lock).
- Platform.Tests fast: 43 passed. Hardware-tagged: 3 passed (twice).
- `native/gate.sh hardware` itself could not complete during my final window: another worker's in-progress `WavExportTests.cs` broke the solution build (xUnit1051). I ran the same Hardware-tagged tests with `dotnet test --project tests/StemSplitter.Platform.Tests -- --filter-trait "Lane=Hardware"` instead. The orchestrator should run `native/gate.sh hardware` once the tree builds.

## Files

Mine: `native/shim/stemaudio/{miniaudio.h, stemaudio.c, build.sh, README.md, resampler-check.c}`, `native/src/StemSplitter.Platform/Audio/{StemAudioNative.cs, MiniAudioEngine.cs}`, `native/src/StemSplitter.Platform/Mac/MacAudioEngine.cs`, `native/tests/StemSplitter.Platform.Tests/Audio/{MixerRenderTests, InputAndDeviceTests, ResamplerTests, DeviceHardwareTests}.cs`.

Outside my list, changed because I had to:

- `native/src/StemSplitter.Platform/StemSplitter.Platform.csproj`: appended an item that copies `runtimes/<rid>/native/*` for the RID being built next to the assembly (flows to every referencing project), so `DllImport("stemaudio")` resolves with no resolver.
- `native/tests/StemSplitter.Hosting.Tests/HostTests.cs` (that one test assigned to M9 by the orchestrator): in `Production_host_for_macos_builds_without_touching_a_device`, the M2 assertion "Output not supported, placeholder until M9" now checks that the engine is a `MacAudioEngine` and that its `Status` is `Closed`, so building the production host is still proven not to open a device (`536a312`, tightened in `5543e33`; gate fast green, 518 tests, 28 s).
- `THIRD-PARTY-NOTICES.md`: the existing miniaudio line now names 0.11.26 and says it is present.

## Notes for the orchestrator and later milestones

- **Contract (no change made; decide whether to promote):** additions live on `MiniAudioEngine`, not `IAudioEngine`: `Status` (Closed/Stopped/Running/Lost), `Stats` (`AudioEngineStats`), `QueuedFrames`, `BackendName`, `Close()`, `ResetTaps()`, `Dispose()`. M10 and M18 will likely want device-lost status and `ResetTaps` on the interface; today they see loss only through `Output` turning false and `Start` throwing.
- **Semantics M10 should know:** `Clock.Underruns` counts episodes (end of track counts once; silence before anything of a generation was queued never counts). After `Flush`, `Clock` reports 0 frames of the new generation immediately. `ReadInput` and the record tap are stereo 44.1 kHz. Taps are enabled at `Open`; call `ResetTaps()` before a recording. `SetStemGain` requires `Open`, like the fake.
- **Windows and Linux stubs left as they are:** no shim is built for those RIDs in v1. `MiniAudioEngine` is OS-neutral, so a later head can register it directly once `build.sh` grows those targets.
- **Feeder lead:** the callback is immune to GC, but the managed feeder is not. A 640 MB live set on the loaded machine produced multi-second pauses and two underrun episodes; M10's "about one second queued" is fine for app-like heaps.
- **Plan text to apply:**
  - What Is Verified, miniaudio row, right column: "Measured on the Mac Studio (M9): default output at 48 kHz, 10 ms period, 17.3 ms reported output latency. miniaudio converts to the device rate itself with a linear resampler (-1.5 dB, images -20 dB at 10 kHz); the shim replaces it with a windowed-sinc resampler through miniaudio's custom-resampler hook (flat, residual below -90 dB)."
  - M9 checklist: all items checked.

## Review Materials

- `/Users/michaeljosephwork/git/stem-splitter/native/shim/stemaudio/README.md`: design, the resampler measurement table and the hardware numbers.
- `/Users/michaeljosephwork/git/stem-splitter/native/artifacts/gate/audio-hardware.json`: latest hardware-lane measurements (regenerated by `native/gate.sh hardware`).
