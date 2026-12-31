# Stem Splitter

Stem Splitter splits a song into drums, bass, vocals and other with Meta's [Demucs](https://github.com/facebookresearch/demucs), then plays the stems back with a fader, mute and solo for each one. Playback starts right away and separation stays ahead of the playhead. It can also capture live audio (one app, the whole system or an input device), split it as it arrives and play it back a few seconds late with the stems you choose.

![Stem Splitter playing a song split into drums, bass, other and vocals](deploy/screenshot.png)

## Download

Get it from **<https://www.iadev.net/stem-splitter/>**.

- **macOS 14.2 or later**, Apple Silicon or Intel: a notarized DMG for each, with automatic updates.
- **Windows 10 or 11, x64**: a signed per-user MSI (no admin prompt), with automatic updates.
- **Linux, x86_64**: an AppImage (`chmod +x`, then run; it adds itself to the applications menu on first start), with automatic updates. It needs a desktop with PulseAudio or PipeWire and FUSE (or run it with `--appimage-extract-and-run`). The model runs on the processor, so most machines split a song before playing it, and capturing a single app is not available (the whole system and inputs are).

The app and the download page are in English, French, German, Spanish, Japanese and Simplified Chinese. The app follows the system language, and Settings > Language picks another. The translations are drafts not yet reviewed by native speakers; corrections are welcome (`localization/review/<language>.csv`).

The desktop app reads MP3, AAC and M4A, WAV, FLAC and more with the decoder built into your operating system (Mac: MP3, AAC and M4A, ALAC, WAV, AIFF and FLAC; Windows: MP3, AAC and M4A, WAV, FLAC and WMA; Linux: WAV, FLAC and MP3), so nothing needs installing for those. For other formats (OGG, Opus and the like) it asks you to install [ffmpeg](https://ffmpeg.org) and shows the command: `brew install ffmpeg` on a Mac, `winget install --id Gyan.FFmpeg -e` on Windows, your distribution's package on Linux (`sudo apt install ffmpeg`). Settings > Decoder picks Automatic (the default), Built-in only or ffmpeg only. The app runs ffmpeg as a separate program and never bundles it. The Python web player (`stem-split`, `stem-player`) always needs ffmpeg.

**Want to play with other people?** [Play Music Online](https://www.playmusiconline.org/), from the same makers, lets you play music live with people anywhere, in time. It's in beta, for Mac and Windows.

## The model

The app does not ship the model. On first run it asks before doing anything, then downloads Meta's official `htdemucs` checkpoint (pinned by SHA-256) and builds the model on your own computer from a weightless template bundled with the app. Nothing is uploaded.

The Demucs weights are not ours and are not covered by this project's MIT licence. Their author provides them for scientific purposes only, with no clear licence grant. This project never bundles, hosts or redistributes them. Check those terms before using the app for anything beyond research and personal use.

## What it does

- **Play while it splits.** Drop a file (MP3, WAV, FLAC, M4A, AAC, AIFF, or with ffmpeg installed OGG, Opus and anything else it reads) and press play. Each stem gets a fader, mute, solo and a level meter, plus a master fader and keyboard shortcuts. Mixer settings are remembered by stem name.
- **Live capture.** Capture an app, the system sound or an input, hear it split a few seconds later at one fixed delay the app shows, and mute the stems you do not want. You can monitor your own instrument or microphone alongside with no delay, and record what you hear to a WAV file.
- **Practice tools.** Loop a passage, slow it down without changing the pitch, move it to another key and count in on the song's own beat. The app finds the song's beat and draws it on the waveform, so loops snap to the beat or to whole bars (Option, Alt or Ctrl places an edge freely), a wrong tempo can be fixed in a few seconds, and the speed trainer raises the speed by itself each time round a loop. The guide is at Help > Stem Splitter Guide.
- **Export.** Save the stems as separate WAV, M4A or MP3 files for your music app, or as one mixed file without the parts you leave out, such as the song without vocals. (M4A on Mac and Windows; MP3 on all three with ffmpeg installed.)
- **A local library.** Every track you split is kept on your machine (capped at 20 GB, least recently used first) and opens again at once. Songs you mark with Keep are never removed and don't count.
- **A command line and an MCP server.** The app, the `stem-splitter` CLI and a stdio MCP server are generated from one command catalog, so every action is available in all three.
- **Built-in benchmark.** Help > Run Benchmark measures your machine and writes a short report (hardware and timing only).

On a machine too slow to separate ahead of playback, the app splits the track first and then plays it, and refuses live capture with a reason.

### Command line

```bash
stem-splitter doctor                    # checks the decoder, ffmpeg, the model, the speed tier, audio and the library
stem-splitter split song.mp3 -o stems   # one file per stem (add --mp3 for MP3)
stem-splitter library list
stem-splitter export <id> -o out --mix --except vocals   # the song without vocals, as one file
stem-splitter bench --report report.json
stem-splitter --help                    # every verb; each takes --json
```

Batch verbs run on their own. Player and capture verbs (`play`, `stem mute`, `capture start`, ...) control a running app, or a headless `stem-splitter host`.

### MCP

`stem-splitter mcp` runs a stdio MCP server with one tool per catalog command. For Claude Code:

```bash
claude mcp add stem-splitter -- stem-splitter mcp
```

For other clients, the command is `stem-splitter` with the argument `mcp`. Tools that control the player need the app or `stem-splitter host` running.

## Performance

These are the only machines measured. They say nothing about any other hardware.

The native app on macOS (`stem-splitter bench`, 60 s clip, from `hardware-benchmarks.md`):

| Machine | Speed (x realtime) | Warm 10 s chunk | Live delay |
|---|---|---|---|
| Mac Studio, Apple M3 Ultra | 42.3x to 42.5x | 0.17 s | 8.46 to 8.48 s |
| MacBook Air, Apple M4 (fanless) | 10.7x to 10.8x | 0.66 s | 8.96 s (computed, not measured live) |
| iMac 2017, Intel Core i7-7700K, Radeon Pro 580 | 3.4x | 2.07 to 2.11 s | 10.45 to 10.48 s (computed, not measured live) |

The Mac Studio runs were taken with other work on the machine, so they are floors. Only the Mac Studio has run a live session; there the stems played within 0.1 s of the stated delay, and a 30 minute capture had no underruns (`docs/live-capture-results.md`). The MacBook Air slowed to 7.6x to 8.0x after about 3.5 minutes of continuous load.

Windows numbers so far come from the engine spike (`docs/onnx-engine-spike.md`), on a 339 s track, not from the shipped app's benchmark: 52.4x on an NVIDIA RTX 4070 Ti Super with DirectML, 6.1x to 6.4x on the CPU of a 16-core Ryzen 9 7950X3D, and about 3.1x on a 4 vCPU virtual machine with no GPU. Other GPUs are untested; the app checks DirectML's output on one known window at load and falls back to the CPU when it does not match.

Linux runs ONNX Runtime on the CPU only. The app measured 2.6x to 2.9x in WSL on that same Ryzen, so it splits a track first and then plays it, and live capture (which needs 3x) is refused there. No real Linux desktop has been measured.

If your machine is not listed, a benchmark report is the most useful thing you can send. In the app choose **Help > Run Benchmark...**, or run `stem-splitter bench --report report.json`, and attach the report to a GitHub issue. It holds hardware and timing only, no user name, computer name or file path.

## How it works

The model runs without Python: Core ML on the GPU through a small Swift library on macOS, ONNX Runtime with DirectML on Windows and on the CPU on Linux. The STFT, normalization, window grid, blending, library, player and live capture are portable C# on .NET 10 with an Avalonia UI. Audio goes through miniaudio, and live capture uses Core Audio process taps on macOS, WASAPI loopback on Windows and the PulseAudio or PipeWire monitor source on Linux.

There is also an older **web version** in Python (`stem_splitter/`): `stem-player`, a local browser app that plays stems while they separate, and `stem-split`, a whole-file splitter. It runs PyTorch on Apple Silicon (MPS). Both versions read and write the same library folder, whose format is pinned in `docs/library-format.md`, so a track started in one opens in the other.

## Build from source

### Native app (macOS)

You need macOS 14.2 or later, the arm64 .NET 10 SDK (on an Apple Silicon Mac), Xcode for the Swift and C shims (ffmpeg is optional for the app; the Python tests and the slow lane use it). Run every .NET command through `native/dotnet.sh`, never a bare `dotnet`: it picks the arm64 SDK even when an x64 one comes first on your PATH.

```bash
native/dotnet.sh build native/StemSplitter.slnx   # build the solution
native/gate.sh fast                               # build with warnings as errors, run the fast tests (about 30 s)
native/build/make-app.sh                          # build and sign native/artifacts/Stem Splitter.app
open "native/artifacts/Stem Splitter.app"         # launch with open, so macOS shows its permission prompts for the app
native/build/install-cli.sh                       # the CLI, linked at ~/.local/bin/stem-splitter
```

`STEM_APP_RID=osx-x64 native/build/make-app.sh` and `install-cli.sh --rid osx-x64` build for Intel. A build from source has no model templates (they are generated, not committed), so build them once or convert the model directly; both need a separate Python venv. While experimenting, set `STEM_CACHE_DIR` and `STEM_DATA_DIR` to temporary folders so you do not touch your real library and settings. A build from source never moves the songs of an older version; only a released one does.

[`native/README.md`](native/README.md) is the full working guide: the project layout and its rules, model templates, the slow and hardware test lanes, the Windows build, and releasing.

### Web version (Apple Silicon)

```bash
uv venv --python 3.12
uv pip install --python .venv/bin/python -e ".[dev]"
.venv/bin/stem-player                     # serves http://127.0.0.1:8377 and opens it in your browser
.venv/bin/stem-split song.wav --mp3       # writes output/song/<stem>.mp3
.venv/bin/pytest && node --test tests/js/*.test.js
```

`torch` and `torchaudio` are pinned to 2.6.0: earlier versions fail on MPS. Demucs downloads its model on first use. `stem-player` has no authentication, so keep it on localhost.

## Project layout

```text
native/          the C# solution: app, CLI, MCP, engines, shims, tests, build scripts
stem_splitter/   the Python web version and its browser UI
scripts/         model export and template tools, benchmarks, golden-file generators
tests/           Python and JavaScript tests for the web version
deploy/          the download page and update feeds
```

## Licence

Stem Splitter is MIT licensed (see [`LICENSE`](LICENSE)). Third-party packages and their licences are listed in [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md); all are permissive except `DirectML.dll`, which ships in the Windows build only under Microsoft's own licence terms. The Demucs weights are not covered by any of this (see [The model](#the-model)), and ffmpeg is installed by you and never distributed.

## Credits

- [Demucs](https://github.com/facebookresearch/demucs) by Alexandre Défossez and others at Meta AI: the separation model and its code.
- [Avalonia](https://avaloniaui.net), [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet), [System.CommandLine](https://github.com/dotnet/command-line-api), [StreamJsonRpc](https://github.com/microsoft/vs-streamjsonrpc) and the [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk).
- [ONNX Runtime](https://onnxruntime.ai) and DirectML on Windows, Apple's Core ML on macOS.
- [miniaudio](https://miniaud.io) by David Reid, and [Sparkle](https://sparkle-project.org) for updates on macOS.
- [PyTorch](https://pytorch.org) and [FastAPI](https://fastapi.tiangolo.com) for the web version, [coremltools](https://github.com/apple/coremltools) for the model templates.

## Changes

See [`CHANGELOG.md`](CHANGELOG.md).

## Issues

Report bugs, ideas and benchmark results at [github.com/mikejoseph23/stem-splitter/issues](https://github.com/mikejoseph23/stem-splitter/issues).
