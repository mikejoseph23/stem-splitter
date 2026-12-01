# Stem Splitter

Split audio into stems (drums, bass, other, vocals) using [Demucs](https://github.com/facebookresearch/demucs) by Meta. Two tools share one engine:

- **`stem-player`**: a local browser app for playing along. Drop a track in, playback starts in a few seconds while the rest separates ahead of the playhead, and a mixer lets you mute, solo or turn down any stem.
- **`stem-split`**: the original command-line splitter, writing one file per stem.

Runs locally on Apple Silicon with MPS (Metal) acceleration.

## Requirements

- macOS on Apple Silicon (MPS). Other machines fall back to CPU, which is too slow for the player.
- Python 3.11 or newer (the project's venv uses 3.12).
- `ffmpeg` on your PATH (`brew install ffmpeg`). It also provides `ffprobe`, which the app uses for track tags.

## Install

```bash
uv venv --python 3.12
uv pip install --python .venv/bin/python -e ".[dev]"
```

The venv has no pip, so use `uv pip` as above. The torch pin is required: `torch==2.6.0` and `torchaudio==2.6.0` are pinned in `pyproject.toml`. Torch 2.5.1 reports MPS as available and then fails inside Demucs, and `torchaudio` must match `torch` exactly or its import fails. See `benchmark-results.md` for the measurements.

## stem-player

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

Two test lanes:

```bash
# Fast lane: no model download, runs in about 20 seconds
.venv/bin/pytest && node --test tests/js/*.test.js

# Slow lane: real model on MPS, uses test-tracks/ if present
.venv/bin/pytest -m slow
```

Node 22 rejects a bare directory argument, so pass the test files with the glob as shown.

The `test-tracks/` folder is gitignored. Put your own songs there for the slow lane.

## License

MIT
