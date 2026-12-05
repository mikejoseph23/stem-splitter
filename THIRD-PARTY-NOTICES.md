# Third-Party Notices

This project is MIT licensed (`LICENSE`). The native solution (`native/`) uses the packages below. Only permissive licenses are allowed (MIT, BSD, Apache-2.0, zlib, public domain); no GPL or LGPL code is linked or bundled. Versions are pinned in `native/Directory.Packages.props`. Adding a package means one line there and one line here.

## Direct packages

| Package | Version | License | Used by |
|---|---|---|---|
| Avalonia | 12.1.6 | MIT | App |
| Avalonia.Desktop | 12.1.6 | MIT | App |
| Avalonia.Themes.Fluent | 12.1.6 | MIT | App |
| Avalonia.Fonts.Inter | 12.1.6 | MIT (the Inter font itself is SIL OFL 1.1) | App |
| Avalonia.Headless | 12.1.6 | MIT | App tests (pulled in by Avalonia.Headless.XUnit) |
| Avalonia.Headless.XUnit | 12.1.6 | MIT | App tests |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | ViewModels |
| Microsoft.Extensions.DependencyInjection | 10.0.15 | MIT | Hosting |
| Microsoft.Extensions.DependencyInjection.Abstractions | 10.0.15 | MIT | Core |
| Microsoft.Extensions.Logging | 10.0.15 | MIT | Hosting |
| Microsoft.Extensions.Logging.Abstractions | 10.0.15 | MIT | Core |
| xunit.v3 | 3.2.2 | Apache-2.0 | every test project |

## Control channel, command line and MCP (direct, native)

| Package | Version | License | Used by |
|---|---|---|---|
| System.CommandLine | 3.0.0 | MIT | Cli |
| StreamJsonRpc | 2.26.150 | MIT | Hosting (control socket), Cli |
| ModelContextProtocol | 2.4.0 | Apache-2.0 | Cli (`stem-splitter mcp`) |

## Notable transitive packages

| Package | License |
|---|---|
| SkiaSharp and SkiaSharp.NativeAssets.* | MIT (Skia itself is BSD-3-Clause) |
| HarfBuzzSharp and HarfBuzzSharp.NativeAssets.* | MIT (HarfBuzz is MIT) |
| Avalonia.Native, Avalonia.Skia, Avalonia.HarfBuzz, Avalonia.Win32, Avalonia.X11, Avalonia.FreeDesktop | MIT |
| Avalonia.Angle.Windows.Natives | BSD-3-Clause (ANGLE; Windows only) |
| Avalonia.BuildServices | MIT (build-time telemetry collector; `native/dotnet.sh` sets `AVALONIA_TELEMETRY_OPTOUT=1`) |
| MicroCom.Runtime, Tmds.DBus.Protocol | MIT |
| Microsoft.Extensions.Options, Microsoft.Extensions.Primitives | MIT |
| xunit.v3.* (assert, common, core, runner), xunit.analyzers | Apache-2.0 |
| Microsoft.Testing.Platform and extensions | MIT |
| MessagePack, Nerdbank.MessagePack, Nerdbank.Streams, PolyType, Microsoft.VisualStudio.Threading.Only, Microsoft.VisualStudio.Validation (via StreamJsonRpc) | MIT |
| Newtonsoft.Json (via StreamJsonRpc) | MIT |
| Microsoft.Extensions.AI.Abstractions, ModelContextProtocol.Core (via ModelContextProtocol) | MIT, Apache-2.0 |

## Vendored files

| File | Version | License | Notes |
|---|---|---|---|
| `native/shim/stemaudio/miniaudio.h` | 0.11.26 | public domain or MIT-0 (the author's choice) | Vendored unmodified, compiled into `libstemaudio`. `stemaudio.c` is this project's own and replaces miniaudio's default resampler through its custom-resampler hook. |
| `native/shim/stemaudio/signalsmith/signalsmith-stretch.h` | Signalsmith Stretch 1.4.0 (commit `88061fd`) | MIT, Copyright (c) 2022 Geraint Luff / Signalsmith Audio Ltd (`signalsmith/LICENSE-stretch.txt`) | Vendored unmodified, compiled into `libstemaudio` through `stretch.cpp` (this project's own): the playback speed control (slower or faster without changing the pitch). |
| `native/shim/stemaudio/signalsmith/signalsmith-linear/stft.h`, `fft.h` | Signalsmith Linear 0.6.6 (the version Stretch 1.4.0 pins) | MIT, Copyright (c) 2025 Signalsmith Audio (`signalsmith/LICENSE-linear.txt`) | Vendored unmodified (only the two headers Stretch includes), with Stretch. Its portable FFT is used; no Accelerate, IPP or other back end. |

Nothing else is vendored. The player UI in `stem_splitter/web/` is hand-written vanilla JavaScript with no libraries and no fonts. The native app's font is Inter, delivered by the `Avalonia.Fonts.Inter` package above (SIL OFL 1.1).

## Native shims and system frameworks

`libstemmodel` (Swift) links Apple's Core ML, `libstemcapture` (Objective-C) links Core Audio and AudioToolbox, and `libstemaudio` (C, plus one C++ file over Signalsmith Stretch) uses Core Audio through miniaudio on macOS and WASAPI on Windows (`stemaudio.dll`, built with MSVC, the C and C++ runtimes linked statically so it needs no redistributable). On macOS it links the system's `libc++`. These are operating system frameworks that ship with the OS and are not redistributed. The three shims' own source is this project's, under the project license (MIT); built shim binaries are never committed.

## ONNX Runtime and DirectML (the Windows engine)

| Package | Version | License | Used by |
|---|---|---|---|
| Microsoft.ML.OnnxRuntime.DirectML | 1.24.4 | MIT | `StemSplitter.Engine.Onnx` (engine kind `onnx`); its native `onnxruntime.dll` (CPU and DirectML providers) ships in the win-x64 build only. 1.24.4 is the last DirectML build: DirectML is in sustained engineering (`docs/onnx-engine-spike.md`) |
| Microsoft.ML.OnnxRuntime.Managed | 1.24.4 | MIT | transitive (the C# API); the only part of ONNX Runtime a macOS or Linux build carries |
| Microsoft.AI.DirectML | 1.15.4 | **Microsoft Software License Terms (DirectML), not an open-source licence** | `DirectML.dll`, copied into win-x64 and win-arm64 builds only |
| Microsoft.ML.OnnxRuntime | 1.24.4 | MIT | the ONNX engine's tests, for a native runtime on the Mac (its `libonnxruntime.dylib`), and the Linux build's `libonnxruntime.so` (next section) |

**DirectML is the one exception to the permissive-only rule, approved by the owner on 2026-12-03 for the Windows build only** (D12, `distribution-plan.md`). Its terms allow copying and distributing the DLL inside an application that runs on Windows (section 1a); they are not MIT, BSD or Apache. The macOS app and the CLI on macOS carry neither `DirectML.dll` nor `onnxruntime.dll`. A Windows build without DirectML (CPU provider only, MIT) remains possible by swapping the package for `Microsoft.ML.OnnxRuntime`.

## ONNX Runtime and audio on Linux (the Linux engine, L1)

| Package or library | Version | License | Used by |
|---|---|---|---|
| Microsoft.ML.OnnxRuntime | 1.24.4 | MIT | `StemSplitter.Engine.Onnx` on Linux: only its `runtimes/linux-x64/native/libonnxruntime.so` (CPU provider) is copied into a linux-x64 build; nothing else of the package flows to any project (its Windows `onnxruntime.dll` would collide with the DirectML one). Same version as the DirectML package, so the managed API is the same |
| `libpulse` (PulseAudio client), `libasound` (ALSA) | the system's | LGPL-2.1-or-later | Not linked and not bundled: miniaudio inside `libstemaudio.so` loads the copies the user's system has with `dlopen()` at run time. `libstemaudio.so` itself links only glibc (`libc`, `libm`), with GCC's C++ runtime (`libstdc++`, `libgcc`, GPL-3.0 with the GCC Runtime Library Exception, which permits this) linked in statically for `stretch.cpp`, and is built with the build box's C compiler by `native/shim/stemaudio/build-linux.sh` (not committed) |

The Linux build carries the same weightless ONNX template and mapping as the Windows build (`templates/htdemucs.net.onnxpackage.zip` beside the program), described below; the model is built on the user's computer from Meta's checkpoint after consent, as everywhere.

## Sparkle (the app's updater)

| Component | Version | License | Used by |
|---|---|---|---|
| [Sparkle](https://github.com/sparkle-project/Sparkle) | 2.10.1 | MIT (its `LICENSE` also carries bsdiff 4.3, BSD-2-Clause; sais-lite, MIT; orlp/ed25519, zlib) | `libstemupdater` (`native/shim/stemupdater-mac`, Swift, this project's own source under MIT) links it; the app bundle carries `Sparkle.framework`; the release scripts use its `sign_update` |

`native/build/fetch-sparkle.sh` downloads the official release tarball from GitHub, pinned by version and SHA-256, into `native/artifacts/sparkle/` (gitignored). The tarball and the framework are never committed. `Sparkle.framework` itself holds no licence file, so a redistributed app must carry Sparkle's `LICENSE` (from the unpacked tarball) alongside it.

## Python (the web version, the sidecar and the model export)

Installed from PyPI into the user's own venv; none is bundled or committed. Licenses read from each package's metadata.

| Package | Version seen | License | Used for |
|---|---|---|---|
| demucs | 4.0.1 | MIT | The model code and the Python engine (code only; the weights are below) |
| torch | 2.6.0 | BSD-3-Clause | Inference on MPS |
| torchaudio | 2.6.0 | BSD (BSD-2-Clause) | Audio I/O for Demucs |
| numpy | 2.4.4 | BSD-3-Clause (its bundled parts: 0BSD, MIT, Zlib, CC0-1.0) | Arrays |
| scipy | 1.17.1 | BSD-3-Clause | Signal processing |
| fastapi | 0.165.0 | MIT | The player server |
| uvicorn | 0.55.0 | BSD-3-Clause | The player server |
| python-multipart | 0.0.34 | Apache-2.0 | Uploads |
| pytest, httpx | 9.0.2, 0.29.0 | MIT, BSD-3-Clause | Tests (the `dev` extra) |

Model export and the template release step only (the `export` extra, in its own venv `native/spikes/engine/.venv-export`; `scripts/make_template.py` is pinned to torch 2.6.0, demucs 4.0.1 and coremltools 9.0):

| Package | Version seen | License |
|---|---|---|
| coremltools | 9.0 | BSD-3-Clause |
| onnx | 1.23.2 | Apache-2.0 |
| onnxruntime | 1.32.0 | MIT |
| onnxscript | 0.7.2 | MIT |
| einops | 0.8.2 | MIT |

## Spikes (outside the solution, not shipped)

`native/spikes/engine/Harness` references `Microsoft.ML.OnnxRuntime` 1.32.0 (MIT) to measure the ONNX Runtime routes. It has its own package file, is not built by the gate and is not part of the app or the CLI. `native/spikes/onnx/Harness` (D12) does the same for DirectML 1.24.4 and the CPU package 1.32.0. The product's ONNX engine is listed above.

## Bundled model templates (weightless)

The app bundle carries two weightless Core ML templates of the `htdemucs` network (`Contents/Resources/templates/`, one for macOS 15 and later, one for macOS 14) and their weight mappings. They are this project's export of the MIT-licensed Demucs model code (demucs 4.0.1, "Copyright (c) Meta Platforms, Inc. and affiliates") with seeded random weights, converted with coremltools 9.0 (BSD-3-Clause) and torch 2.6.0 (BSD-3-Clause) by `scripts/make_template.py`, with every region that holds a weight then set to zero. No Meta weight is read to make them and none is in them: what remains is the network's program and position tables computed from its shapes. The architecture arguments they are built from (`scripts/htdemucs_architecture.json`) are read from the checkpoint's index, not its tensors. They are generated at release time, pinned by SHA-256 in `DefaultManifest.cs`, and not committed.

The Windows build carries one weightless ONNX template of the same network instead (`templates\htdemucs.net.onnxpackage.zip` beside the program, with its weight mapping): this project's export of the same MIT-licensed model code with seeded random weights, written by `scripts/make_template.py --target onnx` with torch 2.6.0 (BSD-3-Clause) and onnx (Apache-2.0), the graph `htdemucs.net.onnx` with every initializer moved into one external weights file whose weight regions are then zeroed. As with the Core ML templates, no Meta weight is read to make it and none is in it; the app downloads Meta's checkpoint on the user's computer, after consent, and fills the template there. Generated at release time, pinned by SHA-256 in `DefaultManifest.cs`, not committed.

## Windows installer (build tools, not shipped)

| Tool | Version | License | Used for |
|---|---|---|---|
| [WiX Toolset](https://wixtoolset.org) (`WixToolset.Sdk`) | 5.0.2 | MS-RL | Builds the Windows MSI on the build machine (`native/build/windows/installer/`). No WiX extension or custom action is used, so the MSI carries none of WiX's binaries. Pinned in the `.wixproj`, restored from NuGet; WiX 6 and later need the Open Source Maintenance Fee, so stay on 5 unless that is settled |
| Azure Artifact Signing client (`Microsoft.ArtifactSigning.Client`) and `signtool` (Windows SDK) | 1.0.128, 10.0.26100 | Microsoft terms | Sign the app's executable and the MSI on the build machine; nothing from them is redistributed |

## Linux AppImage (packaging, L2)

The Linux download is one AppImage built by `native/build/linux/build-appimage.sh`. Every file below is pinned by version and SHA-256 in `native/build/linux/fetch-appimage-tools.sh` and fetched into a gitignored folder; none is committed. The AppImage also carries the ONNX template described above (`usr/bin/templates/`) and this project's `LICENSE` and this file (`usr/share/doc/stem-splitter/`).

| Component | Version | License | Shipped? |
|---|---|---|---|
| [AppImage type 2 runtime](https://github.com/AppImage/type2-runtime) (`runtime-x86_64`) | release 20251108 | MIT | Yes: it is the first part of every AppImage file (the program that mounts or extracts the image). Statically linked; needs no libfuse2 |
| [appimagetool](https://github.com/AppImage/appimagetool) (with the `mksquashfs` it bundles) | 1.9.1 | MIT (squashfs-tools: GPL-2.0, run as a separate build tool) | No: builds the image on the build machine; nothing from it is in the AppImage but the image format |
| `libICE.so.6` (Ubuntu 20.04 `libice6` 1.0.10-0ubuntu1) | 1.0.10 | X11 (MIT style); copyright file in `usr/share/doc/libice6/` | Yes, beside the program: Avalonia's X11 backend loads it at start and WSLg and minimal desktops lack it |
| `libSM.so.6` (Ubuntu 20.04 `libsm6` 1.2.3-1) | 1.2.3 | X11 (MIT style); copyright file in `usr/share/doc/libsm6/` | Yes, as above |

The update signature uses no new component: the release signs the AppImage with Sparkle's `sign_update` (MIT, listed above) on the Mac, and the app checks it with this project's own Ed25519 code (`Platform/Linux/Updates/Ed25519.cs`, ported from RFC 8032's reference code).

## Obtained by the user, not distributed

- **The Demucs model weights** are never bundled, committed or hosted by this project. The app downloads Meta's official checkpoint (`htdemucs`, `955717e8-8726e21a.th`, from `dl.fbaipublicfiles.com`, pinned by SHA-256 and size) on the user's own computer, only after the user agrees in a step that names that source and quotes the author's statement, and builds the model there by filling a bundled template; the checkpoint is deleted afterwards. The developer route, `scripts/export_native_model.py`, converts the weights Demucs downloaded into the user's torch cache. Either way the model lives under the user's data folder behind a manifest with mandatory SHA-256 hashes. The Demucs author states that the weights are not covered by the MIT license, that they are provided for scientific purposes only, and that their license is unclear; training used MUSDB18, which is academic-use only. A built or converted model carries the same terms as the weights it came from. Anyone other than the owner running this app needs their own answer on those terms first. Community exports of converted weights, whatever license tag they carry, are not used and never committed.
- **`ffmpeg` and `ffprobe`** are user-installed programs (for example `brew install ffmpeg`), found on the PATH and run as separate processes for decoding and tags. The native app needs them only for formats its built-in decoder does not read (the operating system's own decoder, and on Linux the WAV, FLAC and MP3 decoders inside the vendored miniaudio, which are public domain or MIT-0). Nothing from them is linked, bundled or distributed, so their license (which depends on how the user's copy was built) never reaches this project's code.
