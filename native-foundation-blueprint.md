# Native Foundation Blueprint

How to build a second product on the core that Stem Splitter's native app grew. It is written for the owner, starting that second product (a karaoke app, a practice tool, a live re-mixer, any app that needs a windowed model and a player). It describes the code as it stands at version 0.3.0. For the working details of this repo, read `native/README.md` and `CLAUDE.md`; for the reasons behind each choice, read `stem-splitter-native-plan.md`.

## What is foundation and what is product

Everything under `native/src/` except `StemSplitter.App` and the product's own view models is foundation. That is the engine grid, the library, the job worker, the player, live capture, recording, the command catalog, the control socket, the CLI, the MCP server, the platform seams and the three native shims. None of it knows it is a stem splitter's UI. It knows about windows of audio, tracks on disk, a mixer and a command bus.

The product is thin on purpose. For Stem Splitter it is `StemSplitter.App` (the Avalonia views, controls, converters and theme) and the screens' logic in `StemSplitter.ViewModels`. A second product is a new head (its own `App` project, or a CLI-only product with no head at all) plus, where it needs new actions, a command module registered in the composition root. It reuses the engine, library, player, live pipeline, shims, CLI skeleton and MCP layer unchanged.

The honest test for where a piece of code belongs: if something you are about to write in a head would also be true in another head, it belongs in Core. The architecture tests enforce the dependency direction (Core references nothing, heads reference Core and Hosting, `App` defines no `*Service`, `*Manager` or `*Engine` type), so a mistake fails the build and is not found in review.

When you start the second product, the practical first step is to copy the solution, rename the namespaces and delete the screens, not to reference this repo's projects. The foundation is small enough (see the folder layout in `native/README.md`) that a fork is cheaper than a shared package until the second product has taught you what really is shared.

## The composition root

There is exactly one place where services are built: `StemSplitterHost.Create(HostOptions)` in `StemSplitter.Hosting`. The app, the CLI, the headless host (`stem-splitter host`) and every test start there, and registration is split into per-area partial files (`StemSplitterHost.Engines.cs`, `.Library.cs`, `.Player.cs`, `.Commands.cs`, `.Live.cs`, `.Recording.cs`). `HostOptions.ForTests(tempDir)` swaps in the fakes and points the library and data roots at a temp folder, which is why tests never touch the real library.

Everything is constructor injected. There is no static mutable state, no service locator and no `.Install()` call. This is the main change from LymeScribe (below), and it is the rule to defend hardest in the second product: the moment one seam becomes an ambient static, a missed registration starts silently falling back to a no-op.

## Seams, and how to add one

A seam is an interface in `StemSplitter.Core/Platform/` for something the operating system does: `IAppPaths`, `IClock`, `IProcessRunner`, `IToolLocator`, `IAudioEngine`, `ICaptureProvider`, `IPermissions`, `IShellIntegration`, and two that ship only as no-ops in v1, `ILicenseService` and `IUpdateService`. Each has a real macOS implementation in `StemSplitter.Platform/Mac/` (one file each), a stub for Windows and Linux, and a fake in Core for tests.

Every seam that can be missing reports `Capability(Supported, Reason)`. A seam that cannot do its job on this machine says so in one sentence a user can read ("The audio device was disconnected. Choose another output device."), and the UI and CLI print that sentence. It never returns quietly and does nothing. That one rule removed a whole class of "it did nothing and nobody knew why" bugs.

To add a seam:

1. Declare the interface in `Core/Platform/` with a `Capability` where it can be missing. Keep it small and in the product's words, not the OS's.
2. Write a fake in Core that a test can drive (`FakeAudioEngine` consumes frames against a manual clock; `FakeCaptureProvider` and the synthetic capture source stand in for a real capture).
3. Write the macOS implementation as one file under `Platform/Mac/`, and a Windows and a Linux stub that return `Capability(false, ...)`. If it needs native code, add a shim (below).
4. Register the real one and the fake in the right `StemSplitterHost.<Area>.cs`, and nowhere else.
5. Add a contract test that runs against the fake and, in the Hardware lane, against the real one.

Small things count as seams too: do not call `Path.GetInvalidFileNameChars()` (it returns 41 characters on Windows and two on Unix; use the core's file-name sanitizer), do not hard-code a path separator or `.exe`, and do not assume a GUI app inherits the shell's PATH (`IToolLocator` finds `ffmpeg` for that reason). The gate cross-builds for `win-x64`, `linux-x64` and `osx-x64` on every merge to keep these honest.

## The three shims

Code that cannot be managed lives in a small native library with a C ABI that `StemSplitter.Platform` or `Engine.Native` calls through P/Invoke:

- `libstemaudio` (C over vendored miniaudio): owns the device callback, the stem mixer, the meters and input monitoring on the realtime thread. C# fills a lock-free ring. No managed code runs on the audio thread, so the garbage collector can never cause a dropout.
- `libstemmodel` (Swift): loads and runs the Core ML network. Four calls: compile, load, predict, free.
- `libstemcapture` (Objective-C): Core Audio process taps for live capture.

Each has a `build.sh` that takes an optional runtime identifier, and `native/gate.sh` runs them all. The shims are built, never committed as binaries.

## The command catalog

The most reusable idea in this code base is that there is one list of things the app can do. `CommandCatalog.All` (`Core/Commands/CommandCatalog.cs`) is plain data: a name, a one-line summary, a scope (Batch works without the app, Remote needs the running app or `stem-splitter host`), and the argument and result types. From that list:

- the CLI generates one verb per command (a dot in the name becomes a space, `stem mute bass on`) and every verb takes `--json`;
- the MCP server registers one tool per command at run time (a dot becomes an underscore, `stem_mute`), with the input schema built from the `[CommandArg]` attributes on the argument record;
- the view models call the same commands through the same bus the CLI and MCP use, so nothing a screen can do is unreachable from a script;
- a test asserts the CLI verbs and the MCP tools match the catalog, so none can be forgotten.

To add a command: add a name to `CommandNames`, a `CommandSpec` to `CommandCatalog.All`, an arguments record and a result record under `Core/Commands/Shapes/` (mark every argument property with `[CommandArg]`, or it will not appear in the CLI or the MCP schema), a handler deriving from `CommandHandler<TArgs, TResult>`, and one `AddSingleton<ICommandHandler, ...>` line in `StemSplitterHost.Commands.cs`. A test fails if a catalog entry has no handler. Handlers let exceptions bubble; the bus turns them into error results in one place. A command that fails to do something the user asked throws with a sentence, and the sentence is what the CLI prints and the MCP client sees.

Routing is the same for every head: a Remote command needs a running host and otherwise says how to start one; a Batch command goes to the running host when there is one (so only one model is in memory) and runs in the caller's process when there is not. The wire between a CLI and the app is newline-delimited JSON-RPC 2.0 on a Unix socket in the data folder (`ctl.sock`, mode 0600), with two methods, `execute(name, args)` and `subscribe()`. File permissions are the access control; there is no TCP port.

## Adding an engine or a model

The model seam is one interface, `IWindowModel` (`Core/Engine/IWindowModel.cs`): one fixed window of planar float32 audio in, stems out, one call at a time, the same input giving the same output. Everything around it (normalization, the window grid, blending, chunking, the library, the player, live capture) is portable C# and identical for every engine. That is the point of the design: a new model costs one small class, and everything else comes with it.

To add a model that fits an existing engine (another Demucs variant, a different stem count): write its conversion in `scripts/export_native_model.py`, add an entry to the model manifest (`<data>/models/manifest.json`) with the engine kind, sources, sample rate, segment length and a file entry with a mandatory SHA-256. The manifest is the whole contract: a file with no 64-hex-character hash, or a name containing a path separator or `..`, is rejected before a byte is fetched. A directory model (a `.mlpackage`) is delivered as a zip with `"unpack": "zip"` and verified by a tree hash after unpacking. A model id can have one entry per macOS range (`macos_min`, `macos_below`), which is how the macOS 14 export sits beside the macOS 15 one. The user interface is data driven by `ModelDescriptor.Sources`, so a six-stem model already gets six strips.

To add an engine for a new runtime: implement `IWindowModel` and an `IWindowModelFactory` (its `Kind` matches the manifest entry's `engine`, `CheckAsync` returns a `Capability` saying whether the engine can run here, `Create` builds the model and may report load progress), then register the factory in `StemSplitterHost.Engines.cs`. The registry picks a factory by the manifest's `engine` field and falls back to the Python sidecar when a native one cannot run. Then run the engine through `BenchmarkRunner` (`stem-splitter bench`) before trusting it: speed is one result, but the number that decides whether an engine is acceptable is its agreement with the Python reference (this one scores 91.6 dB worst stem) and whether it stays repeatable while the GPU is busy. The Core ML route was chosen over ONNX Runtime's Core ML provider because the latter was fast but fell to 32 dB when the GPU was shared (`native-engine-spike.md`).

Keep the Python sidecar working. It is the oracle that proves the C# grid is right and the fallback when a Mac cannot run the native engine.

## Hardware tiers

Decided by measurement on first run, never by device name. A short calibration runs a few windows through the installed engine; a Mac that does at least 3x realtime with a warm 10 second chunk in 3 seconds or less is the GPU tier (plays while it splits, live capture offered), otherwise it is the CPU tier (split first, then play; live capture refused with a reason). `bench` runs the full measurement on any machine and writes a report; `hardware-benchmarks.md` is where the results are kept. A second product should keep this: a pass or fail based on a measured number is the only requirement that stays true on a machine you have never seen.

## Golden files, and how a Swift port would use them

`native/golden/` holds language-neutral test vectors: JSON for the small structured cases, raw little-endian float32 for audio, with nothing in them that depends on C# or Python. They cover the chunk plan, normalization (including NumPy's pairwise summation order, which matters in the last bits), the window grid, the blend (a small fake model whose output depends on where a sample sits in its window, so a wrong weight or trim changes the answer), the mixer rules, and a tiny library both versions must read. Python is the reference; the C# core is checked against these files on every merge and matches them exactly. `native/golden/README.md` documents every file format and how to regenerate them. A change to a committed golden file is a change to the contract and is reviewed like one.

A Swift port (an iPhone, iPad or Mac App Store edition) would use them as its acceptance test, in this order: first the chunk plan and normalization, then the window grid and blend over a fake model, then the mixer, then the golden library through its reader. When those pass, the port computes the same windows as the C# core and the Python engine, so a track begun in one can be finished in another. Its contract with this code base is exactly three things: the golden files, `library-format.md` and the model manifest. The model files are shared too: a Core ML package is the same file in either language.

## The library as a contract

Two programs share one folder of tracks, so the on-disk format is a contract and `library-format.md` is written to be enough to build a reader or writer without looking at code. The ideas worth carrying over: one folder per item, no database and no index file; a ready flag per chunk that is set only after the chunk's samples are flushed; at most one writer per item (an exclusive-create lock file refreshed every 10 seconds and stale after 60) and any number of readers, who follow a track another process is writing; every replacement of the metadata is a temp file and a rename. The result is that crash safety and two-process sharing came from plain files, with no server between them.

## Lessons carried over from LymeScribe

LymeScribe (`~/git/lymescribe`) extracted a shared core out of a WPF client and showed what to avoid. Each of these became a rule here:

| LymeScribe lesson | What this code base does instead |
|---|---|
| Platform seams were ambient statics installed in five places, and a missed install silently fell back to a no-op | Constructor injection only, one composition root used by the app, the CLI, the host and the tests, and an architecture test that fails the build on a static mutable seam |
| Platform implementations lived in a UI head, so a second head reimplemented them | They live in `StemSplitter.Platform`, a class library with no UI reference, shared by every head |
| A silent no-op hid a missing capability | Every seam reports `Capability(Supported, Reason)` with a sentence a user can read |
| Windows assumptions leaked into the core in small things (invalid file name characters, `.exe` suffixes) and were found after the extraction | Rules written down at the start, and a gate that cross-builds for Windows and Linux on every merge |
| View models and logic ended up in one place, so the heads were thick | Logic in Core, view models in their own project with no UI-framework reference, views only in the head |
| Parity across clients is a standing obligation | The heads here share a command catalog, so a new action exists in the CLI and MCP at once (a test checks they match the catalog) and the UI calls the same commands |

Lessons from this build that LymeScribe could not have taught:

- **Build the fakes first.** `FakeWindowModel`, `FakeAudioEngine` and `FakeCaptureProvider` let the player, the live pipeline and the commands be built and tested before any real device or model existed. The fast lane runs in about 30 seconds because it needs none of them.
- **Three lanes, run by one script.** Fast (every merge, no device, no model, no permission), slow (real model, real `ffmpeg`, wall-clock assertions) and hardware (a device, a permission or a person). Workers name the script, never a raw filter. A flaky test is fixed or moved to the slow lane at once, with no standing list of known flaky tests.
- **Measure, and write the measurement down with its file.** The live delay, the speeds and the GPU findings are in `hardware-benchmarks.md`, `live-capture-results.md` and `native-benchmark-results.md`, and the docs quote them and name the source. Several early guesses were wrong (a meter that cost half the GPU was found only by removing parts of the window).
- **Never launch a permission-gated binary from a terminal.** macOS attributes a microphone or system-audio prompt to the process that launched it. Always `open` the app bundle, sign it with a stable identity so the grants survive rebuilds, and drive hardware tests through the app's control socket.
- **Do not match processes by pattern.** A test that found its app with `pgrep -f` on a path, and a `pkill -f` used to clean up, both killed things that were not theirs. Mark your own process with an environment variable and kill only a pid you started.
- **Do not distribute what you cannot license.** The model weights have no clear license and are research use, so the app converts them on the user's own machine behind a manifest with a mandatory hash, and `ffmpeg` is a user-installed program run as a separate process. `THIRD-PARTY-NOTICES.md` records both.
- **Treat the first tester report as the first test.** macOS 14 and the Intel build were proven only on one Mac each. `stem-splitter bench --report` and Help > Run Benchmark exist so a stranger's Mac can answer the question without a build environment.

## Starting the second product, in order

1. Fork the solution, rename the namespaces, and delete the screens and the commands you do not need. Keep `Core`, `Platform`, `Hosting`, the CLI and the shims.
2. Run `native/gate.sh fast` before changing anything. It should be green and under three minutes. It is your baseline.
3. Decide what your product's model is. If it is a windowed model, write its `IWindowModel` and manifest entry first and benchmark it. If it needs no model, remove the engine projects and keep the player.
4. Define the product's commands in the catalog, with handlers and tests, before any screen. A product you can drive from a script is a product you can test.
5. Build the head last, on the view models, against a mock session so the look can be worked out with no hardware.
6. Pin your on-disk format in a written contract and golden files the day you first write it, not after a second program needs it.
