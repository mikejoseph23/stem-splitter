# Worker Summary: M6 Native Window Model

**Status: Completed.** The product code holds the gate with room to spare (Engine Decision stays A).

- Start: 2026-12-01 17:39
- End: 2026-12-01 18:19
- Commits: `ec7f48d` (Add the native Core ML window model and make it the default engine); `22001cb` (M10's two Engines.cs changes: Python path from `SettingsStore`, `SettingsJsonFile` removed, `SettingsFileException` kept; fast gate GREEN in 26 s, 643 tests)

## Checklist

- [x] **`NativeWindowModel : IWindowModel`**, engine kind `coreml`, in `StemSplitter.Engine.Native`. Compute units `CPUAndGPU`, Core ML defaults otherwise, exactly as the spike. Swift dylib `native/shim/stemmodel-mac/` (`libstemmodel.dylib`, ABI 3: `scm_compile`, `scm_load` (now checks tensor names and shapes), `scm_predict` (whole call in an autorelease pool), `scm_free`, plus the spectral functions below). Compile cache: `<data>/models/<id>/cache/<first 16 hex of the tree hash>/htdemucs.net.mlmodelc`, compiled to a temp name and renamed, stale keys removed, a compile that fails to load is redone once. Registered in `StemSplitterHost.Engines.cs` via `NativeWindowModelFactory`.
- [x] **`DemucsSpectral`** in `Core/Dsp/` (`_spec`, `_ispec`; managed radix-2 double FFT in `ComplexFft.cs`, no native dependency). Golden vectors from HTDemucs' own `_spec`/`_ispec`: `scripts/make_golden.py --spectral` writes `native/golden/dsp/` (2.7 MB, README included). Max difference 2.4e-7 of peak; tests allow 2e-6.
  - **Share measured:** managed is 9.1 to 9.5% of window time in a Release build but 31 to 32% in a Debug build (the slow lane is Debug; it left the speed gate a 2% margin, 42.2x vs 41.2x). So I added the Accelerate path: the whole spec/ispec on vDSP in the same Swift library (`scm_spectral_create/free`, `scm_spec`, `scm_ispec`, which also adds the time branch). It is the default (`NativeWindowModelOptions.Spectral = SpectralBackend.Accelerate`); managed stays the portable reference. Accelerate share: 4.0 to 5.1% in either build. The two backends' stems differ by at most 2.8e-7.
  - **Deviation:** the plan says "behind an interface in Platform". It lives in `Engine.Native` (`SpectralBackend`, internal `ISpectralPath`), because Engine.* may reference only Core and the code belongs in the same native library as the model. No Platform file was touched.
- [x] **Export hardened:** `native/spikes/engine/.venv-export/bin/python scripts/export_native_model.py` (about 20 s total) exports from the official weights, checks the package on the GPU against PyTorch (128.8 dB; refuses below `--min-snr`, default 90), installs `<data>/models/htdemucs/htdemucs.net.mlpackage` with its `.tree.sha256`, writes `<data>/model-archives/htdemucs.net.mlpackage.zip` (stored, deterministic), clears the old compile cache, and adds or replaces the `htdemucs` entry in `<data>/models/manifest.json` with a `coreml` entry (`unpack: zip`, archive SHA-256 and size, `file://` URL), keeping other ids. `--data-dir` or `STEM_DATA_DIR`, else the per-OS default. The M1 spike mode is still there behind `--out DIR`.
- [x] **Native is the default when installed; `STEM_ENGINE=python` forces the sidecar.** `WindowModelRegistry` (my file now) gained `WindowModelRegistryOptions(ForcedEngine, FallbackEngine)` and `ChooseAsync`. Production: manifest engine if installed and runnable, else python fallback (logged with the reason); forced kind wins; forcing coreml never falls back. Production `IWindowModel` now resolves through the registry. Without options the registry behaves exactly as M5 left it (M5's tests unchanged and green).
- [x] **Warm-up at load** (one window, about 0.28 s), and **load progress through `IProgress<EngineLoadProgress>`** (stages Compiling (first run only), Loading, WarmingUp, Ready). `IWindowModelFactory` got a `Create(entry, dir, progress)` overload as a default interface method, so existing factories are unaffected. `EngineLoadMonitor` (singleton) holds the latest step for a UI.
- [x] **Repeatability slow test:** 0 of 30 windows differ alone, 0 of 30 while a second Core ML instance runs windows flat out on another thread (every run, 4 runs).
- [x] **Slow tests:** quality gate (worst stem 91.6 dB, synthetic bass; real clips at least 114.5 dB); native chunked equals whole-file (difference 0); speed through `BenchmarkRunner`: whole file `1.m4a` 56.1x and 55.8x (Debug), 68.3x and 69.1x (Release) against the 41.2x floor (80% of 51.5x); warm 10 s chunk 0.197 to 0.200 s (Debug), 0.166 to 0.169 s (Release); load plus first chunk, cached, 0.36 to 0.41 s.
- [x] **Production measurements** recorded in `native-engine-spike.md`, new section before "Reproduce". I also added `--out native/spikes/engine/models` to the two spike export commands in that file: without `--out` the script now installs.
- [x] **Gate held:** nothing to report to switch the Engine Decision.

## Files

New: `native/shim/stemmodel-mac/{StemModel.swift,build.sh,README.md}`, `native/src/StemSplitter.Core/Dsp/{ComplexFft,DemucsSpectral}.cs`, `native/src/StemSplitter.Engine.Native/{CoreMLInterop,CoreMLCompileCache,NativeWindowModel,NativeWindowModelFactory,SpectralPath}.cs`, `native/golden/dsp/*`, `native/tests/StemSplitter.Engine.Native.Tests/*.cs`, `native/tests/StemSplitter.Core.Tests/Dsp/*.cs`.
Changed: `Core/Engine/WindowModelRegistry.cs`, `Hosting/StemSplitterHost.Engines.cs`, `Engine.Native/{AssemblyInfo.cs,.csproj}`, the Engine.Native test csproj, `scripts/export_native_model.py`, `scripts/make_golden.py` (spectral mode only), `native-engine-spike.md`.

## Tests

- `native/gate.sh fast` (under the merge lock, just before the commit): **GREEN in 27 s**, 643 .NET tests, 0 failed, Python/JS lane green. My additions: 27 fast tests in Engine.Native.Tests (compile cache, factory checks, engine choice, host wiring, Accelerate spectral vs goldens) and 17 in Core.Tests/Dsp.
- `native/gate.sh slow`: **GREEN in 143 s**, 33 tests, 0 failed (7 are mine, run alongside the Python sidecar's slow tests), then `pytest -m slow` green.
- Native slow tests run directly 4 more times (2 Debug, 2 Release), all 7 passing; numbers above.
- Fast lane does not depend on a model: every test uses temp data roots; the native fast tests need only the shim (they return early where Core ML does not exist).

## Notes for the orchestrator

- **Contract additions (non-breaking), for the Contracts section:**
  - Engine: `IWindowModelFactory.Create(entry, dir, IProgress<EngineLoadProgress>?)` (default method); `EngineLoadStage`, `EngineLoadProgress`, `EngineLoadMonitor`; `WindowModelRegistryOptions(ForcedEngine, FallbackEngine)` with `STEM_ENGINE`; `EngineChoice` and `WindowModelRegistry.ChooseAsync`; `CreateAsync(modelId, progress)`.
  - Model Manifest: suggested text: "The manifest holds one entry per model id, naming the engine that model prefers. The native export replaces the `python` entry for `htdemucs` with a `coreml` one; the app falls back to `python` by itself when the native engine cannot run, so the `python` entry need not be listed. Export archives live in `<data>/model-archives/`; the Core ML compile cache is `<data>/models/<id>/cache/<tree-hash prefix>/` and is disposable."
- **Engine Decision block, suggested addition to "Measured speed and quality":** "Product code (M6, `BenchmarkRunner`): 68.3x to 69.1x Release, 55.8x to 56.1x Debug; warm 10 s chunk 0.17 s Release, 0.20 s Debug; worst stem 91.6 dB; repeatable under GPU contention. Spectral steps on Accelerate (default) or managed `DemucsSpectral`."
- **Tracker note for M6:** "`ec7f48d`; Core ML engine default when installed, 68x Release / 56x Debug, warm chunk 0.17 s; spectral on Accelerate (managed was 31% of a window in Debug)".
- **For M8/M14:** the owner's data root has no native model yet (I never touched it). Until the export is run there, the app keeps running the Python sidecar. The slow lane exports once per machine into `native/artifacts/test-data/` (needs the export venv) and installs from that zip into temp roots.
- The production host's slow tests read `STEM_ENGINE` from the shell (production path); `STEM_ENGINE=python` in the shell would make `NativeModelFixture` fail its type check.
- Memory note: the benchmark's working-set sample read 2.6 to 4.9 GB with a 339 s clip and two models alive in the test process; the engine's own buffers are about 70 MB per model. M14's footprint measurement with one track is still to do.

## Review Materials

- `/Users/michaeljosephwork/git/stem-splitter/native-engine-spike.md` ("Production measurements")
- `/Users/michaeljosephwork/git/stem-splitter/native/shim/stemmodel-mac/README.md`
- To make the native engine the owner's default (writes to `~/Library/Application Support/stem-splitter/`, about 20 s): `native/spikes/engine/.venv-export/bin/python scripts/export_native_model.py` from the repo root.
