# Benchmark Results (M1)

Measured 2026-12-01 on the Mac Studio (Apple M3 Ultra, 512 GB, 24 torch CPU threads), demucs 4.0.1, Python 3.12.13, using `scripts/benchmark.py`.

## Recommendation

| Setting | Value |
|---|---|
| Device | **MPS** |
| Torch version | **Pin `torch==2.6.0`** (and `torchaudio==2.6.0`, see below). 2.5.1 does not work on MPS. |
| `PYTORCH_ENABLE_MPS_FALLBACK` | **Not needed** (identical speed with it on or off) |
| Player default model | `htdemucs` (4 stems; native segment 7.8 s) |
| Chunk length | **10 s** |
| Context margin | **0.5 s each side** (1 s is a safe fallback if M2's seam test wants more context) |

**Gate: passed.** `htdemucs` on MPS with torch 2.6.0 runs the whole file at 51x realtime (gate: 3x) and returns a warm 10 s chunk in 0.35 s (gate: 3 s); the cold first chunk is 1.4 s. `htdemucs_ft` also passes on MPS (12.5x, 1.4 s warm), so FU1's alternative is open if the owner wants it; the plan's answer to FU1 is to keep `htdemucs`.

## Setup notes

- Input: the owner's real songs in `test-tracks/` (`1.m4a`, `2.m4a`, `3.m4a`). Every measurement below used `1.m4a` only (339 s, about 5 min 39 s). The other two were not used.
- Decode: `ffmpeg` to float32 stereo 44.1 kHz. Whole-track mean/std normalization, as in the CLI. `apply_model(split=True, overlap=0.25, shifts=0)` under `torch.inference_mode()`. Note `shifts=0`: the old CLI used the library default of 1, which roughly doubles the cost.
- "Chunk" timings are a 10 s chunk fed with 1 s of context each side (12 s of audio), at 30 s into the track (cold) and five later positions (warm, median). A cold chunk is the first separation after the model loads. Weights were already downloaded; download time is excluded.
- Peak memory is max resident set size. On MPS, model and activations also live in Metal buffers; `driver_allocated_memory` is shown for that.
- The machine was not otherwise idle (load average around 3 to 4 from other work), so treat CPU numbers as slightly pessimistic.

Environment check: `.venv` Python 3.12.13, demucs 4.0.1, torch 2.5.1, `torch.backends.mps.is_available()` True, `ffmpeg` at `/usr/local/bin/ffmpeg`. All as recorded in the plan. `.python-version` was `3.11` and is now `3.12.13`.

## Does Demucs run on MPS? (FU8)

| Torch | `PYTORCH_ENABLE_MPS_FALLBACK` | Result with real pretrained `htdemucs` (also `htdemucs_ft`, `htdemucs_6s`) |
|---|---|---|
| 2.5.1 (repo `.venv`) | 0 or 1 | **Fails** in the first conv: `NotImplementedError: Output channels > 65536 not supported at the MPS device.` The fallback flag does not help. Confirms the plan's quick test with real weights. |
| 2.6.0 | 0 and 1 | Works |
| 2.8.0 | 0 and 1 | Works |
| 2.10.0 | 0 and 1 | Works |
| 2.15.0 (newest at test time) | 0 and 1 | Works |

Newer torch was tested in scratch venvs under `/private/tmp/stem-splitter-torch-scratch/`, with demucs 4.0.1 so results transfer. The repo `.venv` and `pyproject.toml` were not changed. 2.6.0 is the first working release, so it is the smallest jump from 2.5.1.

**Gotcha for M2:** `torchaudio` is a transitive dependency of demucs and must match torch. With torch 2.6.0 or 2.8.0 and an unpinned (newest) torchaudio, `import torchaudio` fails with an undefined-symbol load error. Pin both together (`torch==2.6.0`, `torchaudio==2.6.0`) or the reinstall will break the venv.

Correctness: MPS output matches CPU output closely (SNR of MPS against CPU, 12 s excerpt, `htdemucs`: drums 113 dB, bass 125 dB, other 117 dB, vocals 125 dB), so MPS is numerically safe.

Torch version comparison, `htdemucs` on MPS, no fallback:

| Torch | Cold chunk | Warm chunk | Whole file | Realtime factor |
|---|---|---|---|---|
| 2.6.0 | 1.32 s | 0.35 s | 6.7 s | 50.7x |
| 2.8.0 | 0.92 s | 0.45 s | 8.7 s | 38.9x |
| 2.10.0 | 0.97 s | 0.48 s | 9.3 s | 36.5x |
| 2.15.0 | 0.53 s | 0.37 s | 7.1 s | 47.9x |

2.6.0 is as fast as anything newer for warm work, so there is no reason to go further.

## Main results (`1.m4a`, 339 s)

Realtime factor is audio seconds per wall second. MPS rows use torch 2.6.0 without the fallback flag; CPU rows use torch 2.5.1.

| Model | Device | Load | Cold chunk | Warm chunk | Whole file | Realtime | Peak RSS (after file) |
|---|---|---|---|---|---|---|---|
| `htdemucs` | MPS | 0.28 s | 1.40 s | 0.35 s | 6.6 s | **51.0x** | 2551 MB (+2471 MB Metal) |
| `htdemucs_ft` | MPS | 1.04 s | 2.41 s | 1.40 s | 27.1 s | 12.5x | 2701 MB (+3687 MB Metal) |
| `htdemucs_6s` | MPS | 0.25 s | 2.15 s | 0.40 s | 7.6 s | 44.8x | 3069 MB (+2423 MB Metal) |
| `htdemucs` | CPU | 0.14 s | 5.85 s | 5.38 s | 102.6 s | 3.31x | 3148 MB |
| `htdemucs_ft` | CPU | 0.55 s | 22.08 s | 21.57 s | 414.0 s | 0.82x | 3869 MB |
| `htdemucs_6s` | CPU | 0.10 s | 5.83 s | 5.34 s | 104.7 s | 3.24x | 3744 MB |

- MPS beats CPU on every model: about 15x faster on realtime factor and about 15x faster on the warm chunk (0.35 s vs 5.4 s for `htdemucs`).
- **CPU alone does not pass the gate** for `htdemucs`: 3.3x realtime is marginal, and the warm chunk takes 5.4 s against the 3 s limit. The plan's earlier "about 5x realtime on CPU" estimate did not hold with real weights. CPU is a viable fallback for batch work only.
- `htdemucs_ft` is a bag of four models (`num_submodels` 4): about 4x the cost of `htdemucs`, as the plan assumed.
- `PYTORCH_ENABLE_MPS_FALLBACK=1` on torch 2.6.0, `htdemucs`: cold 1.37 s, warm 0.35 s, whole file 6.6 s (51.0x). Same as without. Not needed.
- Native segment length of every model tested: **7.8 s** (39/5 s). Demucs windows it internally with 25 percent overlap, so the window stride is 5.85 s.
- Cold start on MPS is a one-off cost of roughly 1 to 2 s (kernel compilation). Warm up with one dummy pass at load (M2 already plans this).

## Chunk length and context margin sweep

Device and model: MPS, torch 2.6.0, `htdemucs`. Median time to separate one chunk, over four chunks per cell. Overhead is relative to the same chunk length with no margin.

| Chunk | Margin | Audio fed | Median | Realtime | Overhead |
|---|---|---|---|---|---|
| 5 s | 0 | 5 s | 0.12 s | 41.3x | 0 |
| 5 s | 0.5 s | 6 s | 0.24 s | 21.2x | +94% |
| 5 s | 1 s | 7 s | 0.24 s | 21.2x | +95% |
| 5 s | 2 s | 9 s | 0.23 s | 21.5x | +93% |
| 10 s | 0 | 10 s | 0.23 s | 42.7x | 0 |
| 10 s | 0.5 s | 11 s | 0.24 s | 42.5x | +1% |
| 10 s | 1 s | 12 s | 0.35 s | 28.5x | +50% |
| 10 s | 2 s | 14 s | 0.34 s | 29.1x | +47% |
| 20 s | 0 | 20 s | 0.47 s | 42.5x | 0 |
| 20 s | 0.5 s | 21 s | 0.47 s | 42.9x | -1% |
| 20 s | 1 s | 22 s | 0.46 s | 43.1x | -1% |
| 20 s | 2 s | 24 s | 0.57 s | 34.8x | +22% |

Cost moves in steps, not smoothly, because Demucs processes the input in 7.8 s windows at a 5.85 s stride, so cost follows `ceil(audio fed / 5.85)` windows. 11 s and 12 s of audio sit on either side of the step at 11.7 s. That is why a 0.5 s margin on a 10 s chunk is almost free and a 1 s margin costs a third window.

Agreement with a whole-file separation (SNR in dB, mean of four stems, over a 60 to 120 s span; higher means chunked output is closer to the whole-file result; this is a guide, not M2's seam test):

| Chunk | Margin 0 | 0.5 s | 1 s | 2 s |
|---|---|---|---|---|
| 5 s | 16.1 | 18.3 | 19.0 | 19.5 |
| 10 s | 18.4 | 19.5 | 19.6 | 19.7 |
| 20 s | 18.9 | 19.7 | 19.6 | 19.9 |

Context helps most from 0 to 0.5 s (about 1 dB at 10 s); beyond 0.5 s the gain is 0.1 to 0.2 dB. Windows of 5 s are clearly worse and twice as costly, so go no shorter than 10 s. 20 s chunks are efficient but delay the first playable audio.

`htdemucs_ft` shows the same step pattern (10 s with 0.5 s margin: 0.94 s, 10.6x; with 1 s margin: 1.41 s, 7.1x; 20 s with 1 s margin: 1.87 s, 10.7x), so the chunk recommendation holds for it too.

## Conclusions and recommended setup

- **Device:** MPS. It works with torch 2.6.0 or newer, and beats CPU by about 15x on both realtime factor and warm first chunk.
- **Torch:** pin `torch==2.6.0` and `torchaudio==2.6.0` together. 2.5.1 cannot run Demucs on MPS, with or without the fallback flag.
- **Fallback flag:** not needed. M2 should not set `PYTORCH_ENABLE_MPS_FALLBACK`.
- **Chunk length:** 10 s. Fast, a full-sized unit for the scheduler, first audio after about 0.4 s of compute.
- **Context margin:** 0.5 s each side. Costs about 1 percent over no margin and recovers most of the agreement with whole-file output. Fall back to 1 s (0.35 s per chunk, still 28x realtime) if M2's seam measurements need more context.
- **Player default model:** `htdemucs`.
- **Headroom:** `htdemucs_ft` (12.5x, 1.4 s warm chunk) meets the FU1 criteria on this setup if a "high quality" option is wanted later. `htdemucs_6s` costs only about 15 percent more than `htdemucs` on MPS.
- **`get_device` (M2):** return `mps` when the device is available and torch is at least 2.6, otherwise `cpu`. A plain `torch.backends.mps.is_available()` check is not enough; on 2.5.1 it reports True and then fails.

Reproduce with the pinned torch in a venv, from the repo root:

```text
python scripts/benchmark.py --model htdemucs --device mps            # profile
python scripts/benchmark.py --model htdemucs --device mps --sweep    # chunk x margin timing
python scripts/benchmark.py --model htdemucs --device mps --quality  # chunked vs whole-file SNR
```
