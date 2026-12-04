# Worker summary: M5 Model Store, Tiers and Benchmark

**Status:** Completed (all 8 items). Fast gate red only on a file I do not own (see Test status).
**Start:** 2026-12-01 17:26  **End:** 2026-12-01 17:50 (approx.)
**Commit:** `b8d7b88` "Add the model store, engine registry, hardware tiers and benchmark"

## Work completed (against the checklist)

- [x] **Manifest types and parser.** `Core/Models/ModelManifest.cs`, `ModelManifestParser.cs`. Rejects, before any fetch: missing or non-64-hex SHA-256, file name with `/`, `\`, `:`, `..`, control chars or a `.part` suffix, URL that is not absolute `file://` or `https://` (plain `http://` only for loopback, which the HTTP test fixture needs), negative size, duplicate model ids or file names, unsafe model ids, empty sources, bad format number, and a non-`python` engine with no files.
- [x] **`ModelStore`** (`Core/Models/ModelStore.cs`). `LoadManifestAsync` (local file, `file://`, or https URL with `manifest.remote.json` as the saved copy and a warning when it falls back), `ListAsync`/`Status` (installed = every file present at its declared size; reports `PartialBytes`), `InstallAsync` (temp `<name>.part`, HTTP Range or seek resume, SHA-256 and size check, rename into place, progress callback, one automatic restart from zero if a resumed download fails its hash), `RemoveAsync`, `VerifyAsync` (re-hashes).
- [x] **`WindowModelRegistry`** (`Core/Engine/WindowModelRegistry.cs`) plus `IWindowModelFactory`. `CheckAsync` returns a `Capability` with a readable reason for: not in manifest, no factory for that engine kind, files not installed, factory refuses. `CreateAsync` throws `EngineException` with that same reason. `PythonWindowModelFactory` (Hosting) is satisfied when the interpreter runs and `stem_splitter`, `demucs` and `torch` are found by `importlib.util.find_spec` (not imported, so it is fast). Success is cached; failure is retried.
- [x] **Default manifest** written on first run when `<data>/models/manifest.json` is missing (python `htdemucs`, no files). A manifest named by URL or path never triggers the default.
- [x] **`BenchmarkRunner`** (`Core/Hardware/BenchmarkRunner.cs`). Load time, cold chunk, warm chunk (median of N), realtime factor over a synthetic clip (default 60 s) or a supplied `AudioBuffer`, process peak memory, window p50 and p99 (nearest rank), machine CPU, cores, memory, OS, engine kind, tier. `BenchmarkReport.ToJson()` gives camelCase JSON.
- [x] **Tier calibration** (`TierCalibrator`). Cold then warm 10 s chunk of noise (2 windows each, 4 windows total; gives up after the cold chunk if it took over 15 s). Saved in `settings.json` under the top-level key `tierCalibration` with engine, model and machine fingerprint; re-measured when any of the three changes. `STEM_TIER=gpu|cpu` overrides without measuring or saving; a bad value is ignored with a warning.
- [x] **`TierPolicy`**: `Tier?`, `PlayWhileSplitting`, `LiveCapture`, `PlayWhileSplittingReason`, `LiveCaptureReason`. `TierPolicy.From(calibration)`, `TierPolicy.Unmeasured`, and `TierCalibrator.CurrentPolicyAsync(descriptor)` (reads the saved answer, never measures).
- [x] **Tests**: 105 new fast tests (manifest accept and every reject; install from file URL and local HTTP fixture; hash and size mismatch leave nothing; dropped connection then resume with a Range request; seeded `.part`; server ignoring Range; corrupt `.part`; cancel and continue; remote manifest cache and fallback; registry reasons; tier thresholds; calibration with a manual clock; settings keys preserved; benchmark report; python factory with a stub runner; host wiring) and 2 slow tests.

## Slow lane number (for the record)

`BenchmarkSlowTests` against the real sidecar on the M3 Ultra (MPS), 30 s synthetic clip: **23.2x realtime** (an earlier run gave 25.2x), load 2.1 s, cold chunk 0.35 s, warm chunk 0.33 s, window p50 0.143 s, p99 0.151 s, tier Gpu, peak process memory 286 MB (sidecar memory is not included). Calibration measured Gpu at 30.8x in 0.7 s. M1 was timing on the GPU at the same time, so the figures are probably a little low. Print them with: `native/artifacts/bin/StemSplitter.Core.Tests/debug/StemSplitter.Core.Tests -class StemSplitter.Core.Tests.Hardware.BenchmarkSlowTests -showliveoutput` (`dotnet test` hides test output).

## Files

New: `native/src/StemSplitter.Core/Models/{ModelManifest,ModelManifestParser,DefaultManifest,ModelStore}.cs`, `native/src/StemSplitter.Core/Hardware/{BenchmarkRunner,BenchmarkSupport,MachineInfo,SettingsJsonFile,TierCalibration,TierPolicy,Tiers}.cs`, `native/src/StemSplitter.Core/Engine/WindowModelRegistry.cs`, `native/src/StemSplitter.Hosting/PythonWindowModelFactory.cs` (new file in Hosting; I own `StemSplitterHost.Engines.cs`, which is also edited), tests under `native/tests/StemSplitter.Core.Tests/{Models,Hardware}/`.
Modified: `native/src/StemSplitter.Hosting/StemSplitterHost.Engines.cs`. No shared files touched.

## Test status

- `native/gate.sh fast` was run once under the merge lock and is **red**, only because `native/tests/StemSplitter.App.Tests/InteractionTests.cs(203)` (M13's work in progress: `LocalFile` implements Avalonia's non-implementable `IStorageFile`) does not compile. Not my file; I committed anyway as instructed.
- Everything else in the gate was checked directly: Python and JS lane green (JS 46 pass), `StemSplitter.Core.Tests` 181 passed, `Hosting.Tests` 5 passed, `Engine.Python.Tests` 23 passed (fast lane, no failures), `StemSplitter.Hosting` builds for `win-x64` and `linux-x64`. Whole-gate time until the build stopped: 24 s. Core.Tests fast lane runs in about 3 s.
- Slow: 2 of 2 pass in about 8 s.
- Core could not build at first because M7's Library files were mid-edit; I used a scratch copy outside the repo until they compiled. Nothing from it was committed.

## Notes for the orchestrator and later milestones

- **M10 must fold into the settings store:** the top-level `tierCalibration` key in `settings.json` (`TierCalibrationStore`, `SettingsJsonFile` in `Core/Hardware`; read-one-key and replace-one-key, other keys preserved, temp file then rename, a non-JSON file is never overwritten). Also `models.manifestUrl` (today only `STEM_MODEL_MANIFEST` is read, in `StemSplitterHost.Engines.cs` via `ModelStoreOptions`) and `engine.python.path` (not wired: `PythonWindowModelOptions.PythonPath` is still null; `PythonWindowModelFactory` already passes the options through, so M10 sets it on the registered `PythonWindowModelOptions`). When M10 owns the file, delete `SettingsJsonFile` or make it a thin wrapper.
- **M6 (native route):** add the native entry to the default manifest in `DefaultManifest.Create()` (note the manifest on disk is only written when absent, so an existing first-run file will not pick it up; M6 needs a manifest-upgrade rule or to tell the owner to delete `manifest.json`), register an `IWindowModelFactory` with its `Kind` equal to the manifest `engine` value in `StemSplitterHost.Engines.cs`, and decide there which model id the app resolves. `IWindowModel` is still registered as `PythonWindowModel` directly; the registry exists but nothing routes through it yet. A host-level choice of engine by tier or Engine Decision is M6/M10 work.
- **Consumers of tiers:** resolve `TierCalibrator`, call `EnsureAsync(model)` once the engine is loaded (it reuses that instance, so no second sidecar), then `TierPolicy.From(...)`; or call `CurrentPolicyAsync(descriptor)` for a non-measuring read (`Unmeasured` offers nothing). `STEM_TIER` is ignored in `UseFakes` hosts so a shell variable cannot change a test.
- **Timing uses `IClock`** (UTC wall clock) so a `ManualClock` test model controls it. Fine for a 10 s run; a clock step in the middle would skew one calibration.
- **Peak memory** is this process only, and on macOS .NET reports no peak, so the current working set is used. A sidecar's or Core ML runtime's own memory is not in the report. Say so in any published numbers.
- **"Cold" chunk** equals warm for the Python sidecar because it does a warm-up pass at start. It will differ for a native engine.
- **Manifest decisions I took:** `size` 0 means "not stated" (hash still mandatory); loopback `http://` is allowed for tests; a non-python entry with no files is rejected. Contract text allows only `file`/`https`; the loopback exception is an addition, no contract change needed unless you object.
- **Not covered:** two processes installing the same model at once (only an in-process lock). A model with several files keeps already verified files if a later file fails; the model then reports not installed and the next install continues. Install does not repair a file whose size is right but content is wrong: `VerifyAsync` finds it, `RemoveAsync` then `InstallAsync` fixes it.
- **Test note:** `#pragma warning disable xUnit1051` sits at the top of my test files, because the analyzer (error under warnings-as-errors) wants `TestContext.Current.CancellationToken` on every async call. If you would rather set that once in `tests/Directory.Build.props`, remove my pragmas.
- `native/artifacts/bin/.../benchmark` JSON has no file output yet; `stem-splitter bench` (M11) should call `BenchmarkRunner.RunAsync` and write `report.ToJson()`.

Review Materials: none
