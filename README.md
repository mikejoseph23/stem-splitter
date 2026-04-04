# Stem Splitter

Split audio files into individual stems (vocals, drums, bass, other) using [Demucs](https://github.com/facebookresearch/demucs) by Meta.

Runs locally with MPS (Metal) acceleration on Apple Silicon.

## Install

```bash
pip install -e .
```

Or with [uv](https://docs.astral.sh/uv/):

```bash
uv venv --python 3.12
source .venv/bin/activate
uv pip install -e .
```

## Usage

```bash
# Split a song into stems (drums, bass, vocals, other)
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

Output is saved to `output/<filename>/` by default, with one file per stem.

## Models

| Model | Description |
|-------|-------------|
| `htdemucs_ft` | Fine-tuned Hybrid Transformer (best quality, slower) **default** |
| `htdemucs` | Hybrid Transformer (good quality, faster) |
| `htdemucs_6s` | 6-stem variant (adds piano + guitar stems) |
| `mdx_extra` | MDX-Net (good alternative) |

Models are downloaded automatically on first use (~80MB each).

## Development

```bash
# Install with dev dependencies
uv pip install -e ".[dev]"

# Run fast tests (no model download needed)
pytest

# Run integration tests (downloads model on first run)
pytest -m slow
```

## License

MIT
