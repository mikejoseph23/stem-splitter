# Resampler golden files

Test signals and `ffmpeg`'s resampling of them, for checking the streaming resampler (`native/src/StemSplitter.Core/Dsp/Resampler.cs`, used by the live pipeline to bring a capture device's rate to 44.1 kHz). A Swift port checks its resampler against the same files.

## Files

- `cases.json`: one entry per case: `name`, `input_rate`, `output_rate`, `channels`, `input_frames`, `output_frames`, `band_hz` and `min_snr_db`, plus the `ffmpeg` version and filter used.
- `<name>.in.f32`: the input signal. `<name>.ffmpeg.f32`: `ffmpeg`'s output. Raw little-endian float32, interleaved frames, no header.

Signals are 0.3 s long: `sweep` is a mono exponential sine sweep from 20 Hz; `noise` is stereo pink-ish noise with a few harmonic tones. Both stop at 20 kHz or at 85 percent of the lower Nyquist frequency, whichever is lower. Rates: 48000, 96000 and 32000 to 44100, and 44100 to 48000.

## The check

Run the whole input through the resampler (any block size), then compare with the `ffmpeg` output: same frame count, and an SNR of `min_snr_db` (70 dB) or better below `band_hz` (18 kHz, or the signals' top frequency for 32 kHz). The SNR is measured on the middle 96 percent of the signal, Hann-windowed, from FFT bins at or below the band edge, per channel; the worst channel counts. `ffmpeg` and the resampler are both zero phase (output frame `k` is the signal at input time `k * in / out`), so no alignment search is needed.

Measured on 2026-12-01: 81.6 dB (32 kHz noise) to 103.5 dB (32 kHz sweep).

## Regenerate

```bash
.venv/bin/python -I scripts/make_golden_resampler.py            # rewrite this folder (needs ffmpeg)
.venv/bin/python -I scripts/make_golden_resampler.py --check    # regenerate in a temp folder and compare
```

The noise is seeded, so the output is reproducible with the same `ffmpeg` build. A different `ffmpeg` version may change the reference files slightly; the check's margin is wide.
