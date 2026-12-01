# CLAUDE.md

## Project Overview

Audio stem splitter app using Demucs (Meta) for music source separation.
Runs locally on Mac Studio M3 Ultra with MPS (Metal) acceleration.

Two entry points share one engine: `stem-split` (CLI, whole-file, writes one file per stem) and `stem-player` (local FastAPI server plus a browser UI that plays stems while they separate).

## Tech Stack

- Python 3.11+ (venv uses 3.12, see `.python-version`)
- Demucs for stem separation
- PyTorch 2.6.0 with MPS backend (Apple Silicon); `torch==2.6.0` and `torchaudio==2.6.0` are pinned together. Torch 2.5.1 fails on MPS.
- ffmpeg (and ffprobe) for decode and tags, `brew install ffmpeg`
- FastAPI and uvicorn for the player server; vanilla ES modules for the UI (no build step, no npm dependencies)

## Commands

- Install: `uv pip install --python .venv/bin/python -e ".[dev]"` (the venv has no pip)
- Split: `stem-split <input_file> [--output-dir output/] [--model htdemucs_ft]`
- Player: `stem-player [--port 8377] [--host 127.0.0.1] [--model htdemucs] [--cache-dir DIR] [--fake] [--fake-delay S] [--no-browser]`
- Fast tests: `.venv/bin/pytest && node --test tests/js/*.test.js` (Node 22 rejects a bare directory)
- Slow tests (real model on MPS): `.venv/bin/pytest -m slow`
- Benchmarks: `python scripts/benchmark.py --model htdemucs --device mps` (see `benchmark-results.md`)

## Module Layout

- `stem_splitter/audio.py`: ffmpeg/ffprobe I/O, decode to float32 stereo 44.1 kHz, tags and track labels
- `stem_splitter/engine.py`: `ChunkPlan`, Demucs separators, device selection (`get_device`, MPS needs torch 2.6+)
- `stem_splitter/cache.py`: on-disk stem cache, int16 memmap per track, 20 GB LRU cap
- `stem_splitter/jobs.py`: job manager (one worker) that separates tracks chunk by chunk, with seek priority
- `stem_splitter/server.py`: FastAPI app and `stem-player` entry point
- `stem_splitter/cli.py`: `stem-split` entry point
- `stem_splitter/web/`: player UI (`app.js`, `player.js`, `api.js`, `mixer-logic.js`); `?mock=1` runs on mock data
- `scripts/benchmark.py`, `scripts/seam_quality.py`: measurement tools
- `tests/`: Python tests; `tests/js/`: node tests for the UI logic

## Device

- Demucs runs on MPS on Apple Silicon with torch 2.6.0. CPU is the fallback and is too slow for the player (about 3.3x realtime for `htdemucs`).
- `PYTORCH_ENABLE_MPS_FALLBACK` is not needed.

## Markdown Formatting Guidelines

- Always add a blank line after headings
- Escape dollar signs with backslash (`\$`) to prevent LaTeX math rendering
- Add blank lines before and after lists and code blocks
