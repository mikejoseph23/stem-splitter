# CLAUDE.md

## Project Overview

Audio stem splitter app using Demucs (Meta) for music source separation.
Runs locally on Mac Studio M3 Ultra with MPS (Metal) acceleration.

Two versions share one library on disk (`docs/library-format.md`):

- **Web version (Python):** `stem-split` (CLI, whole-file, writes one file per stem) and `stem-player` (local FastAPI server plus a browser UI that plays stems while they separate).
- **Native version (C#, under `native/`):** an Avalonia desktop app, the `stem-splitter` CLI and an MCP server, all driven by one command catalog. It runs the model without Python, plays while it splits, and captures, separates and plays back live audio. The plan is `docs/stem-splitter-native-plan.md`; `native/README.md` is the working guide; `docs/native-foundation-blueprint.md` is how to build another product on the same core. Current released version 2.4.1, build 12 (`native/Directory.Build.props`, `pyproject.toml`): the model's setup opens when a split needs it and works with the keyboard and accessibility tools, on top of 2.4.0's MP3 export through the user's own ffmpeg, a log file (`<data>/logs/app.log`) and a window that no longer waits for a stalled sound system, on top of 2.3.0's export of a song as one mixed file without the stems you leave out, 2.2.0's Keep, the space line and its review, sharing songs with Play Music Online when the person turns it on (`docs/library-format.md`) and the local API (`docs/local-api.md`), on top of 2.1.0's beat grid, loops and speed trainer. It ships for Mac, Windows and Linux with automatic updates (Sparkle on Mac, the app's own updater on Windows and Linux, from feeds on the download page); `native/README.md` has the release steps.

## Keep the Interface Simple

Version 1.0's main appeal was how simple the window was; protect that. Before adding anything visible, find a place that adds no permanent clutter to the main window: the menu bar, a context menu, the library drawer, Settings, a tooltip, or a sheet opened on demand. A new always-visible button, panel or label needs a reason it cannot live elsewhere, and when a feature adds something, look for something to take away. Show the owner a mockup or screenshot of any change to the main window before building on it.

## Tech Stack

- Python 3.11+ (venv uses 3.12, see `.python-version`)
- Demucs for stem separation
- PyTorch 2.6.0 with MPS backend (Apple Silicon); `torch==2.6.0` and `torchaudio==2.6.0` are pinned together. Torch 2.5.1 fails on MPS.
- ffmpeg (and ffprobe) for decode and tags, `brew install ffmpeg`
- FastAPI and uvicorn for the player server; vanilla ES modules for the UI (no build step, no npm dependencies)
- Native: .NET 10 (`net10.0`), Avalonia 12.1.6, CommunityToolkit.Mvvm, System.CommandLine, StreamJsonRpc, the official C# MCP SDK, xUnit v3; four small shims (`libstemaudio` in C over miniaudio, `libstemmodel` in Swift over Core ML, `libstemcapture` for Core Audio process taps, `libstemcaller` in C to check who calls the local API). Licenses are in `THIRD-PARTY-NOTICES.md`; permissive only.

## Python Commands

- Install: `uv pip install --python .venv/bin/python -e ".[dev]"` (the venv has no pip)
- Split: `stem-split <input_file> [--output-dir output/] [--model htdemucs_ft]`
- Player: `stem-player [--port 8377] [--host 127.0.0.1] [--model htdemucs] [--cache-dir DIR] [--fake] [--fake-delay S] [--no-browser]`
- Fast tests: `.venv/bin/pytest && node --test tests/js/*.test.js` (Node 22 rejects a bare directory)
- Slow tests (real model on MPS): `.venv/bin/pytest -m slow`
- Benchmarks: `python scripts/benchmark.py --model htdemucs --device mps` (see `docs/benchmark-results.md`)

## Native Commands

- Every .NET command goes through `native/dotnet.sh`, never a bare `dotnet`. The `dotnet` first on this Mac's PATH is an x64 build under Rosetta, which cannot load the arm64 shims and hangs test hosts here; the script picks the arm64 SDK, fails with one sentence if only an x64 one exists, and switches off build-time telemetry.
- Build and test: `native/dotnet.sh build native/StemSplitter.slnx`
- Gate (the only way to run a lane; never hand-write test filters): `native/gate.sh fast` (every merge, budget 3 minutes, about 30 s), `native/gate.sh slow` (real model, sidecar, real `ffmpeg`, wall-clock; about 16 minutes), `native/gate.sh hardware` (devices, permissions, plays sound: mute the output first). Tag tests `[Slow]` or `[Hardware]` (`tests/TestSupport/Lanes.cs`).
- App: `native/build/make-app.sh` then `open "native/artifacts/Stem Splitter.app"` (always `open`, never the binary inside it, so macOS attributes permission prompts to the app). `STEM_APP_RID=osx-x64` builds the Intel app.
- CLI: `native/build/install-cli.sh` (links `~/.local/bin/stem-splitter`; `--rid osx-x64` for an Intel build).
- For any experiment set `STEM_CACHE_DIR` and `STEM_DATA_DIR` to temp folders: the defaults are the owner's real library and settings. Recordings follow `STEM_DATA_DIR` (`<data>/recordings`), or `STEM_RECORDINGS_DIR`; without either they go to the real `Music` folder. To try a format 3 (shared) library, set `STEM_LIBRARY_DIR` to a temp folder instead of `STEM_CACHE_DIR`, which wins when both are set. Without any of these variables the songs are in the old default folder until the person turns sharing with Play Music Online on (Settings, or **Allow** in the approval question): then `sharing-on` is written in the shared library, the app restarts and moves the songs there. Nothing may make that folder or move a song without that yes. A build from source can turn it on only with `STEM_MOVE_LIBRARY=1`. Never set that, or start a `STEM_RELEASE=1` build, without one of the two folder variables or a made-up `HOME`.
- Windows: `native/gate.sh windows [--machine beast|devbox1] [--slow] [--hardware]` runs the tests that apply over SSH (BEAST by default, about 1 minute fast); it is the only way to run that lane. MSI: `native/build/windows/build-msi.sh`.

## Native Layout and Where Code Goes

```text
native/src/StemSplitter.Core/            engine grid, library, jobs, player, live, commands, platform interfaces (no UI, no native deps)
native/src/StemSplitter.Engine.Native/   IWindowModel on Core ML (default)
native/src/StemSplitter.Engine.Python/   IWindowModel over the Python sidecar (fallback and test oracle)
native/src/StemSplitter.Platform/        per-OS seam implementations (macOS real, Windows and Linux stubs)
native/src/StemSplitter.Hosting/         the one composition root, AppHost, the control socket
native/src/StemSplitter.ViewModels/      CommunityToolkit.Mvvm view models, no Avalonia
native/src/StemSplitter.App/             Avalonia head: views, controls, converters, theme only
native/src/StemSplitter.Cli/             `stem-splitter`: one verb per catalog command, plus `host` and `mcp`
native/shim/  tests/  golden/  spikes/  build/  artifacts/ (gitignored)
```

- Logic goes in Core. If something written in a head would also be true in another head, it belongs in Core. `App` holds views, controls, converters and theme and defines no type named `*Service`, `*Manager` or `*Engine`.
- OS-specific code goes only in `Platform` or a shim. A seam that cannot work on this OS returns `Capability(false, "one sentence a user can read")`, never a silent no-op.
- Constructor injection only: no static mutable state, no service locator, no `.Install()` seams. Registration happens in `Hosting/StemSplitterHost.<Engines|Library|Player|Commands|Live>.cs` and nowhere else. `ArchitectureTests` fails the build when this breaks.
- A new user-facing action is a command in the catalog (`Core/Commands/CommandCatalog.cs`); the CLI verb and the MCP tool are generated from it and a test asserts they match.
- Stay OS-neutral in the small things: no hard-coded path separators or `.exe`, use the core's file-name sanitizer and not `Path.GetInvalidFileNameChars()`, never assume a GUI app inherits the shell's PATH. The gate cross-builds `win-x64`, `linux-x64` and `osx-x64`.
- Package versions live only in `native/Directory.Packages.props`; a new package is one line there plus one in `THIRD-PARTY-NOTICES.md`. Permissive licenses only, with one owner-approved exception: `DirectML.dll` (Microsoft's licence, Windows build only, D12); `ffmpeg` is only ever a user-installed separate process.
- Use UTC (`DateTimeOffset.UtcNow`) for anything saved. Plain `Assert` in tests, no assertion libraries; cover consequential logic, skip pass-throughs.
- Never commit model weights or converted models, anything from `test-tracks/`, built shim binaries, or community model exports.
- Never kill processes by pattern (`pkill`, `killall`): the owner's player and other apps run on this machine. Kill only a pid you started.

## Contracts

These are fixed. A change is reported and decided, not made in passing.

- `docs/library-format.md`: the library on disk, shared by both versions (layout, track ids, `meta.json`, `stems.i16`, `writer.lock`, eviction).
- `native/golden/README.md`: language-neutral golden files (chunk plan, normalization, window grid, blend, mixer, library). Python is the reference; the C# core is checked against them on every merge, and a Swift port would be checked against the same files.
- `stem_splitter/engine.py` is the normative reference for the window grid and normalization; `stem_splitter/web/mixer-logic.js` for mixer rules.
- The command catalog, model manifest, audio and capture seams, and the player state shape are in the Contracts section of `docs/stem-splitter-native-plan.md`.
- The web version's HTTP contract is in `docs/stem-player-v1-plan.md` and does not change.

## Engine Decision

Decided by the engine spike (`docs/native-engine-spike.md`): **Core ML called directly from C# through a Swift dylib** (float32 ML Program, compute units `CPUAndGPU`). Only the network runs in Core ML; the STFT, iSTFT, normalization and window grid are C#. Engine kind id `coreml`. The Python sidecar stays as the fallback and as the oracle for the grid (`STEM_ENGINE=python` forces it). ONNX Runtime's Core ML provider was fast but not repeatable on the GPU (down to 32 dB under contention) and ONNX Runtime stays only as a possible portable CPU tier. Needs macOS 14.2 or later, Apple Silicon or Intel (two builds, not universal). The weights are never bundled (no clear license, research use): the app asks consent on first run, downloads Meta's checkpoint and builds the model on the user's machine from a weightless template bundled with the app, behind a manifest with a mandatory SHA-256 ("option 3"). Windows and Linux use ONNX templates the same way. Measured speeds and machines: `hardware-benchmarks.md`.

## Module Layout (Python)

- `stem_splitter/audio.py`: ffmpeg/ffprobe I/O, decode to float32 stereo 44.1 kHz, tags and track labels
- `stem_splitter/engine.py`: `ChunkPlan`, Demucs separators, device selection (`get_device`, MPS needs torch 2.6+)
- `stem_splitter/cache.py`: the song library (plain folder or format 3): locks, splitting, adding, deleting, 20 GB clean-up
- `stem_splitter/library.py`: reading one song folder (state, added parts, saved versions, mixing) and safe file replacing
- `stem_splitter/jobs.py`: job manager (one worker) that separates tracks chunk by chunk, with seek priority
- `stem_splitter/server.py`: FastAPI app and `stem-player` entry point
- `stem_splitter/cli.py`: `stem-split` entry point
- `stem_splitter/web/`: player UI (`app.js`, `player.js`, `api.js`, `mixer-logic.js`); `?mock=1` runs on mock data
- `scripts/benchmark.py`, `scripts/seam_quality.py`: measurement tools
- `mockups/`: the window as a working HTML drawing, for trying UI ideas; also the source of the download page's demo (`scripts/build-web-demo.mjs`). See `mockups/README.md`
- `tests/`: Python tests; `tests/js/`: node tests for the UI logic

## Device

- Demucs runs on MPS on Apple Silicon with torch 2.6.0. CPU is the fallback and is too slow for the player (about 3.3x realtime for `htdemucs`).
- `PYTORCH_ENABLE_MPS_FALLBACK` is not needed.

## Markdown Formatting Guidelines

- Always add a blank line after headings
- Escape dollar signs with backslash (`\$`) to prevent LaTeX math rendering
- Add blank lines before and after lists and code blocks
