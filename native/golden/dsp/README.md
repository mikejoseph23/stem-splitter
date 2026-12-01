# Spectral golden vectors

HTDemucs' spectrogram and its inverse, computed by demucs 4.0.1 itself (`HTDemucs._spec`, `_magnitude`, `_mask` and `_ispec`, on the CPU in float32), for checking a port: `DemucsSpectral` in `StemSplitter.Core/Dsp/` and the Accelerate code in `native/shim/stemmodel-mac/`.

```bash
.venv/bin/python scripts/make_golden.py --spectral
```

The model is not needed (the functions only read `nfft`, `hop_length`, `cac` and `wiener_iters`), and the signals are fixed formulas, so the files are reproducible up to torch's FFT. About 2.7 MB, committed.

## Files

`spectral.json` lists the cases. Every `.f32` file is raw little-endian float32 in C order.

| Key | Shape | Meaning |
|---|---|---|
| `mix` | [2, L] | planar stereo window of `segment_samples` samples |
| `spec` | [4, 2048, frames] | `_magnitude(_spec(mix))`: channel `2c` real, `2c + 1` imaginary of audio channel `c`; `frames = ceil(L / 1024)` |
| `ispec_input` | [S, 4, 2048, frames] | a spectrogram per source in the same layout (the network's `spec_out`) |
| `ispec` | [S, 2, L] | `_ispec(_mask(ispec_input), L)` |

Cases: `short` (L = 9000, one block of frames in the C# code), `blocks` (L = 33000, 33 frames: three blocks, so the overlap-add between blocks is exercised) and `noise` (two sources of hash noise, with a non-zero imaginary DC part that the inverse must ignore). The first two use their own `spec` as the inverse's input.

## Tolerance

Both ports compute in double precision; torch computes in float32. The largest difference seen is 2.4e-7 of the peak magnitude; the tests allow 2e-6 of the peak.
