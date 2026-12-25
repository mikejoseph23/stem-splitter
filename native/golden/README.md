# Golden files

Language-neutral test vectors. Python (`stem_splitter/engine.py`) is the reference; the C# core is checked against these files on every merge, and a later Swift port must pass the same ones. Nothing here depends on C# or on Python: JSON for the small structured cases, raw float32 for audio.

| Folder | In git | What |
|---|---|---|
| `library/` | yes | A tiny library both versions must read (written by `scripts/make_golden_library.py`, described in `docs/library-format.md`) |
| `library-v3/` | yes, about 0.7 MB | Four small format 3 libraries, reference mixes and what a reader must find in them, from `scripts/make_golden_library_v3.py` (below). Also for Play Music Online. Format 3 is approved and not released yet |
| `engine/` | yes, about 1.5 MB | Engine vectors from `scripts/make_golden.py --small` (below) |
| `mixer/` | yes, about 190 KB | Mixer vectors from `scripts/make_golden_mixer.mjs`, produced by running the web player's `mixer-logic.js` (below) |
| `model-template/` | yes, about 5 KB | A tiny synthetic model template, mapping and checkpoint and the filled result, from `scripts/make_golden_template.py` (below); no Meta data |
| `generated/` | no (gitignored) | Real-model clips from `scripts/make_golden.py --model` (below), about 350 MB |

## Regenerate

```bash
.venv/bin/python scripts/make_golden.py --small            # rewrite native/golden/engine/ (a second, no model)
.venv/bin/python scripts/make_golden.py --small --check    # rebuild in a temp folder and compare; nothing is written
.venv/bin/python scripts/make_golden.py --model            # native/golden/generated/ (about 15 s on the GPU)
```

`--small` uses fixed formulas and an integer hash for noise (no random generators), so the output is reproducible. A change to the committed files is a change to the contract: review it like one. `--model` needs the `htdemucs` weights and decodes `test-tracks/` (never committed); without that folder it writes the synthetic clip only.

```bash
node scripts/make_golden_mixer.mjs            # rewrite native/golden/mixer/ from stem_splitter/web/mixer-logic.js
node scripts/make_golden_mixer.mjs --check    # regenerate in memory and compare; exit 1 on a difference
```

```bash
.venv/bin/python -I scripts/make_golden_template.py           # rewrite native/golden/model-template/
.venv/bin/python -I scripts/make_golden_template.py --check   # rebuild in a temp folder and compare
```

```bash
.venv/bin/python scripts/make_golden_library_v3.py            # rewrite native/golden/library-v3/
.venv/bin/python scripts/make_golden_library_v3.py --check    # rebuild in a temp folder and compare
```

## File formats

- **Raw audio** (`*.f32`): little-endian IEEE float32, C order, no header. Shapes are planar: `[channels][samples]` for a mix, `[stems][channels][samples]` for stems. The sample rate is always 44100 and channels always 2.
- **JSON** (`*.json`): UTF-8. Numbers are written so that doubles round-trip exactly. Integers are sample counts or indexes.
- Stem order is the model's: `drums`, `bass`, `other`, `vocals`.

## `library-v3/` (committed)

The rules are Part 2 of `docs/library-format.md`. Four implementations run the same checks: Python, Stem Splitter's C#, and Play Music Online's Swift and C#. `tests/test_library_v3_golden.py` holds a small reader written from the document alone, as an example.

| Path | What |
|---|---|
| `main/` | A library with every kind of song: from today's version (no `song.json`), a finished split with parts and saved versions, a partial split made by the built-in decoder, added without a split, made only of parts, deleted, a damaged `song.json` with and without a split, unknown files and values, a kept live session, a `meta.json` from a later format with and without a person's own files, no title but an original called `README`, `.demo` or `Take 1.wav~` (stored as `source.bin`), parts and saved versions added within one second. Also a `.new-*`, a `.trash-*` and a `.moving/` folder, unfinished `.tmp` files, and folders that aren't songs |
| `newer-writer/` | `min_writer` is 4: opens read-only |
| `newer-reader/` | `min_reader` is 4: must not be opened, and its song must not be listed |
| `damaged/` | A cut-off `library.json`: must not be opened |
| `reference/*.f32` | Reference mixes, float32 `[2][count]`: all of the left channel, then all of the right |
| `expected.json` | What a reader must find |
| `.gitattributes` | Stops Git changing line ends. Keep it in every copy |

### `expected.json`

- `reader_format`: the number the reader under test uses for itself, 3.
- `mix_tolerance`: the largest allowed difference of any mixed sample.
- `file_names[]`: for an original called `source_name`, the name it is stored under (`source_file`), and the `title` of a song that has no other.
- `libraries.<name>.open`: `read_write`, `read_only`, `too_new` or `damaged`.
- `libraries.<name>.songs.<id>`: exactly the songs a reader lists, in no particular order (the real order depends on file times).
- `libraries.<name>.hidden`: every other entry of `songs/`, with the reason: `deleted`, `damaged` or `not_a_song`.
- `files`: the SHA-256 of every file except `expected.json` itself, by path. A copy in another repo is checked against this list, so nobody edits it by hand.

Each song has:

| Key | Meaning |
|---|---|
| `state` | `added`, `partly_split` or `split`, as the files are. They hold no `writer.lock` |
| `state_with_live_lock` | The state after the test creates a `writer.lock` with the current time. With one 61 seconds old, it is `state` again |
| `title`, `artist`, `source_name`, `added_by`, `created` | `created` may have a fraction. After the rules for missing and damaged values. `null` for none |
| `kept` | `keep` exists or `pinned` is true |
| `source_file`, `source_sha256` | The original, or `null` |
| `can_split` | Whether Stem Splitter could split it or finish it |
| `length_samples` | `null` when the original must be decoded to know |
| `decoder` | `ffmpeg` when there is no `decoder` file |
| `split` | `null`, or `format`, `kind`, `sources`, `num_samples`, `chunk_samples`, `chunks_ready`, `may_modify` (false for a format above 2) and `chunk_sha256` |
| `parts` | The usable parts in list order: `id`, `name`, `start`, `created`, `frames` (from the WAV) and `sha256` |
| `ignored_parts`, `ignored_mixes` | Ids of descriptions that must be passed over, sorted |
| `mixes` | The saved versions in list order: `id`, `name`, `created`, `gains` (one per part that exists) and `unused_levels` (names in the file that fit no part, sorted) |

- **`chunk_sha256`** is as in `library/`: the int16 samples of the chunk for each source, for each channel, in order; `null` for a chunk that isn't ready. Those chunks hold wrong samples on purpose.
- **A part's `sha256`** is of its samples as stored: interleaved int16, little-endian, whole samples only, without any header.
- **`mix_sections[]`**: mix the song `song` in `main/` with the saved version `mix` (`null`: everything at 0 dB) from position `start` for `count` samples. Compare with `file`. `gains` are the gains to use, `peak` is the loudest reference sample, and `sha256` is of the reference file, not something a mixer has to reach.

### Running the checks

- Copy the library to a temp folder first. Opening a song touches `used`.
- Git keeps no file times, so none are expected here. A test sets the ones it needs.
- Compare text by its UTF-8 bytes. One title is in decomposed form (`e` and a combining accent), and Swift's `==` calls it equal to the composed one.
- On Windows, open every file with read, write and delete sharing, and don't map any into memory ("Files on Windows" in the document).
- File names are plain ASCII. Accents, emoji and Japanese are inside the JSON.
- Skip `.DS_Store` files, which Finder adds.
- No file here has the same key twice in one object, and a test must not depend on what a reader makes of that.

## `engine/` (committed)

### `chunkplan.json`

`cases[]`: `{num_samples, chunk_samples, num_chunks, bounds: [[start, end], ...], chunk_at: [[sample, index], ...], bounds_out_of_range: [index...], chunk_at_out_of_range: [sample...]}`. Chunk `i` is `[i * chunk_samples, min(that + chunk_samples, num_samples))`; `num_chunks` is the ceiling of the division, 0 for an empty track; `chunk_at(s)` is `s / chunk_samples` (integer division). The out-of-range lists must be rejected with an error. `invalid[]`: constructor arguments that must be rejected (non-positive `chunk_samples`, negative `num_samples`).

### `normalization.json`

`cases[]`: `{name, channels, num_samples, mean, std, input, normalized, restored}`. `input` is a raw `[2][N]` file. `mean` and `std` are of the mono mix (mean of the channels), computed in float64 over the whole track: mean = sum / N, std = sqrt(sum((x - mean)^2) / (N - 1)). A std below 1e-8 or not finite (a silent track, a constant, one sample) becomes 1. `normalized` is `(input - mean) / std` and `restored` is `normalized * std + mean`, both computed in float32 with `mean` and `std` rounded to float32 first.

Python sums with NumPy's pairwise summation (blocks of at most 128 values, eight running partial sums, split points rounded down to a multiple of 8). The `noise-long` case (30000 samples) is long enough that a plain left-to-right sum differs in the last bits; the C# core uses the same pairwise scheme and matches bit for bit.

### `grid.json`

The window grid for each `(segment, num_samples, chunk_samples)` case: `segment` is 343980 (the real model) or 1000 (a small model for the blend cases), `stride = int(0.75 * segment)`. Each chunk lists `first_window` and `windows[]`, one `{offset, length, input_start, pad_left, pad_right, trim_left}` per window the chunk must run, in order:

- windows sit at `offset = k * stride` from sample 0 of the track, for `k >= first_window` while `offset < chunk end`; `first_window = max(0, floor((start - segment) / stride) + 1)` with a **floor** division (negative numerators happen);
- `length = min(segment, num_samples - offset)`; when it is below `segment` the window is the short final window (or the only window of a track shorter than one segment);
- the model input is `segment` samples per channel starting at `input_start = offset - (segment - length) / 2` (integer division), using the track's samples where they exist and zeros elsewhere: `pad_left` zeros first, `pad_right` zeros last (`pad_left` is only non-zero for a track shorter than one segment, `pad_right` for the short final window and for such a track). A full window has `input_start = offset` and no padding;
- the model output for a short window is trimmed by `trim_left = (segment - length) / 2` samples on the left and the rest on the right, to `length` samples.

Python derived these from the loop in `DemucsSeparator._grid_one` and the generator checks every window against Demucs' own `TensorChunk.padded` and `center_trim`.

### `blend.json` and `blend-<N>.*.f32`

The whole separator (normalization, grid, blend) against the real Python grid code (`DemucsSeparator.separate_chunk`, the crossfade seam) running a small fake torch model, so no weights are needed. The model has `segment = 1000`, four stems, and

```text
y[k, c, i] = x[c, i] * a[k] + b[k] * t[i]      (every product rounded to float32, then the sum)
a[k] = float32((k + 1) * 0.1)     b[k] = float32((k + 1) * 0.01)     t[i] = float32(i mod 97)
```

(`a` and `b` are computed in float64 and then rounded.) The ramp `t` makes the output depend on where a sample sits in its window, so neighbouring windows disagree and a wrong weight, a wrong centered input or a wrong trim changes the answer. Each case has `input` (raw `[2][N]`) and `stems` (raw `[4][2][N]`, the whole-track result after `out * std + mean`), plus `mean`, `std` and `chunk_sizes`. The same result must come out whole (one chunk) and chunked at every size in `chunk_sizes`: a chunk's samples equal the matching slice of `stems`. Python asserts that itself while generating.

The blend, in the order that matters for exact results: for each window in ascending offset, `acc += w[i] * win[i]` (the product is rounded before the add) and `sum_w += w[i]` over the overlap of the window with the chunk, then `out = acc / sum_w`, then `out * std + mean`, all float32. The weights are `w[i] = (i + 1) / m` for `i < segment / 2` and `(segment - i) / m` after, with `m = segment - segment / 2` (171990 for the real model), a short window using `w[0 .. length)`.

## `mixer/` (committed)

One file per function of `stem_splitter/web/mixer-logic.js`, each `{source, generator, function, notes, cases[]}` with `cases[]` of `{name, input, expected}`. The JavaScript is the reference: the generator runs it over the tables in `scripts/make_golden_mixer.mjs` and writes what it returned, so to change a rule change the module first and regenerate. `MixerLogic` in the C# core (`native/src/StemSplitter.Core/Mixer/`) is tested against every case.

| File | `input` | `expected` |
|---|---|---|
| `clamp-db.json` | `{db}`: any JSON value, coerced as JavaScript's `Number()` does | the dB clamped to -60 to +6; anything that is not a finite number is 0 |
| `db-to-gain.json` | `{db}` | linear gain; -60 or lower is 0, a non-number is 1 (relative tolerance 1e-12) |
| `audible-flags.json` | `{stems: [{name, gainDb, mute, solo}]}` | one boolean per stem: any solo silences the stems not soloed, mute wins over solo |
| `resolve-gains.json` | `{stems, soloOthersDb?}` | one linear gain per stem, fader, mute and solo combined; while any stem is soloed, one neither soloed nor muted is multiplied by the soft solo gain (`soloOthersDb` left out is -60, silent) (relative tolerance 1e-12) |
| `clamp-solo-others-db.json` | `{db}`: any JSON value, coerced as `Number()` does | the soft solo level clamped to -60 (off) to 0; anything not a finite number is -60 |
| `restore-mix.json` | `{saved, names}`: saved state (any JSON) and a track's stem names | `{stems: [{name, gainDb, mute, solo}], masterDb}`, matched by name, tolerant field by field |
| `merge-mix.json` | `{saved, stems, masterDb}` | `{stems: {name: {gainDb, mute, solo}}, masterDb}`: the saved stems plus these, nothing forgotten |
| `seconds-to-sample.json` | `{seconds, samplerate, numSamples}` | whole sample position, rounded half up, clamped to the track |
| `chunk-index-at.json` | `{sample, chunkSamples, numSamples}` | the chunk holding the sample, clamped to a real chunk |

Inputs avoid what JSON cannot carry (no `undefined`, `NaN` or `Infinity`): a value that is not a number is written as a string such as `"abc"`, which `Number()` also turns into NaN. The generator refuses a case whose expected value JSON cannot hold.

## `generated/` (not committed)

One set per clip, from the real `htdemucs` on this machine: `synthetic-20s` (a formula-built 20 s clip) and `track-<name>` (the first 60 s of each `test-tracks/` file). For each: `<clip>.json` (`name, model, device, sources, num_samples, chunk_samples, mean, std, mix, stems`), `<clip>.mix.f32` (the decoded mix `[2][N]`, before normalization) and `<clip>.stems.f32` (`[4][2][N]`, produced by Python's `separate_chunk` over 10 s chunks, concatenated). The grid over the Python sidecar must reproduce `stems` from `mix` with a maximum absolute difference of 1e-6 or less (expected 0), chunk by chunk with the same `chunk_samples`. This is the slow lane (`native/gate.sh slow`).

## Tolerances

| Quantity | Tolerance |
|---|---|
| `library-v3/`: chunks and parts read as int16 | exact |
| `library-v3/`: gains of a saved version | relative 1e-12 in float64 |
| `library-v3/`: mixed sections | maximum absolute difference 1e-6. Exact results differ with the order of adding, fused multiply-add and the system's power function |
| Plans, bounds, window geometry, indexes | exact |
| `mean`, `std` | relative 1e-12 (the C# core matches exactly; a port that sums differently needs the slack) |
| Normalized and restored samples | maximum absolute difference 1e-6 (the C# core matches exactly) |
| Blended stems, fake model | maximum absolute difference 1e-6 (the C# core matches exactly) |
| Real-model stems | maximum absolute difference 1e-6 (expected 0: same model, same device, same input bits) |

A different device or accelerator for the real model can legitimately differ by more than 1e-6; compare against a Python run on the same device before treating that as a grid bug.

## `model-template/` (committed)

The model build from a template ("option 3", `docs/model-template-spike.md`). `template.zip` holds a package folder `tiny.package/` (deflated) whose `Data/com.apple.CoreML/weights/weight.bin` is laid out like a MILBlob file (a 64-byte header, then per blob a 64-byte record and its 64-aligned data) and whose `model.mlmodel` is plain bytes around one inline region. `checkpoint.th` is a `torch.save`-shaped zip (stored entries `archive/data/N`, float16, little-endian; its `data.pkl` is not a pickle, since the filler never reads it). `mapping.json` is a format 1 mapping (described in `scripts/fill_template.py`) with one region of each kind: `identity`, two `slice`s of one tensor, a `fold` (a strided gather `[1, 2, 3, 4]` from a `[3, 2]` tensor, then three float32 multiplies, so the order shows) and an `inline` region at an unaligned offset of `model.mlmodel`. A third file, `net.weights`, is a flat run of float32 values like ONNX external data (the Windows model's `htdemucs.net.weights`), holding constants and two `transpose` regions (W2): a whole `[3, 4]` tensor read as its `[4, 3]` transpose (gather shape `[4, 3]`, strides `[1, 4]`), and rows 1 and 2 of a `[4, 4]` tensor transposed (shape `[4, 2]`, strides `[1, 4]`, base 4), the way the ONNX export stores the linear layers' `MatMul` weights and the parts of `in_proj_weight`. The float16 values include signed zero, subnormals, the largest finite value and infinity. `expected/tiny.package/` is the filled package from the Python reference filler; `expected.json` has each file's SHA-256, the tree hash (the model store's `TreeHash`) and the region count per kind. A filler must produce the same bytes, and must refuse a template whose mapped regions are not zero.
