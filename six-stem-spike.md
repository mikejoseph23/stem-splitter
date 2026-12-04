# Six-stem spike (`htdemucs_6s`)

Measured 2026-12-04 on the Mac Studio (M3 Ultra, macOS 27.2): the repo `.venv` (torch 2.6.0, demucs 4.0.1) for MPS, the export venv (`native/spikes/engine/.venv-export`: torch 2.6.0, coremltools 9.0) for export and templates, and a copy of the engine spike harness (`native/spikes/engine/Harness`, one change: a `--sources` flag passed to `CoreMLModel`) built with `native/dotnet.sh`. Input for speed: `test-tracks/1.m4a` (339 s). Every model file, template and clip stayed in a temp folder; no app code changed.

**Contention.** Other workers were running (load average 7 at the start, 11 to 18 during the timings). Each timing ran twice; the tables show the middle of the two runs. The 4-stem numbers match the clean M1 and M6 runs within 5 percent, so contention had little effect.

## Speed

Realtime factor is audio seconds per wall second. Warm chunk is a 10 s chunk (median of five).

| Path | Model | Cold chunk | Warm chunk | Whole file | Realtime |
|---|---|---|---|---|---|
| Python, MPS | `htdemucs` | 1.60 s | 0.37 s | 7.06 s | **48.0x** |
| Python, MPS | `htdemucs_6s` | 1.88 s | 0.40 s | 7.67 s | **44.2x** |
| Native, Core ML `CPUAndGPU` | `htdemucs` | 0.61 s | 0.35 s | 6.77 s | **50.1x** |
| Native, Core ML `CPUAndGPU` | `htdemucs_6s` | 0.64 s | 0.36 s | 7.03 s | **48.3x** |

Six stems cost 8 percent on MPS and 4 percent on Core ML. On Core ML the network itself is slightly faster for 6s (4.5 s against 4.6 s per file, a smaller transformer); the extra time is the C# iSTFT and add for two more sources (1.9 s against 1.7 s). Both are far inside the player's budget. First-ever compile of the 6s package: 0.17 s (4s: 0.24 s).

## Memory

| | `htdemucs` | `htdemucs_6s` |
|---|---|---|
| Python MPS, peak RSS after whole file | 2.56 GB (+2.47 GB Metal) | 3.07 GB (+2.42 GB Metal) |
| Core ML harness, peak RSS (includes about 1 GB of reference audio) | 4.38 GB | 4.82 GB |
| Engine buffers per model handle (`spec_out` + `wave_out`) | 55 MB | 83 MB |
| Whole-track float stems, 339 s (what a reader holds in float32) | 478 MB | 718 MB |

The rise is the output side (1.5x stems), not the model: the 6s network is smaller.

## Export and graph

`scripts/export_native_model.py --model htdemucs_6s` works unchanged for Core ML and ONNX. The window contract is identical: input `mix` [1, 2, 343980] and `spec` [1, 4, 2048, 336], same STFT, segment (7.8 s), window grid and normalization. Outputs become `spec_out` [1, 6, 4, 2048, 336] and `wave_out` [1, 6, 2, 343980].

| Check | Result |
|---|---|
| Core ML package on the GPU against PyTorch (export script) | 122.5 dB |
| C# STFT, Core ML network, C# iSTFT with S = 6, raw window against PyTorch MPS | **128.8 dB** (the 4s spike: 128.8 dB) |
| Repeatability, 50 runs of one window | 0 differ |
| ONNX network on CPU against PyTorch | 83.5 dB |

**The graph differs in more than S.** `htdemucs_6s` was trained with `bottom_channels` 0, so it has no channel up and down samplers around the transformer (8 fewer tensors: 525 against 533) and its cross transformer is 384 wide instead of 512. Parameters: 27.4 M against 42.0 M; checkpoint 55 MB against 84 MB (`5c90dfd2-34c22ccb.th`); built Core ML package 142 MB against 200 MB. The last decoder layers are 1.5x wider for six sources. So it is a separate template and mapping, not a parameter of the existing one. The STFT, grid, normalization and engine code need nothing beyond S = 6.

**The template pipeline works for 6s today.** In a scratch copy of the scripts, pointing `make_template.py` at a recorded `htdemucs_6s_architecture.json` was the only change. With `--real` and `--compare` against real 6s exports, every gate passed for both targets:

| Target | Regions | Checkpoint tensors covered | Kinds | Zeroed real equals template | Filled equals real export |
|---|---|---|---|---|---|
| `macos15` Core ML | 533 | 525 of 525 | identity 492, slice 16, inline 24, fold 1 | yes | weight file and program identical, GPU outputs bit identical |
| `onnx` | 529 | 525 of 525 | identity 494, transpose 30, slice 4, fold 1 | yes | weights and graph identical, CPU outputs bit identical |

Templates are 2.35 MB (Core ML) and 0.30 MB (ONNX), against 3.1 MB and 0.40 MB for 4s. `macos14` was not built; nothing suggests it differs. Small fixes the real version needs: `make_template.py` hard-codes the architecture file name and the checkpoint URL in `--record-architecture` (it wrote the 4s URL for the 6s checkpoint), and `DefaultManifest.cs` holds one model's checkpoint, packages and pins.

## Quality as a practice tool

No reference stems, so 6s is scored against 4s as the reference (higher SDR means closer to what the user gets today), over whole songs.

| Song | Length | Bass SDR | Drums SDR | Vocals SDR | 4s other into 6s: other / guitar / piano (energy share) | other+guitar+piano vs 4s other |
|---|---|---|---|---|---|---|
| 1 | 339 s | 16.3 dB | 14.1 dB | 14.1 dB | 0.02 / 0.52 / 0.12 | 10.0 dB |
| 2 | 183 s | 14.2 dB | 17.8 dB | 17.5 dB | 0.33 / 0.10 / 0.13 | 8.7 dB |
| 3 | 417 s | 12.7 dB | 14.0 dB | 9.0 dB | 0.00 / 0.90 / 0.00 | 11.0 dB |

| Song | Bass energy 6s/4s | Bass above 300 Hz, 4s to 6s | Drums energy 6s/4s | Vocals energy 6s/4s |
|---|---|---|---|---|
| 1 | 0.98 | 0.56 to 0.58 percent | 0.99 | 0.97 |
| 2 | 1.00 | 2.46 to 2.53 percent | 1.00 | 0.98 |
| 3 | 1.04 | 0.21 to 0.67 percent | 0.98 | 1.06 |

My read:

- **Bass and drums stay close to 4s.** The difference is 2 to 5 percent of the stem's energy (SDR 13 to 18 dB) and the level is unchanged. On song 3 the 6s bass carries three times as much content above 300 Hz (still under 1 percent) and the 6s vocals 6 percent more energy, which looks like a little guitar bleeding into both. Nothing here says 6s makes bass or drums clearly worse, but it isn't free; the clips decide it.
- **Guitar swallows `other`.** On songs 1 and 3 the 6s `other` is nearly empty and guitar holds most of what 4s called other (synths and pads likely included). Only song 2 keeps a real `other`.
- **Piano is weak.** It takes 12 to 13 percent of `other` on songs 1 and 2 and nothing on song 3. Demucs' own README says the piano source "is not working great" with "a lot of bleeding and artifacts".

**Listening clips** (20 s, 16-bit WAV, 44.1 kHz, the 20 s with the most 6s guitar plus piano in each song): `/private/tmp/claude-503/s/718431166790/scratchpad/six-stem-clips/`. Per song: `songN-0-mix`, `-1-4stem-bass`, `-2-6stem-bass`, `-3-4stem-other`, `-4-6stem-other`, `-5-6stem-guitar`, `-6-6stem-piano`. Clip starts: song 1 at 245 s, song 2 at 30 s, song 3 at 251 s. The scratch folder is temporary: copy the clips somewhere durable to keep them.

## Disk

`stems.i16` is `S * 2 * N * 2` bytes (`docs/library-format.md`).

| | `htdemucs` | `htdemucs_6s` |
|---|---|---|
| Stems per minute | 42.3 MB | 63.5 MB |
| A 4 minute song | 169 MB | 254 MB |
| Stem minutes under the 20 GB cap | about 470 | about 315 |

A track id ends in the model id, so one song in both versions is two folders, each with its own `source.<ext>` copy: 106 MB per minute for both, plus two copies of the source.

## Recommendation

Offer 6 stems as an option and keep 4 as the default. Speed, memory and the native pipeline are not obstacles: 44x to 48x realtime, the same window contract, and the template build already passes its gate for 6s. The case for it is guitar: songs with real guitar get a usable guitar stem, which a practice tool wants. The case against it as default: piano is unreliable, `other` often empties into guitar, 1.5x the disk, and bass may pick up a little guitar.

The planning doc must decide:

- **Library.** One song in both versions: two independent tracks (today's format, id suffix, double source copy), or a shared source. Whether eviction and the UI treat the pair as one song, and how the user switches between them.
- **Manifest.** `DefaultManifest` becomes a list of models: per model its checkpoint (URL, SHA-256, size), sources, built packages and pins for each target, and the consent text (6s is the same license question as 4s). Which model downloads at first run, and whether 6s downloads only on demand (55 MB checkpoint).
- **Templates.** Three more template-plus-mapping pairs (`macos15`, `macos14`, `onnx`) recorded from a committed `htdemucs_6s_architecture.json`, with the release step taking a model argument; the ONNX one serves Windows and Linux. Check the Windows DirectML and CPU paths and the Intel Mac build with S = 6.
- **Golden files.** The engine golden set (fake model, "four stems") and the real-model set are 4-source; add 6-source cases (at least the blend and a library track with S = 6) so the Python reference and C# stay checked.
- **Mixer with six strips.** `MixerLogic.cs`, `mixer-logic.js` and `StemPalette.cs` already know `guitar` and `piano`; the work is layout (six strips beside the transport and loop), solo and mute rules with six, and the web player's TrackInfo, which already carries `sources`.
- **Live capture.** Whether live mode offers 6s at all (1.5x output, slightly slower).
