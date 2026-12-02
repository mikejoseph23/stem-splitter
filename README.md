# Stem Splitter

Split audio into stems (drums, bass, other, vocals) using [Demucs](https://github.com/facebookresearch/demucs) by Meta, then play along with a mixer: mute, solo or turn down any stem. It comes in two versions that share one library on disk, so a track started in one opens in the other.

- **The native app** (`native/`, C# and Avalonia): a Mac app, the `stem-splitter` command line and an MCP server, all driven by one command catalog. It runs the model without Python (Core ML), plays while it splits, and can capture what another app or the whole computer is playing, separate it live and play it back a few seconds late with the stems you choose. It can also mix an instrument or microphone into the output with no delay and record the result.
- **The web version** (`stem_splitter/`, Python): `stem-player`, a local browser app, and `stem-split`, the original command-line splitter. It is unchanged and still works. It needs Apple Silicon.

Every number below is a measurement, and the file it came from is named beside it.

## Which version to use

| | Native app and CLI | Web version |
|---|---|---|
| Engine | Core ML through a Swift shim, no Python (the Python engine is the fallback) | PyTorch on MPS |
| Machines | macOS 14.2 or later, Apple Silicon or Intel (two builds) | Apple Silicon, macOS |
| Live capture, monitoring, recording | Yes | No |
| Command line and MCP | `stem-splitter` | `stem-split` |
| Library | `~/Library/Caches/stem-splitter/` | the same folder |

## Requirements

- **Native app:** macOS 14.2 or later, on an Apple Silicon or an Intel Mac. 14.2 is the floor because process taps (live capture) need it (`live-capture-results.md`). A Mac with a GPU that runs the model at 3x realtime or better gets the full app. A slower Mac (the CPU tier) splits a track first and then plays it, and live capture is refused with a reason.
- **`ffmpeg`** on your PATH (`brew install ffmpeg`). It also provides `ffprobe`. The app runs it as a separate program and never bundles it.
- **To build it:** the arm64 .NET 10 SDK, Xcode (Swift and `clang`, for the three small native shims) and the repo checkout. Always go through `native/dotnet.sh`, never a bare `dotnet`: the `dotnet` first on this Mac's PATH is an x64 build under Rosetta.
- **The model:** `htdemucs`, converted for Core ML on your own machine (see below). The weights are not distributed with this project.
- **Web version:** Python 3.11 or newer (the venv uses 3.12), Apple Silicon.

### Which machines have been measured

Three, all with the native engine, and only these (`hardware-benchmarks.md`):

| Machine | Speed (60 s clip) | Warm 10 s chunk | Live delay D |
|---|---|---|---|
| Mac Studio, Apple M3 Ultra | 42.3x to 42.5x | 0.17 s | 8.46 to 8.48 s |
| MacBook Air, Apple M4 | 10.7x to 10.8x | 0.66 s | 8.96 s |
| iMac 2017, Intel Core i7-7700K, Radeon Pro 580 | 3.4x | 2.07 to 2.11 s | 10.45 to 10.48 s |

Nothing is known about any other Mac. No M1, M2 or M3 chip other than the Ultra, no battery-powered run, no other Intel GPU, and no machine on macOS 14 has been measured. The iMac only just clears the GPU tier line (3x). Only the Mac Studio has run a live session; the other two delays are what their calibration computes. **If you have another Mac, please run the benchmark** (see "Send a benchmark" below).

## The native app

### Build and run

```bash
native/build/make-app.sh                       # builds, publishes and signs native/artifacts/Stem Splitter.app
open "native/artifacts/Stem Splitter.app"      # always launch with `open`, never the binary inside it
STEM_APP_RID=osx-x64 native/build/make-app.sh  # the Intel build, into native/artifacts/app-osx-x64/
native/build/install-cli.sh                    # the CLI: native/artifacts/cli/, linked at ~/.local/bin/stem-splitter (no admin)
```

Launch with `open` so macOS attributes the microphone and system-audio prompts to the app and not to your terminal. `make-app.sh` signs with the first "Apple Development" identity in your keychain, so macOS keeps those permissions across rebuilds; with none it signs ad hoc and the prompts come back after every rebuild. Keep the checkout where it is: the Python engine's `.venv` is found by walking up from the app to `pyproject.toml`. More detail: `native/README.md`.

### The model

The app does not run without a model file. On first launch it measures the machine and says what it found. Convert the official Demucs weights on your own machine (about 20 s; the check against PyTorch must reach 90 dB or the export refuses to install):

```bash
uv venv --python 3.12 native/spikes/engine/.venv-export     # once, a separate venv so .venv keeps its torch pin
uv pip install --python native/spikes/engine/.venv-export/bin/python torch==2.6.0 torchaudio==2.6.0 demucs==4.0.1 onnx onnxruntime coremltools einops
native/spikes/engine/.venv-export/bin/python scripts/export_native_model.py            # macOS 15 and later
native/spikes/engine/.venv-export/bin/python scripts/export_native_model.py --macos 14 # also the macOS 14 model
```

`export` extras are in `pyproject.toml`; `native-engine-spike.md` explains the venv. Model files are never committed. If the native model is missing or cannot run, the app falls back to the Python engine (`STEM_ENGINE=python` forces it).

### The engine and its speed

The model sees one fixed 7.8 second window. Normalization, the window grid, blending, chunking, the library, the player and live capture are portable C# and the same for either engine, and the C# grid matches the Python one bit for bit (`native/golden/README.md`).

On the Mac Studio (`native-engine-spike.md`, `native-benchmark-results.md`, `hardware-benchmarks.md`):

| Measure | Result |
|---|---|
| Model alone on a whole track, Release | 68x to 69x realtime (warm 10 s chunk 0.17 s) |
| `bench` on the 60 s synthetic clip | 42.3x to 42.5x |
| End to end with decode and storage | 33x to 35x, first chunk in about 1.1 s (the web version: about 25x) |
| Quality against the Python reference | worst stem 91.6 dB, repeatable under GPU contention |

Those runs were taken while other work ran on the machine, so they are floors. First audio after a drop is 1.0 to 1.5 s (`stem-splitter-native-plan.md`, M12 and M14 entries).

### The library

The native app and the web version read and write the same folder of tracks, and either can finish or follow a track the other started. The rules are pinned in `library-format.md`. Tracks are identified by a hash of the file bytes plus the model name, so dropping a file again is an instant hit. The library is capped at 20 GB, least recently used first; kept live sessions are pinned and never evicted automatically, so delete them from the library drawer. Override the folder with `STEM_CACHE_DIR` and settings, models and logs with `STEM_DATA_DIR`.

### Playing a file

Drop a file on the window (MP3, WAV, FLAC, M4A, AAC, AIFF, OGG and Opus; anything `ffmpeg` reads). Playback starts while the rest separates ahead of the playhead. Each stem has a fader, mute, solo and a level meter; there is a master fader and a library drawer. The keyboard shortcuts are the same as the web version's (below), and mixer settings are remembered by stem name.

### Live capture

Choose a source in the app (one app, the whole system, or an input device) or run `stem-splitter capture start`. The app captures it with Core Audio process taps, silences the original, separates it as it arrives and plays the stems back at one fixed delay `D`: the 7.8 s model window plus twice the measured window p99 plus half a second. On the Mac Studio that is 8.46 to 8.48 s, and the app shows it. Measured end to end (`live-capture-results.md`):

- A session plays `D` plus 0.06 to 0.1 s late at the start, and `D` plus 0.02 to 0.05 s after a restart at the live edge (a play after a pause, a seek past the edge). Good to about 5 ms; no loopback cable was connected, so it was not checked at the speaker.
- A 30 minute capture by the app: 0 late windows, 0 underruns, 0 drift corrections, about 70% of one of 32 cores and 750 to 880 MB.
- Mute the vocals and the singer drops out of the delayed audio at once, while the other stems carry on.

macOS asks for "System Audio Recording" permission the first time; a non-admin account can approve it alone (`live-capture-results.md`). Turn on "keep live stems" and a session joins the library and can be rewound, replayed and exported like a track.

### Monitoring and recording

Monitoring sends an input device (an instrument or a microphone) straight to the output on a direct path, with no stream delay. On the Mac Studio Speakers with a Scarlett 2i2 as the input, the device reports a 27.3 ms round trip (output 17.3 ms plus input buffer 10.0 ms); it was not checked through a loopback (`hardware-benchmarks.md`). Recording writes what you hear, your input plus the stems you left in, as a 24-bit 44.1 kHz WAV in `~/Music/Stem Splitter/` (an MP3 copy is optional). A 10 s recording of playback matched the frames played exactly, with levels within 0.01 dB (`stem-splitter-native-plan.md`, M18 entry).

### The command line

`stem-splitter` has one verb per command in the catalog, `.` in a name becomes a space, and every verb takes `--json`:

```bash
stem-splitter doctor                              # ffmpeg, model, tier, audio, library, socket
stem-splitter split song.mp3 -o stems [--mp3] [-m htdemucs]
stem-splitter export <id>                         # stems of a library track to files
stem-splitter library list | info | delete
stem-splitter models list | install htdemucs
stem-splitter bench [--report report.json]        # measure this machine
stem-splitter host                                # a headless host, for scripts
stem-splitter status | levels | load <path> | play | pause | seek <s>
stem-splitter stem gain|mute|solo ...  |  master gain  |  mixer reset
stem-splitter devices list  |  settings get|set
stem-splitter capture sources | start | stop      # live capture (needs the app or a host)
stem-splitter monitor set  |  record start | stop
```

Batch verbs (`split`, `export`, `library`, `models`, `bench`, `doctor`) go to a running app or host when there is one and run in the CLI process when there is not. The others control a running app or `stem-splitter host` and say how to start one when there is none. Run `stem-splitter --help` for the full list.

### Use it from an MCP client

`stem-splitter mcp` runs a stdio MCP server with one tool per command (`library_list`, `split`, `status`, `stem_mute`, and so on). Tools that control the player need the Stem Splitter app, or `stem-splitter host`, to be running; the rest work without it.

Add it to Claude Code:

```bash
claude mcp add stem-splitter -- stem-splitter mcp
```

Other clients: run `stem-splitter mcp` as a stdio server (command `stem-splitter`, argument `mcp`). Logs go to stderr and to `mcp.log` in the logs folder. Same machine only; the tools are generated from the command catalog, so a new command appears with no extra work.

### Send a benchmark

If you have a Mac that is not in the table above, a benchmark report is the most useful thing you can send. In the app choose **Help > Run Benchmark...**, press **Download the model** if it asks, press **Start** (about a minute, no sound), then **Email Results** (or **Copy Results** if you have no mail app). From the command line: `stem-splitter bench --report report.json`. The report holds hardware and timing only, no user name, computer name or file path. Say whether the Mac was on battery. Details are in `hardware-benchmarks.md` ("How to send a benchmark"). The address the email goes to is a build setting (`BenchmarkReportEmail` in `native/Directory.Build.props`); it is empty in this checkout, so add the address you were given.

## Install the web version

```bash
uv venv --python 3.12
uv pip install --python .venv/bin/python -e ".[dev]"
```

The venv has no pip, so use `uv pip` as above. The torch pin is required: `torch==2.6.0` and `torchaudio==2.6.0` are pinned in `pyproject.toml`. Torch 2.5.1 reports MPS as available and then fails inside Demucs, and `torchaudio` must match `torch` exactly or its import fails. See `benchmark-results.md` for the measurements. The native app's Python engine and the model export use the same venv.

## stem-player (web version)

```bash
stem-player
```

This starts a server on `http://127.0.0.1:8377` and opens it in your browser.

| Flag | Default | Purpose |
|------|---------|---------|
| `--port` | `8377` | Port to listen on |
| `--host` | `127.0.0.1` | Bind address. Keep it on localhost: there is no authentication |
| `--model` | `htdemucs` | Model to separate with |
| `--cache-dir` | see below | Stem cache folder |
| `--no-browser` | off | Do not open a browser window |
| `--fake` | off | Use an instant fake separator (for UI work, not real audio) |
| `--fake-delay` | `0` | Seconds per chunk when `--fake` is set |

Separation runs about 25x realtime end to end on the Mac Studio M3 Ultra. The model alone runs about 51x (see `benchmark-results.md`).

### Keyboard shortcuts

| Key | Action |
|-----|--------|
| `Space` | Play or pause |
| `←` / `→` | Seek 5 seconds |
| `1` to `4` | Mute a stem strip (one key per stem) |
| `Shift` + `1` to `4` | Solo a stem strip |
| `0` | Clear all mutes and solos |
| `L` | Open or close the library |
| `Esc` | Close the library or a dialog |

Double-click a fader to reset it to 0 dB. Mixer settings are remembered globally, so a muted bass stays muted from song to song.

### Cache

- Location: `~/Library/Caches/stem-splitter/`. Override with the `STEM_CACHE_DIR` environment variable or `--cache-dir`.
- Size cap: 20 GB, least recently used tracks removed first.
- Stems are stored as int16, about 170 MB per four-minute track.
- Tracks are identified by a SHA-256 of the file bytes plus the model name, so dropping the same file again is an instant cache hit.

## stem-split

```bash
# Split a song into stems (default model htdemucs_ft)
stem-split song.wav

# Output as MP3
stem-split song.wav --mp3

# Use a different model
stem-split song.wav -m htdemucs

# Custom output directory
stem-split song.wav -o my_stems/

# List available models
stem-split --list-models
```

Output goes to `output/<filename>/` by default, with one file per stem.

## Supported formats

Any format `ffmpeg` can read is accepted by both tools. The browser file picker and drop zone accept MP3, WAV, FLAC, M4A, AAC, AIFF, OGG and Opus. Audio is decoded to stereo 44.1 kHz; multichannel files are downmixed by ffmpeg.

## Models

| Model | Description |
|-------|-------------|
| `htdemucs_ft` | Fine-tuned Hybrid Transformer (best quality, slower). `stem-split` default |
| `htdemucs` | Hybrid Transformer (good quality, faster). `stem-player` default |
| `htdemucs_6s` | 6-stem variant (adds piano + guitar stems) |
| `mdx_extra` | MDX-Net (good alternative) |

Models download automatically on first use (about 80 MB each). The player is data-driven, so `htdemucs_6s` runs there too, though its UI is unpolished. `htdemucs_ft` and `mdx_extra` are accepted by `--model` but not yet tested with the player's chunked engine.

## Device and torch

The model runs on MPS when torch is 2.6.0 or newer and MPS is available, otherwise on CPU. CPU separates `htdemucs` at about 3.3x realtime, so it is only useful for batch work.

## Development

Three test lanes for the native solution, run through one script (`native/gate.sh`):

```bash
native/gate.sh fast       # every merge: shims, build with warnings as errors, all tests not tagged Slow or Hardware,
                          # win-x64, linux-x64 and osx-x64 cross-builds, plus the Python and JS fast lane. About 30 s.
native/gate.sh slow       # real model, the Python sidecar, real ffmpeg fixtures, wall-clock assertions (about 16 minutes)
native/gate.sh hardware   # plays audio through the speakers and opens devices; needs the app's permissions
```

The hardware lane plays sound through `afplay`, so mute the output first. The Python and JS fast lane alone, for the web version, runs in about 20 seconds with no model download:

```bash
.venv/bin/pytest && node --test tests/js/*.test.js
.venv/bin/pytest -m slow      # real model on MPS, uses test-tracks/ if present
```

Node 22 rejects a bare directory argument, so pass the test files with the glob as shown. The `test-tracks/` folder is gitignored; put your own songs there for the slow lanes.

Where the code goes, the contracts and the engine decision are in `CLAUDE.md`. To build another product on the same core, read `native-foundation-blueprint.md`. Third-party packages and their licenses are in `THIRD-PARTY-NOTICES.md`; the Demucs weights are research-use only and are neither bundled nor distributed.

## License

MIT
