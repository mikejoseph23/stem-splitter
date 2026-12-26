# Library Format

The on-disk contract for the song library. The Python web version (`stem_splitter/cache.py`, `jobs.py`) and the native app both read and write it, so a track started in one can be played, followed or finished in the other, and the owner never has to think about which one made it. This document is meant to be enough to write a reader or a writer without looking at any code.

The key words MUST, SHOULD and MAY are used in their usual sense. "Song" and "track" mean the same thing.

## Status

This document has two parts.

- **[Part 1, format 2](#part-1-format-2):** what Stem Splitter 2.1.1 and earlier do. Implemented.
- **[Part 2, format 3](#part-2-format-3-the-shared-library):** the library Stem Splitter shares with Play Music Online (PMO). **Approved (Mike, 2026-12-25).** Planned for Stem Splitter 2.2.0; no released program reads or writes any of it yet. The library code in C# and Python follows it when `STEM_LIBRARY_DIR` is set. Still to come: the new default folder and the move of older libraries.

Format 3 is about the library: where it is, and new small files beside the old ones. The song description `meta.json` and the audio in `stems.i16` keep their format 2 form exactly, and `meta.json` still says `"format": 2`. Where Part 2 says something different from Part 1, Part 2 is right for a format 3 library.

## Contents

- [Status](#status)

Part 1, format 2:

- [Overview](#overview)
- [Library root](#library-root)
- [Track folder](#track-folder)
- [Track ids](#track-ids)
- [meta.json](#metajson)
- [stems.i16](#stemsi16)
- [peaks.json](#peaksjson)
- [decoder](#decoder)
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

Part 2, format 3 (approved, not released yet):

- [Words](#words)
- [Where the shared library is](#where-the-shared-library-is)
- [Sharing](#sharing)
- [Layout](#layout)
- [Song ids](#song-ids)
- [library.json](#libraryjson)
- [Rules for the small files](#rules-for-the-small-files)
- [Files on Windows](#files-on-windows)
- [song.json](#songjson)
- [Added parts](#added-parts)
- [Saved versions](#saved-versions)
- [Reading a song](#reading-a-song)
- [Mixing](#mixing)
- [Who may write what](#who-may-write-what)
- [Adding a song](#adding-a-song)
- [Splitting an added song](#splitting-an-added-song)
- [Two apps, one song](#two-apps-one-song)
- [Keeping a song](#keeping-a-song)
- [Deleting a song](#deleting-a-song)
- [Cleaning up](#cleaning-up)
- [Moving older libraries](#moving-older-libraries)
- [Format numbers and older apps](#format-numbers-and-older-apps)
- [Test files for format 3](#test-files-for-format-3)

## Part 1: format 2

## Overview

- One folder per track under one library root. No database, no index file: the folders are the library.
- A track is separated in fixed-size **chunks** (10 seconds by default). Each chunk has a ready flag in `meta.json`. A chunk's samples are final once its flag is set.
- Audio is stored as signed 16-bit integers, planar by source, stereo, 44.1 kHz.
- Any process may read. At most one process, the holder of the track's `writer.lock`, writes samples and replaces `meta.json`.
- Everything is plain files and atomic renames. Processes never talk to each other directly.

## Library root

The root is chosen in this order:

1. The environment variable `STEM_CACHE_DIR`, if set (a leading `~` is expanded). Tests always set this to a temp folder.
2. The per-OS default. From 2.2.0 on its songs move to [the shared library](#where-the-shared-library-is) once the person turns [sharing](#sharing) on:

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
    decoder        which decoder the samples came from (only when it was not ffmpeg)
    used           empty file; its modification time is the last-used time (format 2)
    writer.lock    present only while some process is separating the track (format 2)
```

| File | Written by | Notes |
|---|---|---|
| `meta.json` | the writer-lock holder only | Replaced atomically. Written last when a track is created. |
| `source.<ext>` | the creator | `<ext>` is the original file name's extension, lower-cased, including the dot (`.m4a`, `.wav`), or `.bin` when it has none. From 2.2.0 on also `.bin` when it has other characters than letters and digits ([song.json](#songjson)). Also recorded as `source_ext`. Kept so an interrupted track can be resumed. |
| `stems.i16` | the writer-lock holder only | Pre-allocated at full size when the track is created. On Windows it takes its full size on disk at once (see [stems.i16](#stemsi16)). |
| `peaks.json` | any process | Atomic replace. Contents are a pure function of the decoded audio, so concurrent writers produce the same data. |
| `decoder` | the writer-lock holder only | See [decoder](#decoder). |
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

The file size is exactly `S * channels * N * 2` bytes. It is created at full size when the track is created (zero-filled; sparse on macOS and Linux, but **not on Windows today**, where a 4 minute song takes 169 MB as soon as it is created), so the region of a chunk whose flag is false contains zeros or half-written data and MUST NOT be read as audio.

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

## decoder

Two decoders can start the same MP3 or M4A a few hundred samples apart. All chunks of a song must therefore come from the same one. `decoder` records which.

- **Content:** one ASCII word and a line feed. `builtin` is the operating system's own decoder (miniaudio on Linux), which the C# version uses by default. `ffmpeg` is the command in [Decode](#decode). A reader removes white space around the word and ignores case.
- **A missing file means `ffmpeg`.** That is every song from the web version, and every song older than the built-in decoder. The C# version writes the file only for `builtin`, and removes it for `ffmpeg`.
- **To play or show a song**, ignore this file. The samples in `stems.i16` are right whatever it says.
- **To finish a song that has at least one ready chunk**, the writer MUST decode with the decoder named here. If it can't (it has no such decoder, or doesn't know the word), it MUST NOT commit any chunk. It leaves the song as it is and says which app can finish it.
- **When no chunk is ready yet**, a writer may use any decoder. Holding `writer.lock`, it corrects the file (written atomically, or deleted for `ffmpeg`) before it commits the first chunk.
- Once a chunk is ready the file MUST NOT change.

**Up to 2.1.1** only the C# version followed this. It wrote the file right after `meta.json`, and read an unknown word as `ffmpeg`. The Python version ignored the file and always used ffmpeg, so a song half split by the built-in decoder and finished in the web version could be slightly out of step from there on. From 2.2.0 on both follow the rules above. The Python version only has ffmpeg, so it refuses to finish a `builtin` song.

## Atomic writes and crash safety

**Replacing a JSON file** (`meta.json`, `peaks.json`): write the full new content to a temp file in the same folder, flush and `fsync` it, then rename it over the target (`rename` on POSIX, `os.replace` semantics). A reader therefore sees either the old file or the new one, never a partial one. Temp names SHOULD be unique per process (`meta.json.<pid>.<random>.tmp`) so two processes never share one.

**Up to 2.1.1 on Windows** the C# version renames with .NET's `File.Move(overwrite: true)` and doesn't try again. That call is refused ("access denied") while any process has the target open, even one that shares everything. So a follower that reads `meta.json` at the wrong moment can make a chunk commit fail. The exception is `UnauthorizedAccessException`, which is not an `IOException`. The split then stops with an error. Nothing is damaged: the flag is taken back, and starting the split again computes that chunk again. Several of its readers (`File.ReadAllBytes`, `File.ReadAllText`) also open small files without delete sharing. From 2.2.0 on both versions do it right, in a plain folder too: [Files on Windows](#files-on-windows).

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
2. Compare `chunks_ready` with the last look. For each chunk that is newly true, in index order, announce it (`chunk_ready`) and make its samples available to playback. A true flag means the samples are on disk and final; reading them through a memory map or a plain read gives the right samples. (On Windows a memory map also stops the song from being deleted, so format 3 forbids it there: [Files on Windows](#files-on-windows).)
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

**From 2.2.0 on** a folder that was already there is never deleted, whatever is in it: the song is finished in it. Only a folder this very call made in a plain folder of songs is removed again when it fails.

## Decode

The web version always decodes with the user's `ffmpeg` (a separate program, never bundled). The C# version uses the operating system's decoder by default and `ffmpeg` when asked to, or when the built-in one can't open the file; the [decoder](#decoder) file records which. This section is the `ffmpeg` decode, which both versions do the same way so that every chunk lines up.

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

**Up to 2.1.1** both versions delete the folder where it stands and ignore errors. On Windows that can stop halfway when another process has a file open without delete sharing, or has one mapped into memory, and leaves a folder with some of its files. If `meta.json` is among the deleted ones, the track is gone from the list and the rest is leftovers. From 2.2.0 on the folder is marked and renamed first, in a plain folder too, there without the three seconds of waiting: [Deleting a song](#deleting-a-song).

## Versions

- A missing `format` means 1. Format 1 and format 2 are **both readable and writable** by any implementation. Format 2 added: the optional `meta.json` keys `format`, `kind` and `pinned`, the `used` file and the `writer.lock` file. Nothing else differs.
- Changes after this are **additions only**: new optional keys, new files. Readers MUST ignore unknown keys and unknown files; writers MUST preserve unknown keys when they rewrite `meta.json`.
- A reader that meets a `format` higher than it knows SHOULD still read the keys it understands, and MUST NOT modify that track. (The Python version checks this from 2.2.0 on.)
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

## Part 2: format 3, the shared library

**Approved (Mike, 2026-12-25), not released yet.** Everything from here to the end is the contract for Stem Splitter 2.2.0 and for PMO's Library, not a description of a released program. Implemented in the code, C# and Python: everything about the library itself and its usual folder. Implemented in C# only, on purpose: turning [sharing](#sharing) on, and [Moving older libraries](#moving-older-libraries).

## Words

- **Stem Splitter** means its app, its command line and the Python web version. They follow the same rules here.
- **PMO** is Play Music Online, on Mac and Windows.
- **Split parts** are the stems in `stems.i16`. **Added parts** are recordings a person put beside them.
- **The original** is `source.<ext>`.

## Where the shared library is

| OS | Library folder |
|---|---|
| macOS | `~/Music/Shared Song Library/` |
| Windows | `%LOCALAPPDATA%\Shared Song Library\` (not the Music folder, which OneDrive may sync) |
| Linux | `$XDG_DATA_HOME/shared-song-library/` (if unset, `~/.local/share/shared-song-library/`) |

On a Mac, ask the system for the Music folder. From inside the sandbox that gives the real one, not the app's container.

Three environment variables change this:

1. `STEM_CACHE_DIR`, if set and not empty: **a plain folder of songs**, as in format 2. The song folders are directly in it. There is no `library.json`, no `songs/`, no `.moving/` and no `.api/`. Nothing is moved into it and the local API is off. The files inside a song folder follow Part 2 all the same.
2. Otherwise `STEM_LIBRARY_DIR`, if set and not empty: a format 3 library in that folder instead of the usual one. Nothing is moved into it automatically.
3. Otherwise, if `STEM_DATA_DIR` (Stem Splitter's settings and models) is set and not empty: a plain folder of songs, `library` in that folder, as in 1. Somebody who only gives an experiment its own settings must not reach the real library.
4. Otherwise the older folder, as a plain folder of songs, until [sharing](#sharing) is on. Then the folder in the table. Even then Stem Splitter still uses the older folder while it holds more split songs than the shared library and this program doesn't move them: see [Before the songs are moved](#before-the-songs-are-moved).

`STEM_CACHE_DIR` wins when both are set, because tests set it to stay away from the real library. PMO ignores `STEM_CACHE_DIR` and MAY honour `STEM_LIBRARY_DIR`. A leading `~` is expanded in both. On Windows choose a short folder: whole paths should stay well under 260 characters, because not every program can open longer ones.

Don't share a plain folder with Stem Splitter 2.1.1 or older: it takes a song without `meta.json` for leftovers and deletes it when the same file is split.

## Sharing

Sharing is on when `sharing-on` exists or a song in `songs/` has a usable `meta.json`. Stem Splitter creates the file when the person turns sharing on, before it moves any song, and puts it back if it is missing. Nobody removes it. PMO only reads it. While sharing is off, Stem Splitter changes nothing in this folder except `.api/`.

- That the folder exists says nothing: PMO makes it too, and may add songs before sharing is on. Those have no `meta.json`.
- The person turns sharing on in two ways: "Turn on" in Stem Splitter's Settings (or `stem-splitter library share --accept`), or **Allow** when PMO asks ([Approval](local-api.md#approval)). It can't be turned off again. There is nothing to turn on under Linux.
- Turning it on, in this order: check the free space, the numbers in `library.json` and that the folder can be written; make the folder, `library.json` and `Read me.txt`; write `sharing-on` last. Stopped before that last step, sharing is still off. The songs move when Stem Splitter starts the next time, which the app does by itself once nothing is playing, being split, recorded or exported.
- The check makes an empty `.probe-*` folder and removes it at once, in the library folder, or in the nearest folder above it while there is none.
- A library named by `STEM_LIBRARY_DIR` counts as on. The app and `stem-splitter host` write `sharing-on` there too.

## Layout

```text
Shared Song Library/
  library.json              format numbers for the whole library
  Read me.txt               for people: what this folder is, and not to edit it
  sharing-on                empty; present means Stem Splitter uses this library
  .api/endpoint.json        Mac: where the local API is listening (docs/local-api.md)
  .moving/                  songs being copied here from another drive
  songs/
    <song id>/
      song.json             title, artist, original file name
      source.<ext>          the original file, if there is one
      keep                  empty; present means never clean up
      deleted               empty; present means the song is gone
      used                  empty; its modification time is the last use
      parts/<part id>.wav   an added part
      parts/<part id>.json  its name and start position
      mixes/<mix id>.json   a saved version
      meta.json, stems.i16, peaks.json, decoder, writer.lock    as in Part 1
    .new-<random>/          a song being added
    .trash-<song id>-<random>/   a song being removed
    .live-<song id>/        a live session being recorded (Stem Splitter only)
```

- Every file and folder is optional except where a rule below needs it. A missing `songs/`, `parts/` or `mixes/` is an empty one.
- The first app to need the library creates the folder, `library.json` and `Read me.txt`. Stem Splitter needs it only once [sharing](#sharing) is on. An existing `Read me.txt` is never rewritten.
- **`<random>`** is 12 lower-case hex characters for an id and at least 8 for a temporary name, from a secure random source.
- **`sharing-on`, `keep`, `deleted` and `used`** are empty when written. Only their presence counts (and `used`'s time). A reader never looks inside.

**What is a song.** An immediate subfolder of `songs/` whose name is a [song id](#song-ids). Everything else in `songs/` is passed over: other names, loose files, names starting with a dot, and copies made by hand such as `9121de8acf83f7a9-htdemucs copy`.

**Unknown things.** A reader MUST ignore files, folders and JSON keys it doesn't know, and MUST NOT delete them, except by deleting the whole song.

## Song ids

| Song | Id | Example |
|---|---|---|
| From a file | first 16 lower-case hex characters of the file's SHA-256, `-`, model id | `9121de8acf83f7a9-htdemucs` |
| From a live session | `live`, 12 random hex characters, `-`, model id | `live7f3a9c1e5b20-htdemucs` |
| Made only of added parts | `parts`, 12 random hex characters, `-none` | `parts7f3a9c1e5b20-none` |

The whole id must match one of these patterns:

```text
^([0-9a-f]{16}|live[0-9a-f]{12})-[A-Za-z0-9][A-Za-z0-9._-]{0,63}$
^parts[0-9a-f]{12}-none$
```

PMO always uses the model id `htdemucs`. The same file added in either app has the same id, so it is stored once. (In a plain `STEM_CACHE_DIR` folder, a folder with a usable `meta.json` is a song whatever its name, as in Part 1.)

Part ids and mix ids are 12 lower-case hex characters: `^[0-9a-f]{12}$`.

## library.json

```json
{"library_format": 3, "min_reader": 3, "min_writer": 3}
```

An app knows one number, the newest library format it was written for. For this document that is **3**. On opening the library:

| What it finds | What it does |
|---|---|
| No `library.json` | Creates it as above, also when `songs/` already has songs. |
| `min_reader` higher than its number | Doesn't open the library. Lists nothing, writes nothing. |
| `min_writer` higher than its number | Opens it **read-only**. |
| Otherwise | Reads and writes. |
| The file is not a JSON object, or one of the three numbers is missing or not a whole number | Doesn't open the library and doesn't change the file. Says that the library can't be read. |

- **Read-only means no writes at all:** not `used`, not `keep`, no clean-up, no move. The one exception in every case is `.api/`, which has its own version number.
- In both refusals the app says which app needs updating.
- An app looks at `library.json` again whenever it lists the library, and before it writes if the file changed.
- A later format raises these numbers. Nobody ever lowers them. Unknown keys are kept.

## Rules for the small files

These hold for `library.json`, `song.json`, `parts/*.json` and `mixes/*.json`.

**Writing:**

- One JSON object, UTF-8, no byte order mark.
- Write the whole file under a temporary name in the same folder (`<final name>.<random>.tmp`), flush it to disk, and rename it over the target. On Windows this needs a particular call and a retry: [Files on Windows](#files-on-windows).
- To change a file, read it fresh, change only your own keys, and write back every other key as it was.
- No lock is needed. If two apps change the same file, the last one wins. That is accepted: each item is its own file, so two apps rarely meet.
- Text is stored exactly as the person typed it. Don't convert it to another Unicode normal form.
- **A title, name or other text never becomes a file name in the library.** Files are named by id only. Two ways of writing the same accented letter would make two files, and on Windows and usually on a Mac `ABC` and `abc` are one file.
- Times are Unix seconds, UTC. They may have fractions, and a reader keeps them.
- Never write the same key twice in one object. A reader may take the last one or call the file damaged, so nothing may depend on either.

**Reading:**

- **Damaged** means: not valid UTF-8 JSON, or not a JSON object. What then happens is said for each file below. A damaged file is never deleted automatically.
- A key with a value of the wrong type counts as missing, unless a rule below says more.
- A whole number may be written as `5` or `5.0`. Both mean 5. `true` and `false` are not numbers, and `1` is not `true`.
- A missing `version` means 1. A file with a higher `version` than the app knows is read as far as possible and MUST NOT be changed. It may be deleted if the person asks.
- "The file can't be opened just now" is not "damaged" and not "missing". Try again; don't replace it.
- Read the whole file at once and close it. Don't keep it open.

## Files on Windows

Windows refuses to rename, replace or delete a file that somebody has open in the wrong way. These rules are for every program that touches the library on Windows, and for every file in it, not only audio.

**Opening:**

- **Always share read, write and delete** (`FileShare.ReadWrite | FileShare.Delete`). One reader without delete sharing blocks everybody's renames. In .NET, `File.ReadAllBytes`, `File.ReadAllText` and `File.OpenRead` don't share delete, so don't use them here. The only exceptions are temporary files nobody else knows about.
- **No memory maps.** The samples read through a map are right, but a mapped file can't be deleted, whatever it shares, not even after the file itself was closed. Read `stems.i16` and the parts by position (`RandomAccess.Read`).
- **Close what you don't need.** No song folder can be renamed while any file in it is open, whatever is shared. That includes your own files.
- **Never make a song folder your current folder,** and don't start another program in one. Watching a folder for changes is fine.

**Replacing a file** (every "rename it over the target" in this part, `meta.json` and `peaks.json` included):

- Open the temporary file with the right to delete, and call `SetFileInformationByHandle` with `FileRenameInfoEx` and the flags "replace if exists" and "POSIX semantics". This works while others have the target open with delete sharing. They go on reading the old contents.
- If it is refused with "access denied" (5) or "in use" (32), try again for up to a second, with short pauses. Then give up: delete the temporary file and report the failure. In .NET, "access denied" is an `UnauthorizedAccessException`, not an `IOException`.
- Don't use `File.Move` with overwrite: it is refused while anybody reads the target. Don't use `File.Replace`: readers find the file missing for a moment.

**Deleting one file** works while others have it open with delete sharing. If it is refused, the text that asks for the deletion says what to do.

**Deleting a folder:** always [rename it first](#deleting-a-song). Never delete a song folder where it stands.

**`stems.i16`:** mark the file sparse (`FSCTL_SET_SPARSE`) after creating it and before setting its length. An ordinary copy of a sparse file is not sparse: it takes the full size.

These rules were tested on Windows 10 with NTFS. Other drive formats were not.

## song.json

```json
{"version": 1, "title": "Song", "artist": "Band", "source": "source.m4a", "source_name": "Song.m4a", "added_by": "pmo", "created": 1798230000}
```

| Key | Type | Meaning |
|---|---|---|
| `version` | integer | 1. |
| `title` | string | Title to show. Not empty. |
| `artist` | string, optional | Shown separately from the title. |
| `source` | string, optional | File name of the original in this folder: `source` plus the original extension in lower case, or `source.bin` (below). Left out when there is no original. |
| `source_name` | string, optional | What the original file was called on the person's disk, without its folder. |
| `added_by` | string | `pmo` or `stem-splitter`: the app that put the song into the library. For information. |
| `created` | number | When the song was added. |

- **A song without `song.json`** is valid if it has a usable `meta.json`. Every song from before format 3 is like that. An app creates `song.json` when the person changes the title or artist, and fills in `source` when there is an original. `added_by` is then `stem-splitter`, whichever app creates the file, because that is where the song came from.
- **A file name's extension** is its last dot and what follows. A dot at the very start or the very end of the name doesn't begin one. So `README`, `.demo` and `Ends with a dot.` have no extension.
- **`source.bin`** is the name of an original without an extension, and of one whose extension has any character other than `a` to `z` and `0` to `9` after `A` to `Z` were made lower case: `Take 1.wav~` is stored as `source.bin`. `source_name` still has the full name.
- **Title:** `title` if it is a string that is not empty, else `meta.json`'s `title`, else `source_name` without its extension (all of it when it has none: `README`, `.demo`), else the song id. (`meta.json`'s title often holds "Artist - Title". Don't take it apart.)
- **`created`:** from `song.json`, else from `meta.json`, else 0.
- **The original:** the file named by `source`, if that is `source.` followed by letters and digits only and the file exists. Else `source` plus `meta.json`'s `source_ext`, if that file exists. Else there is none.
- **Damaged:** read the song as if `song.json` were missing. With a usable `meta.json` it is shown under that title. Without one it isn't shown.

## Added parts

A part is two files with the same id, `parts/<part id>.wav` and `parts/<part id>.json`:

```json
{"version": 1, "id": "4f2a91c07b3e", "name": "Rhodes", "start": 0, "samples": 9261000, "created": 1798230000}
```

| Key | Type | Meaning |
|---|---|---|
| `version` | integer | 1. |
| `id` | string | Equals the file name without `.json`. |
| `name` | string | Name to show. If missing or empty, the id is shown. |
| `start` | integer, 0 or more | Song position of the part's first sample, counted at 44,100 a second. |
| `samples` | integer | Length in samples per channel. For information: the WAV file decides. |
| `created` | number | When it was added, later than every other part and saved version of the song (below). If missing, 0. |

**A part is usable** if its file name is a part id plus `.json`, the JSON isn't damaged, `id` matches the file name, `start` is a whole number of 0 or more, and the WAV exists and can be read as below. Any other part is passed over: it is not shown and not played, and it stays on disk.

**Order.** Parts are listed and mixed by `created`, then by id (plain character order). Saved versions are listed the same way. Compare `created` as it is, with its fraction.

**So that this is the order of adding,** a new part or saved version gets a later `created` than every part and saved version the song has: the current time, or the largest `created` there plus 0.001 if the current time isn't larger. Several added in one go are each later than the one before.

There can be any number of parts, of any length. A part may start after the split parts end, and may end after them.

### The WAV file

**Written** by the app that adds the part, once, in exactly this form: a 44-byte header (`RIFF`, size, `WAVE`, a 16-byte `fmt ` chunk, `data`, size), then the samples. PCM (format tag 1), 2 channels, 44,100 Hz, 16 bits, interleaved left and right, little-endian.

- If the person's file already is 16-bit stereo at 44,100 Hz, copy its samples unchanged.
- Otherwise decode it to float, copy a mono file to both sides without a level change, convert the rate to 44,100 Hz, and convert to 16-bit as in [Float to int16 and back](#float-to-int16-and-back).
- A part needs at least one sample. The audio must stay below 4 GiB, the most a WAV file can describe (over 6 hours).
- The person's own file is only read.

**Read.** A reader MUST accept, whoever wrote the file:

- Chunks it doesn't know, before `fmt `, between `fmt ` and `data`, and after `data`. A chunk with an odd size is followed by one extra byte.
- A `fmt ` chunk of 16, 18 or 40 bytes: format tag 1, or tag `0xFFFE` (extensible) whose sub-format starts with the two bytes `01 00`.
- A wrong size in the `RIFF` header. Ignore it.
- A `data` size that is larger than what is left of the file, such as `0xFFFFFFFF`. Use what is there.
- A `data` size that is not a multiple of 4. Drop the last incomplete sample.

The first `data` chunk is the audio, and `fmt ` must come before it. Anything other than 2 channels, 44,100 Hz and 16 bits, or a file with no complete sample, makes the part unusable. Don't convert it while playing.

### Adding, changing and removing a part

- **Add:** create `keep` if it is missing. Write the WAV under a temporary name, flush, rename. Then write the JSON, last. A WAV without JSON is invisible.
- **Rename or shift:** rewrite the JSON. The WAV never changes; a new recording is a new part.
- **Remove for good:** delete the JSON first, then the WAV. If the WAV can't be deleted, leave it: without its JSON it is invisible, and it is [cleaned up](#cleaning-up) later. Saved versions that name the part are left alone. (Leaving a part out of the mix is a mute in a saved version, not a removal.)

## Saved versions

`mixes/<mix id>.json`:

```json
{"version": 1, "id": "91c07b3e4f2a", "name": "No bass", "created": 1798230000,
 "levels": {"stem:bass": {"gain_db": 0, "muted": true}, "part:4f2a91c07b3e": {"gain_db": -3, "muted": false}}}
```

- `id` equals the file name without `.json`. A saved version that is damaged, or whose id doesn't match, is passed over and left on disk.
- `name`: as for a part. `created`: as for a part.
- **`levels`** holds one object per part. The key is `stem:<name>` for a split part, with the name from `meta.json`'s `sources`, or `part:<part id>` for an added part.
- `gain_db` is a number, held to the range -60 to +6. **-60 or lower is silence.** Missing or not a number: 0.
- `muted` is `true` or `false`. Missing or anything else: `false`.
- **A split or added part that `levels` doesn't name plays at 0 dB, not muted.** The same goes for an entry that isn't an object, and for all parts when `levels` is missing or isn't an object.
- An entry for a part that doesn't exist, or with an unknown key, has no effect. Keep it when rewriting the file: the part may come back.
- With no saved version chosen, everything plays at 0 dB.
- There is no level for the original in version 1. The key `original` is reserved.

An app that saves a version also creates `keep` if it is missing.

## Reading a song

Look at the song in this order. The first line that fits is its state.

| State | When |
|---|---|
| gone | `deleted` exists. Not shown, whatever else is there. |
| split | `meta.json` is usable and every chunk is ready. |
| splitting | `writer.lock` is live. If `meta.json` isn't usable yet, the number of chunks is not known. |
| partly split | `meta.json` is usable and some chunk is not ready, including when none is. |
| added | `song.json` is not damaged. |
| damaged | None of these. Not shown, never removed automatically. |

- **`meta.json` is usable** as Part 1 says: it parses, `id` equals the folder name, and `stems.i16` exists. A reader SHOULD also check that `stems.i16` has the full size. If it isn't usable, the song is read as if `meta.json` were missing.
- **A live lock** is a `writer.lock` whose modification time is 60 seconds old or less.
- **A song can be split** if it has an original, some chunk is not ready, its id doesn't end in `-none`, and `meta.json` isn't in a format newer than 2.
- **`meta.json` with a `format` above 2:** play it, but don't change `meta.json`, `stems.i16`, `decoder`, `peaks.json` or `source.<ext>`, and don't add one that is missing. `keep`, `song.json`, `parts/` and `mixes/` may be written as for any other song, and it may be deleted.
- **Kept** means `keep` exists **or** `meta.json` has `"pinned": true`.
- **Length** in samples is the largest of `num_samples` and `start` + length of each usable part. A song that has an original but isn't split has no known length until the original is decoded.

Every file is opened so that others can still write, rename and delete it. On Windows that takes the rules in [Files on Windows](#files-on-windows).

## Mixing

All positions are whole samples at 44,100 a second. Position 0 is the first sample of the split parts. Keep positions in 64-bit integers and never add up seconds.

For song position `p`:

- Split part `s`, channel `c`: sample `p` of `stems.i16`, if `0 <= p < num_samples` and chunk `p / chunk_samples` (rounded down) is ready.
- Added part: sample `p - start` of its WAV, if `0 <= p - start < length`.
- Outside its own range a part is silent. Parts are never stretched, repeated or lined up in any other way.

The order of operations:

1. **To float:** the 16-bit value divided by 32767, in 32-bit float. This holds for split and added parts. (-32768, which a copied file can hold, gives slightly less than -1. Leave it.)
2. **Level to gain:** muted, or -60 dB or lower: 0. Otherwise `10 ^ (gain_db / 20)`, computed in 64-bit float after holding `gain_db` to -60 to +6, then rounded to 32-bit.
3. **Add up:** start from 0. For each split part in `sources` order, then each added part in list order, add sample times gain. Left and right are separate. There is no pan and no other processing.
4. **Whatever the app does next:** its own volume, speed, limiter, conversion to the device's rate. Not part of this contract.
5. **Clip last:** hold the final result to -1 to +1 only where it leaves as sound or as a file. Don't clip the sum in step 3, so that a master volume can bring a loud mix back.

Mix at 44,100 Hz and convert the one stereo result. Converting each part by itself can put them out of step.

An app that changes a level while playing fades it over a few milliseconds. The reference results are for levels that stand still.

**How exact.** The sum in step 3 must be within **0.000001 (1e-6)** of the reference, sample by sample. A hash of the mixed result is not required, because it can't be promised across languages: `10 ^ x` may differ in the last digit between systems, and fast audio code multiplies and adds in one step or in another order. The test files therefore hold the reference samples themselves. The tolerance is about a thirtieth of one 16-bit step, so it can't be heard, and it still catches a real mistake such as dividing by 32768. Reading is different: the 16-bit samples of a chunk or a part are the same everywhere, so those are compared by SHA-256.

**A song that isn't split yet** plays its original in place of the split parts, at 0 dB, with the added parts beside it. This is not covered by the reference files, because decoders differ.

## Who may write what

| File | Stem Splitter | PMO |
|---|---|---|
| `library.json`, `Read me.txt` | creates if missing | creates if missing |
| `sharing-on` | creates, never removes | **never** |
| `song.json`, `parts/`, `mixes/` | yes | yes |
| `keep` | creates, removes | creates, removes |
| `deleted` | creates | creates |
| `used` | touches | touches |
| `source.<ext>` | when adding | when adding |
| `meta.json`, `stems.i16`, `decoder` | holding `writer.lock` | **never** |
| `writer.lock` | under Part 1's rules | **never** |
| `peaks.json` | yes | **never** |
| `.new-*` | its own | its own |
| `.trash-*`, finishing a deletion | yes | yes |
| `.moving/`, `.live-*`, `.api/` | yes | **never** |
| Cleaning up to save space | yes | **never** |

`deleted` is final. Nobody removes that file; it goes with the folder.

## Adding a song

1. Work out the id. If `songs/<id>/` exists, go to step 5.
2. Build the song in `songs/.new-<random>/`: `source.<ext>`, `song.json`, `used`, any parts, and `keep` if it is to be kept. PMO always adds `keep`.
3. Flush the files to disk.
4. Close every file in it and rename `.new-<random>` to `<id>`. Done. If the rename fails because `<id>` now exists, somebody else was faster: delete your `.new-` folder and go on. If it fails for another reason (on Windows a virus scanner may have a file open), try again for up to a second before reporting it.
5. Use the song that is there:
   - If it has `deleted`, wait until the folder is gone, then start again at step 2. After 10 seconds [finish the deletion](#deleting-a-song) yourself. If that isn't possible, tell the person to try again later.
   - Otherwise create `keep` if the song is to be kept. Leave the title, parts and saved versions as they are.
   - If the original is missing, put it back (temporary name, then rename), also when `song.json` is fine. Its name is the one the song already gives: `source` in `song.json`, else `source` plus `source_ext` from `meta.json`. If it gives none that is valid, name it as for a new song and write that into `song.json`, leaving every other key. If there is no `song.json` to write it into, or it has a higher `version`, leave the song as it is. Do nothing here when `meta.json` is in a format above 2.
   - If the song is damaged, or has neither a usable `song.json` nor a usable `meta.json`, repair it: put `source.<ext>` in place (temporary name, then rename) if it is missing, then write `song.json`. Never delete the folder. With a `meta.json` in a format above 2, write only `song.json`, without `source` if there is no original.
   - If the folder disappears meanwhile, start again at step 2.

A half-added song is never visible, because readers pass over names that start with a dot. No lock is needed. `source.<ext>` is a full copy or a copy-on-write clone, never a link to the person's file.

**A file being copied must look new.** Many copy functions give the copy the date of the original. A temporary file with an old date is a [leftover](#cleaning-up) to every other program, which may delete it during the copy. So copy only the contents, or set the date after the last rename.

**A song made only of parts** is added the same way under a new random id, with `keep` and without `source`.

## Splitting an added song

Stem Splitter only. In a format 3 library a new file is first [added](#adding-a-song), then split. The format 2 rule in [Creating a track](#creating-a-track), to delete a folder that has no `meta.json`, **does not apply**: such a folder is an added song.

1. If `deleted` exists, stop. Take `writer.lock`. Look for `deleted` again, and read `meta.json` again.
2. If `meta.json` is usable, go on with the missing chunks. Mind [decoder](#decoder).
3. Otherwise decode the original. Check that there is free space for the **full** size of `stems.i16`, also where the file is sparse and takes none yet. Create `stems.i16` at full size, write `decoder` if needed, and write `meta.json` last, with all flags false. `title` is a copy for older readers: "Artist - Title", or the title alone.
4. Commit chunks as in Part 1. **Before each chunk, check that `deleted` doesn't exist.** If it does, commit nothing more, close `stems.i16`, release the lock and drop the song.
5. If something fails before `meta.json` is written, remove only `stems.i16`, `decoder` and your own temporary files, and release the lock. The song stays an added song.

## Two apps, one song

- **Following a split.** PMO reads `meta.json` twice a second while the song plays or is shown, and plays only chunks marked ready. A ready chunk never changes. See [Following a track another process is writing](#following-a-track-another-process-is-writing), but PMO never takes the lock over.
- **From original to split parts.** PMO plays the original until the parts are ready, then changes over at the next play or jump, or with a short fade. The two decodes may differ by a few hundred samples, so an instant swap could click.
- **In use.** An app that has a song open for playing touches `used` when it opens it and once a minute after that, also while paused.
- **Gone.** An app that has a song open looks for `deleted`, and for the folder itself, twice a second.
- **Changes by the other app.** Read the list again when the window comes to the front, and when `songs/` or an open song's folder changes.

## Keeping a song

- **Keep:** create `keep`. It needs no lock, so it also works during a split. If the folder is no longer there, the song was just removed: add it again.
- **Stop keeping:** delete `keep`. If `meta.json` has `"pinned": true`, Stem Splitter also sets that to `false`, which needs `writer.lock`. PMO can't do that part, so the song stays kept.
- `pinned` still counts and is still written for what it means today. New code uses `keep`.
- Whoever adds a part or saves a version also creates `keep`, so that a person's own work is never cleaned up.
- Showing a song in a list is not a reason to keep it. PMO creates `keep` only for a song a person adds to PMO, uses in a room, gives a part or a saved version, or marks with its Keep button. Playing a song alone in PMO's Library doesn't keep it. Otherwise every song would be kept, and the clean-up would have nothing to remove.

## Deleting a song

1. **Ask:** "Delete “{song}” from Stem Splitter and Play Music Online? The parts you added and your saved versions are deleted too. If it is playing in either app, it stops." Leave the middle sentence out when the song has no added parts and no saved versions.
   - Both apps use these words. Stem Splitter uses these words whenever [sharing](#sharing) is on. In a plain folder of songs it asks as it always did, without naming the other app.
2. **Mark:** create `deleted`. From then on the song is gone for both apps.
3. **Both apps let go.** A splitting app stops before its next commit. A playing app fades out within about a second. Each closes **every** file it has open in the folder.
4. **After three seconds, remove:** rename the folder to `songs/.trash-<song id>-<random>`, then delete that.
5. **If the rename is refused** (on Windows, somebody still has a file open), change nothing. `deleted` is still there, so the song stays gone. **Never delete the folder where it stands instead:** that can stop halfway with `deleted` already removed, and what is left could show up as a song again.
6. **If deleting the `.trash-*` folder stops halfway,** leave the rest. Nobody sees it.

**Finishing.** At each start, every app looks for songs whose `deleted` file is over three seconds old and does step 4, and deletes every `.trash-*` folder. It may also try again while it runs. It can take several starts until a folder is gone. "Not found" along the way is fine: the other app did it.

There is no "remove from one app only".

## Cleaning up

**To save space: Stem Splitter only**, after a split finishes. The rules in [Eviction and deletion](#eviction-and-deletion) hold, with these changes:

- **Kept songs don't count** towards the 20 GB limit and are never removed. Show what they use.
- A song's size is the sum of the lengths of all its files, including those in `parts/` and `mixes/`. The length counts, also for a sparse file. The limit and every size shown to a person use this rule, and 1 GB is 1024 x 1024 x 1024 bytes.
- Never removed: a kept song, a song with anything in `parts/` or `mixes/`, one with a live `writer.lock`, one used in the last five minutes, one the app itself protects, a damaged one, and one whose `meta.json` is in a format above 2.
- **Removing one:** check all of that again. Rename the folder to `.trash-<song id>-<random>`. Look for `keep` once more, now inside the renamed folder. If it appeared meanwhile, rename the folder back; otherwise delete it. If the rename is refused, skip the song and take the next one. Don't delete it where it stands.

**Leftovers.** Only a program that may write the library removes them:

| What | When | Who |
|---|---|---|
| Files ending in `.tmp` in a song's folder, `parts/` or `mixes/` | over a day old | Stem Splitter |
| `.new-*` | the folder's modification time is over a day old | either app |
| `.trash-*` | at each start; what can't be deleted waits for the next | either app |
| `.moving/<song id>` | see the next section | Stem Splitter |
| A WAV in `parts/` with no JSON | over a day old | Stem Splitter |

Nothing else is ever removed automatically. A program may delete its own temporary files at any time.

## Moving older libraries

Only Stem Splitter moves songs. PMO's sandbox can't see the old folder, which is the default library folder of [Part 1](#library-root). Nothing is moved while [sharing](#sharing) is off, when `STEM_CACHE_DIR`, `STEM_LIBRARY_DIR` or `STEM_DATA_DIR` is set, or when the library is read-only. Tests give the program both folders themselves.

1. At every start, look in the old folder. An older version may have added songs since last time.
2. First finish the recovery of interrupted live sessions (`.live-*`) there.
3. For each song with a usable `meta.json`, take its `writer.lock` in the old folder. If another program holds it, skip the song and try again a minute later.
4. **Same drive (normal):** rename the folder to `songs/<song id>`. This is done or not done, never half.
5. **Another drive:** delete any `.moving/<song id>` left from before. Copy the song there, without `writer.lock`. Check every file's size, flush to disk, rename it to `songs/<song id>`, then remove the original.
6. Release the lock, which on the same drive has moved with the folder.

**Removing an original or an old copy** goes as in [Deleting a song](#deleting-a-song): rename it to `.trash-<song id>-<random>` in the old folder, then delete that. If the rename is refused, leave it and try again later; the song is then in both places for a while. At each start, delete the `.trash-*` folders in the old folder too.

Folders without a usable `meta.json` stay where they are.

**When things go wrong:**

- **Interrupted:** the original is deleted last, so nothing is lost. The next start goes on. A `.moving/<song id>` with no original in the old folder is deleted once it is over a day old.
- **The song is in both places:** the copy with more ready chunks gives the split; on a tie, the new place. Its `keep`, parts, saved versions and `song.json` always stay. If the old copy wins: hold both locks, copy its `source.<ext>` (if missing), `stems.i16`, `peaks.json` and `decoder` into the song's folder under temporary names, delete the `meta.json` there, rename the copies into place (removing a `decoder` or `peaks.json` the old copy doesn't have), and write the old `meta.json` last. If the new place wins and the old copy was `pinned`, create `keep`. Then remove the old copy. If the song in the new place is `deleted`, wait until it is gone, then move as usual.
- **Too little space:** only another drive needs space. Before starting, check for the full size plus 2 GB. Count the full length of `stems.i16`, because the copy may not be sparse. If it doesn't fit, move nothing, keep using the old folder, tell the person, and answer `library_unavailable` in the local API.
- **An older app is running:** a second window app won't start beside it. An old command line or web player is covered by the lock.
- **A file is open on Windows:** the rename is refused and the song stays, whole. Try again a minute later.

Song ids don't change, so saved tempos and loops still match. Moved songs are not marked `keep`.

### Which program moves

The window app and `stem-splitter host`. Only one of the two runs at a time (the control socket sees to that), and it stays open, so it can try a locked song again and finish a long copy. Single commands, the MCP server, the demo mode and the web version never move anything. If two movers ever do run together, each song's `writer.lock` in the old folder decides.

A build from source neither turns sharing on nor moves anything unless `STEM_MOVE_LIBRARY=1` is set. A released build needs nothing but the person's yes.

### Before the songs are moved

While sharing is off every program uses the old folder. Once it is on, a program that doesn't move songs uses the folder with more split songs, and the shared library when both have the same number. Only folders with a valid song id and a usable `meta.json` count. So somebody who opens the web version or runs a command before the app has moved anything sees all their songs, in the old folder. After the move the next start uses the shared library. The choice is made once per run and creates nothing.

With too little space after sharing was turned on (the drive filled up in between) the app chooses the same way: usually the old folder, but the shared library if most songs are already there. In the first case it still opens the local API at the shared library's place (`.api/`), so that PMO finds it, and answers `library_unavailable`, also for songs it has in the old folder. In both it tells the person.

### Details of the move

- Songs whose `meta.json` has a newer format than 2, and folders whose name isn't a valid song id here, stay where they are. So does the old copy of a song whose split in the shared library is in a newer format and has no original there, when the old copy has the only one.
- A song in both places waits when the old copy would win and the one in the shared library was used in the last two minutes, because a program may be playing it. This applies only if the one in the shared library has a usable `meta.json`. A song that was only added plays from its original, which stays, so it gets its split also while it is open.
- If the shared library's folder of the song has neither a usable `meta.json` nor an original that can be split, the old copy gives the split even on a tie.
- Files only the old copy has (parts, saved versions, anything unknown) are copied into the shared library's folder before the old copy goes.

## Format numbers and older apps

- The library is format 3. `meta.json` stays at format 2.
- Small additions (new files, new optional keys) don't raise a number. Readers ignore what they don't know.
- A change that would make an older app write something wrong raises `min_writer`. One that would make it read something wrong also raises `min_reader`. Either is written here first.
- **Stem Splitter 2.1.1 and older** never look in the new place. They show an empty library, and what they split goes to the old folder, to be moved next time the new version starts.
- The Python web version moves to the new place in the same release as the C# version.

## Test files for format 3

`native/golden/library-v3/` holds four small libraries, reference mixes and `expected.json`. Python, Stem Splitter's C#, and PMO's Swift and C# run the same checks. `native/golden/README.md` describes every field and says how to run them.
