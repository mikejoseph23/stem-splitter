# Worker Summary: M1 Engine Spike

**Status:** Completed. **Outcome A (native).**

## Engine Decision block (paste into the plan)

| Field | Value |
|---|---|
| Outcome | `A` (native) |
| Route and runtime | Route 3: Core ML directly, float32 ML Program, compute units `CPUAndGPU`, called from C# through a Swift dylib with a C ABI (`scm_compile`, `scm_load`, `scm_predict`, `scm_free`; spike source `native/spikes/engine/coreml-shim/StemCoreML.swift`). Network only in the model; STFT, iSTFT, normalization and window grid in C# (`native/spikes/engine/Harness/Stft.cs`, `Grid.cs`). Needs macOS 15+ on Apple Silicon. EngineKind id: `coreml`. Route 1 (ONNX Runtime, STFT in graph) failed on speed (0.36x on Core ML); route 2 (ONNX Runtime, STFT outside, Core ML provider) was fast (27x to 30x) but not repeatable on the GPU (down to 32 dB under GPU contention), so it fails quality. Routes 4 and 5 not tried. |
| Measured speed and quality | Mac Studio M3 Ultra, `1.m4a` (339 s): 51.5x / 51.3x / 51.7x realtime whole file; warm 10 s chunk 0.341 / 0.350 / 0.343 s; load plus first chunk 0.70 s cached (2.2 s on the fresh-compile run, package compile 0.25 s). Worst stem 101.7 dB against the Python reference (real clips 114.5 dB or more); 0 of 500 repeated windows differ, 400 of them with other GPU work running. Same-day Python baseline: 50x, 0.35 s. CPU tier: Core ML `CPUOnly` 17.3x (warm 1.0 s); portable ONNX Runtime CPU 12.3x to 12.6x (warm 1.4 to 1.6 s). Details: `native-engine-spike.md`. |
| Model file and how it is produced | `htdemucs.net.mlpackage` (210 MB directory; compiled `.mlmodelc` 200 MB, cached under the data root), produced from the official weights by `scripts/export_native_model.py --target coreml-net` in its own venv (torch 2.6.0, demucs 4.0.1, coremltools 9.0; the `export` extra in `pyproject.toml`). Inputs `mix` [1,2,343980], `spec` [1,4,2048,336]; outputs `spec_out` [1,4,4,2048,336], `wave_out` [1,4,2,343980]; stems = iSTFT(spec_out) + wave_out. The same script also writes `htdemucs.net.onnx` (174 MB; portable CPU tier and WebGPU candidate). Never committed; delivered behind the manifest with SHA-256 over the package's files. |

**Tracker note for M1:** "Outcome A: Core ML direct via Swift shim, 51x, 0.34 s warm chunk, ≥101.7 dB; ORT Core ML provider not repeatable on GPU". Status ✅ Complete, duration 51 min.

## Times

- Start: 2026-12-01 16:46
- End: 2026-12-01 17:38

## Checklist

- [x] Environment confirmed: arm64 SDK 10.0.201 reports `osx-arm64`; `.venv` torch 2.6.0, torchaudio 2.6.0, demucs 4.0.1; `htdemucs` weights cached.
- [x] Same-day baseline: 49.8x / 50.3x, warm chunk 0.35 s both runs.
- [x] Reference set: `native/spikes/engine/make_reference.py` writes synthetic 20 s, first 60 s of `1/2/3.m4a`, one raw window, and all of `1.m4a` decoded, under `native/spikes/engine/ref/` (gitignored).
- [x] C# harness `native/spikes/engine/Harness` (arm64 SDK, own `Directory.Build.props/.targets/.Packages.props` in `native/spikes/`, not in the solution): load, first-ever compile, cold and warm chunk, whole-file RTF, peak RSS, per-stem SNR, plus a repeatability check (`--repeat N`).
- [x] Export: `scripts/export_native_model.py` (re-runnable; `onnx-full`, `onnx-net`, `coreml-net`; writes a manifest with SHA-256 and a parity check).
- [x] Routes in order: 1 failed (speed), 2 failed (repeatability/quality under GPU contention), 3 passed; stopped there.
- [x] Gate on the Mac Studio, `htdemucs`: all items pass for route 3.
- [x] Outcome B not needed.
- [x] CPU-only measured (Core ML `CPUOnly` and ONNX Runtime CPU).
- [x] `native-engine-spike.md` written (results per route, decision, export command, tensors, STFT details, compile time, memory, WebGPU notes).
- [x] Engine Decision block and tracker note: text above, for the orchestrator to apply (plan not edited).
- [x] `.gitignore` lines added (M2 committed them in `a81c245` along with its own; I also added `*.onnx.data`, `native/spikes/**/.venv-export/`, `native/spikes/**/bin/`, `native/spikes/**/obj/`).

## Files and commit

Commit `1d69f8fd66768052579cc1e2e593c365bd15d5cf` ("Engine spike: htdemucs runs natively through Core ML"):

- `native-engine-spike.md`
- `scripts/export_native_model.py`
- `pyproject.toml` (`export` extra: demucs, onnx, onnxruntime, coremltools, einops; not installed into `.venv`)
- `native/spikes/Directory.Build.props`, `Directory.Build.targets`, `Directory.Packages.props`
- `native/spikes/engine/make_reference.py`
- `native/spikes/engine/Harness/` (`Harness.csproj`, `Program.cs`, `Grid.cs`, `Stft.cs`, `OrtModels.cs`, `CoreMLModel.cs`)
- `native/spikes/engine/coreml-shim/` (`StemCoreML.swift`, `build.sh`)

Nothing under `native/spikes/` is tracked beyond source; models, ref data, the export venv, the built dylib and bin/obj are ignored (checked with `git ls-files`).

## Tests

- `native/gate.sh fast` under the merge lock: GREEN in 26 s. .NET: 330 tests, 0 failed. JS: 46 passed, 0 failed. Python fast lane ran inside the gate and passed (gate.sh does not print the count).
- The spike itself is measurement, not tested code; parity checks are in the harness output (window parity 132.4 dB, clips at least 101.7 dB).

## Issues and notes for the orchestrator

- **Plan text to change:** the plan's Decisions table and M6 assume ONNX Runtime with the Core ML provider first. The chosen route is Core ML direct through a Swift shim, so M6 needs a `native/shim/` Swift dylib (like `stemcapture-mac`), and `Microsoft.ML.OnnxRuntime` is only needed if the portable CPU tier on ONNX Runtime is built. No contract change: `IWindowModel` fits as is (one window in, stems out).
- **Model Manifest contract:** the model is a directory (`.mlpackage`); the manifest's SHA-256 must be defined over its files (the export script hashes sorted relative paths plus contents). Please check the Model Manifest contract allows that; I did not edit it.
- **Repeatability test for M6/M8 slow lane:** same window many times, with other GPU work running, must be bit-identical. This is what exposed route 2.
- Numbers were taken under contention (load average 8 to 22; M3 tests, other builds, the owner's player). Pairs agree within 3 percent for route 3.
- First-ever compile caveat: the package had already been loaded from Python on this machine, and Core ML keeps a system cache; a clean machine may take a few seconds more (budget is 10 s).
- coremltools 9.0 + numpy 2 needs a one-function patch during conversion (in the script); `torch.export` fails on demucs' transformer.
- Never touched port 8377, the real library or `.venv` (only read with it).

## Review Materials

- `/Users/michaeljosephwork/git/stem-splitter/native-engine-spike.md` (results and decision)
- Re-run the chosen route from the repo root: `native/spikes/engine/coreml-shim/build.sh && /usr/local/share/dotnet/dotnet build -c Release native/spikes/engine/Harness && native/spikes/engine/Harness/bin/Release/net10.0/osx-arm64/Harness --route coreml-direct --units CPUAndGPU --repeat 100` (needs the reference set and export from the doc's Reproduce section; both are already on disk on this machine).
