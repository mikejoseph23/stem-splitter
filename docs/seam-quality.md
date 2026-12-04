# Seam Quality (M2)

Measured 2026-12-01 on the Mac Studio (MPS, torch 2.6.0, `htdemucs`, `shifts=0`) with `scripts/seam_quality.py`, on all three files in `test-tracks/` (339 s, 183 s, 417 s; 10 s chunks, so 34, 19 and 42 chunks). The reference is one whole-file `apply_model` pass.

## Result

**The plain context margin fails, so the engine uses a crossfade.** `DemucsSeparator` now defaults to `seam="crossfade"`. Each chunk runs only the Demucs model windows that touch it, on a window grid fixed for the whole track, and blends them with Demucs' own triangular crossfade weights. Neighbouring chunks compute their shared windows the same way, so **the reassembled track is bit-identical to the whole-file pass on all three songs** (SNR infinite, `np.array_equal` true). It stays stateless and order-independent, and the contract's output shape is unchanged.

Cost: 0.34 to 0.36 s per warm 10 s chunk (about 28x realtime), against 0.24 s for the 0.5 s margin alone. The first chunk after load is 0.36 s warm against 1.39 s with no warm-up.

## Numbers

Columns:

- **SNR** is per stem, against the whole-file reference.
- **ratio** is the median step `|x[i+1] - x[i]|` at seams over the median step at all non-seam positions (the plan's criterion, limit 1.5x).
- **local** is each seam step over the median step within 50 ms around it, then the median over seams.
- **ref** is the same statistic for the whole-file reference at the same positions.

Song 1 (339 s):

| Mode | Stem | SNR dB | ratio | ref ratio | local | ref local |
|---|---|---|---|---|---|---|
| margin 0.5 s | drums | 18.1 | 1.41 | 0.86 | 1.34 | 0.93 |
| margin 0.5 s | bass | 20.5 | **7.18** | 0.71 | **8.31** | 0.94 |
| margin 0.5 s | other | 17.4 | **2.36** | 1.26 | **2.70** | 1.18 |
| margin 0.5 s | vocals | 18.4 | 1.10 | 1.53 | **1.92** | 1.38 |
| crossfade | all four | inf | 0.86 / 0.71 / 1.26 / 1.53 | same | 0.93 / 0.94 / 1.18 / 1.38 | same |

Songs 2 and 3, margin 0.5 s, bass: ratio 8.72 and 15.41, local 4.37 and 13.46. Crossfade is identical to the reference on both.

A 1 s margin on song 1 still fails (bass ratio 5.22, local 4.96) and costs as much as the crossfade (0.35 s per chunk).

## About the 1.5x criterion

Taken literally (seam median over track median), the criterion also fails on the **whole-file reference itself** at the same positions: song 1 vocals 1.53, song 2 drums 1.78 and other 2.04. With 20 to 40 seams it samples the music's loudness at those points as much as the seams. The script therefore reports the literal result and passes a mode when both ratios stay within 1.5x of the reference's ratios. Crossfade passes that on every stem of every song (it equals the reference). Margin fails it on every song.

## Reproduce

```text
.venv/bin/python scripts/seam_quality.py                     # first file in test-tracks/, both modes
.venv/bin/python scripts/seam_quality.py test-tracks/2.m4a --modes margin --margin 1.0
```
