# Native Engine Spike (M1)

Measured 2026-12-01 on the Mac Studio (Apple M3 Ultra, 512 GB, macOS 27.2.1) with the arm64 .NET SDK 10.0.201 (`/usr/local/share/dotnet/dotnet`), Swift 6.4.2, ONNX Runtime 1.32.0 (NuGet `Microsoft.ML.OnnxRuntime`), model `htdemucs` (official weights, demucs 4.0.1, exported with torch 2.6.0 and coremltools 9.0).

## Decision

**Outcome A (native).** Route 3 passes the gate: the network as a float32 Core ML ML Program (`htdemucs.net.mlpackage`, STFT outside the graph), called from C# through a small Swift dylib with a C ABI, compute units `CPUAndGPU`. The STFT, iSTFT, normalization and window grid are C#.

Route 1 failed on speed. Route 2 first looked like a pass, but repeated runs showed that ONNX Runtime's Core ML provider gives **non-repeatable output on the GPU**, dropping to 32 to 35 dB when other GPU work runs at the same time; that fails the quality gate. Route 3 runs the same Core ML runtime without that problem, so the spike stopped there; routes 4 and 5 were not tried.

| Gate item | Limit | Route 3, Core ML direct, `CPUAndGPU` | Pass |
|---|---|---|---|
| Quality, worst stem on any reference clip | 40 dB or more | 101.7 dB (synthetic, vocals); real clips 114.5 dB or more | yes |
| Repeatable | same input, same output | 0 of 500 repeated windows differ, including 400 with two harnesses and PyTorch MPS running at once | yes |
| Whole-file realtime factor, `1.m4a` (339 s) | 15x or more | 51.5x, 51.3x, 51.7x | yes |
| Warm 10 s chunk | 1.0 s or less | 0.341 s, 0.350 s, 0.343 s | yes |
| Load plus first chunk, compile cached | 10 s or less | 0.70 s, 0.68 s (load 0.09 s, first chunk 0.60 s) | yes |
| First-ever compile (recorded, not gated) | none | 0.25 s package compile; load plus first chunk 2.2 s on that run (see the caveat under [First-run compile](#first-run-compile-and-the-cache)) | n/a |
| No Python at runtime; permissive licenses | required | Core ML and the Swift runtime are OS components; the shim and harness are our code; no third-party runtime dependency | yes |

Every gate timing was taken at least twice; pairs agree within 3 percent. Runs were under contention from other workers (load average 8 to 22 on 32 cores; M3 ran its tests, the owner's `stem-player` held a model). Route 3 needs macOS 15 or later (ML Program target) and Apple Silicon.

## Same-day baseline (Python engine)

`.venv/bin/python scripts/benchmark.py --model htdemucs --device mps`, two runs: whole file 6.8 s and 6.7 s (49.8x and 50.3x realtime), warm chunk 0.35 s both times (10 s chunk with 1 s margin), cold chunk 1.59 s and 1.39 s, load 0.32 s. Route 3 matches the Python engine's speed (51.5x against 50x; warm chunk 0.34 s against 0.35 s).

PyTorch on MPS is repeatable: 0 of 647 repeated windows differed from the saved reference, also while two Core ML harnesses ran, so the reference itself is trustworthy.

## Results per route

All rows come from the C# harness (`native/spikes/engine/Harness`) running the contract's window grid in C#: whole-track normalization, windows of 343,980 samples at a 257,985 stride, triangular weights. "Warm chunk" is the median of five 10 s chunks (3 windows each) after one cold chunk. "Whole file" is one grid pass over all 339 s (58 windows). Peak RSS is `getrusage` max resident size of the harness process and includes about 1 GB of reference audio and result buffers. "Repeat" runs one window again and again and compares every output with the first.

### Route 1: ONNX Runtime, STFT inside the graph

STFT and iSTFT rebuilt from `Conv` and `ConvTranspose` with Hann-windowed DFT kernels (the approach of `demucs-onnx` [S5]). Model file 317 MB.

| Provider | Load | Cold chunk | Warm chunk | Whole file | Worst SNR | Notes |
|---|---|---|---|---|---|---|
| CPU | 1.24 s, 1.24 s | 2.20 s, 2.20 s | 1.75 s, 1.77 s | 9.99x, 9.99x | 104 dB (window, Python check) | |
| Core ML `CPUAndGPU` | 27.8 s (fresh) | 49.2 s | 48.7 s, 48.7 s | not run (estimate 0.36x) | 116.9 dB (window, Python check) | 26 partitions |
| Core ML `ALL` | 44.0 s (fresh) | 48.8 s | 48.6 s | not run (estimate 0.36x) | 116.9 dB (window, Python check) | 26 partitions |

How much of the graph Core ML takes: 1440 of 1470 nodes, in **26 partitions**. The provider rejects:

- the two STFT convolutions and the first time-branch convolution (`Input shape: {2,1,351232} exceeds CoreML convolution memory limit of 16384`), and every other 1-D `Conv` or `ConvTranspose` whose time axis is longer than 16,384 (24 `Conv`, 2 `ConvTranspose`, all in the time branch);
- the `Reshape` and `Pad` around the iSTFT, because the provider allows rank 5 at most (`{1,4,2,2,2048,336}`).

The STFT convolutions (2 x 2049 output channels, kernel 4096) then run on the CPU between Core ML partitions, and a window takes about 16 s instead of 0.6 s on the CPU alone. The cause is the in-graph STFT itself, not something an upstream fix would change.

### Route 2: ONNX Runtime, STFT outside the graph

Network only in the graph (`htdemucs.net.onnx`, 174 MB); `_spec` and `_ispec` in C# (`Stft.cs`).

| Provider | Load (cached) | Cold chunk | Warm chunk | Whole file | Worst SNR (stem, clip) | Repeat |
|---|---|---|---|---|---|---|
| CPU | 0.23 s, 0.24 s | 1.92 s, 1.93 s | 1.41 s, 1.57 s | 12.61x, 12.27x | 69.3 dB (other, `2`) | 0 of 10 differ |
| Core ML `CPUAndGPU` | 0.30 s to 0.33 s | 1.04 s to 1.09 s | 0.577 s to 0.599 s (5 runs) | 27.1x to 30.3x (5 runs) | 104.9 dB when clean; **43.4 dB** seen; single windows down to **32.2 dB** | 2 to 15 of 150 differ alone; up to 150 of 150 under GPU contention |
| Core ML `ALL` | 7.74 s, 7.84 s | 0.89 s, 1.04 s | 0.474 s, 0.577 s | 37.1x, 35.1x | **35.3 dB** (other, synthetic) | not measured |

**Why route 2 fails.** On the Core ML provider the same window does not always give the same output. Run alone, 2 to 15 of every 150 repeated windows differ from the first, with errors spread over the whole window (largest 0.003 on normalized samples), scoring 47 to 52 dB against Python. With a second harness running on the GPU at the same time, one session gave degraded output on every call (33.7 dB on its first window, worst 35.0 dB) and the other dropped to 34.8 dB. Whole clips scored 43 to 71 dB on affected runs instead of 105 to 130 dB. Things that did not fix it: `AllowLowPrecisionAccumulationOnGPU=0` set explicitly (one session degraded on every call, worst 32.2 dB), `SpecializationStrategy=FastPrediction` (worst 38.6 dB), one intra-op thread (every call degraded, 49 to 56 dB). `ModelFormat=NeuralNetwork` is repeatable but only 61.8 dB. `MLComputeUnits=CPUOnly` is repeatable (124.8 dB, 0 of 100 differ). The same model as a Core ML package (route 3) is repeatable under the same contention, so the fault sits in how the provider drives Core ML across 26 partitions, not in Core ML's GPU numerics. It did not look worth chasing inside ONNX Runtime once route 3 worked.

Core ML takes the same share of this graph as in route 1 (1426 of 1451 nodes, 26 partitions); what it rejects is the time-branch `Conv` and `ConvTranspose` layers longer than 16,384 samples.

### Route 3: Core ML directly, through a Swift dylib (chosen)

The route 2 network converted with coremltools to a float32 ML Program (`htdemucs.net.mlpackage`, 210 MB; compiled `.mlmodelc` 200 MB), called through `libstemcoreml.dylib` (`native/spikes/engine/coreml-shim/StemCoreML.swift`, four C functions). Inputs are passed as `MLMultiArray`s over the caller's buffers without a copy; outputs are copied out honouring their strides.

| Compute units | Load (cached) | Cold chunk | Warm chunk | Whole file | Worst SNR (stem, clip) | Repeat | Peak RSS |
|---|---|---|---|---|---|---|---|
| `CPUAndGPU` | 0.09 s, 0.09 s | 0.608 s, 0.591 s | 0.350 s, 0.343 s (0.341 s fresh run) | 51.27x, 51.71x (51.53x fresh run) | 101.7 dB (vocals, synthetic) | 0 of 500 differ | 4.3 GB |
| `ALL` | 0.15 s | 0.615 s, 0.599 s | 0.351 s, 0.350 s | 49.92x, 50.36x | 101.7 dB (identical output) | 0 of 20 differ | 4.4 to 4.8 GB |
| `CPUOnly` | 0.01 s | 1.141 s, 1.141 s | 1.004 s, 1.011 s | 17.38x, 17.28x | 64.4 dB (vocals, synthetic) | 0 of 20 differ | 3.2 to 4.7 GB |

Per-stem SNR against the Python reference, route 3 `CPUAndGPU` (dB):

| Clip | drums | bass | other | vocals |
|---|---|---|---|---|
| synthetic, 20 s | 114.7 | 134.2 | 113.3 | 101.7 |
| `1.m4a`, first 60 s | 119.0 | 128.0 | 121.7 | 128.9 |
| `2.m4a`, first 60 s | 124.8 | 119.8 | 114.5 | 126.7 |
| `3.m4a`, first 60 s | 119.7 | 126.6 | 122.7 | 118.1 |

Raw window parity (one model window, no grid): 132.4 dB against Python.

Where the time goes on `CPUAndGPU` (whole-file run, 58 windows, 6.6 s): network 4.5 s, iSTFT and add 1.6 s, STFT 0.2 s. The C# signal processing is about a quarter of the total; the iSTFT (one 4096-point complex FFT per frame per source, parallel over the four sources only) is the first place to optimize.

`ALL` gives bit-identical output to `CPUAndGPU` at the same speed, so Core ML evidently keeps this float32 program off the Neural Engine. Use `CPUAndGPU` anyway, so that never changes under us (the Neural Engine computes in float16, which destroys this model's quality [S6]).

### Routes 4 and 5

Not tried: the plan says to stop at the first route that passes, and route 3 passed. MLX (route 4) reports about 112x on an M4 Max [S7] if more speed is ever needed. TorchSharp 0.107.0 (route 5) bundles libtorch 2.10.0, which runs Demucs on MPS (`benchmark-results.md`), so it remains a plausible fallback.

## CPU tier

Best CPU-only configuration found: **route 3 with `CPUOnly`**, 17.3x whole file, warm 10 s chunk 1.00 s, worst stem 64.4 dB, repeatable. Core ML is Apple-only, so the best **portable** CPU configuration is route 2 on ONNX Runtime's CPU provider: 12.3x to 12.6x, warm chunk 1.41 s to 1.57 s, worst stem 69.3 dB, repeatable. Both are M3 Ultra numbers (24 performance cores) under contention; smaller machines will be several times slower. Both beat PyTorch on the CPU (3.3x, `benchmark-results.md`).

## Model files and how they are produced

Re-runnable, conversion-time Python only, in the spike's own venv (never the repo `.venv`):

```text
uv venv --python 3.12 native/spikes/engine/.venv-export
uv pip install --python native/spikes/engine/.venv-export/bin/python torch==2.6.0 torchaudio==2.6.0 demucs==4.0.1 onnx onnxruntime coremltools einops
native/spikes/engine/.venv-export/bin/python scripts/export_native_model.py \
    --target coreml-net --target onnx-net --target onnx-full --check native/spikes/engine/ref \
    --out native/spikes/engine/models
```

`pyproject.toml` records the same tools as the `export` extra. Output goes to `native/spikes/engine/models/` (gitignored) with a `manifest.json` holding each file's SHA-256, size, shapes and a check against the original PyTorch model (Core ML on the GPU 128.8 dB; both ONNX files on the ONNX Runtime CPU provider 104.0 dB). The Core ML export takes about 10 s, each ONNX export about 3 s. The ONNX export is byte-for-byte repeatable.

What the export changes, all exact at inference:

- `CrossTransformerEncoder._get_pos_embedding` with the shift fixed at 0 (`random.randrange(1)` is always 0 in eval).
- `torch.backends.mha.set_fastpath_enabled(False)`, so attention traces as plain matrix multiplies and softmax.
- Routes 2 and 3: a module that copies `HTDemucs.forward` line by line without `_spec`, `_mask` and `_ispec` (`NetOnly` in the script), traced with `torch.jit.trace`. For Core ML it is converted with `ct.convert(convert_to="mlprogram", compute_precision=FLOAT32, minimum_deployment_target=macOS15)` and the two traced outputs are renamed `spec_out` and `wave_out`.
- coremltools 9.0 with numpy 2 fails on `aten::Int` of a folded one-element array (`TypeError: only 0-dimensional arrays can be converted to Python scalars`); the script patches that one converter function for the duration of the conversion. `torch.export` instead of tracing fails earlier, in Dynamo, on demucs' transformer layer (`Unsupported: call_method ... _sa_block`).
- Route 1 only: real-valued `_spec`, `_ispec`, `_magnitude` and `_mask` (conv STFT).
- Each ONNX file carries a `CACHE_KEY` metadata entry (first 32 hex characters of its SHA-256) for ONNX Runtime's Core ML cache, which otherwise keys on the file path and never notices a changed file.

### Model tensors (route 3 `htdemucs.net.mlpackage`; route 2 `htdemucs.net.onnx` is the same)

| Name | Shape | Meaning |
|---|---|---|
| input `mix` | float32 [1, 2, 343980] | the normalized window (planar stereo) |
| input `spec` | float32 [1, 4, 2048, 336] | complex-as-channels spectrogram of `mix`: channel `2 * c + 0` real, `2 * c + 1` imaginary, for audio channel `c` |
| output `spec_out` | float32 [1, 4, 4, 2048, 336] | per source (drums, bass, other, vocals), the same layout, already de-normalized (`x * std + mean` of the spectral branch) |
| output `wave_out` | float32 [1, 4, 2, 343980] | per source, the time branch, already de-normalized |

Stems = `iSTFT(spec_out) + wave_out`. Route 1's file has one input `mix` [1, 2, 343980] and one output `stems` [1, 4, 2, 343980].

## STFT details confirmed from source

Read line by line in the export venv's demucs 4.0.1 (`demucs/htdemucs.py` `_spec`, `_ispec`, `_magnitude`, `_mask`, `forward`; `demucs/spec.py` `spectro`, `ispectro`) and implemented in `native/spikes/engine/Harness/Stft.cs`. The C# path matches PyTorch to 104 dB with ONNX Runtime's CPU network and 132 dB with Core ML's GPU network on a raw window, so the constants below are right.

- `nfft = 4096`, `hop = 1024`, `le = ceil(343980 / 1024) = 336` frames, `pad = hop / 2 * 3 = 1536`.
- `_spec`: reflect-pad the window by 1536 on the left and `1536 + le * hop - 343980 = 1620` on the right (347,136 samples). Then `torch.stft` with `n_fft = 4096`, `hop_length = 1024`, a periodic Hann window of 4096, `normalized=True` (scale `1 / sqrt(4096) = 1/64`), `center=True` with reflect padding of 2048 on each side: 2049 bins by 340 frames. Drop the Nyquist bin and keep frames 2 to 337: 2048 by 336.
- Reflect padding never repeats the edge sample (it mirrors around index 0 and N - 1).
- `_magnitude` with `cac=True`: `view_as_real(z).permute(0, 1, 4, 2, 3).reshape(B, C * 2, F, T)`, so channel `2c` is real and `2c + 1` imaginary.
- `_mask` with `cac=True`: `view(B, S, C, 2, F, T)` back to complex; no Wiener filtering (`wiener_iters = 0`).
- `_ispec(z, 343980)`: append a zero Nyquist bin, add two zero frames on each side (340 frames), `torch.istft` with the same window, `normalized=True`, `center=True`, `length = 1024 * 336 + 2 * 1536 = 347136`, then keep samples 1536 to 1536 + 343980. `istft` multiplies each frame by `sqrt(4096)` before the inverse real FFT (which divides by 4096), ignores the imaginary part of the DC bin, windows, overlap-adds and divides by the overlap-added squared window of all 340 frames, then drops the first 2048 samples (center). Net: output sample `j` is the overlap-add at padded index `2048 + 1536 + j`.
- Two real channels share one complex FFT (left as the real part, right as the imaginary part) in both directions.
- On MPS, demucs runs `spectro` and `ispectro` on the CPU (it moves the tensor), so the Python engine also does this part on the CPU.

## First-run compile and the cache

- Route 3: compiling the `.mlpackage` into an `.mlmodelc` took 0.25 s, and load plus the first chunk on that run took 2.2 s. **Caveat:** the same package had already been loaded from Python on this machine, and Core ML keeps its own system-level cache of GPU work, so a true first run on a clean machine may take a few seconds longer. Either way it is far inside the 10 s budget. With the `.mlmodelc` on disk, load is 0.09 s.
- M5 should ship the `.mlpackage` (or compile it on first run) and keep the compiled `.mlmodelc` under the data root, next to the model and keyed by its SHA-256. It is disposable; delete and recompile when the model changes.
- Warm-up: the first chunk after load costs about 0.25 s extra (0.60 s against 0.35 s warm). One dummy window at load, as the Python engine does, hides it.
- For the record, route 2's ONNX Runtime Core ML cache: first-ever compile 26.4 to 27.3 s (`CPUAndGPU`), 44.0 s (`ALL`), 0.6 GB on disk per model and setting. Its cache key ignores provider options, so different options need different cache folders.

## Memory

Peak RSS of the harness on route 3 was 4.3 GB on the GPU, including about 1 GB of reference audio and result buffers held by the harness; a repeat-only run (no reference audio) peaked at 0.9 GB. Core ML's GPU buffers live in unified memory and appear in RSS. For comparison, the Python engine on MPS peaks at 2.5 GB RSS plus 2.5 GB of Metal buffers, and route 2 at 6.0 GB (ONNX Runtime's CPU arena). M6 should measure the app's own footprint with one track loaded.

## Notes for M6

- Use route 3: `htdemucs.net.mlpackage` through a Swift shim, `CPUAndGPU`. `Stft.cs` and `Grid.cs` in the harness are the reference implementations for the C# spectrogram and window grid; both are verified against Python above. `CoreMLModel.cs` shows the P/Invoke surface. The shim belongs with the other native shims (`native/shim/`) in the real build; the spike's `build.sh` is one `swiftc` line and needs no admin.
- One call at a time per model handle; reuse the input and output buffers, as the harness does.
- Add a repeatability test to the slow lane: the same window run many times, with other GPU work running, must give identical output. That is what caught route 2.
- The model file is a directory (`.mlpackage`), so the manifest's SHA-256 must be defined over its files (the export script hashes sorted relative paths plus contents).
- Tested only on this Mac. The M5 calibration decides the tier on each machine. Windows and Linux get no Core ML: their native engine would be route 2's ONNX file on ONNX Runtime's CPU provider (portable CPU tier above), or the Python sidecar.

## Notes for an in-browser (WebGPU) version

No browser was measured; this is what the sources and this spike indicate.

- **Export shape:** route 2's ONNX file, STFT outside the graph, float32 (`htdemucs.net.onnx`, opset 17). The sources report that in-graph STFT exports fail on WebGPU [S5], and the community WebGPU and WebNN exports keep the STFT outside [S4][S5]. The page would port `Stft.cs` and `Grid.cs` to JavaScript or WASM.
- **File size:** 174 MB float32. Weight-only float16 storage would halve the download, but float16 compute destroys quality for this model ([S6], and route 2's 35 dB `ALL` result), so weights must be widened to float32 before compute.
- **Obstacles to expect:**
  - The largest intermediate is the cross-transformer attention matrix: 8 heads x 2688 x 2688 float32, about 231 MB for the frequency branch's self-attention. That is above WebGPU's default `maxStorageBufferBindingSize` (128 MiB); the page must request a higher limit from the adapter, and some devices will not offer it.
  - Working memory per window is several hundred MB on top of the 174 MB of weights; tabs on low-memory devices may be killed.
  - The graph has 1,451 nodes including `Erf`, `InstanceNormalization` and `LayerNormalization`; any operator the WebGPU provider lacks falls back to WASM, with partition costs like the ones seen with Core ML here.
  - Repeatability: route 2 showed that a provider can return slightly different output from run to run on a GPU. A browser build needs the same repeat test.
  - The STFT and iSTFT in script: about a quarter of a window's time natively; slower in JavaScript unless done in WASM with SIMD or as a compute shader.
  - The weights' license (research use, unclear [S9]) applies to any public page that serves them.

## Production measurements

Measured 2026-12-01 (M6) through the product code: `NativeWindowModel` (engine kind `coreml`) in `StemSplitter.Engine.Native`, `libstemmodel` (`native/shim/stemmodel-mac/`), the model installed into a temp data root by the model store from the zip `scripts/export_native_model.py` writes, and the speed taken by the product's `BenchmarkRunner`. Same Mac Studio and software as above, `CPUAndGPU`. Every number was taken twice, with other workers building and testing on the machine (load average 6 to 7 for the first run of each, 11 to 18 for the second); the slow gate also passed with the Python sidecar's slow tests running on the GPU at the same time. The slow lane (`native/gate.sh slow`) builds Debug; the Release rows are the configuration the app ships in.

| Gate item | Limit | Debug build | Release build | Spike (Release harness) | Pass |
|---|---|---|---|---|---|
| Quality, worst stem on any generated clip (`native/golden/generated/`) | 40 dB | 91.6 dB (synthetic, bass); real clips 114.5 dB or more | 91.6 dB | 101.7 dB | yes |
| Repeatable, same window | identical | 0 of 30 alone, 0 of 30 with a second Core ML instance running windows flat out (every run) | same | 0 of 500 | yes |
| Whole-file realtime factor, `1.m4a` (339 s, 58 windows) | 15x, and at least 80% of the spike (41.2x) | 56.1x, 55.8x | 68.3x, 69.1x | 51.5x | yes |
| Warm 10 s chunk | 1.0 s | 0.200 s, 0.197 s | 0.169 s, 0.166 s | 0.34 s | yes |
| Load plus first 10 s chunk, compile cached | 10 s | 0.39 s, 0.41 s | 0.37 s, 0.36 s | 0.70 s | yes |
| First-ever compile (into the temp root's cache) | recorded | compile 0.15 s, load 0.68 s, warm-up 0.28 s: 1.12 s in all; 1.15 s | 1.15 s, 1.15 s | 2.2 s | n/a |
| Native chunked against native whole-file | 1e-5 | 0 (bit-identical) on `synthetic-20s` and `track-1` | 0 | n/a | yes |

Per-stem SNR against the Python reference (dB), from the slow lane:

| Clip | drums | bass | other | vocals |
|---|---|---|---|---|
| `synthetic-20s` | 95.4 | 91.6 | 119.4 | 133.3 |
| `track-1` (first 60 s of `1.m4a`) | 119.0 | 128.0 | 121.7 | 128.9 |
| `track-2` | 124.8 | 119.8 | 114.5 | 126.7 |
| `track-3` | 119.7 | 126.6 | 122.7 | 118.1 to 118.3 |

The synthetic clip is not the spike's (`make_golden.py --model` uses its own seed), so its numbers differ from the spike's table; the real clips match the spike's to 0.2 dB.

**Where a window's time goes** (per window, `NativeWindowTimings`):

| Spectral code | Build | `_spec` | network (Core ML, with copying its outputs) | `_ispec` plus adding the time branch | Spectral share |
|---|---|---|---|---|---|
| Accelerate (`scm_spec`, `scm_ispec`; the default) | Debug | 1.0 to 1.8 ms | 75.8 to 83.1 ms | 2.2 to 2.4 ms | 4.0 to 5.1% |
| Accelerate | Release | 1.1 to 1.2 ms | 75.4 to 78.4 ms | 2.3 to 2.4 ms | 4.1 to 4.5% |
| Managed `DemucsSpectral` | Debug | 5.5 to 5.6 ms | 77.3 to 78.8 ms | 30.2 to 31.0 ms | 31.1 to 32.1% |
| Managed `DemucsSpectral` | Release | 1.6 ms | 76.5 to 78.6 ms | 6.2 to 6.4 ms | 9.1 to 9.5% |

The managed code is under the 15 percent line in a Release build but not in a Debug one (the JIT does not optimize a Debug assembly, about 5x slower here), and the slow lane runs Debug, where it left the speed gate a 2 percent margin (42.2x against 41.2x). So the spectral steps also exist on Accelerate (vDSP's double-precision DFT, the same arithmetic), in the same Swift library as the Core ML calls, and that is the default; the managed `DemucsSpectral` stays the portable reference. The two give stems within 2.8e-7 of each other, and both match HTDemucs' own `_spec` and `_ispec` to 2.4e-7 of the peak (`native/golden/dsp/`). The plan asked for this FFT behind an interface in Platform; it lives in `StemSplitter.Engine.Native` instead (`SpectralBackend`, `ISpectralPath`), because the engine projects may reference only Core and the code belongs to the same native library as the model.

Against the spike, the product is faster: the iSTFT now runs over blocks of frames for all four sources in parallel and adds the time branch in the same pass (the spike's ran four FFT chains, one per source), and nothing copies the 44 MB `spec_out` a second time.

**Memory.** The benchmark's working-set sample after a run read 2.6 to 2.8 GB (Debug) and 2.8 to 4.9 GB (Release), with a 339 s clip, its stems and a second loaded model alive in the test process; the engine's own buffers are about 70 MB per model (`spec_out` 44 MB, the rest a few MB each) plus Core ML's.

**How the model gets onto a machine.** `native/spikes/engine/.venv-export/bin/python scripts/export_native_model.py` (about 20 s, of which 9 s is the conversion) checks the package on the GPU against PyTorch (128.8 dB; it refuses anything below `--min-snr`, default 90 dB), installs it as `<data>/models/htdemucs/htdemucs.net.mlpackage` with its `.tree.sha256`, writes the archive to `<data>/model-archives/htdemucs.net.mlpackage.zip` (210 MB, stored, deterministic entry order and times) and replaces the `htdemucs` entry of `<data>/models/manifest.json` with a `coreml` entry naming that zip (`"unpack": "zip"`, archive SHA-256 and size). From then on the app runs `coreml` by default; it falls back to the Python sidecar when the native model is missing or cannot run on the machine, and `STEM_ENGINE=python` forces the sidecar. The slow lane exports once per machine into `native/artifacts/test-data/` and installs from that zip into a temp data root through the model store (0.25 s to unzip and hash).

## Reproduce

```text
.venv/bin/python native/spikes/engine/make_reference.py         # reference set -> native/spikes/engine/ref/
native/spikes/engine/.venv-export/bin/python scripts/export_native_model.py --target coreml-net --target onnx-net --target onnx-full --check native/spikes/engine/ref --out native/spikes/engine/models
native/spikes/engine/coreml-shim/build.sh                       # libstemcoreml.dylib
/usr/local/share/dotnet/dotnet build -c Release native/spikes/engine/Harness
H=native/spikes/engine/Harness/bin/Release/net10.0/osx-arm64/Harness
$H --route coreml-direct --units CPUAndGPU --fresh-cache --repeat 100   # compile, speed, quality, repeatability
$H --route coreml-direct --units CPUAndGPU --skip-quality               # cached
$H --route coreml-direct --units CPUOnly                                # CPU tier (Apple)
$H --route ort-net --provider cpu                                       # CPU tier (portable)
$H --route ort-net --provider coreml --units CPUAndGPU --skip-speed --skip-clips --repeat 150   # route 2's repeatability failure
$H --route ort-full --provider coreml --units CPUAndGPU --no-whole --warm 2 --skip-quality
```

Run from the repo root. The harness prints a summary and a `RESULT {json}` line (`--json FILE` saves it). `--ep Key=Value,...` passes extra Core ML provider options on routes 1 and 2.
