# Stem Splitter Native Plan

<a id="top"></a>

## Summary

**Goal:** a native desktop version of the stem player, built as one portable C# core with a thin Avalonia UI, a CLI and an MCP server on top. The web version stays as it is and keeps working; both share one library on disk. The same core is meant to carry later products (practice tools, karaoke, live stream re-mixing, other local-AI audio apps), so this plan is also the blueprint for that foundation.

**Key objectives, in delivery order:**

1. A file player at parity with the web version: drop a file, transport, one strip per stem (fader, mute, solo, meter), master, keyboard shortcuts, labels from audio tags, stem cache, library drawer.
2. One library on disk shared with the web version, pinned by a written contract both versions follow.
3. Live capture from one app, the whole system or an input device, separated and played back at one fixed delay, with the original silenced.
4. Optional recording of a live session's stems (setting, default off) for rewind, replay and export.
5. Microphone or instrument input mixed into the output on a direct path, with no stream delay.
6. Recording the result (the user's input plus the stems left in) to a file.
7. A CLI covering batch jobs and remote control of the running app, and an MCP server that is a thin layer over the same commands. Same machine only.

**Critical success factors:**

- The model runs natively, without Python, if the [M1](#m1-engine-spike) spike passes its speed and quality gate. If it does not, the app runs today's Python engine behind the same seam and the plan carries on without stopping.
- Logic lives in the core, never in a view. Every platform dependency sits behind a constructor-injected interface. Windows and Linux keep compiling.
- The core is small and documented, with golden test files so a later Swift port can be checked against it. Model files and on-disk formats are shared across languages.
- The file player is usable ([M14](#m14-file-player-integration-and-hands-on-sign-off)) before any live-capture work starts.
- Numbers in the docs are measurements. Three Macs are benchmarked (`hardware-benchmarks.md`); the live delay is measured end to end on the Mac Studio ([M20](#m20-testing-live-monitor-and-record)): `D` plus up to about 0.1 s.

**In scope (v1):** a build the owner runs himself on the Mac Studio (Apple Silicon). Licensing, auto-update and a signed installer exist only as interfaces with no-op implementations.

**Out of scope:** finished Windows and Linux builds, mobile, a SwiftUI edition, a hosted web version, tempo or pitch change, the delayed window mirror (evaluated in M20, not built). See [Later Phases](#later-phases).

### Engine Decision

Filled in by [M1](#m1-engine-spike). Every later milestone reads this block.

| Field | Value |
|---|---|
| Outcome | `A` (native), decided by M1 on 2026-12-01 |
| Route and runtime | Route 3: Core ML directly, float32 ML Program, compute units `CPUAndGPU`, called from C# through a Swift dylib with a C ABI (`scm_compile`, `scm_load`, `scm_predict`, `scm_free`; spike source `native/spikes/engine/coreml-shim/StemCoreML.swift`). Network only in the model; STFT, iSTFT, normalization and window grid in C#. Needs macOS 14+ (a Sonoma export for 14, the original for 15+; M23), Apple Silicon or Intel (two builds). Engine kind id: `coreml`. Route 1 (ONNX Runtime, STFT in graph) failed on speed (0.36x on Core ML); route 2 (ONNX Runtime, STFT outside, Core ML provider) reached 27x to 30x but was not repeatable on the GPU (down to 32 dB under GPU contention), so it fails quality. Routes 4 and 5 not tried. |
| Measured speed and quality | Mac Studio M3 Ultra, `1.m4a` (339 s): 51.3x to 51.7x realtime whole file; warm 10 s chunk 0.34 to 0.35 s; load plus first chunk 0.70 s cached (2.2 s on a fresh compile). Worst stem 101.7 dB against the Python reference (real clips 114.5 dB or more); 0 of 500 repeated windows differ, 400 of them with other GPU work running. Same-day Python baseline: 50x, 0.35 s. Product code (M6, `BenchmarkRunner`): 68.3x to 69.1x Release, 55.8x to 56.1x Debug; warm 10 s chunk 0.17 s Release, 0.20 s Debug; worst stem 91.6 dB; repeatable under GPU contention. Spectral steps on Accelerate (default) or the managed `DemucsSpectral`. CPU tier: Core ML `CPUOnly` 17.3x (warm 1.0 s); ONNX Runtime CPU 12.3x to 12.6x (warm 1.4 to 1.6 s). Details: `native-engine-spike.md`. |
| Model file and how it is produced | `htdemucs.net.mlpackage` (a 210 MB directory; compiled `.mlmodelc` 200 MB, cached under the data root), produced from the official weights by `scripts/export_native_model.py --target coreml-net` in its own venv (torch 2.6.0, demucs 4.0.1, coremltools 9.0; the `export` extra in `pyproject.toml`). Inputs `mix` [1,2,343980] and `spec` [1,4,2048,336]; outputs `spec_out` [1,4,4,2048,336] and `wave_out` [1,4,2,343980]; stems = iSTFT(`spec_out`) + `wave_out`. The script also writes `htdemucs.net.onnx` (174 MB; portable CPU tier and WebGPU candidate). Never committed; delivered behind the manifest as a zip archive (see [Model Manifest](#model-manifest)). |

### Milestone Progress Tracker

| Milestone | Model | Status | Duration (min) | Notes |
|---|---|---|---|---|
| M1 Engine spike | Opus (core risk, unproven conversion) | ✅ Complete | 52 | `1d69f8f`; outcome A: Core ML direct via Swift shim, 51x, 0.34 s warm chunk, ≥101.7 dB; ORT Core ML provider not repeatable on GPU |
| M2 Solution scaffold and seams | Sonnet | ✅ Complete | 17 | `a81c245`, `a791776`; gate fast 28 s |
| M3 Library format contract and Python conformance | Sonnet | ✅ Complete | 13 | `6245328`; `library-format.md` |
| M4 Core engine, sidecar and golden files | Sonnet | ✅ Complete | 20 | `c76b286`; C# grid matches Python bit for bit |
| M5 Model store, tiers and benchmark | Sonnet | ✅ Complete | 24 | `b8d7b88`, `352dd20` (zip models) |
| M6 Native window model | Opus (numerics parity on an accelerator) | ✅ Complete | 40 | `ec7f48d`, `22001cb`; Core ML default when installed, 68x Release / 56x Debug, warm chunk 0.17 s; spectral on Accelerate |
| M7 Library, decode and jobs in the core | Sonnet | ✅ Complete | 23 | `f37411b`; golden library round-trips byte for byte |
| M8 Testing: engine and library | Sonnet | ✅ Complete | 31 | `a420dfc`; native end to end 33x to 35x Release (first chunk 1.1 s) beside Python 25x, under load |
| M9 Audio I/O shim | Opus (realtime lock-free C) | ✅ Complete | 41 | `536a312`, `ddb70c3`, `5543e33`; 60 s with 0 underruns, 17.3 ms latency |
| M10 Player core and host | Sonnet | ✅ Complete | 26 | `fa498a8`; `StemPlayer`, `MixerLogic` with golden files, `SettingsStore`, `AppHost` |
| M11 Commands, CLI and control channel | Sonnet | ✅ Complete | 29 | `6f0f22c`; catalog, control socket, `stem-splitter` CLI and `host`; starts without a model |
| M12 Testing: player, CLI and control | Sonnet | ✅ Complete | 27 | `435663c`; first audio about 1.5 s, separation about 28x with decode, drift -1.2 ms over 60 s |
| M13 UI design and shell | Opus (new screens, look is the deliverable) | ✅ Complete | 40 | `ff91d65`; 3 screenshots; meters on the render thread |
| M14 File player integration and hands-on sign-off | Sonnet | ✅ Complete | 54 | `24c8716`; bundle signed; first audio 1.0 to 1.5 s, 31x to 34x; owner checks carried to M21 |
| M15 Capture spike | Opus (unknown OS API behavior, go/no-go) | ✅ Complete | 46 | Gate passed (`700da1d`, `666bc36`); device change, denied permission and prompt wording carried to M21 |
| M16 Live pipeline in the core | Opus (streaming and clock alignment) | ✅ Complete | 31 | `b17ae7b`; D = 8.495 s on Core ML; live vs file 63.5 to 68.4 dB |
| M17 Capture sources and live sessions | Sonnet | ✅ Complete | 58 (35 + 23) | Part A `046bc24`; part B `56f7aa9`: real app, system and input capture on the bundle |
| M18 Input monitoring and recording | Sonnet | ✅ Complete | 22 | `346d89c`; 24-bit WAV recorder, hardware recording exact to 0.01 dB |
| M19 MCP server | Sonnet | ✅ Complete | 23 | `ff680eb`; tools registered at runtime from the catalog |
| M20 Testing: live, monitor and record | Sonnet | ✅ Complete | 196 (78 + 118) | Part A `96d361d`; part B `5b5a6be`: end-to-end delay D + 0.06 to 0.1 s, 30 min clean |
| M21 Live integration and hands-on sign-off | Sonnet | ✅ Complete | — | Part A (`d94e148`, `ef4be4b`), part B (`d717406`, `c8dadbe`, `5a3e841`, 62 min); owner signed off 2026-12-02 |
| M23 Tester benchmarks, Intel and Sonoma | Opus (new window design, model export risk, cross-architecture build) | ✅ Complete | 27 | `aea30a3`; iMac Intel official build 3.4x, Air 10.7x; macOS 14 model bit-identical; report email empty |
| M22 Docs, blueprint and wrap-up | Sonnet | ✅ Complete | 5 | `c81b5e7`; README, CLAUDE.md, new `native-foundation-blueprint.md`, BACKLOG, notices, version 0.3.0; fast gate green in 29 s; slow lane pending (output not muted) |

## Table of Contents

- [Summary](#summary)
- [Architecture and Decisions](#architecture-and-decisions)
- [What Is Verified and What Is Not](#what-is-verified-and-what-is-not)
- [Contracts](#contracts)
- [Shared Worker Rules](#shared-worker-rules)
- [M1 Engine Spike](#m1-engine-spike)
- [M2 Solution Scaffold and Seams](#m2-solution-scaffold-and-seams)
- [M3 Library Format Contract and Python Conformance](#m3-library-format-contract-and-python-conformance)
- [M4 Core Engine, Sidecar and Golden Files](#m4-core-engine-sidecar-and-golden-files)
- [M5 Model Store, Tiers and Benchmark](#m5-model-store-tiers-and-benchmark)
- [M6 Native Window Model](#m6-native-window-model)
- [M7 Library, Decode and Jobs in the Core](#m7-library-decode-and-jobs-in-the-core)
- [M8 Testing: Engine and Library](#m8-testing-engine-and-library)
- [M9 Audio I/O Shim](#m9-audio-io-shim)
- [M10 Player Core and Host](#m10-player-core-and-host)
- [M11 Commands, CLI and Control Channel](#m11-commands-cli-and-control-channel)
- [M12 Testing: Player, CLI and Control](#m12-testing-player-cli-and-control)
- [M13 UI Design and Shell](#m13-ui-design-and-shell)
- [M14 File Player Integration and Hands-On Sign-Off](#m14-file-player-integration-and-hands-on-sign-off)
- [M15 Capture Spike](#m15-capture-spike)
- [M16 Live Pipeline in the Core](#m16-live-pipeline-in-the-core)
- [M17 Capture Sources and Live Sessions](#m17-capture-sources-and-live-sessions)
- [M18 Input Monitoring and Recording](#m18-input-monitoring-and-recording)
- [M19 MCP Server](#m19-mcp-server)
- [M20 Testing: Live, Monitor and Record](#m20-testing-live-monitor-and-record)
- [M21 Live Integration and Hands-On Sign-Off](#m21-live-integration-and-hands-on-sign-off)
- [M23 Tester Benchmarks, Intel and Sonoma](#m23-tester-benchmarks-intel-and-sonoma)
- [M22 Docs, Blueprint and Wrap-Up](#m22-docs-blueprint-and-wrap-up)
- [Later Phases](#later-phases)
- [Parallel Development Recommendations](#parallel-development-recommendations)
- [Sources](#sources)
- [Follow Ups](#follow-ups)
- [Progress Log / Notes](#progress-log--notes)

## Architecture and Decisions

```text
 heads (thin)                    foundation (reusable)
┌──────────────────┐   ┌──────────────────────────────────────────────────────┐
│ StemSplitter.App │──►│ StemSplitter.ViewModels   (MVVM, no Avalonia)        │
│ Avalonia views   │   ├──────────────────────────────────────────────────────┤
├──────────────────┤   │ StemSplitter.Hosting   one composition root, AppHost,│
│ StemSplitter.Cli │──►│                        control server (local socket) │
│ batch, remote,   │   ├──────────────────────────────────────────────────────┤
│ mcp, host        │   │ StemSplitter.Core      engine grid, library, jobs,   │
└──────────────────┘   │   (no UI, no native    player, live, recording,      │
                       │    dependencies)       commands, platform interfaces │
 web version           ├───────────────────────┬──────────────────────────────┤
┌──────────────────┐   │ Engine.Native (M6)    │ StemSplitter.Platform        │
│ stem-player      │   │ Engine.Python (M4)    │ per-OS implementations,      │
│ (Python, as is)  │   │ both: IWindowModel    │ P/Invoke to the shims        │
└────────┬─────────┘   └───────────┬───────────┴──────────────┬───────────────┘
         │                         │                          │
         ▼                         ▼                          ▼
   one library on disk      model files behind        libstemaudio (C, miniaudio)
   (library-format.md)      a manifest, downloaded    libstemcapture (macOS taps)
```

**The idea in four sentences.** The model only ever sees one fixed 7.8 second window; everything around it (normalization, the window grid, blending, chunking, the library, the player, live capture) is portable C# in the core and is the same for either engine. So the engine seam is one small interface, `IWindowModel`, with a native implementation and a Python one. The UI, the CLI and the MCP server all drive the core through one command catalog, so nothing a view can do is unreachable from a script. Audio is mixed on the realtime thread in a small C library, so the .NET garbage collector can never cause a dropout.

**Folder layout** (all new code lives under `native/`; the Python and web version are untouched except where a milestone names a Python file):

```text
native/
  dotnet.sh  gate.sh  global.json  Directory.Build.props  Directory.Packages.props
  src/StemSplitter.Core/            net10.0; BCL plus logging/DI abstractions only
  src/StemSplitter.Engine.Python/   IWindowModel over the Python sidecar (oracle and fallback)
  src/StemSplitter.Engine.Native/   IWindowModel on the route M1 picks (outcome A)
  src/StemSplitter.Platform/        seam implementations for macOS, stubs for Windows and Linux
  src/StemSplitter.Hosting/         composition root, AppHost, control server
  src/StemSplitter.ViewModels/      CommunityToolkit.Mvvm, no Avalonia reference
  src/StemSplitter.App/             Avalonia head: views, controls, theme, nothing else
  src/StemSplitter.Cli/             `stem-splitter`: batch, remote control, `mcp`, `host`
  shim/stemaudio/                   C, vendored miniaudio -> libstemaudio
  shim/stemcapture-mac/             Swift or Objective-C -> libstemcapture (process taps)
  tests/                            one xUnit project per src project
  golden/                           language-neutral golden files (generated/ is gitignored)
  spikes/                           engine/ and capture/, kept for the record, not in the solution
  build/                            make-app.sh, install-cli.sh, package.sh (stub)
  artifacts/                        gitignored build output
```

**Foundation versus product.** Everything except `StemSplitter.App` and the product's view models is foundation. A later product (karaoke, a practice tool) is a new head plus a command module registered in the composition root; it reuses the engine, library, player, live pipeline, shims, CLI skeleton and MCP layer unchanged. [M22](#m22-docs-blueprint-and-wrap-up) writes this up as `native-foundation-blueprint.md`.

**Improvements on the LymeScribe pattern** (read `~/git/lymescribe/CLAUDE.md`, Architecture section, for the lessons these answer):

| LymeScribe lesson | What this plan does |
|---|---|
| Platform seams are ambient statics installed in five places; a missed install silently falls back to a no-op | Constructor injection only. One composition root, `StemSplitterHost.Create(HostOptions)`, used by the app, the CLI, the headless host and the tests. An architecture test fails the build on a static mutable seam. |
| Platform implementations live in a UI head, so a second head reimplements them | They live in `StemSplitter.Platform`, a class library with no UI reference, shared by the app and the CLI. |
| A silent no-op hides a missing capability | Every seam reports `Capability(Supported, Reason)`; the reason is a sentence the UI and CLI can print. |
| Windows assumptions leaked into the core in small things | Core rules in [Shared Worker Rules](#shared-worker-rules); the gate cross-builds for `win-x64` and `linux-x64` on every merge. |
| View models and logic in one place made the heads thick | Logic in Core, view models in their own UI-framework-free project, views only in the head. |

**Decisions baked in** (source tags like `[S3]` point at [Sources](#sources); defaults the owner has not confirmed are in [Follow Ups](#follow-ups)):

| Area | Decision | Why |
|---|---|---|
| Runtime | .NET 10, `net10.0` everywhere, run through `native/dotnet.sh` | The `dotnet` first on PATH here is an x64 build under Rosetta; the native arm64 SDK is at `/usr/local/share/dotnet/dotnet` (10.0.201). An x64 process cannot load ONNX Runtime 1.32.0 (no osx-x64 binary [S1]) or an arm64 shim, and Rosetta test hosts are known to hang on this machine. |
| UI | Avalonia 12.1.6, MIT packages only, CommunityToolkit.Mvvm 8.4.2 | 12.2.x came out on 2026-11-23 and 2026-12-01 and changes the default theme [S20]. No paid Avalonia components; `AvaloniaUI.DiagnosticsSupport` is not referenced because it carries no open-source license expression [S20]. |
| Engine seam | `IWindowModel`: one 343,980-sample stereo window in, stems out | Smallest possible seam. The grid and blend logic that made chunks bit-identical to a whole-file pass (`seam-quality.md`) is written once in C# and checked against Python exactly. |
| Native route | **Decided by M1: Core ML directly through a Swift dylib** (route 3), with the STFT in C#. ONNX Runtime is kept only for a possible portable CPU tier. | Route 2 (ONNX Runtime's Core ML provider) was fast but not repeatable on the GPU and fell to 32 dB under contention. Core ML direct matched Python at 51x. See `native-engine-spike.md`. |
| Fallback engine | A long-lived Python sidecar (`stem_splitter/sidecar.py`) that runs one window per request | Reuses today's proven model code. Also serves as the oracle for the C# grid in both outcomes. |
| Model delivery | Downloaded component behind a manifest with a mandatory SHA-256, never bundled, never committed | The Demucs author states the weights have no clear license and are for research [S9]; training used MUSDB18, which is academic-use only [S10]. Community "MIT" tags on converted weights contradict that. |
| Decode | User-installed `ffmpeg` as a separate process, with the exact command line the Python version uses | Same decode in both versions, so a track started in one can be resumed in the other. No LGPL-only macOS arm64 ffmpeg binary was found [S19]; nothing is bundled. |
| Library | Same root and layout as the web version, format pinned in `library-format.md` (M3) | "One library" with no thought required. Needs three small Python changes for two processes to share it safely. |
| Realtime audio | A C shim over miniaudio 0.11.26 (public domain or MIT-0 [S14]) owns the device callback, the stem mixer, meters and input monitoring; C# fills a lock-free ring | No managed code on the audio thread. LymeScribe already ships this shim pattern. Managed-callback libraries were rejected for GC exposure; OwnAudioSharp for LGPL code inside it [S15]. |
| Capture (macOS) | Core Audio process taps (macOS 14.2+) through a small native shim; the tap's mute behavior silences the original | No driver and no installer [S11]. `CATapDescription` has no .NET binding [S13]. |
| Live delay | One constant: the model window (7.8 s) plus a measured compute and buffer budget. No setting. | A sample is final only when the last window covering it has run, which is what keeps live output identical to the file path. `D` is 8.46 to 8.48 s on the Mac Studio with Core ML (7.8 s window plus twice the 0.083 s p99 window time plus 0.5 s). M20 measured it end to end: a session plays `D` plus 0.06 to 0.1 s late at the start and `D` plus 0.02 to 0.05 s after a restart at the live edge (8.53 to 8.58 s in all), good to about 5 ms; no loopback was available to hear it. |
| Commands | One catalog in the core; CLI verbs and MCP tools are generated from it and a test asserts they match | The CLI is the foundation and MCP is a thin layer. |
| Control channel | JSON-RPC over a Unix domain socket (named pipe on Windows) with StreamJsonRpc 2.26.150 | No TCP port, file permissions are the access control, same machine only. |
| MCP | `stem-splitter mcp`, a stdio server on the official C# SDK (`ModelContextProtocol` 2.4.0, Apache-2.0 [S17]) that forwards to the running app | stdio is the transport every client documents; a client marks an HTTP server failed if the app is not running at startup [S18]. |
| CLI | System.CommandLine 3.0.0 (MIT) [S16] | First-party, stable. |
| Tests | xUnit v3 3.2.2, plain `Assert` | Avalonia.Headless.XUnit needs at least 3.2.2; 4.x with it is unverified [S20]. FluentAssertions 8 is commercially licensed. |
| Signing (dev) | The app bundle is signed with the Apple Development identity already installed on this machine | An ad-hoc signature has no stable identity, so macOS forgets permission grants on every rebuild [S12]. |
| App identity | Name `Stem Splitter`, bundle id `net.iadev.stem-splitter`, CLI `stem-splitter`, version starts at 0.3.0 | Change freely before any release; a new bundle id only means the permission prompts appear again. |
| Database | None | No Schema Review milestone. The on-disk library format is the nearest thing, and M3 pins it. |

**Hardware tiers.** Decided by measurement on first run, never by device name. A short calibration runs a few windows through the installed engine. GPU tier (at least 3x realtime and a warm 10 s chunk in 3 s or less, the v1 gate): plays while it splits, and live capture is offered. CPU-only tier: split first, then play; live capture is refused with a readable reason. `stem-splitter bench` runs the full measurement on any machine and writes a JSON report, so other hardware can be measured before any requirements are published.

**Environment observed 2026-12-01:** Mac Studio, Apple M3 Ultra, 512 GB RAM, macOS 27.2.1, non-admin account (nothing in this plan may need `sudo`). .NET SDK 10.0.302 x64 on PATH and 10.0.201 arm64 at `/usr/local/share/dotnet`. Xcode and Swift 6.4.2, `clang`, `cmake`. `ffmpeg` 8.1 at `/usr/local/bin` (x86_64 Homebrew build, `--enable-gpl`). Node v22.20.0. Python venv `.venv/` with torch 2.6.0 and demucs 4.0.1; `htdemucs` weights cached. Two code-signing identities installed (Apple Development, Developer ID Application). `test-tracks/` holds `1.m4a`, `2.m4a`, `3.m4a`.

[Return to Top](#top)

## What Is Verified and What Is Not

Workers treat the right-hand column as open questions, not facts.

| Topic | Verified (looked up 2026-12-01) | Not verified; where it gets settled |
|---|---|---|
| ONNX Runtime | `Microsoft.ML.OnnxRuntime` 1.32.0, MIT; its osx-arm64 binary contains the Core ML provider; enabled with `SessionOptions.AppendExecutionProvider("CoreML", options)` [S1][S2] | Any speed for `htdemucs` on that provider, and whether Core ML takes the whole graph or splits it. M1. |
| Export | Upstream Demucs is archived; ONNX export is blocked by the complex STFT and a few other constructs; community exports either move STFT outside the graph or rebuild it from convolutions [S3][S4][S5] | Which export shape runs fastest. M1. Community export quality claims carry no numbers we can trust. |
| Other routes | A Core ML package exists (float32 only; float16 destroys quality; needs macOS 15) [S6]. MLX ports report about 112x [S7]. TorchSharp 0.107.0 supports MPS and `torch.jit.load` [S8] | Nobody has published a working TorchScript export of the base `htdemucs`. M1 if reached. |
| Weights license | The author's own statements: not covered by MIT, research purposes, license unclear [S9]. MUSDB18 is academic-use only [S10] | Whether any commercial use is possible. Not a v1 blocker (owner-run build); see FU2. |
| Process taps | API available from macOS 14.2; mute behaviors; `NSAudioCaptureUsageDescription`; additions in macOS 26; a denied permission returns silence with no error [S11] | M15: the non-admin account approves alone with no password (Settings: "System Audio Recording Only"); there is no public permission check and the start calls block while the prompt is up; a force-killed public muted tap leaves the source muted, while muted-when-tapped and private taps do not. Device changes are not yet measured (M21 sign-off). |
| Reaching taps from .NET | No .NET binding exists; a Swift dylib using `CATapDescription` builds here without admin [S13] | The end-to-end path into a .NET process. M15. |
| miniaudio | 0.11.26 (2026-10-31), public domain or MIT-0, Core Audio / WASAPI / ALSA / PulseAudio, duplex, WAV / FLAC / MP3 decoders [S14] | Measured on the Mac Studio (M9): default output at 48 kHz, 10 ms period, 17.3 ms reported output latency. miniaudio converts to the device rate itself with a linear resampler (-1.5 dB and images only 20 dB down at 10 kHz); the shim replaces it with a windowed-sinc resampler through miniaudio's custom-resampler hook (flat, residual below -90 dB). |
| MCP | C# SDK 2.4.0 stable, implements the 2026-07-28 spec, stdio and HTTP transports, attribute-based tools [S17] | Settled by M19: the SDK registers tools at runtime through its list and call handlers; no build-time generation is needed. |
| Avalonia | 12.x is MIT, Metal is the default renderer on macOS, custom drawing and render-thread visuals exist, headless testing exists [S20] | Meter smoothness at 60 fps with the chosen approach. M13. |
| Live delay | Computed 8.464 s by the host's calibration; measured end to end by timing a click track through the real tap and output: 8.53 to 8.58 s; 30 minutes by app with 0 late windows, 0 underruns, 0 drift corrections | Through a loopback cable (none connected), on any other Mac, and device changes mid-capture. |
| Hardware | Mac Studio (42x), MacBook Air M4 (10.7x) and iMac i7 Intel (3.4x), the last two on the official M23 builds (`hardware-benchmarks.md`) | macOS 14 on a real machine (a tester's report is the first); other testers' Macs. |

[Return to Top](#top)

## Contracts

These are fixed so milestones can be built in parallel. A worker who needs to change one stops and reports it in the summary instead of changing it alone. Additions that break nothing are allowed and are recorded here by the worker.

### Toolchain

- Every .NET command goes through `native/dotnet.sh`, which runs the arm64 SDK (`/usr/local/share/dotnet/dotnet` when present, otherwise the `dotnet` on PATH if its RID matches the machine) and fails with one clear sentence if only an x64 SDK is found on an arm64 Mac.
- `native/gate.sh fast` is the per-merge gate. `native/gate.sh slow` and `native/gate.sh hardware` are the other two lanes. Milestones name these scripts, never raw test filters.
- Paths come from `IAppPaths`. Environment overrides, which every test sets to temp folders: `STEM_CACHE_DIR` (library root, shared with Python), `STEM_DATA_DIR` (settings, models, logs, socket).

| Path | macOS | Windows | Linux |
|---|---|---|---|
| Library root | `~/Library/Caches/stem-splitter/` | `%LOCALAPPDATA%\stem-splitter\cache\` | `$XDG_CACHE_HOME/stem-splitter/` |
| Data root | `~/Library/Application Support/stem-splitter/` | `%LOCALAPPDATA%\stem-splitter\data\` | `$XDG_DATA_HOME/stem-splitter/` |
| Control socket | `<data>/ctl.sock` (fallback `$TMPDIR/stem-splitter-<uid>/ctl-<12 hex of SHA-256 of the data root>.sock` if the path exceeds 100 bytes: one per data root, never shared) | named pipe `stem-splitter-ctl` | as macOS |
| Recordings | `~/Music/Stem Splitter/` | `%USERPROFILE%\Music\Stem Splitter\` | `$XDG_MUSIC_DIR/Stem Splitter/` |

### Engine (C#)

```csharp
namespace StemSplitter.Core.Engine;

public sealed record ModelDescriptor(
    string Id,                         // "htdemucs"; equals the Python model name
    IReadOnlyList<string> Sources,     // ["drums", "bass", "other", "vocals"]
    int SampleRate, int Channels,      // 44100, 2
    int SegmentSamples,                // 343980 (7.8 s)
    string EngineKind);                // "python" or the route id from M1

public interface IWindowModel : IDisposable
{
    ModelDescriptor Descriptor { get; }
    // mix:   planar float32 [2 * SegmentSamples], already normalized
    // stems: planar float32 [S * 2 * SegmentSamples], normalized
    // One call at a time. Same input gives the same output.
    void Infer(ReadOnlySpan<float> mix, Span<float> stems);
}

public readonly record struct ChunkPlan(long NumSamples, int ChunkSamples)
{   // NumChunks, Bounds(index) -> [start, end), ChunkAt(sample); same rules as engine.py
}

public interface ISeparator
{
    string Name { get; }
    IReadOnlyList<string> Sources { get; }
    PreparedTrack Prepare(AudioBuffer wav);                 // float32 [2, N] at 44.1 kHz
    void SeparateChunk(PreparedTrack track, ChunkPlan plan, int index, Span<float> dest);
        // dest: planar [S * 2 * n]. Stateless, any order, same result whatever ran before.
}

public sealed class GridSeparator : ISeparator { /* built on any IWindowModel */ }
public sealed class FakeWindowModel : IWindowModel { /* every stem = mix / S */ }
```

`stem_splitter/engine.py` is the normative reference for everything below; where this text and that file disagree, the file wins and the worker reports it.

**Normalization.** Mean and unbiased standard deviation (n − 1) of the mono mix (mean of the two channels), computed in float64 over the whole track. A standard deviation below 1e-8 or not finite becomes 1. The model sees `(wav − mean) / std`; output is `out * std + mean` in float32.

**Window grid.** With `seg = 343980`, `stride = int(0.75 * seg) = 257985`:

1. Windows sit at offsets `k * stride` for `k = 0, 1, …` while the offset is below `N`, on a grid fixed from sample 0 of the track.
2. A window's length is `L = min(seg, N − offset)`. A full window feeds `mix[offset : offset + seg]`. A short final window is fed centered: `delta = seg − L`, `start = offset − delta / 2` (integer division), the model input is the `seg` samples from `start`, using real audio where it exists and zeros elsewhere. The model output is then center-trimmed back to `L`: drop `delta / 2` samples on the left and the rest on the right.
3. Weights are triangular: `w[i] = (i + 1) / 171990` for `i < 171990` and `(seg − i) / 171990` after. A short window uses `w[0 .. L)`, not a centered slice.
4. For a chunk `[start, end)`: the first window index is `max(0, floor((start − seg) / stride) + 1)`. This is floor division; C# integer division truncates toward zero, so a negative numerator needs care. Run every window whose offset is below `end`, accumulate `w * window` and `w` over the overlap with the chunk, then divide.

Because neighbouring chunks compute shared windows identically, a chunked track equals a whole-file pass. `GridSeparator` over the Python sidecar must match Python's `DemucsSeparator.separate_chunk` to a maximum absolute difference of 1e-6 (expected 0).

**Sidecar protocol** (`.venv/bin/python -m stem_splitter.sidecar --model htdemucs [--device mps] [--fake]`). Binary on stdin and stdout, logs on stderr. Each message is one JSON line followed by an optional raw payload of little-endian float32:

| Request | Payload in | Reply | Payload out |
|---|---|---|---|
| `{"op":"hello"}` | none | `{"ok":true,"model":…,"sources":[…],"samplerate":44100,"channels":2,"segment_samples":343980,"device":"mps"}` | none |
| `{"op":"infer"}` | `2 * seg * 4` bytes, planar | `{"ok":true}` or `{"ok":false,"error":"…"}` | `S * 2 * seg * 4` bytes, planar |
| `{"op":"quit"}` | none | process exits 0 | none |

Inference is `apply_model(model, x, shifts=0, split=False, device=…)` under `torch.inference_mode()`, after one warm-up pass. `--fake` returns `mix / S` without loading torch.

### Library on Disk

The full contract is `library-format.md` (written in [M3](#m3-library-format-contract-and-python-conformance)). The parts other milestones depend on:

- **Layout,** one folder per track id under the library root: `meta.json`, `source.<ext>`, `stems.i16`, `peaks.json`, plus two new files, `used` and `writer.lock`.
- **Track id:** first 16 hex characters of the SHA-256 of the source file's bytes, then `-<model id>`. A captured live session uses `live` plus 12 random hex characters in place of the hash.
- **`stems.i16`:** int16 little-endian, planar `[S][2][N]`. Float to int16 is clamp to [−1, 1], multiply by 32767, round half to even. Back is divide by 32767.
- **`meta.json`:** the keys `cache.py` writes today, plus optional `format` (2), `kind` (`"file"` or `"capture"`) and `pinned` (bool). A missing `format` means 1. Unknown keys are preserved. It is replaced atomically (temp file, then rename) and **only by the process holding the track's writer lock**.
- **Crash safety:** a chunk's samples are written and flushed before its ready flag is set.
- **`used`:** an empty file whose modification time is the track's last-used time. Any process may touch it. This replaces rewriting `meta.json` on every read, which is what would let two processes overwrite each other's flags.
- **`writer.lock`:** created with exclusive-create; holds `{"pid":…,"app":…,"started":…}`; the holder refreshes its modification time at least every 10 s. A lock older than 60 s is stale and may be taken over. A process that wants a track someone else is writing follows it: it re-reads `meta.json` about twice a second and uses chunks as their flags appear.
- **Discovery:** both versions rescan the root when listing, so a track created by the other shows up without a restart.
- **Decode:** the exact `ffmpeg` arguments in `stem_splitter/audio.py::decode` (including the mono `pan` rule). A process resuming a track whose fresh decode length differs from `num_samples` trims or zero-pads to `num_samples`.
- **Eviction:** least recently used first down to 20 GB, never a track with a live writer lock, a `used` time in the last 5 minutes, or `pinned` set.

### Model Manifest

`<data>/models/manifest.json`, also loadable from an `https` URL (setting `models.manifestUrl`, env `STEM_MODEL_MANIFEST`). Installed files live in `<data>/models/<id>/`.

```jsonc
{
  "format": 1,
  "models": [{
    "id": "htdemucs",                 // suffix of library track ids; same in every language
    "engine": "python",               // which IWindowModel loads it
    "sources": ["drums", "bass", "other", "vocals"],
    "samplerate": 44100, "channels": 2, "segment_samples": 343980,
    "files": [{ "name": "htdemucs.onnx", "url": "file:///… or https://…", "sha256": "…", "size": 0 }],
    "license_note": "Demucs weights: not MIT; their author provides them for scientific purposes only, with no clear license grant. …"
  }]
}
```

A file entry with no SHA-256 of 64 hex characters, or a `name` containing a path separator or `..`, is rejected before a byte is fetched. Downloads go to a temp name, are hashed, then renamed into place.

**Directory models (added after M1).** A Core ML model is a directory (`.mlpackage`). It is delivered as a file entry with `"unpack": "zip"`: `sha256` and `size` are those of the archive, the archive is verified before extraction, entries that would land outside `<data>/models/<id>/` are rejected, and the archive is deleted after a successful unpack. On install the store writes `<name>.tree.sha256` beside the unpacked directory: SHA-256 over the sorted relative paths and contents of its files, as `scripts/export_native_model.py` computes it. Verifying an installed directory model re-computes that tree hash. Entries without `unpack` behave as before. The manifest holds one entry per model id, naming the engine that model prefers. (Relaxed by M23: an entry may carry `macos_min` and `macos_below`; one id may have one entry per non-overlapping macOS range, and the store presents only the entry for the running macOS. `htdemucs` has a macOS 14 entry, `htdemucs.macos14.net.mlpackage`, and the original with `macos_min` 15.0.) The native export replaces the `python` entry for `htdemucs` with a `coreml` one; the app falls back to `python` by itself when the native engine cannot run, so the `python` entry need not be listed. Export archives live in `<data>/model-archives/`; the Core ML compile cache is `<data>/models/<id>/cache/<tree-hash prefix>/` and is disposable. For an `unpack` entry, `name` is the unpacked directory's name while `url`, `sha256` and `size` describe the archive; the zip may hold that directory as one top-level folder named `name` or hold its contents directly (M5's choice). The tree hash is written on the user's machine at install, so a publisher supplies only the archive's SHA-256 and size.

**Built models (format 2, added by D7 of `distribution-plan.md`; design in `model-template-spike.md` §5).** A directory model may be built on the user's machine instead of downloaded: the file entry carries `build` and no `url`, `sha256`, `size` or `unpack` of its own (an entry with both is rejected). A manifest holding a `build` entry has `"format": 2`; this format also reads format 1, and an older app reading format 2 says to update the app.

```jsonc
{ "name": "htdemucs.net.mlpackage",                 // the finished directory, as for "unpack"
  "build": {
    "checkpoint": { "url": "https://dl.fbaipublicfiles.com/demucs/hybrid_transformer/955717e8-8726e21a.th",
                    "sha256": "8726e21a…", "size": 84141911 },          // the publisher's weights; size mandatory
    "template":   { "url": "bundle:templates/htdemucs.net.mlpackage.zip", "sha256": "…", "size": 3121805 },
    "mapping":    { "url": "bundle:templates/htdemucs.net.mlpackage.mapping.json", "sha256": "…", "size": 242795 },
    "tree_sha256": "833d36cc…" } }                                     // the finished model, supplied by the publisher
```

- **Rejected before a byte is fetched:** an input without a SHA-256 of 64 hex characters, a checkpoint without a positive size, a checkpoint URL whose last segment is not a plain file name, a `tree_sha256` that is not 64 hex characters, a URL that is not `https`, `file` or loopback `http`. Only the template and the mapping may be `bundle:<relative path>`, resolved in the app bundle's `Contents/Resources` (outside a bundle, the program's folder) and never outside it: the path is relative, `/`-separated, with no empty, `.` or `..` part, no backslash and no colon, and is checked again against the resolved root. The checkpoint is never `bundle:` (the weights are never shipped).
- **Consent first:** the store fetches a checkpoint only after a recorded yes (`<data>/model-consent.json`: `accepted_utc` in UTC, `source`, `version`; see the distribution plan's Consent contract). Without it, install fails with `ConsentRequired` and fetches nothing.
- **Install:** download the checkpoint to `<data>/model-archives/<url file name>` (the `.part` resume as for any file), verify its size and SHA-256; verify the template and the mapping against their pins; fill the template from the checkpoint into a staging folder under `<data>/models/<id>/` (the mapping names every region and its source storage entry; the filler streams region by region and refuses a template whose regions are not zero); check the tree hash against `tree_sha256`; move the directory into place and write `<name>.tree.sha256` last. The checkpoint is deleted afterwards unless the store is told to keep it. Any mismatch installs nothing.
- **The template and the mapping** come from `scripts/make_template.py` (pinned to torch 2.6.0, demucs 4.0.1, coremltools 9.0; onnx 1.23.2 for the ONNX target), are reproducible byte for byte with that toolchain, and are pinned together in the app's first-run manifest (`DefaultManifest.cs`): a new template means a new mapping, new hashes and a new `tree_sha256`. The mapping format is described in `scripts/fill_template.py`; its golden files are `native/golden/model-template/`. Region kinds: `identity`, `slice`, `fold`, `inline`, and (W2) `transpose`: a strided gather with no multiplies that is not one contiguous run (the ONNX export stores the linear layers' `MatMul` weights, and the matching parts of `in_proj_weight`, transposed). An app without `transpose` refuses such a mapping by name; the mapping stays format 1 because a template and its mapping ship together inside one app.
- **First-run manifest:** since D7 it offers `htdemucs` on `coreml` as two `build` entries (macOS 15 and later, macOS 14 to 15), so until the model is set up the registry falls back to `python` as before. A first-run manifest written by an earlier build (format 1, the single untouched `python` entry) is replaced by the current one; any other manifest is left alone. The store writes the manifest for the system it runs on (W2): the Mac's is unchanged (format 2); Windows gets one `onnx` `build` entry, format 3, `"os": "windows"`, from the same checkpoint behind the same consent, for `htdemucs.net.onnxpackage`, the folder the ONNX engine loads: `htdemucs.net.onnx` (the graph) beside `htdemucs.net.weights` (every initializer as ONNX external data, one file), template `bundle:templates/htdemucs.net.onnxpackage.zip` and its mapping.

**Entries per system (format 3, added by W2 of `distribution-plan.md`).** An entry may carry `"os"`: `"macos"`, `"windows"` or `"linux"`. Without it an entry is for every system, except that one with `macos_min` or `macos_below` is for macOS only (an `os` other than `macos` with a macOS range is rejected). One id may have several entries when no two are for the same system, or when the shared system is macOS and their ranges do not overlap. A manifest with an `os` has `"format": 3`; this format also reads 1 and 2, and an older app reading format 3 says to update the app. The store presents one entry per id for the running system: on macOS the one for that system whose range holds the running version (none: the id is left out); elsewhere one for that system, one without a macOS range first, else the id's first entry so the engine can say why it cannot run.

### Audio Engine Seam

```csharp
namespace StemSplitter.Core.Platform;

public sealed record Capability(bool Supported, string? Reason = null);

public interface IAudioEngine : IAsyncDisposable
{
    Capability Output { get; }
    Capability Monitoring { get; }
    IReadOnlyList<AudioDevice> Devices(DeviceKind kind);        // Output or Input
    void Open(AudioEngineConfig config);       // output device, optional input device, stem count, 44.1 kHz
    void Start();
    void Stop();
    int  Write(ReadOnlySpan<float> stemFrames, uint generation);  // interleaved frames of S*2 floats; returns frames accepted
    void Flush(uint newGeneration);            // drop queued audio (seek, track change)
    void SetStemGain(int stem, float linear);  // ramped about 15 ms on the audio thread
    void SetMasterGain(float linear);
    void SetMonitor(bool on, float linear);    // input device straight to the output
    void ReadLevels(Span<float> stemPeaks, out float monitorPeak, out float masterPeak);
    PlaybackClock Clock { get; }               // stem frames actually played, generation, underrun count, output latency
    int  ReadRecordTap(Span<float> stereoFrames);  // post-master mix, for recording
    int  ReadInput(Span<float> frames);            // raw input device, for capture from a device
}
```

**Additions decided after M9 (additive).** `IAudioEngine` gains `AudioEngineStatus Status { get; }` (`Closed`, `Stopped`, `Running`, `Lost`), `event Action<AudioEngineStatus>? StatusChanged`, `void ResetTaps()` (clear the record and input taps; call before a recording) and `void Close()`. `MiniAudioEngine` already has `Status`, `ResetTaps` and `Close`; M10 promotes them to the interface, adds the event, and implements them in `FakeAudioEngine` and the Windows and Linux stubs. A lost device makes `Output` `Capability(false, "The audio device was disconnected. Choose another output device.")` and `Start` throw that sentence. Semantics for M10: `Clock.Underruns` counts episodes; after `Flush`, `Clock` reports 0 frames of the new generation at once; `ReadInput` and the record tap are stereo 44.1 kHz; taps are enabled at `Open`; `SetStemGain` needs `Open`. About one second queued is enough for app-like heaps; a very large managed heap can pause the feeder for seconds.

Done in M10: `AudioEngineStatus` lives in `StemSplitter.Core.Platform` (the Platform enum `AudioDeviceStatus` was renamed). `MiniAudioEngine` raises `StatusChanged` from a 200 ms timer while a device is open and after every managed state change.

All stems travel in one interleaved frame, so they can never drift apart. Stem meters are post-fader, pre-master, as in the web version. `FakeAudioEngine` in the core consumes frames against a manual clock for tests.

**Speed addition (additive).** `IAudioEngine` gains `Capability TimeStretch { get; }` and `void SetSpeed(double speed)` (0.25 to 2; 1 is normal): the shim stretches the summed stem mix after the faders with Signalsmith Stretch (MIT), pitch unchanged, and bypasses it at 1. `PlaybackClock` gains `HeldFrames` (stem frames taken from the ring that the stretcher has not played) and `Speed`, both defaulted (0 and 1); `FramesPlayed` still counts stem frames taken, so the heard frame is `FramesPlayed - HeldFrames - OutputLatencySeconds * rate * Speed` (`PlaybackSpeed.Heard`). `AudioEngineConfig` gains `UnstretchedStem` (null by default): one stem the stretch leaves out, mixed in after the stretcher at the frame being heard, so it is neither smeared nor delayed but its frames still pass at the speed; the player opens the engine with the count-in's click channel there and writes the clicks compressed by the speed, so they keep their tempo and tick in output time. The shim's ABI is 2. Details in `native/shim/stemaudio/README.md`.

**Transpose addition (additive, owner confirmed 2026-12-05).** `IAudioEngine` gains `void SetTranspose(double semitones)` (-24 to 24; 0 is none) behind the existing `TimeStretch` capability: the same Signalsmith stretcher shifts the pitch of the summed stem mix without changing the speed, together with any speed. The stretcher runs whenever the speed is not 1 or the transpose is not 0 and is bypassed only when both are at rest, so at speed 1 with a transpose `PlaybackClock.HeldFrames` is not 0 and `PlaybackSpeed.Heard` applies unchanged. The `UnstretchedStem` (the count-in's clicks) is never transposed. The shim's ABI is 3 (`sa_set_transpose` is new).

### Capture Seam

```csharp
public interface ICaptureProvider
{
    Capability Supports(CaptureKind kind);                     // App, System, InputDevice
    Task<IReadOnlyList<CaptureTarget>> ListTargetsAsync();     // audible apps, "System", input devices
    Task<PermissionState> CheckPermissionAsync(CaptureKind kind);
    ICaptureStream Open(CaptureTarget target, CaptureOptions options);   // options.MuteSource defaults to true
}

public interface ICaptureStream : IDisposable
{
    AudioFormat Format { get; }                 // device rate, float32, channel count
    void Start();
    void Stop();
    int  Read(Span<float> interleaved);         // non-blocking, from a native ring
    event Action<CaptureEvent> Changed;         // format or device change, source quit, silence suspected
}
```

Targets are named by what the user sees (an app's display name, "System", a device name). Nothing in code, UI or docs names a specific streaming service.

**Idle apps (additive, owner confirmed 2026-12-04).** `CaptureTarget` gains `bool Idle = false`: an open app that has not opened audio yet. `ListTargetsAsync` lists idle apps where the provider can wait for one to play, and `capture.sources` marks them `idle`. Opening an idle target waits with no tap until one of the app's processes opens audio (a `Changed` event says it is waiting, another says sound started) and tells an app that quit from one that only closed its audio. Menu-bar apps, Finder and other system services appear only once they play. The capture shim's ABI is 2 (`sc_list_apps`, `sc_watch_*`). Details in `native/shim/stemcapture-mac/README.md`.

**Formats (from M16).** A capture stream with one channel is copied to both; with more than two, the first two are used. Any rate is resampled to 44.1 kHz in the core.

### Player State and Mixer Rules

The state snapshot mirrors the web player's `getState()` so both UIs behave alike:

```jsonc
{ "mode": "file",                    // or "live"
  "status": "playing",               // empty | loading | splitting | ready | playing | paused | buffering | error
  "position": 12.4, "duration": 240.0,
  "track": { /* TrackInfo, as in the web contract */ },
  "chunksReady": [true, true, false],
  "stems": [{ "name": "bass", "gainDb": 0, "mute": true, "solo": false }],
  "masterDb": 0,
  "soloOthersDb": -60,               // soft solo; -60 is off
  "tier": "gpu",                     // or "cpu"
  "live": { "source": "…", "delaySeconds": 8.6, "keepingStems": false },   // null in file mode
  "monitor": { "device": "…", "on": false, "gainDb": 0 },
  "recording": { "active": false, "path": null, "seconds": 0 },
  "loop": { "start": 30.0, "end": 45.5, "on": true },   // null when no loop is set; always null in live mode
  "countIn": { "on": false, "beats": 4, "bpm": 120, "fromLoopStart": true, "beat": 0 },   // null in live mode; beat is 1..beats while counting in, else 0
  "error": null }
```

Mixer rules, identical to `stem_splitter/web/mixer-logic.js`: gain from +6 to −60 dB, −60 is silence; any solo silences every non-solo stem, unless soft solo is on (`soloOthersDb` above -60, up to 0), when a stem neither soloed nor muted plays at its fader plus `soloOthersDb` as a quiet reference; mute wins over solo on the same stem; gain changes ramp over about 15 ms; mixer settings are global and last-used, restored by stem name. Keyboard: Space play or pause, Left and Right seek 5 s, `1` to `9` mute that strip, Shift + number solo, `0` clear mutes and solos, `I` and `O` loop start and end at the playhead, `R` loop on or off, Shift + `R` clear the loop, `C` count-in on or off, `T` tap the tempo, `L` library, Esc close. Double-click a fader to reset to 0 dB.

**Soft solo and Reset all (owner confirmed 2026-12-05).** `resolveGains(stems, soloOthersDb = -60)` and `clampSoloOthersDb` in `mixer-logic.js` (golden `resolve-gains.json`, `clamp-solo-others-db.json`); -60, the default, is the old rule exactly. The level is a preference kept apart from the saved mixer (settings key `soloOthersDb`; the web player's `stem-player-solo-others-db`), so `mixer.reset` leaves it. The catalog gains `solo.others <db>`, returning the mixer result with `soloOthersDb`. The master strip shows Clear, Reset all (`mixer.reset`) and a picker: off, -24, -18, -12 dB; a stem that is soft is tagged with the level ("−18 dB ref") and steps back less than a silent one.

**Core types (from M10).** `StemSplitter.Core.Player`: `IPlayer`, `StemPlayer`, `PlayerSnapshot` (plus `PositionSamples`), `PlayerRefusedException`. A command that cannot be carried out throws `PlayerRefusedException` with a sentence a user can read. File playback never opens an input device (that would raise the microphone prompt); monitoring opens it (M18).

**A/B loop additions (additive).** The snapshot gains `loop: {start, end, on}` (seconds), null when none is set and always in live mode; `IPlayer` gains `SetLoop(start?, end?)`, `SetLoopOn(on)` and `ClearLoop()`; the catalog gains `loop.set [start] [end]`, `loop.toggle [--on]` and `loop.clear`, each returning `{loop}`. A run that starts at or before the loop's end wraps back to its start, sample-accurate, with about 5 ms fade out and in at the jump; a run that starts past the end (a seek past it) plays on with the loop kept. Live mode refuses loop commands with a sentence.

**Count-in additions (additive).** The snapshot gains `countIn: {on, beats, bpm, fromLoopStart, beat}`, null in live mode; `beat` moves with the position (no change event) and is 0 unless a count-in is sounding. `IPlayer` gains `SetCountIn(on?, beats?, bpm?, fromLoopStart?)`; the catalog gains `countin.set [--on] [--beats 1..16] [--bpm 30..300] [--from-loop-start]` and `tempo.tap` (one tap per call; the average of the last eight taps becomes the open track's tempo), each returning `{countIn}` (`tempo.tap` also `bpm` and `taps`). Pressing play with the count-in on queues `beats` clicks (a short tick, the first accented) ahead of the music in the same output stream, so the music starts on the beat after the last click, to the sample; the click timing is output time and does not depend on a playback rate. The clicks ride on one extra engine channel after the stems (the engine opens with stems + 1 in file mode), so no fader, mute or solo moves them and nothing reaches the stems or the library. Only an explicit play counts in: a seek, a loop wrap, a resume after a stall and a loop change do not. With a loop on and the playhead inside it, `fromLoopStart` makes play start from the loop's start. The tempo is per track and lives in `settings.json` (`countIn.tempos` by track id; `countIn.on`, `countIn.beats`, `countIn.bpm` for the default, `countIn.fromLoopStart`), not in the library, so `library-format.md` is untouched. Live mode refuses the commands with a sentence.

**Speed addition (additive).** The snapshot gains `"speed": 1.0`, the playback speed as a ratio (0.5 to 1.25 in steps of 0.05, pitch unchanged; always 1 in live mode). `position`, `duration` and `chunksReady` stay in seconds of the track at any speed. `IPlayer` gains `SetSpeed(double)`. Keyboard: `-` slower, `+` (the `=` key) faster, 5 % a step; clicking the readout returns to 100 %.

**Transpose addition (additive, owner confirmed 2026-12-05).** The snapshot gains `"transpose": 0`, whole semitones from -6 to +6 (0 is none; tempo unchanged; always 0 in live mode). It applies to the whole stem mix at any speed; faders, mutes and solos are unaffected and the count-in's clicks are not transposed. `IPlayer` gains `SetTranspose(int)`, which refuses live mode and a value out of range with a sentence; like the speed, the transpose stays for the next track and live mode resets it to 0. The catalog gains `playback.transpose [semitones]` (Remote), returning `{semitones}`; with no value it shows the transpose. Keyboard: `[` down and `]` up a semitone; clicking the readout returns to 0.

**Detected tempo for the count-in (additive, owner confirmed 2026-12-05).** The count-in needs no setup: the core detects the beat grid from the separated `drums` stem (`Core/Tempo`: an onset envelope, windowed autocorrelation that follows a drifting tempo, a dynamic-programming beat tracker; registered as `ITempoDetector` in `Hosting`), on a below-normal thread that reads each chunk as it is separated, so a fresh song has a grid a few seconds in and it is refined as the rest arrives. The octave is the one between 70 and 180 bpm unless the drums say otherwise (kick and snare on the off-beats: drum and bass at 174, not 87). Detected grids are not cached; they are recomputed when a track opens (a few tens of milliseconds per chunk). Changes to the contracts:

- The snapshot's `countIn` gains `source` (`"none"`, `"detected"` or `"tapped"`), `detectedBpm` (the detected average tempo, or null) and `confidence` (0 to 1, the detection's). `bpm` is the tempo the count-in uses: the tapped one, else the detected one, else (`source: "none"`) the default, which is then not used.
- A count-in play with a confident grid places the clicks on the song's own beats at the local tempo around the play or loop point: just after a beat, play starts from that beat; otherwise the music comes in as a pickup, so the song's next beat falls where the click after the last one would. With no tempo (no drums, rubato, a passage without a steady beat, confidence under 0.35) a count-in play starts two seconds (heard) before the play or loop point with no clicks (the pre-roll), never before the start of the separated audio around it.
- A tapped or typed tempo (`tempo.tap`, `countin.set --bpm`) is an override for the open track, still kept in `settings.json` under `countIn.tempos`; it uses the detected grid's phase when there is one. The catalog gains `tempo.clear` (Remote, no arguments, returns `{countIn}`) and `IPlayer` gains `ClearTempo()`, which forgets the override (refused in live mode and with no track open). The CLI and MCP get the verb and tool from the catalog.
- The clicks now follow the song at any speed: a beat is the song's beat in stream frames, so at 75 % a 120 bpm song is counted in at 90 bpm heard (it was fixed in output time before). `tempo.tap` divides the heard tempo by the speed, so taps at any speed set the song's own tempo. The clicks still bypass the stretcher (`UnstretchedStem`) and are never transposed. Live mode still has no count-in.

**Tempo grid additions (additive, 2026-12-06; accepted under the owner's skip-the-gates instruction, to be confirmed at the pre-release review).** The snapshot gains `tempo`, null in live mode and with no track: `{bpm, source, detectedFrom, confidence, beatsPerBar, barStart, nudgeMs, revision, factor}`. `bpm` is the tempo in effect after the user's correction (null when there is none); `source` is `"none"`, `"detected"` or `"tapped"` (any correction by the user counts as tapped); `detectedFrom` is `"drums"` or `"others"` (the grid was found in the bass and other parts where the drums are missing or too weak), or null when nothing usable was detected; `confidence` is 0 to 1; `beatsPerBar` is 2 to 12 (4 unless set; the app offers 3, 4 and 6); `barStart` is where bar 1 starts, in seconds (the bar start the user set, else the grid's first bar; null with no beats); `nudgeMs` is how far every beat is moved (negative is earlier; at most half a beat); `factor` is `"half"`, `"normal"` or `"double"` (a typed or tapped tempo resets it to `"normal"`); `revision` changes whenever the beats, bars or trusted stretches change, and it is the cue to ask `tempo.grid` again. `countIn` is unchanged. The beat positions are not in the snapshot (thousands of numbers). `IPlayer` gains `SetTempo(TempoChange)` and `ReadTempoGrid()`; the catalog gains:

- `tempo.grid` (Remote, no arguments): `{bpm, source, confidence, beatsPerBar, revision, beats, bars, barStartIndex, usable}`. `beats` are the beats of the grid in effect, ascending, in seconds; `bars` are indices into `beats` where a bar starts; `barStartIndex` is the index of bar 1's beat (null with none); `usable` lists the stretches where the grid is trusted, as `[from, to]` pairs in seconds. The app draws marks and snaps only inside them. The beats are the ones the count-in plans with.
- `tempo.set [--bpm 30..300] [--factor half|normal|double] [--nudge ms] [--bar-start here|seconds] [--beats-per-bar 2..12]` (Remote), returning `{tempo}`. Every field is optional and the ones given are applied in that order. `--bpm` builds a steady grid from an anchor (the anchor the track already had, else the detected beat nearest the playhead, else the playhead; taps along with the playing song anchor it where they were heard) and sets the factor back to normal; `--factor` halves (keeps every other beat, which half follows the bar start) or doubles (a beat midway between each pair) the grid; `--nudge` is an absolute offset in milliseconds, not a step; `--bar-start here` or a time puts a bar start on the nearest beat. The corrections are kept for the track.
- `tempo.tap` also records where each tap was heard, so tapping along while the song plays sets the anchor as well as the tempo; paused, it sets the tempo only. `tempo.clear` now forgets every correction (tempo, factor, nudge, bar start, beats per bar). `countin.set --bpm` still sets only how fast the clicks go, as in 2.0; `tempo.set --bpm` also gives the tempo a phase.
- Corrections live in `settings.json` under `tempo.tracks`, an object keyed by track id: `{bpm?, anchorSeconds?, factor?, nudgeMs?, barStartSeconds?, beatsPerBar?, loop?: {start, end}}`. `countIn.tempos` is still read (a plain number means a bpm with no anchor) and an entry moves to `tempo.tracks` the first time it is written. An entry is removed when its track is deleted, and entries for ids no longer in the library are dropped when the player starts. `library-format.md` is untouched. Detected grids are still not cached.
- Live mode refuses `tempo.set` and `tempo.grid` with a sentence, as the count-in does.

**Loop snap additions (additive, 2026-12-06; accepted under the owner's skip-the-gates instruction, to be confirmed at the pre-release review).** The snapshot's `loop` gains `snap` (`"off"`, `"beat"` or `"bar"`) and `bars` (an integer or null): `snap` is what both edges sit on in the grid in effect now (`"bar"` only when both are bar starts), and `bars` is the loop's length in whole bars when both edges are on the grid and it spans a whole number of bars (the app then shows "4 bars"). Both are worked out from the edges on every snapshot, so a correction of the grid changes them without moving the loop; "on the grid" has a tolerance of 4 ms. `IPlayer.SetLoop` gains an optional snap mode. Snapping happens in the core, only where the grid near the point is trusted (inside `usable`); elsewhere the point stays where it was put and the loop behaves as it did in 2.0. A snapped edge sits 17 ms before its beat (`BeatSnap.LeadSeconds`, measured with `tests/tools/LoopSeamBench`; 5 ms softened the first hit on about a quarter of bars) so the wrap's fade does not soften the hit; the grace for closing a loop at the playhead grows by the snap distance. The catalog gains, each returning `{loop}`:

- `loop.set [start] [end] [--snap beat|bar|off]`: without `--snap`, the `loop.snap` setting decides.
- `loop.bars <count 1..64> [--from seconds]`: turns on a loop of that many bars of real detected beats, from the beat at or before the playhead (or `--from`) when snap is `beat`, from the bar start when it is `bar` or `off`. It refuses with a sentence when there is no steady beat there ("tap the tempo first"), or when the track has not that many bars of beats after the point.
- `loop.shift back|forward`: moves the loop by its own length, in beats when it sits on the grid and in seconds otherwise, inside the track; the playhead goes with it when it was inside the loop.
- `loop.scale half|double`: keeps the start and moves the end, on the grid when it was on it; respects the minimum loop length.

The last loop of each track is saved in its `tempo.tracks` entry (`loop: {start, end}`) and comes back, turned off, when the track is opened; clearing the loop removes it. Settings: `settings.get` and `settings.set` gain `loopSnap` (`--loop-snap`; `beat` by default, `off` or `bar`), kept as `loop.snap` in `settings.json`. In live mode the new commands refuse with the existing loop sentence. Keyboard: Cmd (Ctrl) with `1`, `2`, `4` or `8` loops that many bars; comma and period move the loop back and forward; Shift with them halves and doubles it; holding Option (Mac), Alt (Windows) or Alt or Ctrl (Linux) while setting an edge sends `--snap off`.

**Speed trainer addition (additive, 2026-12-06; accepted under the owner's skip-the-gates instruction, to be confirmed at the pre-release review).** While a loop repeats, the speed steps by itself on the existing speed grid (50 to 125 % in steps of 5; the speed contract does not change). The snapshot gains `trainer`: `{on, start, step, every, target, pass, passesLeft, done}`, null until the trainer has been started on the open track and in live mode. `start`, `step` and `target` are percents; `step` is 5, 10 or 15 and `every` is 1 to 8 passes at each speed; a start equal to the target is refused, and a start above the target steps down. `pass` is the pass playing at the current speed, from 1; `passesLeft` counts the passes until the target, including the one playing (0 at the target); both move without a change event, like the position, and a step raises one (the speed changed). `done` is true once the target speed is reached, and the trainer then stays on at the target. A pass is counted when its wrap is heard, not when it is queued; a step takes hold 6 to 21 ms after the heard wrap. After a stop the block stays, with `on` false and the pass it stopped at. `IPlayer` gains `SetTrainer(TrainerChange)` and `StopTrainer()`; the catalog gains, each returning `{trainer}`:

- `trainer.set [--start N] [--step N] [--every N] [--target N] [--on true|false]` (Remote): values left out are the last ones used (defaults 70, 5, 2, 100). It starts by default: it needs a loop that is set and on (the app's sheet turns a loop on first) and `IAudioEngine.TimeStretch`, otherwise it refuses with a sentence (the capability's own reason where there is no stretcher), sets the start speed at once and counts from the next time the loop's start is heard. `--on false` only saves the values and stops a trainer that runs.
- `trainer.stop` (Remote, no arguments): stops it and leaves the speed where it is.

The trainer also stops when the loop is turned off or cleared, a new track opens, a live session starts, or the speed is changed by hand; pausing keeps the count; moving a loop edge does not reset it; the count-in plays only on an explicit play, not on each pass. Settings: `settings.get` returns the rules as `trainer` (`{start, step, every, target}`, the last started or saved by `trainer.set`; there is no `settings.set` field for it; in `settings.json` as `trainer.start`, `trainer.step`, `trainer.every` and `trainer.target`). Live mode refuses both commands with a sentence.

**Live additions (from M16).** `live` also carries `secondsCaptured`, `atLiveEdge` and `lateWindows`. In live mode `position` and `duration` are on the session timeline (0 is the first captured sample; `duration` is the live edge). A kept session's title is `<source> yyyy-MM-dd HH.mm` in local time.

### Command Catalog and Control Channel

```csharp
namespace StemSplitter.Core.Commands;

public sealed record CommandSpec(string Name, string Summary, CommandScope Scope, Type Args, Type Result);
public enum CommandScope { Batch, Remote }

public interface ICommandBus
{
    IReadOnlyList<CommandSpec> Catalog { get; }
    Task<JsonElement> ExecuteAsync(string name, JsonElement args,
                                   IProgress<CommandProgress>? progress, CancellationToken ct);
}
```

| Scope | Commands |
|---|---|
| Batch (work without the app) | `split`, `export`, `library.list`, `library.info`, `library.delete`, `models.list`, `models.install`, `bench`, `doctor` |
| Remote (need the running app or `stem-splitter host`) | `status`, `levels`, `load`, `play`, `pause`, `seek`, `loop.set`, `loop.toggle`, `loop.clear`, `countin.set`, `tempo.tap`, `tempo.clear`, `stem.gain`, `stem.mute`, `stem.solo`, `master.gain`, `mixer.reset`, `solo.others`, `playback.speed`, `playback.transpose`, `devices.list`, `capture.sources`, `capture.start`, `capture.stop`, `monitor.set`, `record.start`, `record.stop` |

- CLI spelling replaces dots with spaces (`stem-splitter stem mute bass on`, `stem-splitter library list`); MCP tool names replace dots with underscores (`stem_mute`). Every CLI verb takes `--json`.
- Routing: a Remote command needs a running host and otherwise fails with a sentence saying how to start one. A Batch command is sent to the running host when there is one (so only one model is in memory) and runs in-process when there is not.
- Control channel: JSON-RPC 2.0, newline-delimited, over the control socket. Two methods: `execute(name, args)` and `subscribe()` for state-change notifications. The socket file is mode 0600. A host that finds a live socket at startup exits with a message (single instance); a dead socket file is removed.
- Handlers let exceptions bubble. The bus turns them into error results in one place.

**Additions from M13 (additive).** The view models need these, so M10 and M11 build them:

- New Remote commands: `settings.get` and `settings.set` (`keepLiveStems`, `outputDevice`, `inputDevice`, `firstRunDone`), `shell.reveal {path}` through `IShellIntegration`, `permissions.request {kind: "systemAudio" | "microphone"}`.
- `library.info {id, peaks: true}` also returns `peaks: {buckets, min, max}` for the seek bar. `capture.sources` returns capabilities and permission states with the targets (`CaptureSourcesResult`). `doctor` returns the tier, a one-sentence tier text, and model, ffmpeg and audio checks, each with `ok`, `summary`, `fix` and `fixCommand`.
- Argument and result shapes as the UI sends and reads them are in `native/src/StemSplitter.ViewModels/Commands/UiCommandShapes.cs` (camelCase on the wire; errors are `{ "error": "…" }` or `{ "error": { "message": "…" } }`). M11 matches them or changes both sides in one commit.

**Additions for the built-in decoder (additive, owner confirmed 2026-12-05).** ffmpeg becomes optional in the native app:

- `settings.get` and `settings.set` gain `decoder`: `auto` (default; the OS decoder first, ffmpeg only for a file it cannot open and only when ffmpeg is installed), `builtin` (never ffmpeg) or `ffmpeg` (always, as before). It is stored in `settings.json` as `decoder` only when it is not `auto`. Per OS the built-in decoder is AudioToolbox on macOS (MP3, AAC and M4A, ALAC, WAV, AIFF, FLAC), Media Foundation on Windows (MP3, AAC and M4A, WAV, FLAC, WMA), miniaudio on Linux (WAV, FLAC, MP3); it lives in `libstemaudio` (`sa_decode_*`, ABI 4). Output is the same as the ffmpeg path: planar stereo float32 at 44.1 kHz, the start at the file's first sample.
- `doctor`'s `ffmpeg` check gains `optional` (omitted when false): ffmpeg is not an error when the built-in decoder reads songs; it is an error when the setting is `ffmpeg` or this machine has no built-in decoder. `DoctorResult` gains a `decoder` check (which decoder opens songs and what the built-in one reads here).
- `load` fails with the error code `decoder.needsFfmpeg` when a file needs ffmpeg and none is installed; the app answers with its install guide and a Check again button (`STEM_FFMPEG` or PATH are looked up again each time, no restart).
- Resume safety: a track folder written by the native app may hold a one-line `decoder` file (`builtin`; absent means ffmpeg). A track with separated chunks is only ever resumed with the decoder that made them, whatever the setting says; the web version ignores the file (the format contract says other files must be ignored). `docs/library-format.md` is not changed; documenting the file there is a proposal for the owner.
- The state feed the UI reads is `ViewModels/State/IPlayerStateFeed.cs` and `PlayerSnapshot.cs`: `Current` (never blocks), `Changed` (any thread, everything but position) and `ReadLevels(stemPeaks, out monitorPeak, out masterPeak)` polled per frame. The snapshot adds `status: "ended"`, `recording.error`, and optional `kind` and `used` on a track. Hosting cannot reference ViewModels, so M10 exposes a core snapshot and M14 adapts it in the App head. `StemSplitter.Core.Library.TrackInfo` and the UI's `TrackInfo` share a name; M14 maps one to the other in one place.
- If M16 can report seconds captured, it goes in the snapshot's `live` block; the view model counts it itself until then.

**Done in M11.** The four commands above are in the catalog as Remote commands. The control channel's `execute` takes `(name, args = {}, progress?)`; progress arrives as StreamJsonRpc `$/progress` notifications; `subscribe()` returns the current snapshot and then `stateChanged(snapshot)` notifications. `status` returns the core snapshot with the track in the web contract's shape (`num_samples`, `chunks_ready`, …) plus `positionSamples`. A result is an error only when `error` is its only member, because the snapshot has its own `error` field; the UI reads the snapshot from the state feed, not through `status`. Argument and result records live in `StemSplitter.Core.Commands.Shapes`. A new command is one catalog entry, one handler class and one registration line in `StemSplitterHost.Commands.cs`; CLI verbs follow by themselves.

### Other Seams

Declared in `StemSplitter.Core/Platform/` in M2, constructor-injected, each with a `Capability` where it can be missing: `IAppPaths`, `IClock`, `IProcessRunner`, `IToolLocator` (finds `ffmpeg` and `ffprobe`), `IAudioEngine`, `ICaptureProvider`, `IPermissions`, `IShellIntegration` (reveal a file, open a URL), `ILicenseService`, `IUpdateService`. The last two ship only as no-ops in v1 (`AlwaysLicensed`, `NoUpdates`). `IUiDispatcher` lives in `StemSplitter.ViewModels` and is implemented by the head.

**Additions recorded from M2 (additive, nothing above changed).** Shapes are M2's where the contract only named a type; the owning milestone may reshape its own (M4 owns `AudioBuffer` and `PreparedTrack`).

- Types: `AudioBuffer` (planar float32, `Channels`, `Length`, `Channel(i)`), `PreparedTrack(AudioBuffer Mix, double Mean, double Std)`, `PlatformKind`, `AudioDevice`, `DeviceKind`, `AudioEngineConfig`, `PlaybackClock`, `AudioFormat`, `CaptureKind`, `CaptureTarget`, `CaptureOptions`, `CaptureEvent(Kind)`, `PermissionState`, `PermissionKind`, `ToolLocation`, `ProcessSpec`, `ProcessResult`, `IRunningProcess`, `LicenseStatus`, `UpdateInfo`, `CommandProgress`.
- `IAppPaths` members: `LibraryRoot`, `DataRoot`, `ModelsRoot`, `LogsRoot`, `SettingsFile`, `ControlEndpoint`, `RecordingsRoot`.
- Test lane tags: `[Slow]` and `[Hardware]` (`using StemSplitter.Tests;`).
- Registration lives in `Hosting/StemSplitterHost.{Engines,Library,Player,Commands,Live}.cs`, one method per area; macOS seams are one file each under `Platform/Mac/` (`MacAudioEngine.cs` for M9, `MacCaptureProvider.cs` for M15 and M17, `MacPermissions.cs` for M17).
- Not yet declared in C#: the player state snapshot (M10) and the model manifest (M5).

[Return to Top](#top)

## Shared Worker Rules

Every milestone prompt includes these.

- **Complete every item.** Workers finish ALL items in their milestone. Do not skip an item because it looks low priority or slightly out of scope. If you think an item should be removed or deferred, say so in your summary for the orchestrator to decide, and still attempt it unless it is truly blocked.
- **Branch:** work directly on `develop`. No feature branches. Do not push.
- **Commits:** commit completed work without asking. Write commit messages as a human developer would, with no AI attribution or co-author trailers of any kind.
- **No admin:** the account is not an administrator. Never run `sudo` and never plan a step that needs it. If something truly needs admin rights, stop and report it.
- **Do not change the owner's settings:** no edits to Claude or MCP client configuration, system settings or shell profiles. Hands-on steps that need those are written for the owner to run.
- **.NET:** always `native/dotnet.sh`, never a bare `dotnet`. Package versions live only in `native/Directory.Packages.props`; adding a package means one line there plus a line in `THIRD-PARTY-NOTICES.md` with its license. Use UTC (`DateTimeOffset.UtcNow`) for anything saved.
- **Where code goes:** logic in `StemSplitter.Core`. `StemSplitter.App` holds views, controls, converters and theme only. OS-specific code only in `StemSplitter.Platform` or a shim. If something you are about to write in a head would also be true in another head, it belongs in Core.
- **Injection:** constructor injection only. No static mutable state, no service locator, no `.Install()` seams. Registration happens in `StemSplitter.Hosting` and nowhere else.
- **Capabilities, not silent no-ops:** a seam that cannot do its job on this OS returns `Capability(false, "one sentence a user can read")`.
- **OS-neutral in the small things:** no hard-coded path separators or `.exe`, no reliance on `Path.GetInvalidFileNameChars()` (it differs per OS; use the core's file-name sanitizer), no assumption that a GUI app inherits the shell's PATH.
- **Licenses:** permissive dependencies only (MIT, BSD, Apache-2.0, zlib, public domain). No GPL or LGPL code linked or bundled. `ffmpeg` is only ever a user-installed program run as a separate process.
- **Never commit:** model weights or converted models, anything from `test-tracks/`, built shim binaries, or community model exports. Community exports may be downloaded for measurement only, into a gitignored folder.
- **Python:** change Python only where a milestone lists a Python file. Use the repo venv (`.venv/bin/python`, `.venv/bin/pytest`; install with `uv pip`). The web version's HTTP contract in `stem-player-v1-plan.md` does not change.
- **Contracts:** the [Contracts](#contracts) section is fixed. Report a needed change; do not make it unilaterally.
- **Permission prompts:** macOS attributes a prompt to the process that launched the binary. Always launch the app bundle with `open`, never by running the binary inside it from a terminal. A test that needs system-audio or microphone permission drives the app bundle through the control socket; it never opens a tap or a microphone from the test process or from `stem-splitter host` in a terminal.
- **Test lanes:**
  - Fast lane, run on every merge: `native/gate.sh fast`. It builds the shims, builds the solution with warnings as errors, runs every test not tagged `Slow` or `Hardware`, cross-builds the app and CLI for `win-x64` and `linux-x64`, and runs the existing Python and JS fast lane (`.venv/bin/pytest && node --test tests/js/*.test.js`) alongside. No model, no audio device, no permission, no network. **Budget: under 3 minutes wall time.** A merge that pushes it over fixes that in the next testing milestone before adding more.
  - Slow lane: `native/gate.sh slow`. Real model, the Python sidecar, real `ffmpeg` fixtures, anything that asserts wall-clock time. Runs serially in the testing milestones and before any release.
  - Hardware lane: `native/gate.sh hardware`. Needs a real audio device, a granted permission or a person. Runs only in the milestones that name it.
  - Test classes are capped: `xunit.runner.json` sets `maxParallelThreads` to 8 and the conservative parallel algorithm, and classes that open a socket, a process or a device share one named collection per resource.
  - A read-only test class shares one fixture per class. A fresh host per test is the exception and the test says why. Generated audio fixtures are cached across runs.
  - A flaky test is fixed or moved to the slow lane in the milestone that finds it. No standing "known flaky" list.
  - Workers run targeted tests while working and the full fast lane once before committing (under the orchestrator's merge lock when workers run in parallel).
- **Tests:** cover consequential logic (grid math, library, job ordering, mixer, player state, delay alignment, command routing). Skip trivial pass-throughs. Plain `Assert`; no assertion libraries.
- **Docs:** new markdown files use lowercase-hyphenated names and go in the repo root. Never move or rename `CLAUDE.md`, `RESUME.md` or `BACKLOG.md`. Escape dollar signs, and put blank lines around headings, lists and code blocks.
- **Finish:** commit, then write a summary to `.orchestrator/worker-summary-[milestone-slug].md`, then prompt the user to close or clear the context.

[Return to Top](#top)

## M1 Engine Spike

**Model:** Opus (core technical risk; conversion and accelerator behavior are unproven). **Depends on:** nothing. **Blocks:** M6 only. **Files:** `native/spikes/engine/**`, `scripts/export_native_model.py`, `native-engine-spike.md`, `pyproject.toml` (an optional `export` extra), `.gitignore`, the [Engine Decision](#engine-decision) block of this plan.

Prove or disprove that `htdemucs` runs natively, without Python at runtime, fast enough and close enough to the Python engine. **This milestone never pauses the plan.** Either outcome leads on: A makes M6 build the native engine; B makes the Python sidecar the production engine and M6 is skipped. Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

Read first: `benchmark-results.md`, `seam-quality.md`, `stem_splitter/engine.py`, the Window grid text in [Contracts](#contracts), and [Sources](#sources) S1 to S10. Treat prior beliefs about model conversion and accelerator speed as unreliable; check documentation as you go.

- [x] Confirm the environment: `/usr/local/share/dotnet/dotnet --info` reports `osx-arm64`; `.venv` has torch 2.6.0 and demucs 4.0.1; the `htdemucs` weights are cached. Do not use the `dotnet` on PATH (x64 under Rosetta).
- [x] Re-run today's baseline so the comparison is same-day: `.venv/bin/python scripts/benchmark.py --model htdemucs --device mps`. Record realtime factor and warm chunk time.
- [x] Build the reference set with the Python engine: stems for a 20 s synthetic clip (`scripts/seam_quality.py::synthetic`) and for the first 60 s of each file in `test-tracks/`, saved as raw float32 with the decoded mix under `native/spikes/engine/ref/` (gitignored).
- [x] Write a small C# harness (`native/spikes/engine/Harness`, run with the arm64 SDK) that loads a candidate model, runs the contract's window grid over a decoded mix, and reports: load time, first-ever compile time, cold and warm 10 s chunk time, whole-file realtime factor on `test-tracks/1.m4a` (339 s), peak memory, and per-stem SNR against the reference set.
- [x] Export from the official weights the Python engine already downloaded. `scripts/export_native_model.py` does the export and is re-runnable. Conversion-time Python is fine; runtime Python is not.
- [x] Try the routes in this order and **stop at the first that passes the gate**. Give each one honest attempt; if it dies on something that needs an upstream fix, record the error text and move on.
  1. **ONNX Runtime 1.32.0, STFT inside the graph** (built from convolutions, as the `demucs-onnx` exporter does [S5]). CPU provider first, then Core ML with `ModelFormat=MLProgram`, `MLComputeUnits` of `CPUAndGPU` and `ALL`, `RequireStaticInputShapes=1`, and `ModelCacheDirectory` set. Record how much of the graph Core ML takes.
  2. **ONNX Runtime, STFT outside the graph:** export only the network (spectrogram and waveform in, both branches out) and do `_spec` and `_ispec` in C#, confirmed line by line against `demucs/htdemucs.py`, `demucs/hdemucs.py` and `demucs/spec.py` in the venv. Same provider matrix.
  3. **Core ML directly:** a `coremltools` package called through a small Swift dylib with a C ABI. Float32 only [S6].
  4. **MLX** through a Swift dylib or `mlx-c` [S7].
  5. **TorchSharp 0.107.0** on MPS with a TorchScript export [S8].
- [x] **Gate, on the Mac Studio, model `htdemucs`.** All must hold:
  - Quality: every stem at least 40 dB SNR against the Python reference on every clip in the reference set.
  - Speed: whole-file realtime factor at least 15x on `1.m4a`, and a warm 10 s chunk in 1.0 s or less.
  - Start-up: once any first-run compile is cached, load plus first chunk in 10 s or less. Record the first-ever compile time separately.
  - No Python at runtime, and every runtime dependency permissively licensed.
- [x] If no route passes: outcome B. Say so at the top of the summary. Do not stop the plan.
- [x] Measure the best CPU-only configuration found as well, for the CPU tier, whatever the outcome.
- [x] Write `native-engine-spike.md`: a results table per route tried, the decision, the exact export command, the model's input and output tensors, the STFT details confirmed from source, first-run compile time, memory, and a section **"Notes for an in-browser (WebGPU) version"** saying which export shape the sources indicate will load in ONNX Runtime Web on WebGPU (STFT outside the graph, float32 [S5]), the file size, and the obstacles to expect. No browser measurement is required.
- [x] Fill in the [Engine Decision](#engine-decision) block and the tracker note in this plan.
- [x] Add to `.gitignore`: `native/spikes/**/ref/`, `native/spikes/**/models/`, `native/golden/generated/`, `native/artifacts/`, `*.onnx`, `*.mlpackage`, `*.mlmodelc`, `*.safetensors`.

**Done when:** `native-engine-spike.md` exists with measured numbers, the Engine Decision block is filled, and nothing under `native/spikes/` or any model file is tracked by git beyond source code.

[Return to Top](#top)

## M2 Solution Scaffold and Seams

**Model:** Sonnet. **Depends on:** nothing. **Blocks:** every C# milestone. **Files:** everything under `native/` except `native/spikes/`, plus `.gitignore` and `THIRD-PARTY-NOTICES.md`.

Create the solution exactly as laid out in [Architecture and Decisions](#architecture-and-decisions) with empty but compiling projects, the seam interfaces from [Contracts](#contracts), and the gate. Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] `native/dotnet.sh` per the Toolchain contract, and `native/global.json` pinning SDK `10.0.200` with `rollForward: latestFeature`.
- [x] `native/Directory.Build.props`: `net10.0`, nullable and implicit usings on, warnings as errors, version `0.3.0`.
- [x] `native/Directory.Packages.props` with central package management. Pins at planning time: Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent, Avalonia.Fonts.Inter, Avalonia.Headless and Avalonia.Headless.XUnit at 12.1.6; CommunityToolkit.Mvvm 8.4.2; System.CommandLine 3.0.0; StreamJsonRpc 2.26.150; ModelContextProtocol 2.4.0; xunit.v3 3.2.2; Microsoft.Extensions.DependencyInjection and Logging 10.0.x. Confirm each resolves and record any change.
- [x] The eight `src` projects and one test project each, with these reference rules: Core references no other project and no UI or native package; Engine.* and Platform reference Core; Hosting references Core, Platform and the engines; ViewModels references Core; App references ViewModels and Hosting; Cli references Hosting.
- [x] Every interface, record and enum in [Contracts](#contracts), with XML doc comments, in the namespaces shown. `FakeWindowModel`, `FakeAudioEngine`, a manual `IClock`, `AlwaysLicensed` and `NoUpdates` implemented. Platform implementations for Windows and Linux exist as stubs returning `Capability(false, reason)`.
- [x] `StemSplitterHost.Create(HostOptions)` in Hosting as the only place services are registered, with `HostOptions.ForTests(tempDir)` swapping in the fakes.
- [x] Architecture tests in `StemSplitter.Core.Tests`: Core's referenced assemblies contain nothing named Avalonia, CommunityToolkit or a native runtime; ViewModels references no Avalonia; no type in Core or Hosting has a static non-readonly field or a static settable property; App defines no type whose name ends in `Service`, `Manager` or `Engine`.
- [x] `xunit.runner.json` per the test-lane rules, shared by every test project.
- [x] `native/gate.sh` with `fast`, `slow` and `hardware` modes as described in the rules. Decide the runner flags for trait filtering with xUnit v3 and keep them inside the script.
- [x] `native/build/make-app.sh`, `install-cli.sh` and `package.sh` as stubs that print what they will do (filled in by M11 and M14; `package.sh` stays a stub in v1: it is the signed-installer seam).
- [x] `native/README.md`: layout, the dependency rules, how to run the gate. `THIRD-PARTY-NOTICES.md` in the repo root listing each package with its license.
- [x] `.gitignore` entries for `native/artifacts/`, `native/**/bin/`, `native/**/obj/`, `native/src/StemSplitter.Platform/runtimes/`.

**Done when:** `native/gate.sh fast` is green in under 3 minutes, including the `win-x64` and `linux-x64` cross-builds, and `native/dotnet.sh run --project native/src/StemSplitter.App` opens an empty window.

[Return to Top](#top)

## M3 Library Format Contract and Python Conformance

**Model:** Sonnet. **Depends on:** nothing. **Blocks:** M7. **Files:** `library-format.md`, `stem_splitter/cache.py`, `stem_splitter/jobs.py`, `tests/test_cache.py`, `tests/test_jobs.py`, `tests/test_library_contract.py`, `scripts/make_golden_library.py`, `native/golden/library/**`.

Write the contract both versions follow, and bring the Python version up to it, so the native app can share the library the moment it exists. The owner should never have to think about this. Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] Write `library-format.md` from the Library on Disk text in [Contracts](#contracts) and the current behavior of `stem_splitter/cache.py`: every file, every `meta.json` key with type and meaning, the int16 conversion, the peaks algorithm (bucket edges exactly as `compute_peaks` produces them), the atomic write order, `used`, the `writer.lock` protocol with its timings, discovery, the pinned decode command and the trim-or-pad rule, eviction, per-OS roots, and the version rule (`format` 1 and 2 are both readable; additions only).
- [x] `cache.py`: `touch` updates the `used` file's modification time instead of rewriting `meta.json`; listing order and eviction read it (falling back to `last_used` in `meta.json` when the file is missing).
- [x] `cache.py`: rescan the root in `list_tracks`, and on a miss in `has` and `info`, so tracks created by another process appear without a restart. Re-read `meta.json` for a track this process is not writing.
- [x] `cache.py`: acquire, refresh and release `writer.lock` around writing; only the holder replaces `meta.json`. Stale-lock takeover per the contract.
- [x] `jobs.py`: if another process holds a track's writer lock, follow it instead of computing: poll `meta.json` about twice a second and emit `chunk_ready` and `done` as flags appear. If the lock goes stale, take it over and continue.
- [x] `cache.py`: `default_cache_root` returns the per-OS roots in the contract; `kind` and `pinned` are honored (pinned tracks are never evicted); resume trims or zero-pads a fresh decode to `num_samples`.
- [x] `scripts/make_golden_library.py`: build a tiny deterministic library from synthetic audio (one complete track, one partial track, one `kind: "capture"` pinned track; about half a second each with a small `chunk_samples` so flags are exercised) into `native/golden/library/`, with an `expected.json` listing each track's TrackInfo and a SHA-256 of each chunk's samples. Commit the output; keep it under 2 MB.
- [x] Tests: two `StemCache` instances on one root see each other's tracks; a reader touching a track does not disturb the writer's flags; lock exclusion, refresh and stale takeover; follower mode event order; a subprocess writer with an in-process follower; the golden library loads and matches `expected.json`; existing tests still pass.
- [x] The web version behaves as before for a single process: run it by hand with `stem-player --fake` and load a track.

**Done when:** `.venv/bin/pytest && node --test tests/js/*.test.js` is green and still under 60 seconds, `library-format.md` is complete enough that someone could implement a reader from it alone, and the golden library is committed.

[Return to Top](#top)

## M4 Core Engine, Sidecar and Golden Files

**Model:** Sonnet. **Depends on:** M2. **Files:** `native/src/StemSplitter.Core/Audio/**`, `native/src/StemSplitter.Core/Engine/**`, `native/src/StemSplitter.Engine.Python/**`, `stem_splitter/sidecar.py`, `tests/test_sidecar.py`, `scripts/make_golden.py`, `native/golden/engine/**`, `native/golden/README.md`, the matching test projects.

Implement the [Engine contract](#engine-c): the portable part of the engine, and the Python-backed window model that is both the oracle and the fallback. Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] `AudioBuffer` (planar float32, channels by samples), `ChunkPlan`, and normalization, each matching `stem_splitter/engine.py`.
- [x] The window grid as pure functions: which windows touch a sample range, the model input for a window (including the centered short final window), the weights, and the blend. Keep planning and blending separate from inference so [M16](#m16-live-pipeline-in-the-core) can reuse them for a stream.
- [x] `GridSeparator` over any `IWindowModel`, stateless and order-independent.
- [x] `stem_splitter/sidecar.py` per the Sidecar protocol in [Contracts](#contracts), with `--fake`. `tests/test_sidecar.py`: protocol round trip with `--fake` (fast) and with the real model (slow).
- [x] `PythonWindowModel` in `StemSplitter.Engine.Python`: starts the sidecar through `IProcessRunner`, does the `hello` exchange, runs `infer`, forwards stderr to the log, restarts once after a crash, and ends the process on dispose. The Python path comes from the setting `engine.python.path` or `STEM_PYTHON`, defaulting to `.venv/bin/python` found by walking up from the executable to the folder holding `pyproject.toml`. A missing interpreter gives one readable sentence.
- [x] `scripts/make_golden.py --small`: from the Python code, write committed, language-neutral vectors to `native/golden/engine/` (JSON and raw float32, under 5 MB in total): `ChunkPlan` cases, normalization cases, grid plans for several track lengths and chunk bounds (including a track shorter than one window and a short final window), and a blended result using the fake model on a short synthetic signal.
- [x] `scripts/make_golden.py --model`: write the real-model set to `native/golden/generated/` (gitignored): the decoded mix and Python stems for a 20 s synthetic clip and the first 60 s of each `test-tracks/` file.
- [x] `native/golden/README.md`: the file formats, tolerances and how to regenerate, written so a Swift port can consume the same files.
- [x] Fast tests: every committed golden case; `GridSeparator` with `FakeWindowModel` sums back to the input; out-of-order equals in-order; chunked equals whole.
- [x] Slow tests (tagged `Slow`): `GridSeparator` over `PythonWindowModel` against Python's `separate_chunk` on the generated set, maximum absolute difference 1e-6 or less; sidecar crash and restart.

**Done when:** `native/gate.sh fast` is green, and `native/gate.sh slow` shows the C# grid matching Python within 1e-6 on every generated clip.

[Return to Top](#top)

## M5 Model Store, Tiers and Benchmark

**Model:** Sonnet. **Depends on:** M4. **Files:** `native/src/StemSplitter.Core/Models/**`, `native/src/StemSplitter.Core/Hardware/**`, `native/src/StemSplitter.Core/Engine/WindowModelRegistry.cs`, tests.

Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] Manifest types and parser per the [Model Manifest](#model-manifest) contract, with the rejection rules checked before any download.
- [x] `ModelStore`: resolve the manifest (local file, or URL with a cached copy), list models with installed state, install (download `file://` and `https://` to a temp name with progress, verify SHA-256 and size, rename into place), remove, and verify an installed model's hashes.
- [x] `WindowModelRegistry`: engine kinds map to factories registered in the composition root. Asking for a kind that is not registered, or a model that is not installed, returns a readable reason. The `python` kind needs no files; its entry is satisfied when the interpreter and `stem_splitter` are importable.
- [x] A default manifest written on first run if none exists, containing the `python` entry for `htdemucs`. M6 adds the native entry on outcome A.
- [x] `BenchmarkRunner` in the core: for the installed engine, measure load time, cold and warm 10 s chunk, realtime factor over a synthetic clip or a given file, peak memory, and window inference p50 and p99. Result is a JSON document with the machine's CPU, memory, OS and engine kind.
- [x] Tier calibration: a run of about 10 seconds (a few windows of noise) that classifies the machine per the Hardware tiers rule in [Architecture and Decisions](#architecture-and-decisions), stored in `settings.json` with the engine, model and machine it was measured for, and repeated when any of those change. Override for testing only through `STEM_TIER=gpu|cpu`; there is no UI setting.
- [x] `TierPolicy` consumed by later milestones: `PlayWhileSplitting` and `LiveCapture` booleans plus the reason text for a refusal.
- [x] Tests: manifest acceptance and every rejection; install from a local HTTP fixture and from a file URL; hash mismatch leaves nothing installed; interrupted download resumes cleanly; tier classification from synthetic timings; calibration with `FakeWindowModel` and a manual clock.

**Done when:** `native/gate.sh fast` is green and a slow test runs `BenchmarkRunner` against the Python sidecar and prints a realtime factor.

[Return to Top](#top)

## M6 Native Window Model

**Model:** Opus (numerics parity on an accelerator; the STFT port is unforgiving). **Depends on:** M1 with outcome A, M4, M5. **If the Engine Decision is outcome B, the orchestrator marks this milestone "Skipped (fallback)" and moves on; nothing else changes.** **Files:** `native/src/StemSplitter.Engine.Native/**`, `native/src/StemSplitter.Core/Dsp/**` if the route keeps the STFT outside the model, a `native/shim/stemmodel-mac/` dylib if the route needs Swift, `scripts/export_native_model.py`, tests.

Turn the winning spike route into the production engine. Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

Read first: `native-engine-spike.md` and the [Engine Decision](#engine-decision) block.

- [x] `NativeWindowModel : IWindowModel` on the chosen runtime, registered under the route id from M1. Session options, compute units and cache directory exactly as the spike's best configuration; the compile cache lives under `<data>/models/<id>/cache/`.
- [x] If the STFT is outside the model: `DemucsSpectral` in `StemSplitter.Core/Dsp/` (`_spec` and `_ispec`, managed FFT, no native dependency), with small committed golden vectors made by `scripts/make_golden.py`. Measure its share of window time; if it exceeds 15 percent, add an Accelerate-backed FFT behind an interface in Platform and keep the managed one as the portable default.
- [x] Harden `scripts/export_native_model.py`: one command exports from the official weights, writes the files to `<data>/models/htdemucs/` and adds the native entry (with SHA-256 and size) to the local manifest.
- [x] Make the native kind the default when its model is installed. `STEM_ENGINE=python` forces the sidecar.
- [x] Warm-up at load so the first real window is not the cold one. First-ever compile shows progress through `IProgress`.
- [x] Slow test for repeatability (added after M1): the same window run many times, some while other GPU work runs, gives bit-identical output.
- [x] Slow tests: the M1 quality gate (every stem at least 40 dB SNR against the Python reference on every generated clip); native chunked equals native whole-file within 1e-5; the M1 speed gate re-measured through `BenchmarkRunner` in product code, no worse than 80 percent of the spike's realtime factor.
- [x] Record the product-code numbers in `native-engine-spike.md` under "Production measurements".
- [x] If the product code cannot hold the gate, say so at the top of the summary; the orchestrator switches the Engine Decision to B and continues.

**Done when:** `native/gate.sh slow` passes the quality and speed checks with no Python process running, and `native/gate.sh fast` is unaffected by whether a model is installed.

[Return to Top](#top)

## M7 Library, Decode and Jobs in the Core

**Model:** Sonnet. **Depends on:** M3, M4. **Files:** `native/src/StemSplitter.Core/Library/**`, `native/src/StemSplitter.Core/Audio/Ffmpeg*.cs`, `native/src/StemSplitter.Core/Jobs/**`, tests.

The C# counterpart of `cache.py`, `audio.py` and `jobs.py`, following `library-format.md` to the letter. Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] `IToolLocator` implementation: `STEM_FFMPEG`, then PATH, then `/opt/homebrew/bin`, `/usr/local/bin`, `/usr/bin` (a GUI app does not inherit the shell's PATH). A missing `ffmpeg` gives the same readable guidance as the Python version.
- [x] `FfmpegDecoder`: the exact arguments from `audio.py::decode`, including the mono `pan` rule, streamed into an `AudioBuffer`. `ProbeTags` and `TrackLabel` with the same rules as `audio.py` (`Artist - Title`, tag title alone, else the filename stem). MP3 encode through `ffmpeg` for export.
- [x] `StemLibrary`: track ids (streamed SHA-256), create, info, list with rescan, chunk write (samples flushed before the flag), chunk read, peaks (same bucket edges and rounding as Python), `used` touch, writer lock with refresh and stale takeover, follower reads, delete, eviction, and full-stem WAV export streamed from disk.
- [x] `JobManager` with the scheduling rules in the header of `stem_splitter/jobs.py`: one worker; first missing chunk at or after the priority index, wrapping; `SetPriority` takes effect after the current chunk; switching the active track pauses the previous one and resumes it later; a failure in one track becomes an error event and does not stop the worker; follower mode when another process holds the lock.
- [x] Events for `chunk_ready`, `done` and `error` per track, raised off the worker thread without blocking it.
- [x] Fast tests: the golden library from M3 loads and matches `expected.json` (TrackInfo and every chunk hash); int16 round trip and rounding; crash safety (samples without a flag are recomputed, a flag is never set without samples); lock protocol; eviction rules; job ordering, priority, wrap, track switching, error isolation, follower mode; label rules.
- [x] `ffmpeg` fixtures (WAV, MP3, FLAC, mono, 48 kHz) generated once and cached across runs; a non-audio file gives the documented error. Tagged `Slow` if they need `ffmpeg` at test time.

**Done when:** `native/gate.sh fast` is green and the golden library round-trips byte for byte.

[Return to Top](#top)

## M8 Testing: Engine and Library

**Model:** Sonnet. **Mode:** unit and integration, plus the slow lane with the real model. **Depends on:** M5, M6 (or skipped), M7. **Files:** `native/tests/**`, `native/tests/tools/LibraryProbe/**`, `tests/test_library_contract.py`, `native-benchmark-results.md`.

Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] `LibraryProbe`, a small console tool for tests only: create a track, write chunks, list, dump TrackInfo and chunk hashes as JSON.
- [x] Cross-language conformance, both directions: Python creates and partly fills a track and C# reads identical TrackInfo and samples; C# creates one and Python's `StemCache` reads it. Driven from pytest and from xUnit, tagged `Slow`.
- [x] Two processes, one track: a Python writer with a C# follower, and the reverse. The follower sees every chunk and never recomputes one.
- [x] Resume across languages: Python splits half of `test-tracks/1.m4a` (first 60 s) and C# finishes it. With the Python engine the finished file equals an all-Python run within 1 int16 step; with the native engine every stem meets the M1 quality gate.
- [x] End to end in C#: decode, split and store the first 60 s of each `test-tracks/` file; stems sum to roughly the original; a second run is an instant cache hit.
- [x] Record in `native-benchmark-results.md`: end-to-end realtime factor and time to first chunk in C# for each installed engine, beside the Python figures from `benchmark-results.md`, with the date and machine.
- [x] Fast lane green and under 3 minutes; if it is over, fix that here. Slow lane green; record its run time.

**Done when:** both gates are green and `native-benchmark-results.md` holds measured numbers.

[Return to Top](#top)

## M9 Audio I/O Shim

**Model:** Opus (realtime lock-free C on the audio thread, device handling). **Depends on:** M2. **Files:** `native/shim/stemaudio/**`, `native/src/StemSplitter.Platform/Audio/**`, `native/tests/StemSplitter.Platform.Tests/**`.

Build `libstemaudio` and the `IAudioEngine` implementation over it. Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

Read first: `~/git/lymescribe/src/LymeScribe.Linux/native/lymescribe-audio/README.md` (the house pattern this follows), and [Sources](#sources) S14 and S15.

- [x] Vendor `miniaudio.h` 0.11.26 unmodified into `native/shim/stemaudio/` with a README saying how to update it. One C file, `stemaudio.c`, exposing a flat `sa_*` C ABI that covers the [Audio Engine Seam](#audio-engine-seam).
- [x] `build.sh [rid]` builds the library into `native/src/StemSplitter.Platform/runtimes/<rid>/native/` with `clang`, no admin rights. `osx-arm64` is built and tested; the script documents the `win-x64` and `linux-x64` commands without running them. Built binaries are gitignored; `native/gate.sh` builds the shim first.
- [x] A single-producer, single-consumer lock-free ring of interleaved stem frames. The device callback pulls from it, applies per-stem gain with a ramp of about 15 ms, sums to stereo, adds the monitor input, applies master gain, and updates peak meters. No locks, allocation or system calls in the callback.
- [x] Clock: frames actually consumed, the generation tag, an underrun counter, and the device's reported output latency. `Flush` swaps the generation so stale audio is never played after a seek.
- [x] Input: duplex when input and output are the same device; otherwise a second device feeding a ring, with drift between the two clocks handled and measured. Monitor path, raw input tap and post-master record tap as separate rings read by managed threads.
- [x] Device enumeration with stable ids and names, default-device changes and rerouting, and a clean error when a device disappears.
- [x] The mix routine callable without a device (`sa_test_render`), so tests can render frames offline.
- [x] `MiniAudioEngine : IAudioEngine` in Platform with P/Invoke bindings. A missing or unloadable library becomes `Capability(false, "audio library not built; run native/shim/stemaudio/build.sh")`, never a crash.
- [x] Find out and write in the shim README what converts 44.1 kHz to the device's rate on Core Audio (miniaudio's resampler or the system). If it is miniaudio's linear resampler, either raise its filter order or open the device at its own rate and note the choice.
- [x] Fast tests through `sa_test_render`: gains, ramp shape, mute to silence, stereo sum, meters, generation flush, underrun produces silence and counts.
- [x] Hardware-lane tests on the Mac Studio's default output: enumeration, start and stop, a 60 second four-stem playback with zero underruns while a managed thread allocates heavily, reported output latency and callback period recorded in the summary. Output needs no permission. The input and monitor paths are tested offline here; with a real device they are exercised through the app bundle in M15, M18 and M20, because the microphone permission belongs to the bundle.

**Done when:** `native/gate.sh fast` is green with the shim built, and `native/gate.sh hardware` plays 60 seconds with no underruns.

[Return to Top](#top)

## M10 Player Core and Host

**Model:** Sonnet. **Depends on:** M7, and M9's contract (build against `FakeAudioEngine`; the real one drops in). **Files:** `native/src/StemSplitter.Core/Mixer/**`, `native/src/StemSplitter.Core/Player/**`, `native/src/StemSplitter.Core/Settings/**`, `native/src/StemSplitter.Hosting/AppHost*.cs`, `scripts/make_golden_mixer.mjs`, `native/golden/mixer/**`, tests.

The player logic the web version has in `player.js` and `mixer-logic.js`, in the core, with no UI. Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] `MixerLogic` as pure functions with the same results as `stem_splitter/web/mixer-logic.js`: dB clamp, dB to gain, mute and solo resolution, restore and merge of saved mixer state by stem name.
- [x] `scripts/make_golden_mixer.mjs`: run the JS module over a table of cases and write `native/golden/mixer/*.json`; commit the output. The C# tests read the same files, so the two implementations cannot drift.
- [x] `Player`: load a track, play, pause, seek, and a feeder thread that reads chunks from the library and keeps about one second queued in `IAudioEngine`. Position comes from the audio clock, minus the reported output latency.
- [x] Buffering: when the next chunk is not ready, enter `buffering`, ask `JobManager` to prioritize it, and resume by itself when it arrives. Seeking into an unseparated region does the same.
- [x] Behavior matches the web version where `BACKLOG.md` records it: playback does not start by itself after a drop; loading a second track stops the first and leaves the second paused; `ended` at the end, and play after the end restarts.
- [x] State snapshot per [Player State and Mixer Rules](#player-state-and-mixer-rules), change events, and a level reader the UI can poll at 60 fps.
- [x] `Settings`: `settings.json` under the data root, written atomically; mixer state global and last-used; device choices; `live.keepStems` (default false).
- [x] Tier policy: on the CPU tier, status is `splitting` with progress and play is refused until the track is complete.
- [x] `AppHost` in Hosting: builds the container, starts the library, jobs, engine and player, and shuts down cleanly (worker stops after its current chunk, locks released, settings flushed).
- [x] Tests with `FakeAudioEngine`, `FakeWindowModel` and the manual clock: every golden mixer case; play, pause and seek positions exact in samples; buffering and resume; stems never out of step; state transitions; settings restore with a different stem list; CPU-tier refusal; clean shutdown.

**Done when:** `native/gate.sh fast` is green and a test plays a whole fake track from load to `ended` with sample-exact positions.

[Return to Top](#top)

## M11 Commands, CLI and Control Channel

**Model:** Sonnet. **Depends on:** M5, M10. **Files:** `native/src/StemSplitter.Core/Commands/**`, `native/src/StemSplitter.Hosting/Control/**`, `native/src/StemSplitter.Cli/**`, `native/build/install-cli.sh`, tests.

Implement the [Command Catalog and Control Channel](#command-catalog-and-control-channel) contract for every command that exists so far, and the CLI on top of it. Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] The catalog and one handler per command for: `split`, `export`, `library.list`, `library.info`, `library.delete`, `models.list`, `models.install`, `bench`, `doctor`, `status`, `levels`, `load`, `play`, `pause`, `seek`, `stem.gain`, `stem.mute`, `stem.solo`, `master.gain`, `mixer.reset`, `devices.list`. Argument and result types are plain records with JSON names. The capture, monitor and record commands are added by M17 and M18.
- [x] `LocalCommandBus` (in-process), with progress for long commands and the single place exceptions become error results.
- [x] Control server in Hosting: StreamJsonRpc over the control socket, newline-delimited JSON-RPC, `execute` and `subscribe`, socket mode 0600, single-instance check, stale socket cleanup, length check with the fallback path.
- [x] `RemoteCommandBus` and the routing rule (Remote needs a host; Batch prefers a running host, else runs in-process).
- [x] `stem-splitter` on System.CommandLine: one verb per catalog command with the CLI spelling, `--json` on each, human-readable output otherwise, non-zero exit codes on failure, progress on stderr. `split` accepts `-o`, `-m` and `--mp3` like `stem-split`.
- [x] `stem-splitter host`: the headless host in the foreground (player, jobs, control server, no window), for scripting and tests. `stem-splitter doctor` reports `ffmpeg`, engine kind, model state, tier, the audio library and the socket in plain sentences.
- [x] `bench` writes its JSON report to a given path or to `<data>/bench/` and prints a short table.
- [x] `native/build/install-cli.sh`: publish the CLI for `osx-arm64` into `native/artifacts/cli/` and link `~/.local/bin/stem-splitter` to it. No admin rights.
- [x] Tests: every catalog command has a CLI verb and the reverse; argument binding and `--json` shapes; routing in all four cases; a Remote command with no host fails with the documented sentence; two clients at once; a client that disconnects mid-command; socket permissions.

**Done when:** `native/gate.sh fast` is green, and by hand `stem-splitter host` in one terminal answers `stem-splitter status --json` from another.

[Return to Top](#top)

## M12 Testing: Player, CLI and Control

**Model:** Sonnet. **Mode:** integration, plus slow and hardware lanes. **Depends on:** M9, M10, M11. **Files:** `native/tests/**`.

Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] Fix `native/gate.sh slow` running the .NET slow tests twice (added after M8): `require_ran` runs the whole `Lane=Slow` set to check the filter matches, then `run_tests` runs it again, wasting about 88 s. Check the filter with `--list-tests` or count from the single run.
- [x] Fast, in-process host with fakes: load a fixture, play, mute and solo through the command bus, and check the rendered output of `FakeAudioEngine` sample by sample against the expected mix.
- [x] Fast: `subscribe` delivers every state change in order; a late subscriber gets the current state first.
- [x] Slow, real engine and real `ffmpeg`: `stem-splitter split test-tracks/1.m4a -o <temp>` writes four stems of the right length; `export` of a cached track matches the library samples; `library list --json` matches what the Python server's `GET /api/tracks` returns for the same root.
- [x] Slow: `stem-splitter host` with the real engine, driven only through the CLI: load, play 20 seconds, seek far ahead into an unseparated region (buffering, then resume), pause. No underruns reported.
- [x] Hardware, on the Mac Studio's output: the same script with the real audio engine; position advances at real time within 20 ms over 60 seconds; zero underruns.
- [x] Measure and record in the summary: seconds from `load` to first audio, and whole-track separation time against track length, for each `test-tracks/` file.
- [x] Fast lane green and under 3 minutes; slow lane green with its run time recorded.

**Done when:** all three lanes are green and the measurements are in the summary.

[Return to Top](#top)

## M13 UI Design and Shell

**Model:** Opus (new screens in a new toolkit; the look and feel are the deliverable). **Depends on:** M2 only; builds against mocks. **Files:** `native/src/StemSplitter.ViewModels/**`, `native/src/StemSplitter.App/**`, `native/tests/StemSplitter.ViewModels.Tests/**`, `native/tests/StemSplitter.App.Tests/**`.

**Design brief.** This is a rehearsal tool used by someone holding a bass, a few feet from the screen, and later by someone running a karaoke night. The web version's look is approved and is the starting point: read `stem_splitter/web/styles.css`, `index.html` and `app.js` and carry over the palette, the per-stem colors, the 64 px mute and solo buttons and the LED meters. Then make it a native piece of audio gear, not a web page in a window: custom-drawn faders, meters and waveform, deliberate spacing and hierarchy, subtle transitions, considered micro-interactions. Take cues from Logic Pro channel strips and hardware mixers. It must feel hand-designed and intentional. Use the `frontend-design` skill. Use only MIT Avalonia packages. Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

Read first: [Sources](#sources) S20 (Avalonia 12 specifics: drag and drop through `DragEventArgs.DataTransfer`, the Space key being swallowed by a focused button, render-thread visuals).

- [x] View models in `StemSplitter.ViewModels` for every surface below, talking only to `ICommandBus`, the state feed and `IUiDispatcher`. No Avalonia types. No logic beyond mapping state to bindable properties and user actions to commands.
- [x] `MockSession`: an `ICommandBus` and state feed with simulated separation progress, a moving position, fake levels and a fake live session, selected with `--mock`. Every surface is reachable in it.
- [x] Empty state: the whole window is the drop target with a clear invitation and a visible drag-over state, and a file picker button.
- [x] Transport: large play and pause, elapsed and total time, a seek bar drawn over the waveform peaks with an overlay showing which regions are separated.
- [x] One channel strip per entry in `sources` (never hard-code four): name, vertical fader in dB with double-click reset, large mute and solo, level meter. A master strip.
- [x] Meters as a render-thread visual (`CompositionCustomVisualHandler`); if that proves unworkable, one `Render` control driven by `RequestAnimationFrame`. Say which in the summary. Waveform as a `Render` control with cached geometry, redrawn only on load and resize.
- [x] Status treatment for each player state, including the CPU tier's split-first progress and a readable error.
- [x] Library drawer: recent tracks, click to load, delete with in-window confirmation, captured sessions marked as such.
- [x] Live surfaces: a source picker (apps, System, input devices, with a permission-needed state and a not-supported state that prints the capability's reason), a live status showing the source and the fixed delay, a keep-stems indicator.
- [x] Input strip: device picker, monitor on or off, gain, meter. A record button with elapsed time and a reveal-in-Finder link when it stops.
- [x] First-run and settings surfaces: tier result in one sentence, model and `ffmpeg` checks with what to do when one is missing, the keep-live-stems switch, device choices. No delay setting and no tier setting.
- [x] All keyboard shortcuts from the contract, shown in the UI. Space works whatever control has focus (tunnel handler on the window).
- [x] Hit targets sized for arm's length; layout holds from a laptop-width window up to a large display.
- [x] Tests: view models with plain xUnit against `MockSession`; a small headless suite for fader drag, double-click reset, the shortcuts and file drop.
- [x] Render three images from the headless suite into `.orchestrator/stem-splitter-native-plan/screenshots/`: `player-playing.png`, `player-live.png`, `library-open.png`. If a state cannot be reached legitimately, skip that file and report it; never fake one. The orchestrator lists the absolute paths for the owner and does **not** pause; the look is signed off in M14's hands-on pass.

**Done when:** `native/gate.sh fast` is green and `native/dotnet.sh run --project native/src/StemSplitter.App -- --mock` shows every surface working on mock data.

[Return to Top](#top)

## M14 File Player Integration and Hands-On Sign-Off

**Model:** Sonnet. **Mode:** integration tests, plus a hands-on pass with the owner (visual sign-off is folded in). **Depends on:** M8, M12, M13. **Files:** `native/src/StemSplitter.App/**` (wiring only), `native/src/StemSplitter.Hosting/**`, `native/build/make-app.sh`, tests.

Deliverables 1 and 2: the file player, usable, sharing the library with the web version. Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] Start `AppHost` inside the app and bind the view models to the real bus. `--mock` still works.
- [x] File drop and the file picker call `load`; the library drawer lists the shared library and refreshes while open.
- [x] First run: tier calibration with a visible, short progress state; model and `ffmpeg` checks with readable guidance. On outcome B the guidance names the Python environment instead of a model download.
- [x] `native/build/make-app.sh`: publish self-contained for `osx-arm64`, assemble `native/artifacts/Stem Splitter.app` (`Info.plist` with bundle id `net.iadev.stem-splitter`, `NSMicrophoneUsageDescription` and `NSAudioCaptureUsageDescription`), copy the shim libraries in, and sign with the first "Apple Development" identity found (`STEM_CODESIGN_IDENTITY` overrides). With no identity, sign ad hoc and print a warning that macOS will ask for permissions again after every rebuild. Sign nested libraries first if signing the bundle in one step fails.
- [x] Slow end-to-end test: the headless host with the real engine and a temp library plays a fixture from drop to `ended`.
- [x] Measure on the three `test-tracks/` files and record in the summary: seconds from drop to first audio, and separation time against track length. Compare with the web version's figures in `stem-player-v1-plan.md` (about 1 s to first audio, about 25x end to end).
- [x] Walk the checklist below yourself against the real build and fix what you find before handing off.
- [x] Fast lane green and under 3 minutes; slow lane green.
- [x] **Pause for owner sign-off.** The orchestrator hands the owner the start command and the checklist exactly as written here.

**Hands-on checklist (owner).**

Start: `cd ~/git/stem-splitter && native/build/make-app.sh && open "native/artifacts/Stem Splitter.app"`. No login. Have one or two songs you know well ready to drag in.

- [ ] First launch shows a short hardware check and then the empty window. Expected: it says in one sentence that this Mac plays while it splits.
- [ ] Drag a song onto the window, then press Space. Expected: playback within a few seconds, and the seek bar shows the separated region growing ahead of the playhead.
- [ ] Press `2` (bass strip). Expected: bass drops out instantly with no click.
- [ ] Play along for a full song with bass muted. Expected: no gaps, clicks or drift between stems.
- [ ] Solo each stem, then move faders while playing. Expected: only that stem is heard; smooth level changes; meters match what you hear.
- [ ] Seek far ahead into a region not yet separated. Expected: a short buffering state, then playback from there.
- [ ] Compare one song with the web version by ear. Expected: the stems sound the same.
- [ ] Quit and reopen, press `L`, load the first song. Expected: opens instantly, bass still muted, title from the file's tags.
- [ ] Shared library: run `source .venv/bin/activate && stem-player` and look at its library. Expected: the songs you just split are there and open instantly. Drop a new song into the browser, then press `L` in the native app. Expected: it is listed there too.
- [ ] Judge the look: strips readable and buttons hittable from playing distance; it feels like a piece of gear, nothing generic or cramped.
- [ ] Drop a non-audio file. Expected: a readable error, app still usable.

[Return to Top](#top)

## M15 Capture Spike

**Model:** Opus (OS API behavior that documentation and memory do not settle; go/no-go). **Depends on:** M14 signed off (the owner is then at the machine). **Files:** `native/spikes/capture/**`, `live-capture-results.md`.

**Before dispatch:** the orchestrator tells the owner that a macOS permission prompt will appear within a few minutes and may ask for an administrator password, and waits for a "ready".

Prove the capture path end to end on this machine before building on it. Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

Read first: [Sources](#sources) S11 to S13.

- [x] Build a probe: a small native library (Swift or Objective-C, C ABI, built with `swiftc` or `clang`, no admin) that creates a process tap and a private aggregate device and exposes a ring-buffer read; and a .NET console program that loads it and writes what it captures to a WAV file. Package the probe as an app bundle with the **same bundle id and signing identity as the real app** (`net.iadev.stem-splitter`, Apple Development), so a permission granted now should still hold for the product. Launch it with `open`.
- [ ] (Partial: non-admin approval with no password, Settings location and grant surviving rebuilds are recorded; the wording and denied-means-silence moved to the M21 sign-off.) Permission: record exactly what the prompt says, whether the non-admin account can approve it alone, where it appears in System Settings, and whether the grant survives a rebuild signed with the same identity. Confirm that a denied permission delivers silence with no error, and write down how the product should detect that.
- [x] One app: play a known tone with `afplay` and tap that process. Check the captured WAV against the tone (level, no gaps). Then tap a browser playing audio and record whether the sound comes from helper processes and how to include them (on this macOS, by bundle id).
- [x] Whole system: a global tap that excludes the probe's own process. Confirm the probe's own playback is not captured.
- [x] Silencing: with each mute behavior, ask the owner whether the source is audible. Record which one silences the original while tapped and restores it when the tap stops, including after the probe is killed.
- [ ] (Partial: 48 kHz, 2 channels, float32, 512-frame callbacks; the mid-capture device change moved to the M21 sign-off.) Format: the tap's sample rate, channel count and sample type on this machine's output device, and what happens when the output device changes mid-capture (rebuild needed, or format change).
- [x] The source quits and restarts mid-capture: what the tap does, and whether the restore-by-bundle-id option on macOS 26 and later brings it back.
- [x] Input device: capture from an input device through `libstemaudio` in the same probe, to confirm the microphone prompt and the path.
- [x] Measure capture callback size and the time from a sample being played to it arriving in the .NET process.
- [x] Write `live-capture-results.md`: what works, the exact API calls and settings, permission findings, pitfalls, and the recommended shim design for M17. State the minimum macOS version the approach needs.
- [x] **Gate:** one-app and whole-system capture both deliver correct audio into a .NET process with the original silenced, on the owner's non-admin account. If the gate fails, stop, say so at the top of the summary, and the orchestrator pauses for the owner with the fallback laid out (ScreenCaptureKit audio needs the Screen Recording permission and has no way to silence the source [S11]).

**Done when:** the gate result and `live-capture-results.md` are in.

[Return to Top](#top)

## M16 Live Pipeline in the Core

**Model:** Opus (streaming window scheduling and clock alignment). **Depends on:** M10. **Files:** `native/src/StemSplitter.Core/Live/**`, `native/src/StemSplitter.Core/Dsp/Resampler*.cs`, `native/golden/resampler/**`, tests.

Everything about live capture that is not OS-specific, testable with a synthetic source. Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] `Resampler`: a windowed-sinc converter from any common rate to 44.1 kHz and back, streaming, managed, no native dependency. Golden files compare it with `ffmpeg`'s resampler on a sweep and on music-like noise; pass at 70 dB SNR or better below 18 kHz.
- [x] `IncrementalGrid`: the M4 window grid as a stream. Samples go in; a window runs as soon as its 343,980 samples exist; a sample comes out once the last window covering it has run. Stopping flushes the tail with the short-window rule, so a finite stream gives exactly what the file path gives.
- [x] Normalization for a stream has no whole track to measure. Start with identity (mean 0, standard deviation 1), on the reasoning that the model normalizes each window internally. Test it: a file pushed through the live path against the same file through the file path, per-stem SNR recorded. If any stem is under 60 dB, switch to a running estimate over the trailing 30 seconds and record that instead.
- [x] `LiveSession`: a pump thread reads the capture stream, resamples, and feeds the grid; a worker runs inference; separated frames are released to `IAudioEngine` exactly `D` seconds after their capture time. `D` is fixed when the session starts: the window length plus a budget taken from the tier calibration (twice the p99 window time plus half a second). There is no user setting. The session reports `D` in the player state.
- [x] Late inference: if a window is not done when its audio is due, output silence, count it, and rejoin on time. `D` does not grow.
- [x] Clock drift between a capture device and a different output device: track the queue's fill level; if it wanders more than 100 ms, correct with a tiny resampling ratio change. Log every correction.
- [x] `SyntheticCaptureSource`: plays a file as if captured, at a simulated clock with adjustable jitter, rate and drift, for tests and for `capture.start --simulate <file>`.
- [x] Session recording, off by default (`live.keepStems`): when on, stems are written to a growing session folder, the player can rewind and replay inside the session with the normal transport, and stopping finalizes it as a library track per `library-format.md` (`kind: "capture"`, `pinned: true`, the captured mix as `source.wav`, peaks). When off, nothing is written and only a short in-memory window exists.
- [x] In live mode the mixer, meters, mute and solo behave exactly as in file mode; they act on the delayed stems.
- [x] The CPU tier refuses to start a session with the tier's reason text.
- [x] Tests with `FakeWindowModel`, `SyntheticCaptureSource` and the manual clock: output equals input delayed by exactly `D` in samples; the file-through-live comparison; flush at stop; late-inference recovery; drift correction keeps the fill level bounded over a simulated hour; keep-stems on and off; rewind and return to live; a finalized session opens through `StemLibrary` and through Python's `StemCache`.

**Done when:** `native/gate.sh fast` is green, and a slow test runs a real file through the live path with the real engine and reports the SNR against the file path.

[Return to Top](#top)

## M17 Capture Sources and Live Sessions

**Model:** Sonnet. **Depends on:** M15 (gate passed), M16. **Files:** `native/shim/stemcapture-mac/**`, `native/src/StemSplitter.Platform/Capture/**`, `native/src/StemSplitter.Core/Commands/Capture*.cs`, `native/src/StemSplitter.Hosting/**` (live wiring), tests.

Turn the capture probe into the product's `ICaptureProvider` and wire live sessions into the host. **Split by the orchestrator (2026-12-01):** part A, dispatched before M15 because the owner is away, does the first five items, the Windows and Linux stubs, `capture.sources`/`capture.start --simulate`/`capture.stop` with CLI verbs, the host wiring and the fast tests with a fake provider. Part B, after M15's gate, does `libstemcapture`, `MacCaptureProvider`, permissions, capture events, the real `--app`, `--system` and `--input` sources and the hardware tests. Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

Read first: `live-capture-results.md`.

- [x] Keep the job worker off the model during a live session (added after M16): the live worker calls `IWindowModel.Infer` from its own thread, `GridSeparator` serializes only its own calls, and `JobManager` has no pause. Pause separation while a session runs (a `JobManager` pause and resume) or put one shared gate around the host's model, with live windows first, so a file chunk never eats into the delay budget. Test it.
- [x] Register `capture.start` and `capture.stop` per M16's notes: `LiveSessionFactory.StartSimulated(path)` for `--simulate <file>`, `LiveSessionFactory.Start(stream, displayName)` for real captures, then `StemPlayer.EnterLive(session)`; stop is `player.ExitLive()`, `session.Stop()` (returns the kept `TrackInfo` or null), `session.Dispose()`, then reload the previous file track. Surface `LiveSession.Failed` and `CaptureChanged` in the player state.
- [x] Store the window inference p99 in the tier calibration record (`Core/Hardware`, settings key `tierCalibration`) and compute the live delay from it (added after M16): today `D` uses the warm 10 s chunk time divided by its two windows, which agreed with the measured p99 (0.098 s) but is an estimate.
- [x] Human-readable CLI output for the `monitor.*`, `record.*` and `capture.*` commands in `Cli/Formatter.cs` (added after M18; they print JSON today).
- [x] At startup, recover or delete `.live-*` folders a crash left in the library root (added after M16): a folder with enough finished audio is finalized as a kept session, anything else is removed. Both libraries ignore these folders today, but they use disk space.
- [x] `libstemcapture` for macOS following the design M15 recommends (`live-capture-results.md`, "Capture spike (M15)": `CATapMutedWhenTapped` with private taps, so a crash cannot leave the Mac silent; never call `AudioDeviceCreateIOProcID` or `AudioDeviceStart` on the UI thread, since they block while the permission prompt is up; reap this app's own leftover public taps at startup): create and destroy taps and the private aggregate device, a lock-free ring filled by the IO callback, a flat C ABI, `build.sh` into `runtimes/osx-arm64/native/`, binaries gitignored.
- [x] `MacCaptureProvider : ICaptureProvider`: list audible apps by display name (including their helper processes, tapped by process object and not by `bundleIDs`, which gives no audio for Chrome; owned by the current user; retarget when the process list changes), "System" (a global tap that always excludes this app's own process), and input devices (through `IAudioEngine`). Source muting on by default. The original is restored when the stream stops, and on any exit path including a crash where the OS allows it.
- [x] Permission state for system audio and for the microphone, with the request flow the spike found, and detection of the denied-means-silence case.
- [x] Events: output device or format change (rebuild the tap and carry on), source app quit and restart, sustained silence.
- [x] Windows and Linux providers stay as stubs whose `Capability` reason says what a later port needs (per-process loopback on Windows, PipeWire link rerouting on Linux [S11]).
- [x] Commands `capture.sources`, `capture.start` (`--app <name>`, `--system`, `--input <device>`, `--simulate <file>`) and `capture.stop`, with CLI verbs. Starting a capture switches the player to live mode; stopping returns to the previous file track.
- [x] Host wiring: a live session uses the same `IAudioEngine` and mixer as the file player; only one of file playback or live runs at a time.
- [x] Fast tests with a fake provider: target listing, permission states, start and stop through the bus, mode switching, event handling. Hardware-lane tests on the Mac Studio, driving the app bundle (started with `open`) through the CLI: capture `afplay` of a tone by app and by system, and check the recorded session against the tone.

**Done when:** `native/gate.sh fast` is green and, with the app bundle running, `stem-splitter capture start --app <a playing app>` silences that app and plays the delayed, mixable version. The capture permission belongs to the bundle, so the host for any real capture is the app, not `stem-splitter host` in a terminal.

[Return to Top](#top)

## M18 Input Monitoring and Recording

**Model:** Sonnet. **Depends on:** M9, M11. **Files:** `native/src/StemSplitter.Core/Recording/**`, `native/src/StemSplitter.Core/Player/Monitor*.cs`, `native/src/StemSplitter.Core/Commands/{Monitor,Record}*.cs`, `native/src/StemSplitter.Hosting/**`, tests.

Deliverables 5 and 6: hear yourself with no stream delay, and record the result. Both work in file mode and in live mode. Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] Monitor state in the player: input device choice (persisted), on or off, gain, meter. The input goes straight to the output inside the audio shim; it never passes through the model or the live delay.
- [x] `monitor.set` and `devices.list` commands with CLI verbs. Microphone permission checked before the device opens, with a readable state when it is missing.
- [x] `Recorder`: reads the post-master tap on a managed thread and writes a WAV file (24-bit, 44.1 kHz stereo) under the Recordings path, named `yyyy-MM-dd HH.mm.ss <track title or source name>.wav` through the core's file-name sanitizer. Written incrementally with a valid header at all times, so a crash leaves a playable file.
- [x] Alignment: what the player heard and what they played are offset by the input plus output latency. Shift the stems in the recording by the reported round-trip latency so the file lines up as performed. Document the method and its limits in the summary.
- [x] `record.start` and `record.stop` with CLI verbs; `record.stop` returns the path. Optional `--mp3` converts through `ffmpeg` after stopping and keeps the WAV on failure.
- [x] Disk full or a vanished device stops the recording cleanly and reports it in the player state.
- [x] Reveal-in-Finder through `IShellIntegration`.
- [x] Fast tests with `FakeAudioEngine`: the recorded file equals the expected mix sample for sample (stems at their gains and mutes, plus the monitor input); the alignment shift; file naming; crash-safe header; error paths. Hardware-lane test: record 10 seconds of playback and check the file's length and level.

**Done when:** `native/gate.sh fast` is green and a hardware-lane recording plays back correctly.

[Return to Top](#top)

## M19 MCP Server

**Model:** Sonnet. **Depends on:** M11. **Files:** `native/src/StemSplitter.Cli/Mcp/**`, tests.

A thin layer over the command catalog. Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

Read first: [Sources](#sources) S17 and S18.

- [x] `stem-splitter mcp`: a stdio MCP server on `ModelContextProtocol` 2.4.0. Nothing but protocol messages on stdout; logs go to stderr and the log file.
- [x] One tool per catalog command, generated from the catalog: name with dots replaced by underscores, description from the command's summary, input schema from its argument type. If the SDK cannot register tools at runtime, generate the attribute classes at build time from the same catalog; either way no tool is written by hand.
- [x] The same routing as the CLI. A Remote tool with no running host returns a readable error saying to open the app or run `stem-splitter host`.
- [x] Progress notifications for long commands (`split`, `models.install`, `bench`); cancellation honored.
- [x] Tests: an in-process MCP client lists the tools and the set equals the catalog (this test keeps passing as M17 and M18 add commands); `library_list` and `status` round-trip; an error result is readable; nothing unexpected reaches stdout.
- [x] A short section for the README draft in the summary: `claude mcp add stem-splitter -- stem-splitter mcp`. Do not run it and do not edit any client configuration.

**Done when:** `native/gate.sh fast` is green and the tool list equals the catalog.

[Return to Top](#top)

## M20 Testing: Live, Monitor and Record

**Model:** Sonnet. **Mode:** integration, plus measurements in the slow and hardware lanes. **Depends on:** M17, M18. **Files:** `native/tests/**`, `live-capture-results.md`, `hardware-benchmarks.md`.

This milestone replaces estimates with measurements. Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] Watch for one unexplained fast-lane failure M17 part A saw once in a back-to-back gate run and never again in about 30 runs (it hardened a timing assertion in its live controller tests). If it recurs, fix or move it to the slow lane here.
- [ ] (Part A did the live-mode switch on fakes and an offline shim reopen. Part B: the recording's line-up on separate devices was not checked; it needs a loopback cable, now an optional M21 item.) Monitoring across a switch into and out of live mode (added after M18: the audio reopen in live mode has no test of its own), and the recording's alignment shift measured with input and output on separate devices (M18's shift is exact only on one duplex device and uses the input buffer as the input latency).
- [x] Fast: a full simulated session through the host (`capture.start --simulate`, mixer changes, monitor on, record, stop), with the recorded file checked against the expected mix.
- [x] Slow, real engine: a 10 minute simulated capture at real time. Record window inference p50 and p99, late windows (expect zero), and memory growth (expect none).
- [x] Hardware (app bundle started with `open`, driven through the CLI): capture `afplay` of a click track by app and by system. **Measure the end-to-end delay** from a sample entering the tap to the same sample leaving the output, from timestamps inside the pipeline, over at least 50 clicks. Report the mean and the spread, and compare with the session's stated `D`. Also measure the extra lag after rejoining the live edge (entering live, `GoLive`, a monitor toggle or any reopen restarts at `CapturedSamples - D`, and `CapturedSamples` trails the clock by what the resampler holds, so part A expects D plus 5 to 10 ms) and decide whether to compensate.
- [x] Hardware: a 30 minute capture; record drift corrections, queue fill level over time, underruns, and CPU and GPU load.
- [x] (Device-reported 27.3 ms; no loopback connected.) Hardware: monitor round-trip latency as reported by the device, and measured through a loopback cable if one is connected (say which in the results).
- [ ] (Not done: needs a loopback; optional M21 item.) Hardware: a recording made during a live session lines up (clicks in the stems against clicks in the monitor input, when a loopback is available).
- [x] (Part A wrote the 10 minute numbers and started `hardware-benchmarks.md`; part B corrected the 8.495 s and "8.5 to 9 s" figures once measured.) Write all of it into `live-capture-results.md` under "Measurements", and correct any figure elsewhere in the repo that still quotes an estimate. Start `hardware-benchmarks.md` with the Mac Studio's `stem-splitter bench` row and the note that no other hardware has been measured.
- [x] **Evaluate, do not build, the delayed window mirror:** a short section in `live-capture-results.md` on showing the source app's window held back by the same delay. Cover the ScreenCaptureKit window filter, the Screen Recording permission (it needs administrator approval on macOS [S11]), protected video appearing black, memory for `D` seconds of frames, and a recommendation.
- [x] Fast lane green and under 3 minutes; slow lane green with its run time recorded.

**Done when:** the measured live delay is written down and every lane is green.

[Return to Top](#top)

## M21 Live Integration and Hands-On Sign-Off

**Model:** Sonnet. **Mode:** integration tests, plus a hands-on pass with the owner. **Depends on:** M13, M19, M20. **Files:** `native/src/StemSplitter.App/**` (wiring), `native/src/StemSplitter.ViewModels/**`, tests.

Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] Also read `live.notice` and `live.noticeKind` (added by M17 part A: capture changes and suspected silence) and show them in the live status.
- [x] Add `SecondsCaptured`, `AtLiveEdge` and `LateWindows` to `ViewModels.State.LiveSnapshot`, wire the live view model to them (it counts fill progress itself today), and make `SnapshotShapeTests` an exact match again (added after M16).
- [x] Wire the source picker, live status, input strip, record button and the keep-live-stems setting to the real bus. Permission-needed and not-supported states show the real reasons.
- [x] The live status shows the measured delay for the session in plain words.
- [x] Captured sessions appear in the library drawer when keep-stems is on, and replay like any track.
- [x] Rebuild the bundle and CLI (`native/build/make-app.sh`, `native/build/install-cli.sh`) and walk the checklist yourself as far as an agent can; fix what you find.
- [x] (Added after M20.) Review M20 part B's fix in `native/shim/stemcapture-mac/StemCapture.m` (with a duplex default output, the aggregate's first input buffer is the device's own input, not the tap; it now reads the trailing buffer) and add a fast test on the fake shim if one can express it.
- [x] (Added after M20; explained, cut by about half, the rest is a look change in `BACKLOG.md`.) Explain the high GPU use during a live session (58 to 78 percent mean against 0 to 9 percent idle on the Mac Studio, with a window every 7.8 s that takes about 0.1 s). Fix it if it is waste (for example meter or waveform redraws, or the model re-running).
- [x] (Done later: a stopped device starts on a silent queue and the edge is read once it plays, `BeginLiveRunLocked`.) (Optional, after M20.) Read the live edge after the output has started, so a restart at the live edge does not add 20 to 50 ms. Do it only if it is small and contained in `Core/Player`; otherwise record it in `BACKLOG.md`.
- [ ] (Not done: no cable; in `BACKLOG.md`.) (Optional, after M20; needs the owner to connect a cable from the Scarlett's output to its input.) The loopback checks: the probe reports a loopback is connected, then a click-alignment check of a recording made during a live session. Otherwise record as not done.
- [x] Fast lane green and under 3 minutes; slow lane green.
- [x] **Pause for owner sign-off.** The orchestrator hands the owner the commands and the checklist exactly as written here.

**Hands-on checklist (owner).**

Start: `cd ~/git/stem-splitter && native/build/make-app.sh && native/build/install-cli.sh && open "native/artifacts/Stem Splitter.app"`. Have music playing in any app (a browser tab or a music app), and your bass plugged into the interface.

- [x] Open the source picker and choose the app that is playing. Expected: the first time, macOS asks for permission; after you allow it, the app's own sound goes quiet and a few seconds later the same music plays from Stem Splitter. The status line says how many seconds behind it is.
- [x] Pull the vocals fader down, then mute it. Expected: the singer fades and disappears; the band carries on. This is the karaoke case.
- [x] Switch the source to System. Expected: everything the computer plays comes through delayed and mixable; Stem Splitter's own output does not feed back.
- [x] Stop the capture. Expected: the app's own sound returns at once.
- [x] Mute the bass, choose your interface in the input strip and turn monitoring on. Play along. Expected: you hear yourself immediately, with no delay, over the delayed band.
- [x] Press record, play for a minute, stop. Expected: a file appears in `~/Music/Stem Splitter/`; it opens from the reveal link and sounds like what you heard, with your bass in time.
- [x] In Settings turn on "keep live stems", capture for a minute, then drag the seek bar back. Expected: it replays the last minute with the mixer still working, and the session is in the library afterwards.
- [x] Choose your interface as the capture source (an instrument or a microphone). Expected: it is separated and played back delayed, like an app.
- [x] In a terminal: `stem-splitter status`, then `stem-splitter stem mute vocals on`. Expected: the app reacts instantly.
- [x] MCP: run `claude mcp add stem-splitter -- stem-splitter mcp`, start Claude Code, and ask it to mute the bass and tell you what is playing. Expected: it does both.
- [x] Judge the live screens: source, delay and recording state are obvious at a glance from playing distance.

**Carried from M15 (the capture spike, cut short when a leftover tap muted the Mac).**

- [x] With live capture running, switch the output to the Scarlett 2i2 in Control Center > Sound, then back to Mac Studio Speakers. Expected: live playback follows each switch within a second or two and keeps going.
- [x] In System Settings > Privacy & Security > Screen & System Audio Recording > "System Audio Recording Only", turn Stem Splitter off. Expected: the app says plainly that system audio is blocked (not just silence). Turn it back on. Expected: the switch turns back on (in M15 it would not) and capture works again. Note whether either asked for a password.
- [x] Note the exact wording of the system-audio and microphone prompts the first time the real app asks, and whether the real app gets its own row in Settings or inherits the probe's.

**Carried from M14 (auto-approved there; a worker checked what it could through the control socket on a locked screen, see M14's log entry).** Start the same way, with one or two songs you know well.

- [x] First launch shows the hardware check, then the empty window with the one-sentence tier result. (The first-run sheet has not been dismissed on your data root yet.)
- [x] Drag a song from Finder onto the window, press Space. Expected: playback within a few seconds and the seek bar's separated region growing ahead of the playhead.
- [x] Press `2`. Expected: the bass drops out at once with no click.
- [x] Solo each stem, move faders while playing. Expected: only that stem is heard, smooth level changes, meters match what you hear.
- [x] Compare one song with the web version by ear. Expected: the stems sound the same.
- [x] With the library drawer open, drop a new song into the web version (`stem-player`). Expected: it appears in the drawer by itself.
- [x] Judge the file player's look: strips readable and buttons hittable from playing distance; it feels like gear, nothing generic or cramped.
- [x] Watch for playback pausing by itself (M14 saw one unexplained pause at 84 s while another user session was active; a rerun was clean).

[Return to Top](#top)

## M23 Tester Benchmarks, Intel and Sonoma

**Model:** Opus (new window design, a model export that may fail, cross-architecture build changes; switched from Sonnet on 2026-12-02 after the planning rule went back to Opus as the implementation default). **Depends on:** M21 signed off. Runs before M22 so the docs cover it. **Files:** `native/src/StemSplitter.Core/Commands/Bench*.cs` and shapes, the bench code it calls, the settings or help screen in `StemSplitter.App` and its view model, `native/shim/stemmodel-mac/build.sh`, `native/src/StemSplitter.Engine.Native/**` (the platform check only), the `StemAudioRid`/`StemModelRid` properties in the Platform and Engine.Native project files, `native/build/install-cli.sh`, `native/gate.sh`, `hardware-benchmarks.md`, and their tests.

Added 2026-12-02: the owner will send the app to a few people and wants their benchmark results back, the official build should run on Intel Macs (a 2017 iMac ran the engine at 3.4x with correct output from a scratch build), and on macOS 14 Sonoma (a tester's Intel i5 Mac may be on it). Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] **Benchmark report a tester can send.** Help menu > "Run Benchmark…" (built to the existing design) opens a small window: one sentence on what it does and how long it takes, a Start button, a progress bar, then the result in plain words (speed, live delay, whether live mode will keep up). It runs the same measurement as `stem-splitter bench`, through the command catalog, so `stem-splitter bench --report <file>` and MCP get it too. If the model isn't installed yet, the window says so and offers the download first.
- [x] **Sending it:** the main button is "Email Results". It opens the tester's mail app with a new message already addressed to the owner (the address is a build setting, `BenchmarkReportEmail`, not hard-coded in source), subject "Stem Splitter benchmark: <chip>, <macOS version>", and a body holding the plain-words result followed by the compact JSON. The tester only presses Send. A second button, "Copy Results", puts the same text on the clipboard for anyone without a mail app set up. Keep the body small enough for a `mailto:` link (check its length; the JSON should be about 1 KB).
- [x] The report holds hardware and timing only: OS version, chip, RAM, GPU, engine kind and compute units, speeds, window p50 and p99, peak memory, D, app version. No user name, host name, paths, library contents or serial numbers; a test asserts that.
- [x] No server in v1. Note an upload endpoint as a later phase.
- [x] **Intel build:** relax the Arm64 check in `NativeWindowModelFactory.PlatformProblem()`; add an `osx-x64` mode to the Core ML shim's `build.sh` (`-target x86_64-apple-macos15.0`); make `StemAudioRid` and `StemModelRid` follow `RuntimeIdentifier` so an `osx-x64` publish ships x64 dylibs; `install-cli.sh` and an x64 build check in `gate.sh` (build only; the lanes still run on the Mac Studio). Decide universal app versus two builds and say why.
- [x] **Sonoma (macOS 14):** first, a test export of the model with a macOS 14 deployment target (`scripts/export_native_model.py`, iOS 17 opset). If an operation is unsupported, stop this item and report which one and what reworking it would take. If it exports: ship it as a second model entry in the manifest chosen by OS version (macOS 15 and later keep today's model unchanged; each Mac downloads only its own), build the Core ML shim for `macos14.0` (both architectures), check its output against the macOS 15 model with the golden files (report the dB figure) and benchmark it on the Mac Studio for the speed difference. Process taps need 14.2, so live capture is unaffected. Set the app's minimum macOS to 14.2 and state it in the summary. No Sonoma machine is available; say so, and note that a tester's benchmark report is the first real check.
- [x] Re-run the benchmark on the iMac (`Mikes-iMac.local`) and the MacBook Air (`Macs-MacBook-Air.local`) with the official builds through `bench --report`, over SSH, in a temp folder deleted afterwards along with any Core ML caches it writes under `~/Library/Caches` and `$TMPDIR` (the owner requires a full clean-up; nothing installed). Update their rows in `hardware-benchmarks.md` and add a "How to send a benchmark" section.
- [x] Fast lane green.

**Done when:** a saved report from the official Intel build on the iMac is in `hardware-benchmarks.md`.

[Return to Top](#top)

## M22 Docs, Blueprint and Wrap-Up

**Model:** Sonnet. **Depends on:** M21 signed off, M23. **Files:** `README.md`, `CLAUDE.md`, `BACKLOG.md`, `native-foundation-blueprint.md`, `THIRD-PARTY-NOTICES.md`, `pyproject.toml`, this plan.

Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] `README.md`: what the native app is beside the web version, requirements (macOS version from `live-capture-results.md`, Apple Silicon or Intel per M23, `ffmpeg`), how to build and run the app and the CLI, the engine in use and its measured speed, the shared library, live capture and its measured delay, monitoring and recording, the CLI verbs, the MCP setup line, the three test lanes. Every number is a measurement with its source file named. Say plainly which machines have been measured (`hardware-benchmarks.md`), and how a tester runs and sends a benchmark (M23).
- [x] `CLAUDE.md`: the `native/` layout, `native/dotnet.sh` and why, the gate commands, the where-code-goes rules, the contracts' locations (`library-format.md`, `native/golden/README.md`), and the engine decision.
- [x] `native-foundation-blueprint.md`: how to build another product on this foundation. Cover what is foundation and what is product, the seams and how to add one, the command catalog as the single surface for UI, CLI and MCP, how to add an engine or a model, the golden files and how a Swift port would use them, and the lessons carried over from LymeScribe. Plain prose, written for the owner starting a second product.
- [x] `BACKLOG.md`: add everything in [Later Phases](#later-phases) plus anything deferred during the build. Keep the existing entries.
- [x] `THIRD-PARTY-NOTICES.md` complete: every package and vendored file with its license, and a note that `ffmpeg` and the model weights are obtained by the user and not distributed.
- [x] Bump `pyproject.toml` to `0.3.0` to match the native version.
- [ ] (Fast lane green, 29 s: 1107 .NET, 254 Python, 46 JS. Slow lane not yet run: output was not muted.) Final run of all three lanes; record the totals.
- [x] Fill in the Duration column and final notes in the tracker; add a closing Progress Log entry. Do not push.

[Return to Top](#top)

## Later Phases

Not part of v1. Recorded so v1 choices do not block them, and copied into `BACKLOG.md` by M22.

- **Practice tools:** A/B loop (already first in `BACKLOG.md`), slow-down without pitch change (Signalsmith Stretch is the MIT option [S15]; SoundTouch is LGPL and Rubber Band is GPL), part transcription.
- **Karaoke product:** a head of its own on the same foundation: pick "whatever is playing on this computer", one big vocals control. Its built-in lyrics display, if the source app has one, runs ahead of the delayed audio; the delayed window mirror is the candidate answer.
- **Live stream re-mixing:** capture a stream, cut a part, add your own, send the result out. Needs an output-to-virtual-device or streaming sink behind `IAudioEngine`.
- **Other local-AI audio apps:** anything that needs a windowed model plus a player. `IWindowModel` and the manifest are the entry points.
- **Windows and Linux, finished:** capture (Windows per-process loopback from build 20348, with no documented way to silence the source; PipeWire link rerouting on Linux [S11]), the audio shim built per OS, an accelerated engine (ONNX Runtime with DirectML or CUDA), packaging.
- **Mobile app.**
- **SwiftUI edition** (iPhone, iPad, Mac App Store, possibly a separate paid tier), built after the Avalonia UI matures. The golden files, `library-format.md` and the model manifest are its contract with this code base.
- **Hosted web version.** Hosting notes: an always-on Azure T4 VM is about \$384 a month per third-party trackers (not verified here); serverless GPU and in-browser inference are the cheaper routes. `native-engine-spike.md` records what the engine spike learned for WebGPU.
- **Licensing, auto-update, signed installer:** real implementations behind `ILicenseService`, `IUpdateService` and `native/build/package.sh`. The owner's licensing server (`~/git/licensing-server`) is the natural backend.
- **Model licensing and hosting** before anyone else runs the app: see FU2.
- **Drop the `ffmpeg` requirement:** a platform decoder (AudioToolbox on macOS reads MP3, AAC, ALAC, FLAC, WAV and AIFF [S19]) behind the decoder seam, with the library contract's trim-or-pad rule covering length differences.
- **Published hardware requirements,** once `stem-splitter bench` has been run on more machines.
- **`htdemucs_ft` and `htdemucs_6s`** natively; a lower-delay live mode that trades quality; an in-app HTTP MCP endpoint; the delayed window mirror if M20 recommends it; shared mixer settings between the web and native versions.

[Return to Top](#top)

## Parallel Development Recommendations

**Sequential blockers:**

- **M2** blocks every C# milestone. **M3** blocks M7.
- **M1** blocks only M6. On outcome B the orchestrator marks M6 "Skipped (fallback)" and carries on. M1 never pauses the plan.
- **M14** ends in an owner pause and gates all live work, so the file player is usable first.
- **M15** needs the owner at the machine for a permission prompt, and pauses the plan only if its gate fails.
- **M21** ends in an owner pause. **M22** runs last.

**Parallel groups:**

| Group | Milestones | Starts after | Notes |
|---|---|---|---|
| A | M1, M2, M3 | nothing | Disjoint: `native/spikes/`, the rest of `native/`, Python and `library-format.md`. M1 and M2 both touch `.gitignore`; merge in order. |
| B | M4, M9, M13 | M2 | Core engine folders, the audio shim and Platform, ViewModels and App. |
| C | M5, M7 | M4 (and M3 for M7) | `Core/Models` and `Core/Hardware` against `Core/Library` and `Core/Jobs`. |
| D | M6, M10 | M6: M1, M4, M5. M10: M7 | M6 is skipped on outcome B. |
| E | M8, M11 | M8: M5, M6, M7. M11: M5, M10 | Tests against `Core/Commands`, Hosting and Cli. |
| F | M12, then M14 | M12: M9, M10, M11. M14: M8, M12, M13 | M14 pauses for the owner. |
| G | M15, M16, M18, M19 | M14 signed off | M15 in `native/spikes/capture/`; M16 in `Core/Live`; M18 in `Core/Recording`; M19 in `Cli/Mcp`. M18 and M19 both add nothing to each other's folders. |
| H | M17 | M15, M16 | |
| I | M20, then M21, then M23, then M22 | M20: M17, M18. M21: M13, M19, M20. M23: M21 | M21 pauses for the owner. |

Shared files to watch: `native/Directory.Packages.props` (M2 pins everything known; later milestones add single lines), `THIRD-PARTY-NOTICES.md`, `.gitignore`, and `StemSplitter.Hosting` registration (M10, M11, M17 and M18 each add lines; keep them in separate methods per area).

**Gap-filling prompts.** When a milestone comes back with items skipped or partly done, the follow-up prompt must:

- Follow the same structure as the original milestone prompt (header, mission statement, reference to this planning document, shared worker rules).
- Be labeled as gap-filling work, for example "Worker Context: M11 Commands, CLI and Control Channel - Gap Fill".
- State what the original attempt already completed and which files it changed.
- List other active workers and the files or folders they own, to avoid conflicts.
- End with the standard completion steps: commit code changes first, write the summary to `.orchestrator/worker-summary-[milestone-slug]-gap.md`, then prompt the user to close or clear the context.

**Orchestrator context management.** Dispatching several prompts at once can fill the orchestrator's context. The orchestrator watches its own usage and, when it is getting close to the limit, asks the user to run `/compact` while workers are busy. After compacting it resumes by reading `.orchestrator/state.json`.

[Return to Top](#top)

## Sources

Looked up on 2026-12-01. Workers re-check anything they build on.

| Tag | What it supports | Where |
|---|---|---|
| S1 | ONNX Runtime 1.32.0 (2026-11-13), MIT; osx-arm64 binary includes the Core ML provider; no osx-x64 binary | <https://www.nuget.org/packages/Microsoft.ML.OnnxRuntime> (package contents inspected) |
| S2 | Core ML provider options and limits (`ModelFormat`, `MLComputeUnits`, static shapes, cache directory, unsupported operators fall back to CPU) | <https://onnxruntime.ai/docs/execution-providers/CoreML-ExecutionProvider.html> |
| S3 | Demucs repository archived 2025-01-01; ONNX export issue open and unanswered | <https://github.com/facebookresearch/demucs>, <https://github.com/facebookresearch/demucs/issues/530> |
| S4 | Community exports with the STFT outside the graph, and their tensor shapes | <https://huggingface.co/Ghilda/htdemucs-onnx>, <https://github.com/sevagh/demucs.onnx>, <https://huggingface.co/webnn/stem-separator> |
| S5 | An export with the STFT inside the graph (about 5x realtime on an M4 Pro CPU; Core ML figure "TBD"); in-graph STFT exports fail on WebGPU | <https://pypi.org/project/demucs-onnx/>, <https://huggingface.co/StemSplitio/htdemucs-onnx>, <https://huggingface.co/monteslu/htdemucs-ft-webgpu> |
| S6 | A Core ML conversion: about 42x realtime on an M1 Ultra, float16 destroys quality, needs macOS 15 | <https://huggingface.co/slaughters85j/htdemucs-coreml> |
| S7 | MLX ports reporting about 112 to 114x on an M4 Max; `mlx-c` exists | <https://github.com/ssmall256/demucs-mlx>, <https://github.com/ssmall256/demucs-mlx-swift>, <https://github.com/ml-explore/mlx-c> |
| S8 | TorchSharp 0.107.0, MIT, MPS device and `torch.jit.load` supported | <https://github.com/dotnet/TorchSharp> |
| S9 | The author on the weights: not covered by MIT, research purposes, license unclear | <https://github.com/facebookresearch/demucs/issues/327>, <https://github.com/adefossez/demucs> |
| S10 | MUSDB18 is for academic purposes only | <https://sigsep.github.io/datasets/musdb.html> |
| S11 | Process taps (macOS 14.2+), mute behaviors, the usage-description key, the permission prompt, pitfalls; ScreenCaptureKit audio; Windows and Linux equivalents | <https://developer.apple.com/documentation/coreaudio/capturing-system-audio-with-core-audio-taps>, <https://developer.apple.com/documentation/coreaudio/catapmutebehavior>, <https://developer.apple.com/forums/thread/771864>, <https://developer.apple.com/forums/thread/651579> (Screen Recording needs administrator approval), <https://learn.microsoft.com/en-us/windows/win32/api/audioclientactivationparams/ns-audioclientactivationparams-audioclient_process_loopback_params>, <https://docs.pipewire.org/page_man_pw-link_1.html> |
| S12 | Ad-hoc signatures have no stable identity for permission grants; a tool run from a terminal is attributed to the terminal | <https://developer.apple.com/forums/thread/795739>, <https://developer.apple.com/forums/thread/756510> |
| S13 | No .NET binding for the tap API; example implementations | <https://raw.githubusercontent.com/dotnet/macios/main/tests/xtro-sharpie/api-annotations-dotnet/macOS-CoreAudio.ignore>, <https://github.com/insidegui/AudioCap>, <https://github.com/makeusabrew/audiotee> |
| S14 | miniaudio 0.11.26, public domain or MIT-0, backends, duplex, decoders | <https://github.com/mackron/miniaudio> |
| S15 | Managed-callback audio libraries and their limits; OwnAudioSharp's LGPL component; time-stretch library licenses | <https://github.com/LSXPrime/SoundFlow>, <https://github.com/ModernMube/OwnAudioSharp>, <https://github.com/Signalsmith-Audio/signalsmith-stretch> |
| S16 | System.CommandLine 3.0.0 and StreamJsonRpc 2.26.150, both MIT | <https://github.com/dotnet/command-line-api>, <https://www.nuget.org/packages/StreamJsonRpc> |
| S17 | MCP C# SDK 2.4.0, Apache-2.0, stdio and HTTP transports, attribute-based tools | <https://github.com/modelcontextprotocol/csharp-sdk>, <https://csharp.sdk.modelcontextprotocol.io/concepts/getting-started.html> |
| S18 | How clients register a stdio server; behavior when an HTTP server is not up | <https://code.claude.com/docs/en/mcp>, <https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/streamable-http> |
| S19 | FFmpeg licensing flags; no LGPL-only macOS arm64 binary found; formats macOS decodes natively (checked on this machine with `afconvert -hf`) | <https://www.ffmpeg.org/legal.html>, <https://github.com/BtbN/FFmpeg-Builds> |
| S20 | Avalonia versions, what is MIT and what is paid, Metal default, custom drawing, drag and drop, headless testing, the Space key and focused buttons | <https://www.nuget.org/packages/Avalonia>, <https://docs.avaloniaui.net/docs/avalonia12-breaking-changes>, <https://docs.avaloniaui.net/docs/graphics-animation/custom-rendering>, <https://docs.avaloniaui.net/docs/testing/headless-xunit>, <https://avaloniaui.net/pricing> |

[Return to Top](#top)

## Follow Ups

Questions the sources did not settle. The plan is written on the defaults, so it is usable before any answer arrives.

- **FU1. What counts as "fast enough and close enough" for the native engine?** Matters for M1 and M6 (the go/no-go gate). **Default:** at least 15x realtime on the Mac Studio, a warm 10 s chunk in 1.0 s or less, and every stem within 40 dB SNR of the Python engine. Python does 51x and 0.35 s today. **Alternatives:** a looser gate (3x, the web version's original bar) that would accept a much slower native engine; or a stricter one (30x) that makes the Python fallback more likely.
- **FU2. Where do model files come from for anyone but you?** Matters for M5 and M6 and for any release. The Demucs author says the weights have no clear license and are for research. **Default:** v1 converts the official weights on your own machine and installs them locally; the manifest can point at a URL but nothing is hosted or bundled. **Alternatives:** host converted files yourself (takes on the license risk); point users at a community export (their license tags contradict the author); train or license a model you can ship.
- **FU3. May a pinned captured session grow the library past its 20 GB cap?** Matters for M3 and M16. **Default:** kept live sessions are pinned and never evicted automatically, so they can push the library over the cap; you delete them from the library drawer. **Alternatives:** count them toward the cap and evict like any track; or store them outside the shared library.
- **FU4. Should the shared library stay in `~/Library/Caches/`?** Matters for M3 and M7. **Default:** yes, same place as the web version today (your FU4 answer in the v1 plan), which keeps existing tracks. **Alternative:** move it to Application Support in both versions with a one-time migration, since cleanup tools treat Caches as disposable and recordings of live sessions will now live there.
- **FU5. Is signing development builds with your installed Apple Development identity acceptable?** Matters for M14, M15 and every permission prompt. **Default:** yes; it gives the app a stable identity so macOS remembers the audio permissions between rebuilds. **Alternative:** ad-hoc signing, which works but asks for permissions again after every rebuild.
- **FU6. Can your everyday account approve the System Audio Recording prompt, or does it need the admin account?** Matters for M15, M17 and M21. **Default:** unknown; M15 finds out, and the plan assumes a one-time approval (with the admin password if macOS asks) is acceptable. **Alternative:** if it needs admin every time or cannot be granted, the plan pauses at M15's gate.
- **FU7. Recording format and location.** Matters for M18. **Default:** 24-bit WAV at 44.1 kHz in `~/Music/Stem Splitter/`, with an optional MP3 copy. **Alternatives:** 16-bit WAV, FLAC or M4A by default; a different folder.
- **FU8. After M20 evaluates the delayed window mirror, build it?** Matters for scope after v1. **Default:** no; it stays an evaluated option in the backlog. It needs the Screen Recording permission, which macOS only grants with administrator approval, and protected video shows as black. **Alternative:** add a milestone after M21 if the evaluation looks good.
- **FU9. Which models does the native app need in v1?** Matters for M6 and M13. **Default:** `htdemucs` only is measured and gated; the UI is data-driven, so a six-stem model works if you export one. **Alternatives:** make `htdemucs_6s` a first-class choice; add `htdemucs_ft` (four models in one, about four times slower).
- **FU10. App name and bundle id.** Matters for M14 and M15. **Default:** `Stem Splitter`, `net.iadev.stem-splitter`, CLI `stem-splitter`. **Alternative:** your choice; changing the bundle id later only means approving the permission prompts again.

[Return to Top](#top)

## Progress Log / Notes

Newest first. Format: `**YYYY-MM-DD HH:MM** - entry`.

**2026-12-05 12:00** - Owner confirmed the transpose, built-in decoder and detected-tempo contracts, and the soft solo and Reset all change, for release 2.0.0.

**2026-12-05 03:40** - Count-in with a detected tempo on `develop` (not yet released): the beat grid is detected from the separated drums as the chunks arrive (`Core/Tempo`, no new packages), the count-in clicks land on the song's beat at the local tempo, low confidence falls back to a two second pre-roll, and a tapped tempo is an override with "Use detected" to go back (`tempo.clear`). The count-in button shows the tempo and "auto" or "tap" (or "pre-roll"), hidden below 1240 px wide where the tooltip carries it. Synthetic drums (72 to 174 bpm, swing, ramps): tempo within 0.2 %, beats within 20 ms; rubato, pads, noise and silence stay under the usable confidence. The contract additions are in [Player State and Mixer Rules](#player-state-and-mixer-rules), pending owner confirmation, including one behaviour change: the clicks now follow the song's tempo at any speed.

**2026-12-04 16:10** - Post-release practice features on `develop` (not yet released): A/B loop, playback speed (Signalsmith Stretch in `libstemaudio`, ABI 2), count-in with tap tempo, and live attach to an app that is not playing yet (`libstemcapture` ABI 2). The owner confirmed all four contract additions (loop, speed, count-in, idle capture targets) on 2026-12-04. The count-in clicks bypass the stretch (`dada73d`). Fast, slow, Windows and Linux lanes green. New strings are machine drafts in five languages, except the five live-attach strings, which are English only so far.

**2026-12-02 12:00** - [M22](#m22-docs-blueprint-and-wrap-up) complete in 5 min (`c81b5e7`), and with it the native build: M1 to M23 are done. README covers the native app, CLI, MCP and the three tested Macs, naming each number's source; CLAUDE.md gained the native layout, `dotnet.sh`, the gate, the no-pattern-kill rule and the engine decision; `native-foundation-blueprint.md` explains how to build a second product on the core; BACKLOG holds the later phases and deferred items; THIRD-PARTY-NOTICES lists every package and the vendored miniaudio and says `ffmpeg` and the model weights are the user's to obtain; version 0.3.0. Final fast lane green in 29 s (1107 .NET, 254 Python, 46 JS). **Open:** the final slow lane, skipped because the output was not muted (last full run green at M21 part B, 985 s, before M23's changes). Nothing is pushed.

**2026-12-02 11:55** - [M23](#m23-tester-benchmarks-intel-and-sonoma) complete in 27 min (`aea30a3`). Help > Run Benchmark… window runs `bench` through the catalog, with Email Results (`mailto:`, To: blank because `BenchmarkReportEmail` is empty by the owner's choice; set it in `native/Directory.Build.props` or per build with `BenchmarkReportEmail=... native/build/make-app.sh`) and Copy Results; the report is about 410 bytes of hardware and timing, with a privacy test. Intel: two builds, not universal (one self-contained runtime per architecture); `osx-x64` on the iMac 3.4x, D 10.5 s, which meets the "done when". Sonoma: the macOS 14 export had no unsupported operation, output bit-identical to the macOS 15 model (91.6 dB worst stem), same speed; app minimum now macOS 14.2; no Sonoma machine, so a tester's report is the first real check. Air 10.7x on AC. Both remote machines cleaned up, before and after listings identical. Contract additions: manifest `macos_min`/`macos_below` (recorded under Model Manifest), `bench` `report` with `share`/`sharePath`, optional `IDescribesCompute`, `BenchmarkReport` gains `computeUnits` and `liveDelaySeconds`. Also touched beyond the Files line: `Directory.Build.props`, `make-app.sh`, the capture shim's `build.sh`, `BusClient`, `UiCommandShapes`, `MockSession`, `CommandTypes`. Not checked by hand: the window in the real bundle, Email Results against a mail app, an end-to-end Intel app bundle. Fast lane green (1107 tests, 30 s); the full slow lane was not run (the new Sonoma slow test passes). [M22](#m22-docs-blueprint-and-wrap-up) next.

**2026-12-02 11:19** - [M21](#m21-live-integration-and-hands-on-sign-off) complete: the owner signed off the hands-on checklist, including the M15 and M14 carried items. [M23](#m23-tester-benchmarks-intel-and-sonoma) next.

**2026-12-02 10:40** - [M21](#m21-live-integration-and-hands-on-sign-off) part B done in 62 min (`d717406`, `c8dadbe`, `5a3e841`); the owner sign-off is next. The first part B worker (dispatched 02:55) stalled at 03:27 with its duplex capture edit uncommitted; a new orchestrator session took over at 09:30 and a fresh worker finished it: the tap buffer choice is one testable function with 7 fast tests. **GPU use explained:** not the model (file playback costs the same as live); the six level meters repainted the shadowed wells behind them every frame. Meters are now plain controls at 30 updates a second: 52 to 22 percent in a clean window, about 80 to 40 percent on the owner's desktop; the rest needs a look change (inset blurs), in `BACKLOG.md`. Live-edge rejoin fix and loopback checks not done, in `BACKLOG.md`. Walked by CLI against its own copy and passed: app capture of `afplay` (8.57 s, 0 late windows), vocals mute, system capture, input capture, monitor plus a 62 s recording (shift 27.3 ms), keep live stems with a seek back and replay from the library, CLI and MCP control, first-run sheet. Bundle and CLI rebuilt at `c8dadbe`. Fast lane green in 30 s; slow lane green in 985 s. **Incident:** at 09:48 the worker ran `pkill -f "x"` by mistake and restarted many of the owner's helper processes (Chrome, Slack, Discord, VS Code, Docker, Dropbox, some launchd agents); main apps survived; told to kill only recorded pids from then on. The GPU item ran as an open-ended rebuild and play loop the owner could hear (output found unmuted at 10:08, muted again); the owner had it wrapped up at about 10:00. Also logged: `999de50` (03:03), hardware tests stop only the app copy they launched (`STEM_TEST_MARKER`).

**2026-12-02 02:50** - [M20](#m20-testing-live-monitor-and-record) part B done in 118 min (`5b5a6be`); M20 complete. Measured with an opt-in timing trace (`STEM_LIVE_TRACE`) over 50 or more clicks per run: the live output is `D` plus 60 to 100 ms at session start (8.53 to 8.58 s in all) and `D` plus 18 to 47 ms after a restart at the live edge. The resampler holds only 1.5 ms; the rest is the player restarting its output, so no compensation in `Core/Live` (an optional player fix is in M21). 30 minute capture twice, on one clock and on two: 0 late windows, 0 underruns, 0 drift corrections; GPU use high and unexplained (M21 looks at it). Monitor round trip 27.3 ms as the device reports it; no loopback cable, so the recording's line-up on separate devices is still open. Found and fixed: with the Scarlett as default output (a duplex device), `libstemcapture` read the interface's own input instead of the tap. Fast lane 1065 tests in 30 s; slow lane 987 s. **The owner's earlier app "crash" is explained:** this worker killed a `Stem Splitter` instance on the real data root at 01:02, the owner's copy. The overnight no-sound rule held for the worker, but the output was found unmuted at the end (the owner had muted while another device may have been default) and was muted again.

**2026-12-02 01:45** - Owner tried the file player while M20 part B ran and found three bugs; a side worker (Opus) fixed them in `946c97f`. Fader lag (the slider trailed the pointer): the player's older gain pulled the fader back mid-drag; the fader now follows the pointer and gain commands are coalesced (one in flight, at most one per 25 ms) on every fader. Device dropdowns that would not open: not reproduced; the selectors now open inside the window with the app's own design. The app quitting on the first drop: likely a hardware test that finds its app by `pgrep -f` on the bundle path and sends it SIGTERM, which can hit the owner's copy (M20 part B told to fix it); also a crash log at `~/Library/Application Support/stem-splitter/logs/crash.log` and hardening of the drop path. Fast gate green (1065 tests, 30 s). The owner checks all three at the M21 sign-off.

**2026-12-02 00:55** - [M17](#m17-capture-sources-and-live-sessions) part B done in 23 min (`56f7aa9`); M17 complete. `libstemcapture` (private, muted-when-tapped taps, a lock-free ring, a startup reaper for leftover taps), the real `MacCaptureProvider` (apps by display name with their helper processes, System excluding this app, input devices), permission state (the system-audio check uses the private `TCCAccessPreflight`, loaded at run time, falling back to Unknown), capture events, and a "Waiting for permission" notice while the prompt is up. Hardware, on the rebuilt bundle started with `open` and with no prompt: capture of `afplay` by app (tone 0.0990 against 0.1000, followed an `afplay` restart, stop restored the file track), by system (0 late windows) and from the Scarlett input (0 late windows); 0 leftover taps after every run. Fast gate green (1042 tests, 30 s). No contract change. Not exercised on hardware: an output device change mid-capture, a denied permission and Safari helper grouping (all in the M21 sign-off list or fast tests). The sign-off commands for Spotify or a browser are in `processed/worker-summary-m17b-mac-capture.md`.

**2026-12-02 00:45** - [M23](#m23-tester-benchmarks-intel-and-sonoma) gains macOS 14 Sonoma support at the owner's request: a test export decides whether it is possible; if so, a second model for macOS 14 chosen by OS version, leaving macOS 15 and later unchanged.

**2026-12-02 00:35** - [M15](#m15-capture-spike) complete in 46 min (`700da1d`, `666bc36`); **the gate passes**. One-app and whole-system capture deliver correct audio into .NET with the original silenced, confirmed by the owner's ears, on the non-admin account, which approved the prompt alone with no password; the grant survived four rebuilds. Capture latency from source render to .NET p50 22 ms, p95 33 ms; 48 kHz, 2 channels, float32, 512-frame callbacks; minimum macOS 14.2. Chrome plays from helper processes, which must be tapped by process object. Incident: the first listening session left all Mac audio muted for about two minutes, because a force-killed probe's public muted tap stays in place; the owner stopped the session, the worker destroyed the leftover taps and sound returned. A shorter second session confirmed the fix: muted-when-tapped and private taps leave sound on after a kill, so M17 uses those and reaps leftovers at startup. The device change, a denied permission and the prompt wording moved to the M21 sign-off. Fast gate green (991 tests, 31 s).

**2026-12-02 00:20** - [M23](#m23-tester-benchmarks-intel-and-sonoma) added at the owner's request: a benchmark report testers can run in the app and send back (copy or save, no server in v1, hardware and timing only), and the Intel build so the official app runs on the iMac; it re-benchmarks the iMac and Air with the official builds. Runs after M21, before M22. Intel support moves from `BACKLOG.md` into M23.

**2026-12-02 00:12** - Side task at the owner's request: `stem-splitter bench` on two more Macs (`570ab94`, `hardware-benchmarks.md` only). MacBook Air M4: 10.3x realtime, D 8.99 s, about 25 percent slower after 5.5 min of heat (window p99 0.34 to 0.50 s), live still fits. iMac i7-7700K with Radeon Pro 580 on macOS 15.7: 3.4x, D 10.35 s, output matches the Mac Studio at 122 dB, but only from a scratch build, because `NativeWindowModelFactory.PlatformProblem()` refuses non-arm64 and the Core ML shim build, the RID defaults and `install-cli.sh` are arm64 only (listed in `BACKLOG.md`). Temporary builds were copied over SSH and fully removed afterwards, including Core ML caches under `~/Library/Caches`.

**2026-12-01 22:40** - [M20](#m20-testing-live-monitor-and-record) part A done in 78 min (`96d361d`), no product code changed. Flake watch: 10 back-to-back gates green, and two older timing races (in `JobManagerTests` and `PlayerBufferingTests`) found under load and fixed; 25 of 25 loaded runs green after. New tests: monitoring across live mode on fakes, an offline shim reopen, and a full simulated session through the host whose 24-bit recording matches the expected mix sample for sample. A 10 minute real-engine simulated capture: D 8.464 s, window p50 0.114 s and p99 0.137 s, 0 late windows, 0 underruns, memory flat. Window time inside a session runs 1.4 to 1.7 times the calibration's, still well inside D's budget. `hardware-benchmarks.md` has the Mac Studio row (42.3x to 42.5x); `live-capture-results.md` recommends not building the window mirror for v1 (FU8 default stands). Fast lane 991 tests in 30 s; slow lane 994 s. Finding for part B: rejoining the live edge adds 5 to 10 ms to the real delay.

**2026-12-01 21:30** - Usage so far, as reported by the owner's session (planning, interview and this build, including all workers): estimated \$169.08; 7 h 13 min of API time over 10 h 22 min wall time; 26,333 lines added and 193 removed. By model: Opus \$68.38 (998.6k output tokens), Sonnet \$59.74 (1.8M output), Fable \$39.99 (360.0k output; the plan writer and the orchestrator before the switch to Opus), Haiku \$0.97. The main context's prompt cache served 98 percent of input tokens. At this point 17 of 22 milestones are done (M1 to M14, M16, M18, M19), plus parts A of M17, M20 and M21; the rest waits for the owner at M15.

**2026-12-01 21:25** - [M20](#m20-testing-live-monitor-and-record) split as well while the owner is away: part A (Sonnet) covers the flake watch, monitoring across live mode on fakes, a full simulated session, the 10 minute real-engine simulated capture, the bench row and the delayed-window-mirror evaluation; part B does every real-capture measurement, including the end-to-end delay, after M15 and M17 part B.

**2026-12-01 21:20** - [M21](#m21-live-integration-and-hands-on-sign-off) part A done (`d94e148`, `ef4be4b`). The live UI is on the real bus: source picker, live status (delay in plain words, seconds captured, live edge, late windows, notices), input strip, record button, keep-live-stems, and kept sessions in the library drawer that replay like tracks. A simulated source appears in the picker only with `--simulate-source`, `STEM_SIMULATE_SOURCE=1` or `--mock`. Found and fixed: `seek` refused in live mode ("Open a track first"), so rewinding a kept session could never have worked from the UI, CLI or MCP. Fast gate green in 29 s (983 tests); the App slow tests passed six runs in a row. The delay shown is the calibrated figure until M20 measures it. Nothing real has been captured yet: M15, M17 part B, M20, M21 part B and M22 wait for the owner.

**2026-12-01 20:55** - [M21](#m21-live-integration-and-hands-on-sign-off) split the same way as M17 while the owner is away: part A (Sonnet) wires the live UI to the real bus and tests it on simulated sessions; part B (bundle rebuild, the walk, the lanes and the owner's final sign-off) follows M15, M17 part B and M20.

**2026-12-01 20:50** - [M17](#m17-capture-sources-and-live-sessions) part A done in 35 min (`046bc24`). `JobManager.Pause` leases keep file separation off the model for the whole of a live session (and `split` is refused meanwhile); `capture.sources`, `capture.start` (`--app`, `--system`, `--input`, `--simulate`, `--keep-stems`) and `capture.stop`, with `--simulate` working end to end and the real kinds answering with the macOS placeholder's reason; the tier calibration stores a window p99 and the live delay is computed from it; readable CLI output for the monitor, record and capture commands; crashed `.live-*` folders (which now carry `session.json`) are recovered or removed at startup; Windows and Linux stubs; host wiring with one of file or live at a time. Fast gate green (961 tests, 29 s); the slow simulate test passes. Additive contract changes: `IJobManager.Pause`/`IsPaused`, `TierCalibration.WindowP99Seconds`, `live.notice`/`noticeKind` (M21 shows them). Part B still waits for M15 and the owner.

**2026-12-01 20:20** - [M14](#m14-file-player-integration-and-hands-on-sign-off) complete in 54 min (`24c8716`); its owner pause is auto-approved per the owner's instruction and the lines that need eyes and ears are carried into [M21](#m21-live-integration-and-hands-on-sign-off)'s checklist. The app runs a real `AppHost` (single instance, model load, calibration, control socket); `make-app.sh` builds and signs `native/artifacts/Stem Splitter.app` (Apple Development identity, no password prompt, 112 MB, about 12 s). On the bundle with the native engine: first audio 1.0 to 1.5 s after a drop, separation 31x to 34x with decode while playing (web: about 1 s and 25x), a full song with bass muted played 339 s with 0 dropouts and 21 ms worst drift, a seek near the end of a 62-minute file buffered 0.9 s. Fixed on the way: titles from tags were never wired, a non-audio drop showed the raw ffmpeg line, the paused deck burned about 45 percent of a core on meter redraws (now about 2), a flaky recorder test, the end of a track counted as a dropout. `channels` is on the CLI's track shape and underruns are in the snapshot, `status` and `doctor`. The native model is installed in the owner's data root (about 600 MB with the compile cache), so the owner's app runs on Core ML; the library was not touched. The screen sat at the login window throughout (another user session), so nothing was seen or heard by the worker. Fast gate 896 tests in 28 s; slow gate green in 361 s. With M15 waiting for the owner, [M17](#m17-capture-sources-and-live-sessions) is split and its part A dispatched now.

**2026-12-01 19:40** - [M12](#m12-testing-player-cli-and-control) complete in 27 min (`435663c`). All three lanes green: fast 28 s (883 tests), slow 339 s (the double run is fixed), hardware 176 s. Sample-by-sample render check of load, play, mute, solo, gains, seek and end through the command bus; `subscribe` order and late subscribers; `split`, `export` and `library list` against the Python server; a host driven through the CLI with buffering and resume and 0 underruns; on the speakers, position drift -1.2 ms over 60 s. Measured on the native engine under load: first audio 1.0 to 1.5 s after `load` (1.1 to 1.8 s on the real device), separation about 28x including decode, seek into an unseparated region playing again in about 0.6 s, `stem-splitter split` of a 5.6 minute track 13.5 s. Two gaps go to M14: `channels` is missing from the CLI's track shape, and underruns are not in the snapshot. [M14](#m14-file-player-integration-and-hands-on-sign-off) dispatched (Sonnet) with its owner pause auto-approved per the owner's instruction; its checklist moves to the final sign-off. M14 also installs the native model into the owner's data root.

**2026-12-01 19:35** - [M18](#m18-input-monitoring-and-recording) complete in 22 min (`346d89c`). Monitor state in the player (device, on or off, gain, meter, persisted), `monitor.set`, `Recorder` writing 24-bit 44.1 kHz WAV incrementally with a valid header, latency alignment, `record.start` and `record.stop` with optional MP3, clean stop on disk full or a lost device, reveal through `shell.reveal`. Fast gate green in 30 s (883 tests). Hardware: a 10 s recording of playback at -30 dBFS matched the frames played exactly with zero underruns, levels within 0.01 dB; no input device was opened, so no microphone prompt. MP3 slow tests pass. Small edits outside its list (in `StemPlayer*.cs` and `FakeAudioEngine.cs`), and `HostOptions.RecordingsRoot` keeps host tests out of `~/Music/Stem Splitter/`. Follow-ups: human-readable CLI output for the new commands (M17) and monitoring across live mode plus alignment on separate devices (M20).

**2026-12-01 19:15** - [M19](#m19-mcp-server) complete in 23 min (`ff680eb`). `stem-splitter mcp` is a stdio server with one tool per catalog command, registered at runtime from the catalog through the SDK's list and call handlers (the plan's open question is settled; no build-time generation). Same routing as the CLI, readable error results, progress and cancellation, nothing but protocol on stdout; the tool-list test reads the catalog at run time, so M17 and M18 commands appear by themselves. 800 tests green. The README draft section is in M19's summary for M22. M19 also allowed `mcp` beside `host` in `VerbTests.cs`.

**2026-12-01 19:05** - [M16](#m16-live-pipeline-in-the-core) complete in 31 min (`b17ae7b`). `Resampler` (81.6 to 103.5 dB against ffmpeg), `IncrementalGrid`, `LiveSession` with a fixed delay, late-window silence, drift correction, `SyntheticCaptureSource`, keep-stems sessions finalized as pinned library tracks, live mode in `StemPlayer`, CPU-tier refusal. The delay on this machine is **8.495 s** with Core ML (7.8 s window plus 2 x 0.097 s plus 0.5 s); the window is almost all of it. A real file through the live path against the file path: 63.5 to 68.4 dB per stem, so identity normalization stays. Fast gate green in 28 s (788 tests). Three items moved into later milestones: M17 keeps the job worker off the model during a live session and recovers crashed `.live-*` folders, and registers the capture commands as M16 describes; M21 wires the three new `live` fields into the UI. Contracts gain the live fields and capture format rules.

**2026-12-01 19:00** - [M11](#m11-commands-cli-and-control-channel) complete in 29 min (`6f0f22c`). Command catalog with handlers, `LocalCommandBus`, `RoutingCommandBus`, the JSON-RPC control server on a 0600 socket with the single-instance check, the `stem-splitter` CLI (one verb per command, `--json`), `host`, `doctor`, `bench`, `install-cli.sh`, plus M13's four commands and fields. The host now starts without a model (lazy separator; `ModelProblem` holds the reason; `models.install` readies the engine with no restart), and M7's ffmpeg re-run workaround is gone. Fast gate green in 29 s (788 .NET tests). By hand: `stem-splitter host` in one terminal answered `stem-splitter status --json` from another, and a real split ran through it. `~/.local/bin/stem-splitter` now links into `native/artifacts/cli/` (it must stay inside the checkout so the Python engine finds `.venv`, or set `STEM_PYTHON`). Dispatched [M12](#m12-testing-player-cli-and-control), [M18](#m18-input-monitoring-and-recording) and [M19](#m19-mcp-server) (all Sonnet); M16 still running.

**2026-12-01 18:55** - [M8](#m8-testing-engine-and-library) complete in 31 min (`a420dfc`). `LibraryProbe` and `library_peer.py` mirror each other; cross-language conformance both ways, Python writer with C# follower and the reverse, resume across languages (Python engine: 0 int16 steps from an all-Python run; native: worst stem 91.6 dB), C# end to end on the three test tracks with an instant second run. `native-benchmark-results.md`: on `1.m4a`, native end to end (decode, chunked separation, storage) 33.1x to 34.8x in Release with the first chunk in 1.1 s, against about 25x for Python, all under heavy load (load average 17 to 21). End to end is lower than M6's 68x whole file because chunking runs 101 model windows against 58 for one pass. Slow gate green in 233 s, of which 88 s is `gate.sh` running the .NET slow tests twice; [M12](#m12-testing-player-cli-and-control) gains an item to fix it. Fast gate was red at commit only on M11's and M16's in-progress tests. The tests assume the owner's `test-tracks/` and fail with the reason if it is missing.

**2026-12-01 18:50** - [M6](#m6-native-window-model) complete in 40 min (`ec7f48d`). `NativeWindowModel` (engine kind `coreml`) over the Swift dylib `native/shim/stemmodel-mac/`, with a compile cache keyed by tree hash, warm-up at load and load progress. It is the default when installed; `STEM_ENGINE=python` forces the sidecar, and the registry falls back to Python by itself. Through `BenchmarkRunner`: 68x to 69x realtime in Release (56x in Debug) against a 41.2x floor, warm chunk 0.17 s, worst stem 91.6 dB, chunked equals whole-file exactly, bit-repeatable under GPU contention. The managed STFT was 31 percent of a window in Debug, so the spectral steps run on Accelerate in the same dylib (deviation: it lives in `Engine.Native`, not Platform, because engine projects reference only Core). `scripts/export_native_model.py` exports, checks against PyTorch, zips and installs in about 20 s. Fast gate green (643 tests), slow gate green in 143 s. The owner's own data root has no native model yet, so the app runs the Python sidecar until the export is run there (M14). M10's two `Engines.cs` edits landed as `22001cb` (fast gate green, 643 tests). [M8](#m8-testing-engine-and-library) dispatched (Sonnet).

**2026-12-01 18:40** - [M10](#m10-player-core-and-host) complete in 26 min (`fa498a8`): `MixerLogic` checked against the JS module through golden files, `StemPlayer` (feeder thread, buffering with job priority, sample-exact positions, CPU-tier refusal, device-lost handling), `SettingsStore` (absorbs M5's calibration and the parked keys), `AppHost`, the audio seam additions, and the `SystemProcessRunner` stderr fix. Fast gate green in 29 s (643 tests); a fake track plays from load to `ended` with exact positions; the end-to-end `AppHost` test is slow-lane (needs ffmpeg). Found: the host refuses to start without a model because the job manager takes its separator eagerly, so M11 makes it lazy. M10's two edits to `StemSplitterHost.Engines.cs` (feed `engine.python.path` in, delete the leftover `SettingsJsonFile`) were sent to M6, which owns that file. Dispatched [M11](#m11-commands-cli-and-control-channel) (Sonnet) and [M16](#m16-live-pipeline-in-the-core) (Opus); M16 starts before M14 because the owner's gates are auto-approved and it is pure core.

**2026-12-01 18:30** - [M7](#m7-library-decode-and-jobs-in-the-core) complete in 23 min (`f37411b`): `StemLibrary`, `FfmpegDecoder`/probe/encoder, `JobManager` and per-track events, all following `library-format.md`. The golden library round-trips byte for byte; C# and Python's `StemCache` share one root in cross-language tests; C# decode matches `audio.decode` byte for byte on four fixtures. Fast gate green in 27 s (520 tests); 22 slow tests green. `library-format.md` now says a writer may add keys to `writer.lock` (C# adds `token`, its lock identity) and that a moved live lock may be renamed back where hard links are unavailable. `SystemProcessRunner` can drop early stderr lines; M10 fixes it. [M10](#m10-player-core-and-host) dispatched (Sonnet) with four extra items: promote the audio seam additions, match the UI's snapshot, fold the parked settings into the store, and fix the stderr race.

**2026-12-01 18:20** - [M9](#m9-audio-io-shim) complete in 41 min (`536a312`, `ddb70c3`). `libstemaudio` (vendored miniaudio 0.11.26, unmodified, plus `stemaudio.c`) owns the device callback: lock-free stem ring, ramped gains, meters, monitor input, record and input taps, generation flush, device enumeration and loss. `MiniAudioEngine`/`MacAudioEngine` bind it. Fast gate green in 26 s (518 tests). Hardware: 60 s of four-stem playback with 0 underruns while a managed thread allocated heavily, at 17.3 ms output latency with the device at 48 kHz; the orchestrator re-ran `native/gate.sh hardware` in the main tree: green in 126 s. miniaudio's linear resampler measured poorly, so the shim plugs a windowed-sinc resampler into miniaudio's hook. Contract decision: device status, a status event, `ResetTaps` and `Close` are promoted to `IAudioEngine` (see [Audio Engine Seam](#audio-engine-seam)); M10 makes the change. M9 also touched the Platform csproj, one assertion in `HostTests.cs` (assigned to it) and `THIRD-PARTY-NOTICES.md`.

**2026-12-01 18:10** - [M13](#m13-ui-design-and-shell) complete in 40 min (`ff91d65`). Every surface is built on `MockSession` (`--mock`, plus `--first-run`, `--cpu` and a "Mock data" menu for the other states): empty state and drop, transport with the separated-region seek bar, one strip per stem with hand-drawn faders, 64 px mute and solo and render-thread LED meters, master, input strip and record key, library drawer, live source picker and live deck, first-run and settings sheet, all shortcuts. 61 view-model and 26 headless tests; `native/gate.sh fast` green in 26 s with 508 .NET tests. Three screenshots in `.orchestrator/stem-splitter-native-plan/screenshots/` (`player-playing.png`, `player-live.png`, `library-open.png`), not paused on per the owner's instruction; the orchestrator looked at `player-playing.png` and it reads as audio gear, not a web page. M13 needs four catalog commands and some result fields the plan did not list; they are recorded under [Command Catalog and Control Channel](#command-catalog-and-control-channel) for M10, M11 and M14.

**2026-12-01 17:58** - M5 follow-up committed (`352dd20`): directory models (`"unpack": "zip"`) in the manifest parser and `ModelStore`, zip-slip rejection before anything is written, staging then move, tree hash written last, verify by tree hash; 13 new tests. `native/gate.sh fast` green under the merge lock: 447 tests in 40 s. The [Model Manifest](#model-manifest) note records the zip layout choice.

**2026-12-01 17:52** - [M5](#m5-model-store-tiers-and-benchmark) complete in 24 min (`b8d7b88`): manifest parser and rejection rules, `ModelStore` (install with resume, verify, remove), `WindowModelRegistry`, default manifest, `BenchmarkRunner`, tier calibration and `TierPolicy`. Core 181, Hosting 5 and Engine.Python 23 tests green; the full gate was red only on M13's in-progress App tests. `BenchmarkRunner` over the Python sidecar printed 23.2x on a 30 s synthetic clip (under load; sidecar memory not counted). The directory-model addition (zip, tree hash) reached M5 after it finished and is sent back to it as a follow-up. For M10: fold `tierCalibration`, `models.manifestUrl` and `engine.python.path` (not yet wired) into the settings store. [M6](#m6-native-window-model) dispatched (Opus).

**2026-12-01 17:45** - [M1](#m1-engine-spike) complete in 52 min (`1d69f8f`): **outcome A, native.** Core ML called directly through a Swift dylib, with the STFT in C#, runs `htdemucs` at 51x realtime with a 0.34 s warm chunk and at least 101.7 dB against Python, bit-repeatable under GPU contention; the same-day Python baseline is 50x and 0.35 s. ONNX Runtime's Core ML provider was fast (27x to 30x) but not repeatable on the GPU and fell to 32 dB under contention, so it failed quality; ONNX Runtime stays only as a possible portable CPU tier (12x). The [Engine Decision](#engine-decision) block and the Native route decision are filled in. Because the model is a directory, the [Model Manifest](#model-manifest) contract gains zip delivery and a tree hash (additive); M5, running, was told. Plan changes for [M6](#m6-native-window-model): the Swift dylib goes in `native/shim/stemmodel-mac/` (already allowed by its Files line), and its slow lane must add a repeatability test (the same window many times under other GPU work, bit-identical). Fast gate green at commit (330 .NET tests). The spike's numbers were taken under contention; pairs agree within 3 percent.

**2026-12-01 17:30** - [M4](#m4-core-engine-sidecar-and-golden-files) complete in 20 min (`c76b286`). The C# grid over the Python sidecar matches Python bit for bit (maximum difference 0) on the 20 s synthetic clip and the first 60 s of each test track; golden cases match exactly. Its own tests are green (Core 70, Engine.Python 23 fast and 3 slow, Python 254, JS 46), but the full fast gate was red at commit time on M13's and M9's in-progress files, so the orchestrator re-runs it when the wave lands. Changes: `PreparedTrack.Mix` is the normalized mix (as in `engine.py`), `FakeWindowModel` takes an optional window length, the sidecar has `--segment-samples` for `--fake` only; `engine.python.path` waits for a settings store (`PythonWindowModelOptions.PythonPath`). M5 and M7 dispatched (Sonnet).

**2026-12-01 17:20** - [M2](#m2-solution-scaffold-and-seams) complete in 17 min (`a81c245`, `a791776`). Eight source and eight test projects in `native/StemSplitter.slnx`, every contract seam declared, fakes, composition root, architecture tests, the three-lane `native/gate.sh` and build stubs. `native/gate.sh fast` green in 28 s (re-run by the orchestrator), 43 .NET tests plus the Python and JS lane and the win-x64 and linux-x64 cross-builds. Contract additions recorded under [Other Seams](#other-seams). `dotnet.sh` opts out of Avalonia, testing-platform and .NET CLI telemetry so the fast lane stays offline (the owner can remove those lines). Avalonia stays pinned at 12.1.6 though 12.2.x is out. Wave B dispatched: M4 (Sonnet), M9 (Opus), M13 (Opus); M1 still running.

**2026-12-01 17:03** - [M3](#m3-library-format-contract-and-python-conformance) complete in 13 min (`6245328`). `library-format.md` pins the format; `cache.py` and `jobs.py` follow it (`used` file, rescan, `writer.lock`, follower mode, pinned tracks); golden library in `native/golden/library/`. Fast lane 244 Python and 46 JS tests green (re-run by the orchestrator), slow lane 17 green. Existing tracks read unchanged, no migration. Notes for M7: copy the golden library to a temp folder before opening it (opening touches `used`); `started` in `writer.lock` is Unix seconds as a float; the rules M7 must match are listed in `library-format.md`. A `stem-player` started before this commit ignores locks, so it must not write the same track as a newer process; restarting it picks up the new code.

**2026-12-01 16:55** - Orchestrated build started. Owner instructions for this run: every human testing gate before the end is auto-approved (the [M14](#m14-file-player-integration-and-hands-on-sign-off) owner pause is passed automatically and its checklist is carried to the final sign-off), the [M21](#m21-live-integration-and-hands-on-sign-off) sign-off is a real pause, and the [Follow Ups](#follow-ups) proceed on their defaults. Wave A dispatched: M1 (Opus), M2 (Sonnet), M3 (Sonnet), in the shared tree with disjoint files. M1's export tooling goes in its own venv so `.venv` stays pinned.

**2026-12-01 16:34** - Plan created from the owner's interview brief of 2026-12-01. No code changed. Grounded in the finished web version (`stem-player-v1-plan.md`, `benchmark-results.md`, `seam-quality.md`, `stem_splitter/`) and LymeScribe's core-plus-heads pattern. Load-bearing facts were looked up today and are listed in [Sources](#sources); what could not be verified is in [What Is Verified and What Is Not](#what-is-verified-and-what-is-not) and is settled by M1, M9, M15 and M20. Two findings changed the shape of the plan: the `dotnet` on PATH is an x64 build under Rosetta (every command goes through `native/dotnet.sh` to the arm64 SDK), and nobody has published a speed for `htdemucs` on ONNX Runtime's Core ML provider (so [M1](#m1-engine-spike) tries five routes in order and the Python sidecar is built in [M4](#m4-core-engine-sidecar-and-golden-files) either way). Defaults applied from the planning skill: incremental testing, automated verification first, hands-on sign-off in place of screenshot review, a model recommendation per milestone, no Schema Review milestone (no database). Ten [Follow Ups](#follow-ups) are open.

[Return to Top](#top)
