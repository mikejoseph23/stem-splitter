# Library Format

The on-disk contract for the stem library. The Python web version (`stem_splitter/cache.py`, `jobs.py`) and the native app both read and write it, so a track started in one can be played, followed or finished in the other, and the owner never has to think about which one made it. This document is meant to be enough to write a reader or a writer without looking at any code.

The key words MUST, SHOULD and MAY are used in their usual sense.

## Contents

- [Overview](#overview)
- [Library root](#library-root)
- [Track folder](#track-folder)
- [Track ids](#track-ids)
- [meta.json](#metajson)
- [stems.i16](#stemsi16)
- [peaks.json](#peaksjson)
- [Atomic writes and crash safety](#atomic-writes-and-crash-safety)
- [used](#used)
- [writer.lock](#writerlock)
- [Following a track another process is writing](#following-a-track-another-process-is-writing)
- [Discovery](#discovery)
- [Creating a track](#creating-a-track)
- [Decode](#decode)
- [Eviction and deletion](#eviction-and-deletion)
- [Versions](#versions)
- [Mixed versions and older processes](#mixed-versions-and-older-processes)
- [Golden library](#golden-library)

## Overview

- One folder per track under one library root. No database, no index file: the folders are the library.
- A track is separated in fixed-size **chunks** (10 seconds by default). Each chunk has a ready flag in `meta.json`. A chunk's samples are final once its flag is set.
- Audio is stored as signed 16-bit integers, planar by source, stereo, 44.1 kHz.
- Any process may read. At most one process, the holder of the track's `writer.lock`, writes samples and replaces `meta.json`.
- Everything is plain files and atomic renames. Processes never talk to each other directly.

## Library root

The root is chosen in this order:

1. The environment variable `STEM_CACHE_DIR`, if set (a leading `~` is expanded). Tests always set this to a temp folder.
2. The per-OS default:

| OS | Library root |
|---|---|
| macOS | `~/Library/Caches/stem-splitter/` |
| Windows | `%LOCALAPPDATA%\stem-splitter\cache\` (if `LOCALAPPDATA` is unset, `%USERPROFILE%\AppData\Local\stem-splitter\cache\`) |
| Linux | `$XDG_CACHE_HOME/stem-splitter/` (if unset, `~/.cache/stem-splitter/`) |

The root is created if missing. Immediate children whose names start with a dot (the web server keeps `.uploads/` there) are not tracks and MUST be ignored by readers.

## Track folder

```text
<root>/<track id>/
    meta.json      track description and per-chunk ready flags
    source.<ext>   the original audio file, byte for byte
    stems.i16      all separated audio, int16
    peaks.json     waveform overview of the original mix (optional until written)
    used           empty file; its modification time is the last-used time (format 2)
    writer.lock    present only while some process is separating the track (format 2)
```

| File | Written by | Notes |
|---|---|---|
| `meta.json` | the writer-lock holder only | Replaced atomically. Written last when a track is created. |
| `source.<ext>` | the creator | `<ext>` is the original file name's extension, lower-cased, including the dot (`.m4a`, `.wav`), or `.bin` when it has none. Also recorded as `source_ext`. Kept so an interrupted track can be resumed. |
| `stems.i16` | the writer-lock holder only | Pre-allocated at full size when the track is created. |
| `peaks.json` | any process | Atomic replace. Contents are a pure function of the decoded audio, so concurrent writers produce the same data. |
| `used` | any process | Created or touched on use. |
| `writer.lock` | see [writer.lock](#writerlock) | |

Temporary files are named `<final name>.<anything>.tmp` (or end in `.tmp`) and live in the same folder as their target. Readers ignore them, and a writer MAY delete `.tmp` files it finds older than a minute. Other files in a track folder MUST be ignored, not rejected (see [Versions](#versions)).

## Track ids

- **File tracks:** the first 16 lower-case hex characters of the SHA-256 of the source file's bytes, then `-`, then the model id: `9121de8acf83f7a9-htdemucs`. The hash is of the whole file as stored in `source.<ext>`, streamed.
- **Captured live sessions** (`kind` is `"capture"`): the letters `live` plus 12 random lower-case hex characters, in place of the 16 hash characters, then `-<model id>`: `live7f3a9c1e5b20-htdemucs`.

A capture track's `source.wav` is the captured mix itself (there is no original file to hash).

The id is also the folder name, and `meta.json`'s `id` MUST equal it. Model ids contain no `/` and no whitespace.

## meta.json

A UTF-8 JSON object. Writers use the compact form (`json.dumps` defaults); readers MUST accept any valid JSON formatting. All times are Unix seconds, UTC, as JSON numbers (floating point).

| Key | Type | Meaning |
|---|---|---|
| `id` | string | The track id. Equals the folder name. |
| `title` | string | Display title. The creator's choice; the web version uses `Artist - Title` from the file's tags, else the tag title, else the file name without extension. |
| `model` | string | Model id used to separate (`htdemucs`, `htdemucs_ft`, ...). |
| `sources` | array of string | Stem names in storage order, e.g. `["drums","bass","other","vocals"]`. Length is `S`. |
| `samplerate` | integer | Samples per second. Always 44100 today. |
| `channels` | integer | Always 2 today. |
| `num_samples` | integer | `N`, samples per channel in the whole track. Greater than 0. |
| `chunk_samples` | integer | `C`, samples per chunk (the last chunk may be shorter). Fixed for the life of the track. Greater than 0. |
| `num_chunks` | integer | `ceil(N / C)`. |
| `chunks_ready` | array of boolean | Length `num_chunks`. `true` means that chunk's samples are complete in `stems.i16` and final. |
| `source_ext` | string | Extension of `source.<ext>`, with the dot. |
| `created` | number | When the track was created. |
| `last_used` | number | Last-used time as of the last `meta.json` write. The `used` file supersedes it (see [used](#used)); a format 2 writer still sets it to the current time when it commits a chunk, so older readers sort sensibly. |
| `format` | integer, optional | `2` for tracks written by a format 2 writer. Absent means `1`. |
| `kind` | string, optional | `"file"` (the default when absent) or `"capture"` (a recorded live session). |
| `pinned` | boolean, optional | `true` means the track is never evicted. Absent means `false`. |

Rules:

- **Unknown keys MUST be preserved.** A process that rewrites `meta.json` writes back every key it read, including ones it does not understand.
- A process MUST NOT add or remove `format`, `kind` or `pinned` on a track it did not create, except to change `pinned` deliberately.
- A folder is a usable track only if `meta.json` parses, its `id` equals the folder name, and `stems.i16` exists. Anything else is invisible (a create in flight, or debris).
- Derived values (the web API's TrackInfo): `duration = num_samples / samplerate`, `complete = all(chunks_ready)`. The web API's TrackInfo is `id, title, model, sources, samplerate, channels, num_samples, duration, chunk_samples, num_chunks, chunks_ready, complete` and does not include `kind` or `pinned`.
- Chunk `i` covers samples `[i * C, min((i + 1) * C, N))` of every source and channel.

## stems.i16

Raw signed 16-bit **little-endian** integers with no header, planar, in this order: for each source `s` in `sources`, for each channel `c` (0 left, 1 right), all `N` samples. The sample at source `s`, channel `c`, index `i` is at byte offset:

```text
((s * channels + c) * N + i) * 2
```

The file size is exactly `S * channels * N * 2` bytes. It is created at full size when the track is created (zero-filled, usually sparse), so the region of a chunk whose flag is false contains zeros or half-written data and MUST NOT be read as audio.

Because chunks are slices of a source-major layout, one chunk is `S * channels` separate runs of `min(C, N - i*C)` samples each, not one contiguous block. To read chunk `i` as a `[S][channels][n]` array, read each `(s, c)` run at offset `((s * channels + c) * N + i * C) * 2`.

### Float to int16 and back

- **To int16** (what the writer does): take the float32 sample, clamp to `[-1.0, 1.0]`, multiply by `32767` **in float32** (the product is a float32), then round to the nearest integer with ties to even (`numpy.rint`). The result is in `[-32767, 32767]`; `-32768` is never produced.
- **To float** (what a reader does): convert the int16 to float32 and divide by `float32(32767)`, in float32.

The conversion is lossy by design; a stored chunk is the reference, and both versions play exactly what is stored.

## peaks.json

A waveform overview of the **original mix** (the decoded source, not the separated stems), for drawing the waveform before separation finishes.

```json
{"buckets": 2000, "min": [-0.1234, ...], "max": [0.1301, ...]}
```

`min` and `max` each have `buckets` numbers in `[-1, 1]` rounded to 4 decimal places. When the track has no samples the object is `{"buckets": 0, "min": [], "max": []}` (not produced for a valid track).

Algorithm (`compute_peaks`), exactly:

1. `wav` is the decoded float32 `[2][N]` array (the same array the engine separates, after any trim or pad to `num_samples`).
2. `mix[i] = (wav[0][i] + wav[1][i]) / 2`, computed in float32.
3. `count = min(2000, N)`. A track shorter than 2000 samples gets one bucket per sample.
4. In IEEE double precision: `step = N / count`; bucket edges `edge[k] = trunc(k * step)` for `k = 0 .. count-1`, and `edge[count] = N`. (This is exactly what `numpy.linspace(0, N, count + 1).astype(int64)` yields.) Edges are strictly increasing, so no bucket is empty.
5. Bucket `k` covers `mix[edge[k] .. edge[k+1])`. `min[k]` and `max[k]` are the smallest and largest value in it.
6. Each value is rounded to 4 decimal places (round half to even on the float32 value widened to double, as Python's `round(float(v), 4)` does) and written as a JSON number.

Peaks are display data. A reader uses the file as is. A writer MUST follow steps 1 to 5 exactly and SHOULD match step 6; a difference of one in the fourth decimal place is tolerated by every consumer.

## Atomic writes and crash safety

**Replacing a JSON file** (`meta.json`, `peaks.json`): write the full new content to a temp file in the same folder, flush and `fsync` it, then rename it over the target (`rename` on POSIX, `os.replace` semantics). A reader therefore sees either the old file or the new one, never a partial one. Temp names SHOULD be unique per process (`meta.json.<pid>.<random>.tmp`) so two processes never share one.

**Committing a chunk** (writer-lock holder only), strictly in this order:

1. Write the chunk's samples into `stems.i16` (every `(s, c)` run).
2. Flush them to disk (`msync` / `FlushViewOfFile` / `fsync`).
3. Set `chunks_ready[i] = true` (and optionally `last_used`) in the in-memory meta and replace `meta.json` atomically.

A crash between 1 and 3 leaves samples with no flag; the chunk is simply recomputed. A flag is never set before its samples are on disk. If step 3 fails the writer reverts its in-memory flag.

**Creating a track** is covered in [Creating a track](#creating-a-track); `meta.json` appears last, so a half-created folder is invisible.

## used

`used` is an empty file. Its **modification time** is the track's last-used time. Any process (reader, player, writer) marks use by setting the mtime to now, creating the file if it is missing. Touching it never changes `meta.json`, which is what lets many processes read a track without ever racing the writer's flag updates.

- Creation writes `used`.
- Reading a chunk, loading a track for playback or exporting it touches `used`.
- **Last-used time** = the `used` file's mtime if the file exists, otherwise `meta.json`'s `last_used` (a track written by a format 1 process has no `used` file), otherwise 0.
- Listing order (most recent first) and eviction order (oldest first) use the last-used time.

## writer.lock

At most one process at a time computes a track. It announces that by holding `<track>/writer.lock`.

**Content.** A JSON object `{"pid": <integer>, "app": <string>, "started": <number>}`: the holder's process id, an application name for diagnostics (`stem-splitter-python`, `stem-splitter`), and the Unix time it took the lock. The content is informational, and a writer may add keys to it (the C# version adds `token`, a random string it uses as the lock's identity because .NET has no portable inode). The **modification time** is what matters.

**Taking the lock.**

1. Create `writer.lock` with exclusive-create (`O_CREAT | O_EXCL`). If that succeeds you hold the lock; remember the file's identity (device and inode, or the platform's file id).
2. If the file exists, look at its mtime. If it is **60 seconds or less** old, someone else holds it: you are a follower (next section). If it is **more than 60 seconds** old it is stale and may be taken over:
   1. Rename it to a unique name in the same folder (`writer.lock.stale.<pid>.<random>`). Only one of several racing processes succeeds; a loser gets "not found" and goes back to step 1.
   2. Check the renamed file's mtime. If it is now fresh (you raced a new holder and moved a live lock), hard-link it back to `writer.lock` if that name is free (or rename it back, where hard links are not available), delete your copy, and treat the lock as held by someone else.
   3. Otherwise delete the renamed file and go back to step 1.
3. **After** taking the lock, re-read `meta.json` from disk before doing anything else: the previous holder may have committed chunks since you last looked. Your copy is only authoritative from this point.

**Holding the lock.** Refresh the file's mtime **at least every 10 seconds** (the Python version refreshes every 5 s on a background thread; a chunk can take longer than 10 s to compute, so refreshing must not depend on chunk progress). Before replacing `meta.json`, check that `writer.lock` still exists and is still your file (same identity); if not, you were taken over: discard the chunk you were about to commit, do not touch `meta.json`, and become a follower. Refreshing the mtime again at that point is harmless.

**Releasing.** Delete `writer.lock`, but only if it is still your file. Release when the track completes (the last flag is set), when you drop the track (deleted, error, cancelled), and on clean exit. A crash or kill leaves the lock to go stale after 60 seconds.

**What needs the lock.** Writing sample data into `stems.i16`, and replacing `meta.json`. Nothing else: `peaks.json`, `used` and reading need no lock.

**Clocks.** Staleness compares a file mtime with the local clock; the library is local to one machine. Network and synced folders are not supported.

## Following a track another process is writing

A process that wants a track but finds a live lock does not compute it. It follows:

1. Poll `meta.json` about **twice a second**. Re-read it when its modification time, size or file identity changed since the last read (a replace always changes the identity).
2. Compare `chunks_ready` with the last look. For each chunk that is newly true, in index order, announce it (`chunk_ready`) and make its samples available to playback. A true flag means the samples are on disk and final; reading them through a memory map or a plain read is safe.
3. When every flag is true, announce `done`.
4. If `writer.lock` is absent or stale while chunks are still missing, take it over as above, re-read `meta.json`, announce flags that appeared meanwhile, then continue computing the missing chunks.
5. If the track folder disappears, stop following: the track was deleted.

A follower does not replay chunks that were already ready when it started following; it only announces new ones. The web version emits events `chunk_ready` (with the chunk index), `done` and `error` per track; a follower produces the first two.

## Discovery

A process finds the tracks in the library by listing the root, not by remembering what it has seen.

- **Scan.** For each immediate subfolder not starting with `.`: read `meta.json`; accept the track if `id` equals the folder name and `stems.i16` exists. Skip anything else silently.
- **When.** Rescan whenever the library is listed, so tracks created, completed or deleted by another process appear without a restart. When a specific id is asked for and is not known, look for `<root>/<id>/meta.json` before reporting "not found".
- **Refresh.** For a track this process is not currently writing, re-read `meta.json` when its mtime, size or identity changed. For a track this process is writing, its in-memory copy is authoritative.
- **Order.** Most recently used first (see [used](#used)).

## Creating a track

Done by the process that wants to separate a file that is not in the library yet. In this order:

1. Compute the id (SHA-256 of the file). If a usable track with that id already exists, use it; do not create.
2. Decode the file to find `N` (see [Decode](#decode)).
3. Make the folder with an exclusive mkdir. If the folder already exists but has no readable `meta.json`:
   - another process may be mid-create: while the folder's `writer.lock` is live, or the folder is under 5 seconds old, wait (up to about a minute) for `meta.json` to appear, then use that track;
   - otherwise it is debris from an interrupted create: delete the folder and start again.
4. Take `writer.lock` (the creator is the first writer).
5. Copy the source to `source.<ext>.tmp`, then rename it to `source.<ext>`.
6. Create `stems.i16` and extend it to `S * 2 * N * 2` bytes.
7. Create `used`.
8. Write `meta.json` last, with all flags false, `format: 2`, `kind`, `pinned`, `created` and `last_used` set to now.
9. Write `peaks.json` (any time after the decode; it does not need the lock).

If anything fails before step 8, delete the folder.

## Decode

Both versions decode with the user's `ffmpeg` (a separate program, never bundled) so that a track started in one can be resumed in the other and every chunk lines up.

**Command.** `<ffmpeg>` is found on `PATH` (a GUI app also tries `/opt/homebrew/bin`, `/usr/local/bin`, `/usr/bin`):

```text
<ffmpeg> -nostdin -v error -i <file> -map 0:a:0 -vn -sn -dn <layout> -f f32le -acodec pcm_f32le -ar 44100 -
```

where `<layout>` is chosen from the input's channel count:

- exactly 1 channel: `-af pan=stereo|c0=c0|c1=c0` (a plain `-ac 2` upmix would lower the level by 3 dB, so the mono channel is copied to both sides explicitly);
- anything else: `-ac 2` (ffmpeg downmixes more than two channels).

The channel count comes from `<ffprobe> -v error -select_streams a:0 -show_entries stream=channels -of csv=p=0 <file>`, taking the first comma-separated token as an integer (`<ffprobe>` is the binary next to `<ffmpeg>`, else on `PATH`). A probe failure, an empty answer or a non-numeric answer is a decode error.

**Output.** Standard output is interleaved little-endian float32 stereo at 44100 Hz. Drop any trailing bytes that do not make a whole 8-byte frame. Zero frames, a non-zero exit code or a missing audio stream is a decode error; report the last non-empty line of ffmpeg's stderr. The result is a float32 `[2][N]` array.

**Trim or pad on resume.** Resuming a track decodes `source.<ext>` again. If the new length differs from the stored `num_samples` (a different ffmpeg build can differ by a few samples), the stored length wins: **trim** the decode to `num_samples`, or **zero-pad** it at the end up to `num_samples`. `num_samples` and the chunk grid never change after creation.

## Eviction and deletion

The library is capped (default **20 GB**; a setting in each version). After a track completes, the process that finished it evicts:

1. Rescan, and total the size of every track (the sum of the file sizes in its folder).
2. While the total is over the cap, take the track with the oldest last-used time and delete it, **unless** it is protected. Skip protected ones and carry on to the next oldest; the library may stay over the cap.
3. A track is protected when any of these holds:
   - the process asked to protect it (the track being played or the ones it is still separating);
   - `pinned` is true;
   - its `writer.lock` is live (held by any process, including this one);
   - its last-used time is within the last **5 minutes**.

Deleting a track removes its folder recursively. A user-initiated delete is allowed at any time, including while another process follows it; a writer or follower whose folder has vanished drops the track.

## Versions

- A missing `format` means 1. Format 1 and format 2 are **both readable and writable** by any implementation. Format 2 added: the optional `meta.json` keys `format`, `kind` and `pinned`, the `used` file and the `writer.lock` file. Nothing else differs.
- Changes after this are **additions only**: new optional keys, new files. Readers MUST ignore unknown keys and unknown files; writers MUST preserve unknown keys when they rewrite `meta.json`.
- A reader that meets a `format` higher than it knows SHOULD still read the keys it understands, and MUST NOT modify that track.
- A change that cannot be an addition would bump `format` and be recorded here first.

## Mixed versions and older processes

The format 2 additions are designed so that a process that predates them keeps working on a library the new code also uses, with no migration:

- An older reader or writer ignores `used` and `writer.lock`, and ignores the unknown keys it reads. It orders by `last_used`, which format 2 writers still update when they commit a chunk.
- Tracks written by older code have no `used` file; the new code falls back to `last_used` and creates `used` the first time the track is touched.
- **Do not run an older and a newer process as writers of the same track at once.** The older one does not take the lock, and it rewrites `meta.json` from its own copy (which drops keys it does not know, such as `kind`). Reading is always safe. Two format 2 processes are safe together.

## Golden library

`native/golden/library/` is a tiny library, committed to the repo, that every implementation's tests load. It holds three tracks of about half a second of synthetic audio with small chunks:

| Track | Format | Chunks | Notes |
|---|---|---|---|
| `d200c7b3b7603a6b-htdemucs` | 1 (no `format`, `kind`, `pinned`) | 5, all ready (the last is short) | A complete file track. |
| `b24ea0388a87045d-htdemucs` | 2 | 5, ready `[T, T, F, T, F]` | A partial file track; `meta.json` carries an unknown key `x_unknown` that writers must preserve. |
| `live7f3a9c1e5b20-htdemucs` | 2, `kind: "capture"`, `pinned: true` | 4, all ready | A captured session. |

`native/golden/library/expected.json` lists, per track id: the TrackInfo (`info`), `format`, `kind`, `pinned`, `chunk_sha256` (the SHA-256, in hex, of that chunk's int16 samples read as the little-endian bytes of the `[S][channels][n]` slice: for each source, for each channel, the chunk's run, in order; `null` for a chunk that is not ready), `stems_file_sha256`, `source_file` and `source_file_sha256`. The file track ids are the real hash prefixes of their `source.wav`.

Tests MUST copy the library to a temp folder before opening it, because opening a track touches its `used` file. `scripts/make_golden_library.py` regenerates it (`--check` verifies the committed copy is reproducible); it uses fixed timestamps and formulas, no random numbers, and leaves no lock files.
