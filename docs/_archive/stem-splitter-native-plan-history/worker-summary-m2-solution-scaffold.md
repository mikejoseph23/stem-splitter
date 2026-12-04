# M2 Solution Scaffold and Seams: worker summary

**Status:** Completed. Every checklist item is done and the "Done when" conditions were met.

**Start / end:** 2026-12-01 16:46 / 2026-12-01 17:03

**Commits:** `a81c245` (scaffold), `a791776` (splits the host registration and macOS placeholders into per-area files so parallel workers do not collide). Not pushed.

## Checklist

- [x] `native/dotnet.sh` and `native/global.json` (SDK `10.0.200`, `latestFeature`). `global.json` also sets `"test": {"runner": "Microsoft.Testing.Platform"}`, which `dotnet test` needs for xUnit v3.
- [x] `Directory.Build.props`: net10.0, nullable, implicit usings, warnings as errors, version 0.3.0, `ArtifactsPath` = `native/artifacts`, `NoWarn CS1591`.
- [x] `Directory.Packages.props`: central management. All pins resolve. **No version changes** from the plan. Microsoft.Extensions.* pinned at 10.0.15 (latest 10.0.x). System.CommandLine, StreamJsonRpc and ModelContextProtocol are pinned now (restore confirmed in a throwaway project) so M11 and M19 need not edit this shared file.
- [x] Eight `src` projects and eight test projects, with the reference rules. Solution file is `native/StemSplitter.slnx` (the .NET 10 default); `native/spikes/` is not in it.
- [x] Every Contracts interface, record and enum, with XML docs, in the namespaces shown. Implemented: `FakeWindowModel`, `FakeAudioEngine` (driven by a `ManualClock`, no threads), `ManualClock`/`SystemClock`, `AlwaysLicensed`, `NoUpdates`, `ChunkPlan` (fully, same rules as `engine.py`). Windows and Linux stubs return `Capability(false, reason)`. macOS audio, capture and permissions are placeholders of the same kind, one file each under `Platform/Mac/`.
- [x] `StemSplitterHost.Create(HostOptions)` plus `HostOptions.ForTests(tempDir)` (fakes, temp library and data roots).
- [x] Architecture tests in `StemSplitter.Core.Tests` (all four rules, plus a table check of each assembly's project references).
- [x] `xunit.runner.json` (8 threads, conservative), linked into every test project from `tests/Directory.Build.props`.
- [x] `native/gate.sh fast|slow|hardware`.
- [x] `native/build/make-app.sh`, `install-cli.sh`, `package.sh` stubs.
- [x] `native/README.md`, `THIRD-PARTY-NOTICES.md`.
- [x] `.gitignore` entries, plus `!native/build/` because the repo's existing `build/` rule hid `native/build/`.

## Tests

- `native/gate.sh fast`: GREEN in about 25 s (budget 180 s), including the win-x64 and linux-x64 cross-builds and the Python and JS lane. 43 .NET tests pass. A deliberately failing test and a deliberately broken build both turned the gate red (an early version swallowed failures; fixed).
- `gate.sh hardware` GREEN (its one tagged test ran). `gate.sh slow` was not run in full because it includes `pytest -m slow` on the real model; its .NET half uses the same code path as hardware.
- "Opens an empty window": run for 10 s with `native/dotnet.sh run --project native/src/StemSplitter.App`, process alive and no exception. A headless test (`MainWindowTests`) also asserts it. The first attempt crashed with Avalonia `RenderTimer` error -6661 because both monitors were asleep (no active display); `caffeinate -u` woke them and it ran. If the owner sees that error, wake the display.

## For the orchestrator

**Contract additions (nothing changed, all additive; please record in Contracts):**

- `AudioBuffer` (planar float32, `Channels`, `Length`, `Channel(i)`), `PreparedTrack(AudioBuffer Mix, double Mean, double Std)`, `PlatformKind`, `AudioDevice`, `DeviceKind`, `AudioEngineConfig`, `PlaybackClock`, `AudioFormat`, `CaptureKind`, `CaptureTarget`, `CaptureOptions`, `CaptureEvent(Kind)`, `PermissionState`, `PermissionKind`, `IPermissions` members, `ToolLocation`, `ProcessSpec`/`ProcessResult`/`IRunningProcess`, `LicenseStatus`, `UpdateInfo`, `CommandProgress`, `LaneTests`-style tags `[Slow]` and `[Hardware]`. Shapes are my choice where the contract only named the type. M4 may reshape `AudioBuffer` and `PreparedTrack` (it owns `Core/Audio` and `Core/Engine`).
- `GridSeparator.Prepare` and `SeparateChunk` throw `NotImplementedException` ("M4"); M4 implements them. `FakeWindowModel` is real.
- Not declared as C# (the contract gives only JSON): the player state snapshot and the model manifest. M10 and M5 define those types.
- `IAppPaths` has `LibraryRoot`, `DataRoot`, `ModelsRoot`, `LogsRoot`, `SettingsFile`, `ControlEndpoint`, `RecordingsRoot`. `AppPaths` (Platform) implements the per-OS table.

**For the parallel C# workers (M4, M9, M10/M7 etc.):**

- Package versions are all pinned; do not edit `Directory.Packages.props` except to add a package, and add its license line to `THIRD-PARTY-NOTICES.md`.
- Registrations go in `Hosting/StemSplitterHost.{Engines,Library,Player,Commands,Live}.cs`, one empty method each. macOS seams: replace `Platform/Mac/MacAudioEngine.cs` (M9), `MacCaptureProvider.cs` (M15/M17), `MacPermissions.cs` (M17). No two milestones share a file.
- Tag tests with `[Slow]` or `[Hardware]` (`using StemSplitter.Tests;`). Placeholder test projects have zero tests; the gate ignores exit code 8.
- `native/dotnet.sh test ...` run from anywhere moves into `native/` first (global.json lookup). Build output is in `native/artifacts/`.
- `StemSplitter.Core.Tests` references App and Cli so the architecture tests can load them; Hosting registers `FakeWindowModel` as `IWindowModel` only in test mode (production gets its engine from M4/M6).
- Core's architecture test forbids static mutable fields and settable static properties; `static readonly` is fine.

**Decisions and caveats:**

- `dotnet.sh` exports `AVALONIA_TELEMETRY_OPTOUT=1`, `TESTINGPLATFORM_TELEMETRY_OPTOUT=1`, `DOTNET_CLI_TELEMETRY_OPTOUT=1` (Avalonia's build package otherwise reports project and machine details; the fast lane is meant to be offline). Remove the lines to opt back in. Owner's call.
- Cross-builds use `--no-self-contained -p:UseAppHost=false` so no apphost pack is downloaded.
- Avalonia 12.2.0 and 12.2.1 exist on NuGet now; pins stay at 12.1.6 per the plan.
- The gate's fast lane overlaps the Python and JS lane in the background. It never touched the running player or the real library.
- `native/golden/` and `native/shim/` were not created (M3 and M4 own golden contents, M9 owns shim; `gate.sh` runs any `shim/*/build.sh`).

**Review Materials:** `/Users/michaeljosephwork/git/stem-splitter/native/README.md` (layout, rules, gate). To see the window: `native/dotnet.sh run --project native/src/StemSplitter.App` from the repo root.
