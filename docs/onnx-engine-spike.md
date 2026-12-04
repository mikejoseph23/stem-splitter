# ONNX Engine Spike: Windows and Linux (D12)

Measured 2026-12-03. Route 2 of `native-engine-spike.md`: the `htdemucs` network as ONNX (`htdemucs.net.onnx`, 174 MB, the M1 export, SHA-256 `2048d0e7…`), run by ONNX Runtime; the STFT, iSTFT, normalization and window grid in C# (the M1 harness's `Stft.cs` and `Grid.cs`, linked unchanged). Harness: `native/spikes/onnx/Harness`, published self-contained from the Mac (`native/spikes/onnx/publish.sh`), so no machine needed an SDK or an install. Quality is against the M1 Python reference set (`native/spikes/engine/ref`, PyTorch on MPS), the same clips and method as the Core ML gate.

## Decision

**Go for a Windows Avalonia build on DirectML, with the CPU provider as the fallback.** On BEAST's RTX 4070 Ti Super, DirectML passes every item of the M1 gate at Mac Studio speed (52x, warm chunk 0.33 s), repeatable under GPU contention, once one session option is set (`ep.dml.disable_graph_fusion=1`; without it the output is garbage). The CPU provider is repeatable and accurate but slow: 6x on a 16-core desktop, 3x on a 4-core VM. That is enough to split and to play while splitting, but not for live mode on small machines.

**Linux: not now.** Only the CPU provider was measured (WSL on BEAST: 6.2x, the same as Windows). A GPU path on Linux (CUDA, ROCm or ONNX Runtime's WebGPU provider) was not tried.

**Option 3 carries over.** All 533 checkpoint tensors map onto the ONNX file's initializers with the gather-and-multiply regions `TemplateMapping` already describes. A filled template is byte-identical to the export (details below).

| Gate item (M1) | Limit | DirectML, RTX 4070 Ti Super | CPU, Ryzen 9 7950X3D (16 cores) | CPU, DevBox1 (4 vCPU VM) |
|---|---|---|---|---|
| Worst stem, any reference clip | 40 dB | 106.9 dB (vocals, synthetic); real clips 114.8 dB or more | 69.3 dB (other, `2`) | 69.9 dB (vocals, synthetic; only clip run) |
| Repeatable | identical | 0 of 200 alone; 0 of 300 with 2 more sessions in-process and a second process on the GPU | 0 of 40 alone; 0 of 30 with one more session | 0 of 10 |
| Whole-file realtime factor (`1.m4a`, 339 s) | 15x | 52.4x, 52.4x | 6.1x, 6.4x | about 3.1x (estimated from warm chunks) |
| Warm 10 s chunk | 1.0 s | 0.333 s, 0.339 s | 2.87 s, 2.77 s | 5.69 s, 5.57 s |
| Load plus first chunk | 10 s | 1.49 s, 1.47 s (no compile cache exists or is needed) | 3.94 s, 3.77 s | 7.11 s, 6.49 s |
| Pass | | **yes** | quality and repeat yes; speed no | quality and repeat yes; speed no |

Every timing was taken twice. Quality numbers are identical across runs.

## Machines and Software

| Machine | Details | Load during the runs |
|---|---|---|
| BEAST | Windows 11 Pro 10.0.26300, Ryzen 9 7950X3D (16 cores, 32 threads), 64 GB, RTX 4070 Ti Super 16 GB (driver 610.88), Radeon iGPU | Hyper-V host with its VMs running; CPU about 4% idle. GPU: 824 MiB in use by others before each run (LM Studio open with no model loaded), 0% utilization |
| BEAST, WSL2 | Ubuntu 24.04.2, kernel 6.6.87.2, 32 threads and 30 GB visible | as above |
| DevBox1 | Windows 10 Pro 19045, Hyper-V guest on BEAST, 4 vCPU, 8.6 GB (3 GB free), no GPU | normal |

ONNX Runtime 1.24.4 (`Microsoft.ML.OnnxRuntime.DirectML`, which also holds the CPU provider, with `Microsoft.AI.DirectML` 1.15.4) on Windows; 1.32.0 (`Microsoft.ML.OnnxRuntime`) on Linux and for a CPU-only Windows comparison. .NET 10, self-contained `win-x64` and `linux-x64`.

## DirectML

### The fusion bug

With default settings, DirectML returns output that is wrong but repeatable: −98.7 dB against Python on the reference window, values around 10^5 (`spec_out` −80.8 dB and `wave_out` −106.5 dB against the CPU provider, from the harness's `--diff` mode).

| Setting tried | `spec_out` / `wave_out` against the CPU provider |
|---|---|
| defaults | −80.8 / −106.5 dB |
| graph optimizations off (`ORT_DISABLE_ALL`) | −80.6 / −46.0 dB |
| DML provider option `disable_metacommands=true` | −80.8 / −106.5 dB |
| **session option `ep.dml.disable_graph_fusion=1`** | **97.7 / 96.3 dB**, identical on rerun |

So the fault is in DirectML's own graph fusion (ONNX Runtime's graph optimizations stay on at `ORT_ENABLE_ALL`). It was not narrowed down further. Every DirectML number in this document is with fusion off.

### Results

| Run | Load | Cold chunk | Warm chunk | Whole file | Split (STFT / network / iSTFT and add) | Window parity | Peak working set |
|---|---|---|---|---|---|---|---|
| 1 | 0.96 s | 0.526 s | 0.333 s | 6.47 s, 52.37x | 0.26 / 4.46 / 1.47 s | 130.0 dB | 3.4 GB |
| 2 | 0.95 s | 0.523 s | 0.339 s | 6.47 s, 52.44x | 0.26 / 4.44 / 1.47 s | 130.0 dB | 3.4 GB |

Per-stem SNR against the Python reference (dB), the same on every run:

| Clip | drums | bass | other | vocals |
|---|---|---|---|---|
| synthetic, 20 s | 115.9 | 129.7 | 115.1 | 106.9 |
| `1.m4a`, first 60 s | 114.8 | 125.4 | 119.0 | 127.1 |
| `2.m4a`, first 60 s | 120.4 | 123.6 | 115.6 | 123.4 |
| `3.m4a`, first 60 s | 116.6 | 124.9 | 120.3 | 116.0 |

These are within a few dB of the Core ML engine (`native-engine-spike.md`, route 3: 101.7 dB worst, real clips 114.5 dB or more).

**Repeatability.** 0 of 100 repeated windows differed on each of two runs. Then 0 of 300 differed while two more DirectML sessions in the same process ran the network flat out (683 windows) and a separate harness process did too (`--burn`, 859 windows over 150 s). nvidia-smi read 3,383 MiB and 57 to 61% utilization during that run. This is the test that failed ONNX Runtime's Core ML provider on the Mac.

**Memory.** One session's process took the GPU from 824 MiB to 2,266 MiB (about 1.4 GB). The 3.4 GB working set includes about 1 GB of reference audio and result buffers held by the harness.

**Where the time goes.** The network takes 69% of a window and the C# spectral steps 27% (the M1 spike's `Stft.cs`, Release). The product's managed `DemucsSpectral` is faster (9% share on the Mac, Release), so a product build should beat 52x slightly.

**Not measured:** any other GPU. `device_id 1` was not a valid adapter over SSH, and `performance_preference=minimum_power` still ran on the NVIDIA card (same speed), so the Radeon iGPU was never reached. Intel, AMD and integrated GPUs, and their drivers' repeatability, are untested.

## CPU Provider

| Machine | Run | Load | Cold chunk | Warm chunk | Whole file | Split (STFT / network / iSTFT) | Peak working set |
|---|---|---|---|---|---|---|---|
| BEAST, Windows, ORT 1.24.4 | 1 | 0.55 s | 3.40 s | 2.87 s | 55.4 s, 6.12x | 0.26 / 52.8 / 2.0 s | 7.8 GB |
| | 2 | 0.57 s | 3.20 s | 2.77 s | 53.4 s, 6.35x | 0.25 / 50.9 / 1.9 s | 7.8 GB |
| BEAST, Windows, ORT 1.32.0 (CPU-only package) | 1 | 0.63 s | 3.81 s | 2.92 s | 55.4 s, 6.12x | 0.27 / 52.0 / 2.7 s | 6.7 GB |
| BEAST, WSL2 Ubuntu, ORT 1.32.0 | 1 | 1.88 s | 4.42 s | 2.74 s | 54.4 s, 6.23x | 0.37 / 50.1 / 3.3 s | 7.6 GB |
| | 2 | 1.71 s | 4.10 s | 2.90 s | 55.0 s, 6.16x | 0.38 / 50.5 / 3.4 s | 7.4 GB |
| DevBox1, ORT 1.24.4 | 1 | 0.58 s | 6.54 s | 5.69 s | est. 3.08x | | 6.0 GB |
| | 2 | 0.51 s | 5.98 s | 5.57 s | est. 3.15x | | 6.0 GB |
| DevBox1, CPU memory arena off | 1 | 0.57 s | 6.94 s | 6.24 s | est. 2.81x | | 3.8 GB |

- Quality is the same everywhere: window 104.1 dB (104.0 on 1.32), worst stem 69.3 dB, the same as route 2's CPU result on the Mac. This is below DirectML's because the CPU provider computes in a different order than PyTorch on MPS, but well above the 40 dB bar.
- Repeatable: no differing window on any run, including with a second session running.
- Threads barely matter on BEAST (16 threads: 2.84 s warm, 8 threads: 2.92 s, default: 2.77 to 2.87 s). The profile (`D12_PROFILE`) shows no hot spot: `Conv` 16%, `Gemm` 14%, `ConvTranspose` 11%, `InstanceNormalization` 10%, then element-wise operators and transposes, most of them memory-bound.
- For reference, the M3 Ultra ran this route at 12.3x (warm chunk 1.41 s).
- **Live mode:** BEAST's CPU takes about 0.93 s per window, inside the 1.19 s compute budget the iMac's calibration uses (`hardware-benchmarks.md`), so it would keep up. DevBox1's 1.9 s per window would not. Splitting and play-while-split work on both, since both run faster than realtime.
- **Memory:** ONNX Runtime's CPU arena dominates. With the arena off, DevBox1 peaked at 3.8 GB instead of 6.0 GB and ran 10% slower. An 8 GB laptop should run with it off.

## Option 3 (Template Plus Mapping)

`native/spikes/onnx/option3/onnx_template.py` (export venv; it reads Meta's checkpoint through demucs on this Mac only, and writes to a temp folder):

| Item | Result |
|---|---|
| Initializers in `htdemucs.net.onnx` | 537, all float32 |
| Mapped to the checkpoint | 537 regions, 533 of 533 tensors |
| Kinds | 502 identity, 26 transpose (strided gather: `MatMul` weights of linear layers), 4 slice (cross-attention `in_proj_bias` q and kv halves), 4 slice-transpose (the matching `in_proj_weight` halves, transposed), 1 fold (`freq_emb` × 10, transposed; `torch.onnx` folded only the `emb_scale`, not the broadcast) |
| Constants not from the weights | none (the positional embeddings are computed in the graph) |
| Template | the network re-saved with every initializer in one external file (`htdemucs.net.weights`, 168 MB) plus the graph (6.4 MB), the weights file with every region zeroed: **0.4 MB zipped** |
| Fill | filled weights file **byte-identical** to the export's; ONNX Runtime outputs **bit-identical** to the original single-file model; 0.08 s in numpy |

What the product needs for it:

- Export the Windows model with external data in one file, so a region is a byte offset in a flat file, as in Core ML's `weight.bin`.
- `TemplateMapping` gains one rule: a strided gather without multipliers (the transposes). A new `transpose` kind, or allowing it for `slice`. `TemplateFiller`'s gather already handles strides. Storage entries come from the checkpoint the same way `scripts/make_template.py` derives them.
- The layout comes from `torch.onnx`'s constant folding rather than coremltools, so the template and mapping are made, hashed and pinned together, as on the Mac.

## What This Does Not Cover

- Other GPUs (AMD, Intel, integrated) and other NVIDIA drivers. The fusion bug shows the output depends on DirectML's own passes, so a Windows build needs the repeat-and-quality test in its slow lane, and the app should check one known window at first load and fall back to the CPU provider when the result is wrong.
- Capture (WASAPI loopback), the player's audio output, and packaging. The Later Phase plan covers them.
- Windows on Arm, and a real laptop (DevBox1 is a VM on a desktop CPU).
- Linux GPU providers.

## Owner Decisions

1. **DirectML's license.** `DirectML.dll` (`Microsoft.AI.DirectML`) is under Microsoft's own license terms, not a permissive open-source one. It allows distributing the DLL inside an app that runs on Windows (section 1a). The project's rule is permissive licenses only. Accept it for the Windows build, or ship CPU only (MIT) at 3x to 6x.
2. **DirectML is in sustained engineering.** The last ONNX Runtime DirectML package is 1.24.4 (ONNX Runtime itself is at 1.32.0). Microsoft's path forward is Windows ML (Windows 11 24H2 or later, vendor execution providers). Pinning 1.24.4 is fine for a tester build; the native Windows app should revisit this.
3. **Linux:** skip for now (recommended), or ship CPU only at about 6x on a desktop.

## Reproduce

```text
native/spikes/onnx/publish.sh win-x64                       # DirectML + CPU, ONNX Runtime 1.24.4 -> out/win-x64/
OUT=native/spikes/onnx/out/win-x64-cpu native/spikes/onnx/publish.sh win-x64 -p:OrtCpuOnly=true   # CPU only, 1.32.0
native/spikes/onnx/publish.sh linux-x64                     # CPU, 1.32.0
# copy out/<rid> to <dir>\bin, native/spikes/engine/models/htdemucs.net.onnx to <dir>\models, native/spikes/engine/ref to <dir>\ref
bin\Harness.exe --provider dml --ep ep.dml.disable_graph_fusion=1 --repeat 100
bin\Harness.exe --provider dml --ep ep.dml.disable_graph_fusion=1 --skip-speed --repeat 300 --contend 2   # with a --burn 150 process alongside
bin\Harness.exe --provider dml --diff                       # every output against the CPU provider (the fusion bug)
bin\Harness.exe --provider cpu --repeat 20                  # D12_NO_ARENA=1 turns the CPU arena off; D12_PROFILE=x writes a profile
native/spikes/engine/.venv-export/bin/python -I native/spikes/onnx/option3/onnx_template.py --onnx native/spikes/engine/models/htdemucs.net.onnx --out <temp dir>
```

The remote work folders (`%USERPROFILE%\stem-d12` on BEAST and DevBox1) were deleted afterwards.
