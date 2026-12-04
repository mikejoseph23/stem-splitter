# Worker Summary: M2 Streaming Engine

**Status:** Completed

Commits: `a9dfa8b` (audio I/O, ChunkPlan, protocol, FakeSeparator: early commit for M3), `d434cf8` (torch pin), `e8628b9` (Demucs seams, CLI rebuild, tests, seam report).

## Work completed

- [x] `audio.decode`: ffmpeg to float32 `[2, N]` at 44.1 kHz. Mono is duplicated at full level (ffmpeg's own upmix drops 3 dB, so mono uses an explicit pan, found via ffprobe). Surround is downmixed by ffmpeg. Errors: `FileNotFoundError`, `FFmpegNotFoundError`, `AudioDecodeError` (both subclass `AudioError`).
- [x] `audio.encode_wav` (float32 WAV, same format as before) and `audio.encode_mp3` (ffmpeg libmp3lame, 320k). `lameenc` import removed.
- [x] `ChunkPlan`: bounds, short final chunk, track shorter than one chunk, empty track, `for_track()`, `chunk_at(sample)` for seeks.
- [x] `DemucsSeparator`: loads once, device from `get_device()` (MPS), no MPS fallback flag, `torch.inference_mode()`, warm-up pass at load (first chunk 1.39 s cold, 0.36 s with warm-up).
- [x] `prepare(wav)`: whole-track mean and unbiased std of the mono mix, as in the old CLI. Silent track gets std 1 rather than NaN.
- [x] `separate_chunk`: stateless, order-independent (chunk 7 first equals chunk 7 last, bit-identical, on all three songs).
- [x] Seam quality on all three `test-tracks/` songs: the 0.5 s margin **failed** (bass seam steps 7 to 15x), so a crossfade was added. Now bit-identical to the whole-file pass. Details below and in `seam-quality.md`.
- [x] `FakeSeparator`: stems are `input / S` (0.25 for four), optional `delay` per chunk, `name="fake"` by default.
- [x] `cli.py` rebuilt on the engine. Same flags and output layout, any ffmpeg-readable input, `get_device`/`MODELS`/`DEFAULT_MODEL` still importable. CLI keeps `shifts=1` and `htdemucs_ft` default.
- [x] `numpy` declared in `pyproject.toml`.
- [x] `torch==2.6.0` and `torchaudio==2.6.0` pinned. Venv reinstalled with `uv pip install -e ".[dev]"` (the venv has no pip). `torch.__version__` is 2.6.0.
- [x] Existing tests green. `test_mps_on_apple_silicon` unchanged (MPS was chosen); added a test that torch 2.5.1 does not pick MPS.

## Seam results

| | SNR vs whole file | Seam ratio (bass, worst stem) | Cost per 10 s chunk |
|---|---|---|---|
| 0.5 s margin | 15 to 24 dB per stem | 7.2 / 8.7 / 15.4 (limit 1.5) | 0.24 s |
| 1 s margin (song 1) | 18 to 21 dB | 5.2 | 0.35 s |
| **Crossfade (shipped)** | **identical (inf)** | same as the reference | 0.34 to 0.36 s |

How the crossfade works: Demucs already splits a file into 7.8 s windows at a 5.85 s stride and blends them with triangular weights. Each chunk now runs only the windows that touch it, on that grid fixed from sample 0 of the track, and blends them with the same weights. Neighbouring chunks compute the shared windows identically, so seams vanish. Output shape is unchanged. `seam="margin"` remains available.

## Files modified

- `/Users/michaeljosephwork/git/stem-splitter/stem_splitter/audio.py` (new)
- `/Users/michaeljosephwork/git/stem-splitter/stem_splitter/engine.py` (new)
- `/Users/michaeljosephwork/git/stem-splitter/stem_splitter/cli.py`
- `/Users/michaeljosephwork/git/stem-splitter/pyproject.toml`
- `/Users/michaeljosephwork/git/stem-splitter/tests/conftest.py`, `tests/test_cli.py`, `tests/test_audio.py` (new), `tests/test_engine.py` (new)
- `/Users/michaeljosephwork/git/stem-splitter/scripts/seam_quality.py` (new, not in my listed files; it is the reproducible seam measurement)
- `/Users/michaeljosephwork/git/stem-splitter/seam-quality.md` (new)

## Test status

- Fast lane `.venv/bin/pytest`: 113 passed in 3.5 s (includes M3's tests).
- Slow lane `.venv/bin/pytest -m slow`: 12 passed in 28 s (real htdemucs on MPS: chunks equal whole file, order independence, short tracks, denormalization, margin trimming, fresh-process warm-up under 1 s, CLI WAV/MP3/mono/m4a).
- Manual: `stem-split` on a 15 s m4a clip with `--mp3` on MPS wrote four 15.0 s MP3s.

## Issues or blockers

- The plan's literal seam criterion (seam median within 1.5x of the track's non-seam median) also fails on the whole-file reference at the same positions (song 2 drums 1.78, other 2.04). It measures the music as much as the seams. The script reports the literal result and passes a mode when it stays within 1.5x of the reference. Crossfade is identical to the reference, so the point is moot for the shipped mode.
- Songs 1 and 2 in `test-tracks/` are 4-channel (quad) AAC. ffmpeg downmixes them; M1 did the same.

## Notes for orchestrator

- **Contract additions (no changes to existing signatures):** `PreparedTrack` is a frozen dataclass `(mix, mean, std)` with `num_samples`. `Separator` is `runtime_checkable`. Extras: `ChunkPlan.for_track(num_samples, chunk_seconds=10.0)`, `ChunkPlan.chunk_at(sample)`, `DemucsSeparator.separate_whole(track, progress, shifts)`, `engine.get_device()`, constants `PLAYER_MODEL`, `DEFAULT_CHUNK_SECONDS`, `DEMUCS_SOURCES`.
- `DemucsSeparator(...)` takes about 0.6 to 0.8 s to construct (load plus warm-up). M5 should build it once at startup. It is not thread-safe, so keep the single job-manager worker.
- `DemucsSeparator` in crossfade mode rejects `shifts != 0` (random shifts are not repeatable across chunks).
- `FakeSeparator().name` is `"fake"`, so fake runs never share cache keys with real `htdemucs` output.
- Decode errors to surface in the API (M5): `audio.AudioError` and subclasses, plus `FileNotFoundError`.
- Venv reinstalls use `uv pip install --python .venv/bin/python -e ".[dev]"`; `.venv/bin/pip` does not exist.

## Review Materials

- `/Users/michaeljosephwork/git/stem-splitter/seam-quality.md`
- `/Users/michaeljosephwork/git/stem-splitter/stem_splitter/engine.py` (`DemucsSeparator._grid_chunk` and `_grid_one` are the crossfade)
- Rerun: `.venv/bin/python scripts/seam_quality.py test-tracks/1.m4a` from the repo root (about 30 s)

## Start and end time

2026-12-01 12:28 to 2026-12-01 12:41
