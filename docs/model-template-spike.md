# Spike: Build the Demucs Model on the User's Mac (Option 3)

Measured 2026-12-02 on the Mac Studio (M3 Ultra, macOS 27.2) with the export venv (`native/spikes/engine/.venv-export`: torch 2.6.0, demucs 4.0.1, coremltools 9.0, numpy 2.5.5) and the arm64 .NET 10 SDK. Spike code is in `native/spikes/model-template/`; every model file stayed in a temp folder.

## Verdict

**Feasible with changes.** A weightless Core ML template plus a mapping file, filled from Meta's official `htdemucs` checkpoint, gives a `weight.bin` that is **byte-identical** to today's export, for both the macOS 15 and the macOS 14 model. The program in `model.mlmodel` is identical too (protobuf equality, and byte-identical once serialized deterministically). The filled package runs on the GPU with output bit-identical to the real export's.

The C# side needs no third-party code at all: `System.IO.Compression` reads the checkpoint, `System.Half` widens float16, and no unpickler is required. The prototype fills a model in 0.6 s. The template zips to about 3.1 MB per macOS target, so it can ship in the app bundle.

The changes are a manifest addition (a "build from template" entry), a filler in Core, and a consent step in the UI. The open risk is legal, not technical (see [Risks](#risks)).

## 1. The Checkpoint

| Item | Value |
|---|---|
| URL | `https://dl.fbaipublicfiles.com/demucs/hybrid_transformer/955717e8-8726e21a.th` (demucs 4.0.1: `ROOT_URL` in `demucs/pretrained.py`, plus `root: hybrid_transformer/` and the file name in `demucs/remote/files.txt`; `remote/htdemucs.yaml` names the single model `955717e8`) |
| Live check | `HTTP/2 200`, `content-length: 84141911`, `last-modified: Wed, 26 Oct 2022` (HEAD request today) |
| Size | 84,141,911 bytes |
| SHA-256 | `8726e21a993978c7ba086d3872e7608d7d5bfca646ca4aca459ffda844faa8b4` (the `8726e21a` in the file name is its prefix, torch.hub's convention) |
| Container | `torch.save` zip (format version 3), 535 entries, all stored (no compression): `archive/data.pkl`, `archive/version`, and `archive/data/0` to `archive/data/532` |
| Pickle | protocol 2, 29 distinct opcodes. Globals: `collections.OrderedDict`, `torch._utils._rebuild_tensor_v2`, `torch.HalfStorage`, `demucs.htdemucs.HTDemucs`, `fractions.Fraction`, `numpy.core.multiarray.scalar`, `numpy.dtype`, `_codecs.encode`. Tensors are persistent ids `('storage', HalfStorage, key, 'cpu', numel)` |
| Top level | a dict: `klass` (the `HTDemucs` class reference), `args` (empty), `kwargs` (architecture: sources, `channels` 48, `nfft` 4096, `depth` 4, `freq_emb` 0.2, `emb_scale` 10, ...), `state`, `training_args`, `metrics` |
| `state` | an `OrderedDict` of **533 tensors, all float16**, 41,984,456 parameters. Each tensor has its own storage entry at offset 0, contiguous, and the entry is exactly `2 * numel` bytes. The keys equal `HTDemucs.state_dict()`'s keys |

`torch.load(weights_only=True)` refuses this file (the `HTDemucs` class, `Fraction`, numpy scalars), so anything that reads it through torch runs arbitrary pickle code. The app never needs to do that (see [4](#4-reading-th-in-c)).

**License of the weights.** The code is MIT (`LICENSE`, "Copyright (c) Meta Platforms, Inc. and affiliates"). For the weights, the sources say:

- Issue [#327](https://github.com/facebookresearch/demucs/issues/327), "License of pre-trained models", the author (adefossez), 2022-05-23: *"The model weights are not covered by the MIT license, and are provided only for scientific purposes."*
- The README of the maintained repo ([adefossez/demucs](https://github.com/adefossez/demucs)), License section: *"Demucs code is released under the MIT license as found in the [LICENSE] file. The license of the weights is not clear: MusDB contains some data that were only usable for research purpose."* and *"I sadly cannot help granting a license, both coming from Meta custom data, or from the original MusDB data."*
- The same README says `htdemucs` was *"Trained on MusDB + 800 songs"*. The demucs 4.0.1 package's README (on PyPI) says only *"Demucs is released under the MIT license"*, with no line about the weights.
- In #327 a contributor (not the author) adds that MusDB training means research use only. That's his reading, not the author's.
- Not read: a closed PR on adefossez/demucs (#14, "README: clarify that the MIT licence covers the pretrained weights", closed 2026-10-27). Its title is a proposal, not a statement from the author, and its outcome wasn't checked.

So the author says plainly that the weights aren't MIT and are provided for scientific purposes, and that he can't clarify further. Nothing grants a license for other use. This spike doesn't change that; it only changes who downloads the file.

## 2. Template and Weight Mapping

**coremltools keeps almost every tensor as its own blob, unchanged.** Matching every const in the exported program against the state dict (with random weights, so no match is a coincidence):

| What coremltools did | Regions | Checkpoint tensors | Transform the filler applies |
|---|---|---|---|
| Kept the tensor as a blob, unchanged | 499 | 499 | float16 to float32 |
| Split a cross-attention `in_proj_weight`/`in_proj_bias` into `q` and `kv` blobs | 16 | 8 | a contiguous slice (rows 0 to 511 and 512 to 1535), then float16 to float32 |
| Const-folded `freq_emb`: `0.2 * (10 * W).t()` broadcast over 336 frames into one `[1, 48, 512, 336]` blob (33 MB) | 1 | 1 | a strided gather (transpose and broadcast), then `* 10f` and `* 0.2f` in float32, in that order |
| Put a tensor under 10 elements inline in `model.mlmodel` as packed float32 (`should_use_weight_file`: `val.size >= 10`) | 25 | 25 | float16 to float32, written at a byte offset in `model.mlmodel` |
| Constants that don't come from the weights (`pos_emb`, `pos_emb_2d`; on macOS 14, `pos_emb` plus five `reshape_*` pieces) | 2 (15), 6 (14) | none | kept in the template as they are |

All 533 tensors are covered (541 regions). No fusing into conv weights, no transposed linear weights and no deduplication touched a weight. The folding of `freq_emb` is exact for float16 inputs (it equals `2 * W` bit for bit), but the filler replays coremltools' own float32 operations anyway, so it doesn't depend on that.

**Turning passes off isn't needed.** The default pipeline gives a mapping of four simple kinds, so the passes stay as they are and speed and output don't change. Two optional export tweaks would simplify the mapping and haven't been tried:

- Raising the inline threshold (monkeypatching `should_use_weight_file`) would move the 25 inline tensors into `weight.bin`, so the filler touches one file.
- Removing `const_elimination` around `freq_emb` would keep the 98 KB embedding instead of a 33 MB folded blob, but that changes the graph, so it needs a speed and output check.

Neither is required.

**The weight.bin layout** (MILBlob storage version 2, little-endian, written by `libmilstoragepython`):

- **File header** (64 bytes): `uint32 count` (518 here), `uint32 version` (2), then zeros.
- **Per blob** (at a 64-aligned offset), a 64-byte metadata record: `uint32 0xDEADBEEF`, `uint32 dtype` (2 = float32 for every blob here), `uint64 size in bytes`, `uint64 data offset`, then zeros.
- **Data:** follows directly at the next 64-aligned offset, zero-padded to 64. The blobs tile the file exactly (209,160,960 bytes), in program order.
- **References:** `model.mlmodel` refers to a blob by the offset of its metadata record (`blobFileValue.offset`).

The template keeps every header and offset, so the filler only writes data bytes at fixed offsets and never parses the format. `mlblobs.py` documents the layout and reads it.

**Value dependence.** The template is exported with **seeded random weights**, so it never contains a Meta weight. It equals the real export structurally:

- The real `weight.bin` with the mapped regions zeroed is byte-identical to the template's.
- The real program with its inline weights zeroed equals the template's program (protobuf equality).

So no pass made a decision based on the weight values, for this checkpoint at least.

## 3. Python Proof

The scripts are in `native/spikes/model-template/`:

- `make_template.py --out DIR [--macos 14] [--real PKG]` exports the network with random weights, finds the mapping, zeroes every mapped region, and writes `template.<package>` and `mapping.<15|14>.json`. With `--real`, it also checks the real `weight.bin` with its mapped regions zeroed against the template's.
- `fill_template.py TEMPLATE MAPPING CHECKPOINT OUT [--compare REAL]` fills the template. It uses only `zipfile`, `numpy` and `json`: no torch, no pickle, no coremltools. It ran under `python -I` from the repo `.venv`. `--compare` (export venv) checks the result against a real export from `scripts/export_native_model.py --target coreml-net --out ...`.

| Check | macOS 15 (`htdemucs.net.mlpackage`) | macOS 14 (`htdemucs.macos14.net.mlpackage`) |
|---|---|---|
| Regions mapped, tensors covered | 541, 533 of 533 | 541, 533 of 533 |
| Filled `weight.bin` equals the real export | **byte-identical** (`a901ad38…`) | **byte-identical** (`232681a6…`) |
| Filled `model.mlmodel` equals the real export | program equal; byte-identical when both are serialized deterministically | same |
| Filled `model.mlmodel` bytes as written | differ (see below) | differ |
| Core ML on the GPU, filled vs real export, same input | bit-identical outputs (and the real export repeats bit-identically) | 117.0 dB against PyTorch, as for macOS 15 |
| `MLModel.compileModel` of the filled package | 0.20 s | 0.17 s |
| Fill time (Python, C#) | 0.3 s, 0.6 s | 0.6 s (C#) |

**Why `model.mlmodel` can't be byte-identical to a fresh export.** Two things change in every export, independent of the weights:

- coremltools writes `com.github.apple.coremltools.conversion_date` into the metadata.
- It serializes the metadata's protobuf map in a non-deterministic order.

That moves every later byte. Two real exports can differ in the same way, so this isn't a gap in the method. It doesn't matter in practice either, because we ship one fixed template: the filled package is then **the same bytes on every Mac**. The C# and Python fills give the same tree hash, `0a958e9f…` for macOS 15 and `b67ef7f3…` for macOS 14, so the manifest can carry the expected tree hash of the finished model.

## 4. Reading `.th` in C\#

**No unpickler is needed.** The checkpoint's SHA-256 pins which zip entry holds which tensor, so the mapping names storage entries (`archive/data/N`) directly. The fill needs:

- `ZipFile.OpenRead` (it reads torch's zip fine: stored entries and padding extras);
- `BitConverter.UInt16BitsToHalf` plus a cast to `float` (an exact widening);
- a strided gather and float32 multiplies.

`CSharpFill/Program.cs` does this in about 100 lines, BCL only, and reproduces the Python fill's bytes for both targets.

**A minimal unpickler is also easy, if wanted.** `MiniUnpickler.cs` (about 100 lines) handles the 29 opcodes this file uses. It keeps globals as names, turns `_rebuild_tensor_v2` into a tensor reference and `OrderedDict` into a dictionary, never imports or runs anything, and throws on any other opcode. In the prototype it only cross-checks that each mapped key sits in the storage entry the mapping names (all 533 do). It's worth keeping as a diagnostic, or for a future checkpoint whose mapping we'd generate from keys. It isn't on the fill's critical path.

**Libraries.** TorchSharp is out (too heavy). The BCL covers zip, float16, SHA-256 and JSON, so no package is worth adding. The production estimate is a filler of about 150 to 250 lines in Core (mapping types, the gather, streaming writes), plus tests.

## 5. Fit with the App

**Compiling on the device.** Nothing new is needed. `StemModel.swift` already calls `MLModel.compileModel` on a package it hasn't compiled yet and caches the result under `models/<id>/cache/<tree-hash prefix>/`. A filled package is an ordinary `.mlpackage`, compiling in 0.2 s here. The fill runs once at install, not per load.

**The manifest.** Today a `coreml` entry is one zip archive with its SHA-256. A built model needs these inputs, each with a mandatory SHA-256:

- the checkpoint: Meta's URL, its SHA-256, and size 84,141,911;
- the template: an archive or a bundled resource;
- the mapping (214 KB JSON, 11 KB gzipped);
- the expected tree hash of the result.

A sketch, as an additive field so `format` stays 1 for readers that skip unknown keys (or bump `format` if the parser rejects unknown fields):

```jsonc
{
  "id": "htdemucs", "engine": "coreml", "macos_min": "15.0",
  "files": [{ "name": "htdemucs.net.mlpackage",
              "build": {
                "checkpoint": { "url": "https://dl.fbaipublicfiles.com/demucs/hybrid_transformer/955717e8-8726e21a.th",
                                "sha256": "8726e21a993978c7ba086d3872e7608d7d5bfca646ca4aca459ffda844faa8b4", "size": 84141911 },
                "template": { "url": "bundle:templates/htdemucs.net.mlpackage.zip", "sha256": "…", "size": 3117912 },
                "mapping":  { "url": "bundle:templates/htdemucs.net.mapping.json", "sha256": "…" },
                "tree_sha256": "0a958e9f…" } }]
}
```

The store would:

1. download the `.th` (with the resume it already has) and verify its SHA-256 and size;
2. verify the template and the mapping;
3. fill into a staging folder;
4. check the tree hash against `tree_sha256`;
5. move the model into place and write `<name>.tree.sha256` as today.

Afterwards, delete the `.th`, or keep it in `model-archives/` to rebuild without a download.

**Hosting the template.** It holds no Meta weights, so it can ship inside the app bundle:

- About 3.1 MB zipped per target (6.2 MB for both). The unzipped 209 MB is almost all zeros.
- What's left is about 8 MB of sinusoidal position tables (derived from shapes, not weights) and the 0.5 MB program.
- A sparse format (only the non-zero blobs, with the headers rebuilt) would bring it under 3 MB, but zip already does nearly that.
- Each Mac needs only its own target (macOS 14 or 15). The Intel and arm64 builds use the same template.

**Other contract changes:**

- **Model Manifest:** the `build` entry, the `bundle:` source (or an https URL on our own host), and `tree_sha256` as a publisher-supplied check. Today the tree hash is only written on install.
- **`THIRD-PARTY-NOTICES.md`, `license_note`, Engine Decision text:** "the user converts the weights themselves with `scripts/export_native_model.py`" becomes "the app downloads Meta's official checkpoint on the user's machine and builds the model there". "Never bundled, committed or hosted" stays true for the weights. The template's own provenance belongs in the notices: our export of MIT-licensed model code with random weights, coremltools (BSD-3).
- **`scripts/export_native_model.py`:** stays as the developer path and the oracle. The template build (`make_template.py`) becomes a release step, pinned to torch 2.6.0, demucs 4.0.1 and coremltools 9.0. A new coremltools may change the template and the mapping, so they're versioned and hashed together.
- **UI:** a first-run step that names the source (Meta's server), shows the author's statement on the weights, and asks before downloading.

## Risks

- **License (the real one).** Downloading from Meta instead of from us avoids redistribution. But the app now fetches and installs research-only weights with one click, for any user, so the terms in [1](#1-the-checkpoint) apply to each user. Whether a one-click flow in a distributed (possibly paid) app is acceptable is a call for the owner, and maybe a lawyer. This spike doesn't settle it.
- **The URL.** `facebookresearch/demucs` was archived on 2025-01-01, and `dl.fbaipublicfiles.com` has no promise of staying up. If the file goes, the feature stops, and we can't mirror it. The SHA-256 check makes a changed file fail safely, never silently.
- **Toolchain drift.** The mapping is tied to the exact template. A coremltools upgrade can change folding, splitting or inline thresholds. Mitigation: build the template and the mapping together in one release step, and keep the `--real` and `--compare` checks as its gate.
- **Value-dependent passes.** These were shown absent for this checkpoint (the program from random weights equals the one from real weights). Another checkpoint (`htdemucs_ft`, a bag of 4) needs its own mapping and the same check.
- **Mapping finder.** It's pattern-based (identity, slice, the `freq_emb` fold). A new pattern makes it stop with an unmatched-tensor list, never produce a wrong map, because every key must be covered.
- **Disk and memory.** The fill holds about 300 MB in memory as written. A production filler should stream `weight.bin` region by region. Peak disk at install is about 84 MB (`.th`) plus 209 MB (the model), plus the compile cache.

## Effort Estimate

About **3 to 4 days**, plus the owner's license decision first:

| Piece | Estimate |
|---|---|
| Release step: `make_template.py` into `scripts/` (build from the architecture's kwargs without loading Meta weights, the `--real`/`--compare` gate, the template zips, the mapping and the hashes) | 0.5 day |
| Core: mapping types and the filler (streaming), with golden-file tests on a tiny synthetic template and checkpoint | 1 day |
| Manifest `build` entry: parser and rejection rules, `ModelStore` install flow (download, verify, fill, tree hash, move), tests | 1 day |
| Bundle the templates in `make-app.sh` (both RIDs), the notices, the license note | 0.5 day |
| First-run consent and download UI, plus a slow-lane end-to-end test against the real checkpoint | 0.5 to 1 day |

## Follow-ups and Notes

- `make_template.py` loads the real model before replacing every weight with noise (quickest for the spike). The release version should build `HTDemucs` from its architecture kwargs (stored in our repo) so Meta's weights are never read when the template is made.
- The task said to use `.venv/bin/python`. That venv has no coremltools, so the export and template steps used the export venv, as `scripts/export_native_model.py` itself requires. The torch-free fill ran under `.venv/bin/python -I`.
- The GPU check scored 117.0 dB in this session and 116.7 dB in the export's own log, for the same package. The difference comes from the PyTorch CPU reference computed in a different process; the Core ML outputs themselves are bit-identical.
- A sparse template, and the two optional export tweaks in [2](#2-template-and-weight-mapping), are possible simplifications, not needed.
