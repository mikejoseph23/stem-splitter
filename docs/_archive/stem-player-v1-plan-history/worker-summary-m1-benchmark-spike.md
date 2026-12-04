# Worker Summary: M1 Benchmark Spike

**Status:** Completed. Gate passed (MPS, `htdemucs`: 51x realtime, 0.35 s warm chunk).

Commit: `d75ebaf` on `develop` (not pushed).

## Recommendation

- Device: MPS
- Torch pin: `torch==2.6.0` plus `torchaudio==2.6.0` (2.5.1 fails on MPS; torchaudio must match torch or `import torchaudio` breaks)
- Chunk length: 10 s
- Context margin: 0.5 s each side (1 s is the fallback if M2's seam test wants more)
- Player default model: `htdemucs`
- `PYTORCH_ENABLE_MPS_FALLBACK=1`: not needed (same speed on or off, and it does not fix 2.5.1)

## Work completed

- [x] Environment confirmed: Python 3.12.13, demucs 4.0.1, torch 2.5.1, MPS available, ffmpeg at `/usr/local/bin/ffmpeg`.
- [x] `.python-version` changed from `3.11` to `3.12.13` to match the venv.
- [x] `test-tracks/` added to `.gitignore` (folder already existed with `1.m4a`, `2.m4a`, `3.m4a`). All measurements used `1.m4a` (339 s) only; no synthetic fallback needed.
- [x] Weights for `htdemucs`, `htdemucs_ft`, `htdemucs_6s` downloaded to `~/.cache/torch/hub/checkpoints/` before timing.
- [x] `scripts/benchmark.py` written: one (model, device) per process, `--device cpu|mps`, input defaults to first file in `test-tracks/` else 4 minute synthetic. Modes: profile (default), `--sweep`, `--quality`.
- [x] MPS check with real weights: torch 2.5.1 fails with `NotImplementedError: Output channels > 65536` with and without the fallback flag (all three models). Torch 2.6.0, 2.8.0, 2.10.0 and 2.15.0 (scratch venvs in `/private/tmp/stem-splitter-torch-scratch/`, demucs 4.0.1) all work, with and without the flag. MPS output matches CPU (SNR 113 to 125 dB).
- [x] Per model and device: load, cold and warm 10 s chunk, whole file, realtime factor, peak RSS, all in `benchmark-results.md`. CPU on torch 2.5.1; MPS on torch 2.6.0.
- [x] Native segment length 7.8 s for all three models. Fallback flag not needed.
- [x] Chunk length (5, 10, 20 s) by margin (0, 0.5, 1, 2 s) sweep on MPS, with cost overhead, plus a chunked-vs-whole-file SNR table.
- [x] `benchmark-results.md` written, ending with the recommendation.
- [x] Gate checked and passed.

## Files modified

- `.gitignore` (added `test-tracks/`)
- `.python-version` (`3.12.13`)
- `scripts/benchmark.py` (new)
- `benchmark-results.md` (new)

The repo `.venv` and `pyproject.toml` were not touched.

## Test status

`.venv/bin/pytest`: 8 passed, 3 deselected (slow lane), before commit.

## Issues or blockers

None blocking. Two surprises:

- CPU is slower than the plan assumed: `htdemucs` 3.3x realtime and 5.4 s per warm chunk (plan said about 5x). CPU alone would not pass the gate, so MPS on torch 2.6.0 is required, not optional.
- Machine was not idle (load average 3 to 4), so CPU numbers may be slightly pessimistic. MPS runs were repeatable (0.34 to 0.36 s warm across several runs).

## Notes for orchestrator

- **M2 must pin both `torch==2.6.0` and `torchaudio==2.6.0`** in `pyproject.toml` and reinstall. torchaudio is only a transitive demucs dependency but must match; an unpinned newer torchaudio failed to import against torch 2.6.0 and 2.8.0. numpy was not pinned in the repo venv test; M2 adds it as planned.
- **`get_device` (M2):** do not rely on `torch.backends.mps.is_available()` alone. On 2.5.1 it is True and Demucs then fails. With the pin it is safe to return `mps` when available, else `cpu`.
- **M2 `DemucsSeparator`:** do not set `PYTORCH_ENABLE_MPS_FALLBACK`. Warm up with a dummy pass; cold first chunk is 1.4 s (`htdemucs`), 2.4 s (`htdemucs_ft`), warm is 0.35 s and 1.4 s.
- Chunk cost moves in steps: Demucs windows are 7.8 s at a 5.85 s stride, so cost is `ceil(fed / 5.85)` windows. 10 s plus 0.5 s margin each side (11 s fed) is 2 windows; 1 s margin (12 s fed) is 3 windows (+50%, still 0.35 s). Keep this in mind if the margin or chunk length changes.
- Benchmarks used `shifts=0`. The old CLI used the library default (1), which is about twice as slow. M2 should pick shifts deliberately for the player (0 recommended) and keep the CLI's behavior as is.
- FU1: `htdemucs_ft` also passes the gate on MPS (12.5x, 1.4 s warm chunk). The owner chose `htdemucs`; this just means the alternative is available later.
- No contract change needed.
- `test-tracks/` songs were never staged. `stem-player-v1-plan.md` left unstaged and unedited.

## Review Materials

`/Users/michaeljosephwork/git/stem-splitter/benchmark-results.md`

Raw per-run logs (JSON `RESULT` lines) are in the session scratchpad, not committed.

## Start time and end time

Start: 2026-12-01 12:03
End: 2026-12-01 12:27
