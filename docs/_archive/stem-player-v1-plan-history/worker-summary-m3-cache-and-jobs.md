# Worker Summary: M3 Stem Cache and Job Manager

**Status:** Completed. Commit `d06ff83` on `develop`.

## Work completed

- [x] Track id: `make_track_id(sha256_hex, model)` and `track_id_for_file(path, model)` (streamed hash), first 16 hex plus `-<model>`.
- [x] Layout per track folder: `meta.json`, `source.<ext>`, `stems.i16` (int16 memmap `[S, 2, N]`, pre-allocated sparse), `peaks.json`.
- [x] Atomic chunk commit: samples written and `mmap.flush()`ed, then ready flag set and `meta.json` replaced via fsynced temp file and `os.replace`. If the meta write fails the in-memory flag is rolled back. Tests cover samples-without-flag (treated as missing) and a failed meta replace.
- [x] Float to int16 clamps, scale 32767 both ways (so -1.0 maps to -32767); read gives float32.
- [x] Cache root: `STEM_CACHE_DIR`, constructor arg, else `~/Library/Caches/stem-splitter/`.
- [x] LRU eviction to `max_bytes` (default 20 GB), oldest `last_used` first, skips a `protect` set. `JobManager` runs it after each track completes and protects the focused track (last loaded or prioritized, even if already complete) plus every unfinished job.
- [x] Peaks: `compute_peaks(wav)` min/max of the channel-mean mix in 2000 buckets, written by `submit`/`resume` right after decode. Tracks shorter than 2000 samples get one bucket per sample (no empty buckets), so `buckets` can be below 2000 there.
- [x] Full-stem WAV: `iter_stem_wav` (streamed 16-bit PCM from the memmap, 44-byte header, exact `stem_wav_size` for Content-Length) and `export_stem_wav` (to a file).
- [x] `JobManager` with one worker thread owning the separator.
- [x] Chunk order: first missing chunk at or after the priority index, wrapping to the start.
- [x] `set_priority` takes effect after the chunk in flight (worker re-picks each chunk).
- [x] Loading or prioritizing another track makes it active; previous one pauses with progress kept; when the active one completes the most recently active unfinished track resumes (LIFO).
- [x] Thread-safe subscriptions: `chunk_ready`, `done`, `error`, per track or all tracks.
- [x] Failures become `error` events and the worker keeps going. A failed track can be retried by resubmitting.

## Public API

`stem_splitter/cache.py` (no torch):

- `make_track_id(sha256_hex: str, model: str) -> str`
- `track_id_for_file(path, model: str) -> str`
- `float_to_int16(x) -> np.ndarray`, `int16_to_float(x) -> np.ndarray` (float32)
- `compute_peaks(wav: float32 [2, N], buckets=2000) -> {"buckets", "min", "max"}`
- `default_cache_root() -> Path`
- Exceptions: `TrackNotFound(KeyError)`, `ChunkNotReady`, `TrackIncomplete`
- `StemCache(root=None, max_bytes=20 GiB)`; `.root`, `.max_bytes`
  - `create_track(track_id, *, title, model, sources, num_samples, source_path, chunk_samples=441000, samplerate=44100, channels=2) -> TrackInfo dict` (idempotent; copies source in)
  - `info(track_id) -> TrackInfo dict` (exactly the contract fields); `list_tracks() -> list[TrackInfo]` (most recently used first); `has(track_id) -> bool`
  - `touch(track_id)` (persisted at most once a minute); `source_path(track_id) -> Path`
  - `is_complete(track_id)`, `missing_chunks(track_id) -> list[int]`, `chunk_bounds(track_id, index) -> (start, end)`
  - `write_chunk(track_id, index, stems: float32 [S, 2, n])`
  - `read_chunk(track_id, index) -> float32 [S, 2, n]` (raises `ChunkNotReady` -> 409; `IndexError` out of range; touches the track)
  - `write_peaks(track_id, peaks)`, `has_peaks(track_id)`, `read_peaks(track_id) -> dict`
  - `iter_stem_wav(track_id, stem, block_samples=262144) -> Iterator[bytes]`, `stem_wav_size(track_id, stem) -> int`, `export_stem_wav(track_id, stem, dest) -> Path` (`TrackIncomplete` unless complete; `KeyError` for an unknown stem)
  - `delete(track_id)`, `track_bytes(track_id)`, `total_bytes()`, `evict(protect=None) -> list[str]`

`stem_splitter/jobs.py` (no torch):

- `JobEvent(type, track_id, index=None, message=None)` frozen dataclass; constants `CHUNK_READY`, `DONE`, `ERROR`.
- `JobManager(cache, separator, *, chunk_samples=441000, decode=None)` (`decode` defaults to `stem_splitter.audio.decode`)
  - `start()` (idempotent; the constructor does not start the thread), `stop(timeout=None)`, `wait_idle(timeout=None) -> bool`
  - `submit(source_path, title=None, track_id=None) -> TrackInfo` (see notes)
  - `resume(track_id) -> TrackInfo` (re-decodes the cached source, makes active)
  - `set_priority(track_id, chunk)` (clamps `chunk`; `TrackNotFound` for unknown ids; resumes and activates a cached-but-idle track)
  - `subscribe(track_id | None, fn(JobEvent)) -> unsubscribe()`
  - `status(track_id) -> {"state": "active"|"queued"|"done"|"idle"|"error"|"unknown", "error": str|None}`
  - `active_track() -> str | None`, `delete_track(track_id)`

## Files modified

New: `stem_splitter/cache.py`, `stem_splitter/jobs.py`, `tests/test_cache.py`, `tests/test_jobs.py`. No edits to M2's files; M2's real `engine.py` and `audio.py` were already committed, so no local fake was needed.

## Test status

`.venv/bin/pytest`: 109 passed, 3 deselected, 3.9 s whole fast lane. M3 tests: 27 cache and 24 job tests, about 1 s together, repeated 15 times with no flakes. Job tests use a `FakeSeparator` subclass that records `(track, chunk)` calls and an injected `np.load` decode over tiny `.npy` files.

## Issues or blockers

None.

## Notes for orchestrator and M5

- **Start the worker:** `JobManager.start()` must be called (constructor does not). Call `stop()` on Ctrl+C.
- **`submit` decodes on the calling thread** (so `num_samples` is known for the `TrackInfo` response). Run it in a threadpool from async handlers. A cache hit with a complete track returns immediately with no decode. M5 may pass `track_id` if it hashed while streaming (`make_track_id(hexdigest, separator.name)`).
- **Decode failure** in `submit` emits an `error` event for that id and re-raises (`AudioError` subclasses from M2); map to 422. There is no cache entry in that case.
- **SSE first message:** use `cache.info(id)["chunks_ready"]` plus `jobs.status(id)` (an `error` state carries the message), then live events. Callbacks run on the worker thread; bridge with `loop.call_soon_threadsafe`.
- **WAV endpoint:** check `info["complete"]` before building the `StreamingResponse`; `iter_stem_wav` raises `TrackIncomplete` only on its first `next()`, after headers would be sent. Use `stem_wav_size` for Content-Length.
- **DELETE:** call `jobs.delete_track(id)`, not `cache.delete`, so queued jobs are dropped too.
- **Memory:** each queued job holds its decoded wav (about 85 MB for 4 minutes) until it finishes or fails.
- **Plan wording:** M3's "plan" in `meta.json` is `num_samples` + `chunk_samples` + `num_chunks`; `JobManager` builds `engine.ChunkPlan` from them.
- No contract changes needed.

## Review Materials

none

## Start time and end time

2026-12-01 12:08 (approx) to 2026-12-01 12:35
