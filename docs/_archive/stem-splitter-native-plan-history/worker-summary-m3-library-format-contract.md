# Worker Summary: M3 Library Format Contract and Python Conformance

**Status:** Completed
**Start:** 2026-12-01 16:46  **End:** 2026-12-01 16:59
**Commit:** `6245328` (develop, not pushed)

## Work completed (against the checklist)

- [x] `library-format.md`: every file, every `meta.json` key with type and meaning, int16 conversion (the multiply is float32, round half to even), peaks algorithm (edges as `trunc(k * (N / count))` in double, verified equal to `np.linspace(...).astype(int64)`), commit order, `used`, `writer.lock` protocol and timings, following, discovery, creation sequence, pinned ffmpeg/ffprobe commands, trim-or-pad, eviction, per-OS roots, version rule, mixed-version note, golden library description.
- [x] `cache.py`: `touch` sets the mtime of `used`; listing and eviction read it, falling back to `meta.json` `last_used`.
- [x] `cache.py`: root rescanned in `list_tracks` and `evict`; a miss in `has`, `info` and every other accessor looks on disk; meta re-read (by mtime, size, inode) for tracks this process is not writing.
- [x] `cache.py`: `writer.lock` with exclusive create, background heartbeat (5 s), stale takeover by rename-and-verify, meta re-read after taking it, `WriterLockHeld` / `WriterLockLost`, release on completion, `close()` and at exit. `create_track` leaves the creator holding the lock and waits for another creator mid-flight.
- [x] `jobs.py`: follower mode (poll `follow_poll`, default 0.5 s) emitting `chunk_ready` in index order then `done`; takeover on stale or released lock; worker computes other tracks meanwhile; a track finished by another process before this one starts now emits `done`; locks released on `stop`.
- [x] `cache.py`: `default_cache_root` per OS; `kind` and `pinned` honored (pinned never evicted); `fit_length` trims or zero-pads a fresh decode (used in `submit` and `resume`).
- [x] `scripts/make_golden_library.py` and `native/golden/library/` (1.4 MB; complete format 1 file track, partial format 2 track with an unknown key, pinned capture track; `expected.json`). `--check` verifies the committed copy is reproducible.
- [x] Tests: two instances share a root; reader touch leaves meta.json byte-identical; lock exclusion, refresh, stale takeover, displaced writer; follower event order (also stale, released, deleted, already-ready, other-track-meanwhile); real subprocess writer with in-process follower; golden library loads and matches `expected.json`; existing tests pass.
- [x] Web version by hand: `stem-player --fake` on ports 8391 and 8392 with a temp cache dir (never 8377, never the real library). Upload and playback endpoints worked; a second server on the same folder listed the first one's track, and `POST /priority` on it made it follow, with SSE showing `chunk_ready` 0 to 2 then `done`. No lock file left behind.

## Files

`library-format.md`, `stem_splitter/cache.py`, `stem_splitter/jobs.py`, `tests/test_cache.py`, `tests/test_jobs.py`, `tests/test_library_contract.py`, `scripts/make_golden_library.py`, `native/golden/library/**`.

## Tests

- Fast lane (under the merge lock): 244 passed, 17 deselected (pytest, 22 s) and 46/46 node tests; about 23 s total.
- Slow lane (`-m slow`), run once: 17 passed in 37 s.

## Notes for the orchestrator and later milestones

- **Existing tests changed:** the layout test now expects `used` and `writer.lock`; the eviction tests (cache and jobs) build their cache with `recent_use_seconds=0` because the contract's 5-minute rule would otherwise protect tracks made seconds earlier. Defaults follow the contract.
- **Behavior change to know:** `create_track` leaves the creator holding the lock, and `write_chunk` takes it if needed and releases it when the last chunk lands. Code that keeps a `StemCache` alive without a job manager holds locks until `close()`, `release_writer()` or exit (they are released at interpreter exit).
- **M7 must match:** `used` touch on every read; heartbeat independent of chunk progress; after taking the lock, re-read `meta.json`; check the lock is still yours before replacing `meta.json`; eviction protection list (pinned, live lock including your own, used within 5 min, caller's protect set); creator waits for an in-flight creator (folder without meta, live lock or under 5 s old, up to about 60 s).
- **Golden library:** M7 tests must copy it to a temp folder first (opening touches `used`). Chunk hashes are SHA-256 of the little-endian int16 bytes of the `[S][2][start:end]` slice.
- **Hazard documented:** an older process (like the `stem-player` now running) still rewrites `meta.json` from its own copy and ignores locks; running it and a new process as writers of the same track at once is unsafe. Reading is safe, and no migration is needed. Restart the owner's running player to pick up the new code.
- **No contract change was needed.** One interpretation to confirm: the Contracts text says `started` in `writer.lock` without a type; I used Unix seconds (float), consistent with `created`.
- `test_generator_reproduces_the_committed_library` depends on `numpy.sin` giving identical bits across machines; fine on this Mac, could need loosening elsewhere.

## Review Materials

none
