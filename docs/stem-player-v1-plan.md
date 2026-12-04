# Stem Player v1 Plan

<a id="top"></a>

## Summary

**Goal:** turn the proof-of-concept `stem-split` CLI into a play-along app. Drag a track into a browser window, playback starts within a few seconds while Demucs keeps separating ahead of the playhead, and a mixer lets you turn any stem up, down, off or solo instantly. The main use: mute the bass and play the part yourself, without the old split, open a DAW, mute a track routine.

**Key objectives:**

- Rework the engine so separation is chunked, order-independent and resumable (today it is WAV-only and whole-file).
- Cache stems on disk so a track you have loaded before opens instantly.
- A local server plus a browser UI: drop zone, transport, one channel strip per stem (fader, mute, solo, meter), recent-tracks library.
- Keep the `stem-split` CLI working, now on top of the new engine and accepting any common audio format.

**Critical success factors:**

- Time from drop to first audio is a few seconds on the Mac Studio (M3 Ultra), and separation never falls behind playback. The model runs on MPS if Demucs works there, otherwise on CPU, decided in [M1](#m1-benchmark-spike).
- No audible seams or clicks at chunk boundaries; stems stay sample-aligned with each other.
- Mute, solo and fader moves are instant and click-free.
- Usable with a bass strapped on: big targets and keyboard shortcuts.

**In scope (v1):** file drop only, runs on the Mac Studio, browser UI served from localhost.

**Out of scope:** live or system audio (Spotify, YouTube), native Mac app, tempo or pitch change. See [Later Phases](#later-phases).

### Milestone Progress Tracker

| Milestone | Model | Status | Duration (min) | Notes |
|---|---|---|---|---|
| M1 Benchmark spike | Sonnet | ✅ Done | 24 | Gate passed: MPS on torch 2.6.0, `htdemucs` 51x realtime, 0.35 s warm chunk. 10 s chunks, 0.5 s margin |
| M2 Streaming engine | Opus (seam correctness, core risk) | ✅ Done | 13 | Margin seams failed; shipped a crossfade on Demucs' own window grid, chunks bit-identical to whole file |
| M3 Stem cache and job manager | Sonnet | ✅ Done | 7 | Commit `d06ff83`; 51 tests, no flakes over 15 runs |
| M4 Testing: engine and cache | Sonnet | ✅ Done | 3 | Commit `871d440`; fast 134 in 7 s, slow 16 in 30 s; no source bugs |
| M5 Local server API | Sonnet | ✅ Done | 5 | Commit `f6a6eb6`; SSE `state` event added to the contract |
| M6 Testing: API | Sonnet | ✅ Done | 5 | Commit `731db15`; 50 deterministic API tests, no server bugs |
| M7 UI design and shell | Opus (new screen, look is the deliverable) | ✅ Done | 20 | Commit `0b55da3`; `mock-api.js` defines the `api.js` interface |
| M8 Browser playback engine | Sonnet | ✅ Done | 13 | Commit `231d6e4`; gapless verified at 0 sample error, no AudioWorklet needed |
| M9 Integration and hands-on sign-off | Sonnet | ✅ Done | 8 | Commits `38d1ed1`, `6b3c086`; about 25x realtime; owner signed off 2026-12-01 |
| M10 Docs and wrap-up | Haiku | ✅ Done | 2 | Commit `79f6017`; README, CLAUDE.md, `BACKLOG.md`, version 0.2.0 |

## Table of Contents

- [Summary](#summary)
- [Architecture and Decisions](#architecture-and-decisions)
- [Contracts](#contracts)
- [Shared Worker Rules](#shared-worker-rules)
- [M1 Benchmark Spike](#m1-benchmark-spike)
- [M2 Streaming Engine](#m2-streaming-engine)
- [M3 Stem Cache and Job Manager](#m3-stem-cache-and-job-manager)
- [M4 Testing: Engine and Cache](#m4-testing-engine-and-cache)
- [M5 Local Server API](#m5-local-server-api)
- [M6 Testing: API](#m6-testing-api)
- [M7 UI Design and Shell](#m7-ui-design-and-shell)
- [M8 Browser Playback Engine](#m8-browser-playback-engine)
- [M9 Integration and Hands-On Sign-Off](#m9-integration-and-hands-on-sign-off)
- [M10 Docs and Wrap-Up](#m10-docs-and-wrap-up)
- [Later Phases](#later-phases)
- [Parallel Development Recommendations](#parallel-development-recommendations)
- [Follow Ups](#follow-ups)
- [Progress Log / Notes](#progress-log--notes)

## Architecture and Decisions

```text
 browser (Web Audio)                    Python process (stem-player)
┌──────────────────────┐   HTTP + SSE  ┌────────────────────────────────┐
│ UI: drop, transport, │ ────────────► │ FastAPI server                 │
│ mixer strips         │               │   └ JobManager (1 worker)      │
│ player.js: chunk     │ ◄──────────── │       └ DemucsSeparator        │
│ scheduler + gains    │  stem chunks  │   └ StemCache (disk, memmap)   │
└──────────────────────┘               └────────────────────────────────┘
```

**How "real time" works.** The whole file is on disk the moment it is dropped, so only separation is progressive. The track is cut into fixed chunks (about 10 seconds, tuned in M1). Each chunk is separated on its own, with a margin of surrounding audio as context, and written to the cache. The browser plays chunks as they arrive. Mixing is just four gain nodes, so fader moves cost nothing. If you seek past what is separated, the server jumps to that chunk next.

**Decisions baked in (answers recorded in [Follow Ups](#follow-ups) where noted):**

| Area | Decision | Why |
|---|---|---|
| Decode | `ffmpeg` subprocess to float32, stereo, 44.1 kHz | Any format; replaces the linear-interpolation resampler. `ffmpeg` is already at `/usr/local/bin/ffmpeg`. |
| Player model | `htdemucs` (FU1) | `htdemucs_ft` is a bag of four models, roughly four times slower. CLI default stays `htdemucs_ft`. |
| Stems | 4: drums, bass, other, vocals (FU2) | UI is driven by the model's source list, so 6-stem works later. |
| Device | MPS, with `torch==2.6.0` and `torchaudio==2.6.0` pinned (decided in M1, FU8) | Torch 2.5.1 fails on MPS; 2.6.0 runs `htdemucs` at 51x realtime vs 3.3x on CPU. See `benchmark-results.md`. |
| Chunking | Stateless `separate_chunk(index)`; each chunk runs the Demucs windows that touch it on a grid fixed from sample 0 and blends them with Demucs' own weights (M2) | Makes out-of-order work, resume and seek-priority trivial, and chunked output is bit-identical to a whole-file pass. A plain context margin left audible bass seams. |
| Normalization | Whole-track mean and std, computed once after decode | Same as today's CLI; keeps chunks consistent with each other. |
| Cache | `~/Library/Caches/stem-splitter/`, int16 memmap per track, 20 GB LRU cap (FU4) | About 170 MB per 4-minute track. |
| Track identity | SHA-256 of file bytes + model name | Same file dropped twice is an instant cache hit. |
| Server | FastAPI + uvicorn, bound to `127.0.0.1:8377` (FU3) | Small, testable with `TestClient`. |
| UI | Vanilla ES modules, no build step, no npm dependencies | Nothing to install or bundle; `node --test` covers pure logic. |
| Playback | Web Audio, `AudioContext` at 44.1 kHz, one source node per stem per chunk, all started on the same context time | Sample-accurate stem sync without an AudioWorklet. |
| Mixer memory | Last-used mixer state, global (FU6) | Bass stays muted from track to track. |

**Environment observed 2026-12-01:** Mac Studio, Apple M3 Ultra, 512 GB RAM, Python 3.12.13 venv at `.venv/` (`.python-version` says 3.11, reconciled in M1), demucs 4.0.1, torch 2.5.1, MPS reported available but Demucs failed on it in a quick test (see FU8), no Demucs weights cached yet, node v22.20.0 (Volta).

[Return to Top](#top)

## Contracts

These are fixed so milestones can be built in parallel. A worker who needs to change one stops and reports it in the summary instead of changing it alone.

### Engine (Python)

```python
# stem_splitter/engine.py
SAMPLERATE = 44100
CHANNELS = 2

@dataclass(frozen=True)
class ChunkPlan:
    num_samples: int
    chunk_samples: int          # fixed for a track; last chunk may be shorter
    @property
    def num_chunks(self) -> int: ...
    def bounds(self, index: int) -> tuple[int, int]: ...   # [start, end) in samples

class Separator(Protocol):
    name: str                   # model name
    sources: list[str]          # e.g. ["drums", "bass", "other", "vocals"]
    def prepare(self, wav: np.ndarray) -> "PreparedTrack": ...
        # wav: float32 [2, N] at 44.1 kHz. Computes normalization once.
    def separate_chunk(self, track: "PreparedTrack", plan: ChunkPlan, index: int) -> np.ndarray: ...
        # returns float32 [S, 2, n] for chunk `index`. Stateless, any order,
        # same result regardless of which chunks ran before.

class DemucsSeparator(Separator): ...   # real model on the device M1 recommends
class FakeSeparator(Separator): ...     # instant, deterministic; optional per-chunk delay
```

`FakeSeparator` returns each stem as `input * 0.25` (so the stems sum to the input) with four sources named like the real model. It is used by the fast test lane and by `stem-player --fake` for UI work.

### HTTP API

Base `http://127.0.0.1:8377`. JSON unless noted.

| Method and path | Purpose |
|---|---|
| `GET /api/health` | `{ model, model_ready, device }` |
| `POST /api/tracks` (multipart `file`) | Register the file, start or resume separation, make it the active track. Returns `TrackInfo`. |
| `GET /api/tracks` | Library: `TrackInfo[]`, most recently used first. |
| `GET /api/tracks/{id}` | `TrackInfo` |
| `DELETE /api/tracks/{id}` | Remove from cache. |
| `GET /api/tracks/{id}/events` | SSE: `chunk_ready {index}`, `done`, `error {message}`. |
| `GET /api/tracks/{id}/chunks/{n}` | Binary stem audio for chunk `n`. `409` if not separated yet. |
| `POST /api/tracks/{id}/priority` `{ "chunk": n }` | Separate from chunk `n` onward next (seek, buffering). Also makes the track active. |
| `GET /api/tracks/{id}/peaks` | Waveform overview of the original mix: `{ buckets, min[], max[] }`. |
| `GET /api/tracks/{id}/stems/{name}.wav` | Full stem as WAV for DAW use. `409` until the track is complete. |

```jsonc
// TrackInfo
{
  "id": "9f2c1a7b3d4e5f60-htdemucs",
  "title": "song name from filename",
  "model": "htdemucs",
  "sources": ["drums", "bass", "other", "vocals"],
  "samplerate": 44100,
  "channels": 2,
  "num_samples": 10584000,
  "duration": 240.0,
  "chunk_samples": 441000,
  "num_chunks": 24,
  "chunks_ready": [true, true, false, "..."],
  "complete": false
}
```

**SSE wire format (from M5).** Standard `event:` and `data:` lines, one JSON object per event. `state` always comes first on connect: `{"track": TrackInfo, "state": "active|queued|done|error|idle", "error": null|"message"}`. Then `chunk_ready` `{"index": n}`, `done` `{}`, `error` `{"message": "..."}`, plus `: keepalive` comments about every 15 s. The server does not close the stream on `done` or `error`; the client closes it. Additive extras: `/api/health` may carry `model_error`; `POST .../priority` returns `TrackInfo`.

**API module (from M7, `web/mock-api.js`).** `api.js` exports `health()`, `uploadTrack(file, { onProgress? })`, `listTracks()`, `getTrack(id)`, `deleteTrack(id)`, `getPeaks(id)`, each a promise that rejects with an `Error` whose message a person can read. Chunk, priority and SSE calls are internal to the player.

**Chunk payload:** `application/octet-stream`, little-endian float32, planar, in the order `stem0.L, stem0.R, stem1.L, stem1.R, ...`, each plane `n` samples long. Response headers: `X-Chunk-Samples: n`, `X-Stems: S`, `X-Channels: 2`. One request returns every stem for the chunk so stems can never arrive out of step.

### Player (JavaScript)

```js
// stem_splitter/web/player.js
// export function createPlayer({ apiBase }) -> Player
player.load(trackInfo)                 // TrackInfo from the API
player.play(); player.pause(); player.seek(seconds)
player.setGain(stem, db)               // +6 down to -60; -60 is treated as silence
player.setMute(stem, on); player.setSolo(stem, on)
player.setMasterGain(db)
player.getState()
//  { status: 'empty'|'loading'|'ready'|'playing'|'paused'|'buffering'|'error',
//    position, duration, chunksReady: boolean[],
//    stems: [{ name, gainDb, mute, solo }], masterDb, error? }
player.getLevels()                     // { [stem]: 0..1 }, poll from requestAnimationFrame
player.on('state' | 'progress' | 'ended' | 'error', fn)   // returns unsubscribe
```

`mock-player.js` (M7) implements the same interface with simulated progress and no audio.

[Return to Top](#top)

## Shared Worker Rules

Every milestone prompt includes these.

- **Complete every item.** Workers finish ALL items in their milestone. Do not skip an item because it looks low priority or slightly out of scope. If you think an item should be removed or deferred, say so in your summary for the orchestrator to decide, and still attempt it unless it is truly blocked.
- **Branch:** work directly on `develop`. No feature branches. Do not push.
- **Commits:** commit completed work without asking. Write commit messages as a human developer would, with no AI attribution or co-author trailers of any kind.
- **Python:** use the repo venv (`.venv/bin/python`, `.venv/bin/pytest`). Add dependencies in `pyproject.toml`, never with a bare `pip install`.
- **Node:** no npm dependencies. Tests run with the built-in runner: `node --test tests/js/*.test.js`. Never `sudo npm install`.
- **Contracts:** the [Contracts](#contracts) section is fixed. Report a needed change; do not make it unilaterally.
- **Test lanes:**
  - Fast lane, run on every merge: `.venv/bin/pytest && node --test tests/js/*.test.js`. Uses `FakeSeparator` only. **Budget: under 60 seconds wall time.**
  - Slow lane, real model: `.venv/bin/pytest -m slow`. Runs in M4 and M9 and before any release, never in the per-merge gate. Anything that loads Demucs or asserts wall-clock time is marked `slow`.
  - A test that is flaky is fixed or moved to the slow lane in the milestone that finds it. No standing "known flaky" list.
  - Workers run targeted tests while working and the full fast lane once before committing.
- **Tests:** cover consequential logic (chunk math, cache, job ordering, mixer logic). Skip trivial pass-throughs.
- **Docs:** new markdown files use lowercase-hyphenated names and go in the repo root. Never move or rename `CLAUDE.md`, `RESUME.md` or `BACKLOG.md`.
- **Finish:** commit, then write a summary to `.orchestrator/worker-summary-[milestone-slug].md`, then prompt the user to close or clear the context.

[Return to Top](#top)

## M1 Benchmark Spike

**Model:** Sonnet. **Depends on:** nothing. **Blocks:** everything.

Prove the premise before building on it: separation on this machine runs comfortably faster than playback, and the first chunk comes back fast. Also decide which device runs the model (FU8). Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

**Before dispatch:** the orchestrator asks the owner to place one or two songs he knows well in `test-tracks/` (FU7), and waits for a yes or a "go without" before dispatching M1.

- [x] Confirm the environment still matches the one recorded in [Architecture and Decisions](#architecture-and-decisions) (`.venv` on Python 3.12.13, demucs, torch, MPS reported available, `ffmpeg` on PATH).
- [x] Reconcile `.python-version` (3.11) with the venv's Python (3.12.13) so they name the same version. Note the change in the summary.
- [x] Add `test-tracks/` to `.gitignore` and create the folder if missing. The owner's real songs are expected there (FU7); use them for every measurement. Fall back to synthetic audio only if the folder is empty, and say so in the results.
- [x] Download the weights for `htdemucs`, `htdemucs_ft` and `htdemucs_6s` before measuring (network needed; none are cached on this machine). Download time does not count toward load time.
- [x] Write `scripts/benchmark.py`. Input: an audio file path, default the first file in `test-tracks/`, otherwise a generated 4-minute synthetic signal. Takes a `--device` flag (`cpu` or `mps`).
- [x] Confirm whether the real pretrained `htdemucs` runs on MPS with the current torch (2.5.1), with and without `PYTORCH_ENABLE_MPS_FALLBACK=1`. If it fails, try a newer torch in a scratch venv outside the repo's `.venv` and repeat. Record the torch version, the result and any error text.
- [x] For each of `htdemucs`, `htdemucs_ft`, `htdemucs_6s`, on CPU and on MPS wherever MPS works, measure: model load time, whole-file separation wall time, realtime factor (audio seconds per wall second), time to separate one 10-second chunk cold and warm, peak memory.
- [x] Record the model's native segment length and whether `PYTORCH_ENABLE_MPS_FALLBACK=1` is needed on the recommended setup.
- [x] Try chunk lengths of about 5, 10 and 20 seconds with context margins of 0.5, 1 and 2 seconds on the fastest device. Report cost overhead for each.
- [x] Write results to `benchmark-results.md` in the repo root, ending with a recommended device, torch version to pin (or "keep 2.5.1"), chunk length, context margin and player default model. Recommend MPS only if it works and beats CPU on realtime factor and warm first chunk.
- [x] **Gate:** on the recommended device, the recommended model must hold a realtime factor of at least 3 and return a warm first chunk in 3 seconds or less. If it does not, stop, say so at the top of the summary, and the orchestrator pauses for the user before any other milestone starts.

[Return to Top](#top)

## M2 Streaming Engine

**Model:** Opus (streaming seam correctness, the core technical risk). **Depends on:** M1. **Files:** `stem_splitter/audio.py`, `stem_splitter/engine.py`, `stem_splitter/cli.py`.

Split the monolithic CLI into a reusable engine that implements the [Engine contract](#engine-python). Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] `audio.decode(path)`: `ffmpeg` to float32 `[2, N]` at 44.1 kHz. Mono is duplicated, more than two channels are downmixed by `ffmpeg`. Clear errors for a missing `ffmpeg` binary and for unreadable or non-audio files.
- [x] `audio.encode_wav` and `audio.encode_mp3` (MP3 through `ffmpeg`). Remove the undeclared `lameenc` import.
- [x] `ChunkPlan` with bounds math, short final chunk, and tracks shorter than one chunk.
- [x] `DemucsSeparator`: load the model once, move it to the device recommended in `benchmark-results.md` (not hard-coded MPS), set `PYTORCH_ENABLE_MPS_FALLBACK=1` before torch is used only if M1 says it is needed, run under `torch.inference_mode()`, and warm up with one dummy pass so the first real chunk is not the cold one.
- [x] `prepare(wav)`: whole-track normalization, matching today's CLI.
- [x] `separate_chunk(track, plan, index)`: stateless, with the context margin recommended in `benchmark-results.md`, trimmed back to exact chunk bounds. Order-independent: chunk 7 computed first equals chunk 7 computed last.
- [x] Seam quality, on a `test-tracks/` file when one is present, synthetic audio otherwise. Reassemble a track from chunks and compare with a whole-file `apply_model` reference. Report per-stem SNR. Measure sample-to-sample discontinuity at seams and require it to sit within 1.5 times the track's median discontinuity at non-seam positions. If seams fail, add a short crossfade tail to the chunk scheme (inside the engine, the contract's output shape does not change) and re-measure.
- [x] `FakeSeparator` per the contract, with an optional per-chunk delay.
- [x] Rebuild `cli.py` on the engine. Same flags and output layout as today, now accepting any `ffmpeg`-readable input. `get_device`, `MODELS` and `DEFAULT_MODEL` stay importable from `stem_splitter.cli`. `get_device` returns the device M1 recommends (today it picks MPS whenever MPS is available); update `test_mps_on_apple_silicon` to match if CPU was chosen.
- [x] Add `numpy` as an explicit dependency in `pyproject.toml`.
- [x] If `benchmark-results.md` pins a torch version, apply the pin in `pyproject.toml` and reinstall the repo `.venv` with it.
- [x] Keep the existing test suite green, updating tests the refactor touches.

[Return to Top](#top)

## M3 Stem Cache and Job Manager

**Model:** Sonnet. **Depends on:** M1 (builds against the Engine contract with `FakeSeparator`; if M2 has not landed, write a minimal local fake and delete it when M2 merges). **Files:** `stem_splitter/cache.py`, `stem_splitter/jobs.py`.

Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] Track id: first 16 hex characters of the SHA-256 of the file bytes, plus `-<model>`.
- [x] Cache layout, one folder per track id: `meta.json` (title, model, sources, chunk plan, per-chunk ready flags, last-used time), `source.<ext>` (the original file, for resume), `stems.i16` (int16 memmap shaped `[S, 2, N]`), `peaks.json`.
- [x] Atomic chunk commit: write and flush chunk samples first, then set the ready flag and replace `meta.json` by temp file and rename. A crash never leaves a flag set for missing data.
- [x] Float to int16 with clamping on write, int16 to float32 on read.
- [x] Cache root defaults to `~/Library/Caches/stem-splitter/`, overridable by `STEM_CACHE_DIR` or a constructor argument.
- [x] LRU eviction down to a size cap (default 20 GB), run after a track completes. Never evict the active track.
- [x] Peaks: min and max of the original mix in 2000 buckets, computed right after decode.
- [x] Full-stem WAV export from the memmap for a completed track.
- [x] `JobManager`: one worker thread that owns the `Separator` (one separation job at a time).
- [x] Chunk order for the active track: the first missing chunk at or after the priority index, wrapping to the start when it reaches the end.
- [x] `set_priority(track_id, chunk)` takes effect after the chunk currently being computed.
- [x] Loading or prioritizing a different track makes it active. The previous track pauses with its partial progress kept, and resumes automatically once the active track is complete.
- [x] Thread-safe subscriptions delivering `chunk_ready`, `done` and `error` per track.
- [x] A failure in one track (bad file, model error) is reported as an `error` event and does not kill the worker thread.

[Return to Top](#top)

## M4 Testing: Engine and Cache

**Model:** Sonnet. **Mode:** unit and integration. **Depends on:** M2, M3.

Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

Fast lane (`FakeSeparator`, no model):

- [x] `ChunkPlan`: bounds, exact-multiple length, short final chunk, track shorter than one chunk.
- [x] Decode: WAV, MP3, FLAC, mono and 48 kHz fixtures, generated once per test session with `ffmpeg` and reused. Non-audio file raises the documented error.
- [x] Cache: miss then hit for the same bytes, different id for a different model, int16 round trip within tolerance, clamping.
- [x] Cache crash safety: a chunk written without its flag is recomputed on resume; a flagged chunk is never recomputed.
- [x] LRU eviction removes oldest first, respects the cap, and never removes the active track.
- [x] `JobManager`: default order, order after `set_priority`, wrap-around, switching active track and automatic resume of the paused one, event sequence, error isolation.
- [x] Peaks have the right bucket count and bound the signal.

Slow lane (`@pytest.mark.slow`, real model):

- [x] Chunked reassembly against whole-file reference, on a `test-tracks/` file when present and synthetic audio otherwise: seam discontinuity criterion from M2 holds, and SNR is reported in the test output.
- [x] Out-of-order chunk computation gives the same samples as in-order, within float tolerance.
- [x] `stem-split` end to end on an MP3 input writes four stems of the right length.

Gate:

- [x] Fast lane is green and under 60 seconds. If it is over, fix that in this milestone.
- [x] Slow lane is green. Record its run time in the summary.

[Return to Top](#top)

## M5 Local Server API

**Model:** Sonnet. **Depends on:** M3 (and M2 for the real separator). **Files:** `stem_splitter/server.py`, `pyproject.toml`.

Implements the [HTTP API contract](#http-api). Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] Add dependencies: `fastapi`, `uvicorn`, `python-multipart`; dev: `httpx`.
- [x] `stem-player` console script. Flags: `--port` (default 8377), `--host` (default `127.0.0.1`), `--model` (default from FU1), `--cache-dir`, `--fake` (use `FakeSeparator`), `--fake-delay <seconds>`, `--no-browser`.
- [x] On start, load the model in the background so the server answers immediately. `/api/health` reports `model_ready`.
- [x] Open the default browser at the server URL unless `--no-browser`.
- [x] Every endpoint in the contract, with the exact chunk payload layout and headers.
- [x] `POST /api/tracks` streams the upload to disk while hashing, returns immediately on a cache hit, and rejects non-audio with a `422` and a readable message. Upload limit 500 MB.
- [x] SSE endpoint sends the current state on connect (so a late subscriber misses nothing), then live events, and closes cleanly when the client disconnects.
- [x] Serve the static UI from `stem_splitter/web/` at `/` (a placeholder `index.html` is fine if M7 has not landed). Include the folder as package data.
- [x] Clean shutdown on Ctrl+C: the worker thread stops after its current chunk and `meta.json` is consistent.

[Return to Top](#top)

## M6 Testing: API

**Model:** Sonnet. **Mode:** integration, `TestClient` with `FakeSeparator` and a temp cache dir. **Depends on:** M5.

Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] Upload returns a valid `TrackInfo`; uploading the same bytes again returns the same id and triggers no recomputation.
- [x] Chunk fetch: byte length equals `S * 2 * n * 4`, planar order is correct (use a fake with a distinct constant per stem and channel), final short chunk is right, headers are present.
- [x] `409` for a chunk that is not ready and for a stem WAV on an incomplete track; `404` for unknown ids.
- [x] SSE: state on connect, then `chunk_ready` in the expected order, then `done`.
- [x] `priority` changes the order of later `chunk_ready` events.
- [x] Library listing order, `DELETE` removes the track and its files.
- [x] Non-audio upload returns `422` with a message.
- [x] Peaks and stem WAV export return well-formed data.
- [x] Fast lane still green and under 60 seconds.

[Return to Top](#top)

## M7 UI Design and Shell

**Model:** Opus (new screen, the look and feel are the deliverable). **Depends on:** M1 only; builds against `mock-player.js`. **Files:** `stem_splitter/web/index.html`, `styles.css`, `app.js`, `mock-player.js`.

**Design brief.** This is a rehearsal tool used by someone holding a bass, a few feet from the screen. Apply real front-end craft: deliberate spacing and hierarchy, a cohesive palette, subtle transitions, considered micro-interactions. It should feel like a hand-designed piece of audio gear, not generic generated UI. Take cues from Logic Pro channel strips and hardware mixers; dark theme; one distinct color per stem used consistently on strip, meter and labels. Use the `frontend-design` skill. Vanilla ES modules, no build step, no dependencies. Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] Empty state: the whole window is the drop target, with a clear invitation and a visible drag-over state. A file picker button as a fallback.
- [x] Transport: large play/pause, elapsed and total time, seek bar drawn over the waveform peaks with a clear overlay showing which regions are separated so far.
- [x] One channel strip per entry in `sources` (never hard-code four): name, vertical fader in dB with double-click to reset to 0, large mute and solo buttons, level meter.
- [x] Master volume.
- [x] Status treatment for each player state: loading (model warming or first chunk), playing while still separating, fully separated, buffering, error with a readable message.
- [x] Library drawer: recent tracks, click to load, delete with confirmation done in-page (no browser `confirm` dialog).
- [x] Keyboard: Space play/pause, Left and Right seek 5 seconds, `1` to `9` toggle mute on that strip, Shift + number toggles solo, `0` clears all mutes and solos. Shortcuts are shown in the UI.
- [x] Hit targets sized for use at arm's length; layout holds from a laptop-width window up to a large display.
- [x] `mock-player.js` implementing the [Player contract](#player-javascript) with simulated separation progress, moving position and fake meter levels, selectable with `?mock=1`.
- [x] `app.js` talks only to the Player interface and the API module, so swapping the mock for the real player needs no UI changes.

[Return to Top](#top)

## M8 Browser Playback Engine

**Model:** Sonnet. **Depends on:** M5 (develop against `stem-player --fake --fake-delay 0.3`). **Files:** `stem_splitter/web/player.js`, `api.js`, `mixer-logic.js`, `tests/js/`.

Implements the [Player contract](#player-javascript). Keep everything that can be pure (math, planning, mute and solo resolution) in `mixer-logic.js` so it is testable without a browser. Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] `api.js`: upload, track info, library, delete, chunk fetch into `Float32Array` planes, peaks, priority, SSE subscription.
- [x] `AudioContext` created at 44.1 kHz on first user gesture. Graph: per-stem gain into per-stem analyser into master gain into destination.
- [x] Chunk scheduler: for each chunk, one `AudioBufferSourceNode` per stem, all started at the same context time; consecutive chunks scheduled at exact sample-multiple offsets so boundaries are gapless. Keep at least two chunks scheduled ahead.
- [x] Pause, resume and seek: stop scheduled nodes and reschedule from the exact offset inside the chunk. Position reporting is derived from the context clock.
- [x] Buffering: if the next chunk is not ready, enter `buffering`, post `priority`, and resume automatically when it arrives. Seeking into an unseparated region does the same.
- [x] Mute and solo resolution as a pure function: any solo silences every non-solo stem; mute wins over solo on the same stem. Gain changes ramp over about 15 ms so there are no clicks.
- [x] Memory window: keep decoded chunks from 30 seconds behind to 120 seconds ahead of the playhead, drop the rest, refetch on demand.
- [x] `getLevels()` from the analysers.
- [x] Persist stem gains, mutes, solos and master to `localStorage` (global, last used) and restore on load, matching stems by name.
- [x] `ended` at the end of the track; play after end restarts from the beginning.
- [x] Node tests in `tests/js/`: mute and solo matrix, dB to gain, chunk index and offset math, scheduling plan (given position and ready flags, which chunks to schedule and when), eviction window, state restore with a different stem list.
- [x] If chunk boundaries click despite matched sample rates, move playback to an `AudioWorklet` ring buffer behind the same contract and say so in the summary.

[Return to Top](#top)

## M9 Integration and Hands-On Sign-Off

**Model:** Sonnet. **Mode:** integration tests, plus a hands-on pass with the user (visual sign-off is folded into the hands-on pass; no screenshots). **Depends on:** M5, M7, M8.

Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] Wire `app.js` to the real `player.js`. The mock stays available at `?mock=1`.
- [x] Slow-lane end-to-end test: start the server with the real model on a temp cache, upload a fixture, wait for `done`, fetch every chunk, check the stems sum to roughly the original and that a second upload is an instant cache hit.
- [x] Fast lane green and under 60 seconds; slow lane green.
- [x] Measure and record in the summary, on a real track if `test-tracks/` has one: seconds from drop to first audio, and total separation time against track length.
- [x] Track label from tags: read the title and artist tags with `ffprobe` at upload; `title` is `Artist - Title` when both exist, the tag title alone when there is no artist, and the filename without extension otherwise (added 2026-12-01 at the owner's request).
- [x] Fix defects found by the worker's own pass through the checklist below before handing off.
- [x] **Pause for user sign-off** on the hands-on checklist. The orchestrator hands the user the start command, URL and checklist exactly as written here.

**Hands-on checklist (user).**

Start: `cd ~/git/stem-splitter && source .venv/bin/activate && stem-player`. The browser opens at `http://127.0.0.1:8377/`. No login. Have one or two songs you know well ready to drag in.

- [x] Drag a song onto the window. Expected: playback is available within a few seconds, and the seek bar shows the separated region growing ahead of the playhead.
- [x] Press Space, then `2` (bass strip). Expected: bass drops out instantly with no click; the rest of the mix sounds intact.
- [x] Play along for a full song with bass muted. Expected: no gaps, clicks or drift between stems at any point.
- [x] Solo each stem in turn. Expected: only that stem is heard; meters match what you hear.
- [x] Move faders during playback. Expected: smooth level change, no zipper noise.
- [x] Seek far ahead into a region not yet separated. Expected: a short buffering state, then playback resumes from there.
- [x] Drop a second song mid-playback. Expected: it takes over, and the first song is still in the library.
- [x] Reload the page and load the first song from the library. Expected: opens instantly, mixer still has bass muted.
- [x] Judge the look: strips readable and buttons hittable from playing distance; nothing feels generic or cramped.
- [x] Drop a non-audio file. Expected: a readable error, app still usable.

[Return to Top](#top)

## M10 Docs and Wrap-Up

**Model:** Haiku. **Depends on:** M9 signed off.

Workers must complete ALL items (see [Shared Worker Rules](#shared-worker-rules)).

- [x] `README.md`: what the player is, `stem-player` usage and flags, supported formats, the `ffmpeg` requirement, cache location and size cap, keyboard shortcuts, the two test lanes, the device the model runs on and the pinned torch version (from `benchmark-results.md`).
- [x] `CLAUDE.md`: add the `stem-player` command, the test commands, the module layout, the device and the torch pin.
- [x] If M1 chose CPU, remove or correct the MPS claims in `README.md` and `CLAUDE.md` (the "MPS (Metal) acceleration" overview line in both, and the "PyTorch with MPS backend" stack line in `CLAUDE.md`).
- [x] Bump the version in `pyproject.toml` to `0.2.0` and update the description (drop "with Apple Silicon acceleration" if CPU was chosen).
- [x] Create `BACKLOG.md` in the repo root from [Later Phases](#later-phases) plus anything deferred during the build.
- [x] Fill in the Duration column and final notes in the tracker; add a closing Progress Log entry.

[Return to Top](#top)

## Later Phases

Not part of v1. Recorded so v1 choices do not block them.

- **A/B loop (first item after v1, FU5):** loop a section of the track for learning a part; a modest addition to the scheduler and seek bar.
- **Live or system audio** (Spotify, YouTube): capture system output, separate with a few seconds of delay, play the delayed mix. The stateless chunk engine is the piece this would reuse.
- **Native Mac app:** wrap or replace the browser UI once the workflow has proved itself.
- **Other practice tools:** slow down without pitch change, transpose, count-in.
- **6-stem model** polish (guitar and piano strips).
- **Record yourself** over the mix and export.
- **Use from another machine** on the LAN with proper access control.

[Return to Top](#top)

## Parallel Development Recommendations

**Sequential blockers:**

- **M1** blocks everything (go/no-go gate, and it sets the device, torch pin and chunk parameters).
- **M9** needs M5, M7 and M8, and ends in a user pause.
- **M10** runs last.

**Parallel groups:**

| Group | Milestones | Starts after | Notes |
|---|---|---|---|
| A | M2, M3, M7 | M1 | Disjoint files. M3 uses `FakeSeparator` per the contract. M7 uses the mock player. |
| B | M4, M5 | M2 + M3 | M4 touches `tests/` only; M5 touches `server.py` and `pyproject.toml`. |
| C | M6, M8 | M5 | M6 in `tests/`, M8 in `stem_splitter/web/` and `tests/js/`. M7 and M8 share the `web/` folder but not files. |

`pyproject.toml` is edited by M2 and M5. They are in different groups, so there is no conflict as long as the groups run in order.

**Gap-filling prompts.** When a milestone comes back with items skipped or partly done, the follow-up prompt must:

- Follow the same structure as the original milestone prompt (header, mission statement, reference to this planning document, shared worker rules).
- Be labeled as gap-filling work, for example "Worker Context: M5 Local Server API - Gap Fill".
- State what the original attempt already completed and which files it changed.
- List other active workers and the files or folders they own, to avoid conflicts.
- End with the standard completion steps: commit code changes first, write the summary to `.orchestrator/worker-summary-[milestone-slug]-gap.md`, then prompt the user to close or clear the context.

**Orchestrator context management.** Dispatching several prompts at once can fill the orchestrator's context. The orchestrator watches its own usage and, when it is getting close to the limit, asks the user to run `/compact` while workers are busy. After compacting it resumes by reading `.orchestrator/state.json`.

[Return to Top](#top)

## Follow Ups

All follow ups below were answered by the owner on 2026-12-01. FU8 is settled by measurement in M1.

- **FU1. Which model should the player default to?** Matters for M5 (default flag) and for how fast the first chunk arrives. **Default:** `htdemucs`. **Alternatives:** `htdemucs_ft` if M1 shows it still holds a realtime factor of 3 or more with a warm first chunk under 3 seconds; or a model picker in the UI.
  - Answered: keep `htdemucs` (2026-12-01)
- **FU2. Four stems or six?** Matters for M7 layout polish. **Default:** four (drums, bass, other, vocals); the UI is data-driven so `--model htdemucs_6s` runs, just unpolished. **Alternative:** make six-stem a first-class option in v1.
  - Answered: keep four stems (2026-12-01)
- **FU3. Will you ever open the UI from another machine (laptop to the Mac Studio)?** Matters for M5. **Default:** localhost only. `--host` exists, but there is no authentication, so anything else on the network could reach it. **Alternative:** add LAN access with a simple shared token.
  - Answered: keep localhost only (2026-12-01)
- **FU4. Cache location and size.** Matters for M3. **Default:** `~/Library/Caches/stem-splitter/`, 20 GB cap, int16 (about 170 MB per 4-minute track, so roughly 115 tracks). **Alternatives:** a different folder or cap; FLAC on completion to roughly halve the size at the cost of complexity.
  - Answered: keep `~/Library/Caches/stem-splitter/`, 20 GB cap, int16, no FLAC; the disk has 917 GB free (2026-12-01)
- **FU5. A/B loop in v1?** Matters for M7 and M8. **Default:** no, it is in Later Phases. **Alternative:** include it; it is a modest addition to the scheduler and seek bar and very useful for learning a part.
  - Answered: stays out of v1, and is the first item after v1 in [Later Phases](#later-phases) (2026-12-01)
- **FU6. Should the mixer remember settings globally or per track?** Matters for M8. **Default:** global last-used, so bass stays muted from song to song. **Alternative:** per track, with a global default for new tracks.
  - Answered: keep global last-used (2026-12-01)
- **FU7. Real songs for testing.** Matters for M1 numbers and M9. **Default:** automation uses synthetic audio and `FakeSeparator`; you use your own songs in the hands-on pass. **Alternative:** put one or two songs you know well in `test-tracks/` (gitignored) before M1 so the benchmark and seam checks run on real music.
  - Answered: changed to the alternative. The owner puts one or two songs he knows well in `test-tracks/` before M1 starts; synthetic audio remains the fallback if the folder is empty (2026-12-01)
- **FU8. Which device runs the model, MPS or CPU?** Matters for M1 (what to measure), M2 (`DemucsSeparator` device, torch pin) and M10 (docs). **Default:** decide in M1 by measurement. **Alternatives:** force CPU now and skip the MPS work; or force MPS and accept the fallback and version risk.
  - Answered: M1 decides by measurement. It tries a newer torch in a scratch venv; if Demucs runs on MPS there and is faster than CPU, pin that torch version and use MPS; otherwise use CPU (2026-12-01)
  - Evidence (quick test, 2026-12-01, torch 2.5.1): an HTDemucs built from the demucs class with random weights (26.9M params, 7.8 s segment) failed on MPS with `NotImplementedError: Output channels > 65536` in the first time-domain conv, even with `PYTORCH_ENABLE_MPS_FALLBACK=1`. On CPU it separated 10 s of audio in 2.05 s (4.9x realtime) and 60 s in 11.12 s (5.4x realtime).
  - Limits: random weights, not the pretrained model; `htdemucs_ft` not measured; whether a newer torch fixes MPS is unknown. The repo's slow test (`tests/test_cli.py`, `TestStemSeparation`) already forces CPU "to avoid MPS compatibility issues".

[Return to Top](#top)

## Progress Log / Notes

Newest first. Format: `**YYYY-MM-DD HH:MM** - entry`.

**2026-12-01 14:11** - M10 done (commit `79f6017`, 2 min): README and CLAUDE.md document `stem-player`, flags, shortcuts, cache, device and the torch pin; version 0.2.0; `BACKLOG.md` created from Later Phases (A/B loop first) plus deferred build notes. **Plan complete.** All ten milestones done in one afternoon (orchestration started 11:40, owner sign-off about 14:05). Final state: fast lane 202 Python plus 46 JS tests in about 20 s, slow lane 17 tests in about 35 s; `htdemucs` on MPS separates about 25x realtime with first audio about 1 s after a drop. Nothing pushed; `develop` awaits the owner's go-ahead to push and merge to `main`.

**2026-12-01 14:09** - Owner signed off the M9 hands-on pass with the real model on MPS ("Works great"). M10 dispatched.

**2026-12-01 13:28** - M9 worker done (commits `38d1ed1`, `6b3c086`; 8 min), owner sign-off pending. `app.js` needed no wiring changes. Track labels now come from tags (`Artist - Title`, filename fallback); the three `test-tracks` songs have no tags, so they show `1`, `2`, `3`. New slow end-to-end test on the real model. Measured on MPS: first chunk 0.9 to 1.3 s, whole songs at about 25x realtime (5:39 in 13.2 s, 3:03 in 7.4 s, 6:57 in 16.1 s); playback is about 1 s and one Space press from the drop. Headless pass over the hands-on list found one defect (error text changed a filename's case), fixed. Fast lane 202 Python plus 46 JS in about 19 s; slow lane 17 in about 35 s.

**2026-12-01 13:02** - M8 done (commit `231d6e4`, 13 min). `player.js`, `api.js` and `mixer-logic.js` with 46 node tests. Gapless boundaries verified in headless Chrome: an offline render and a real-time 44.1 kHz capture across two chunk boundaries both matched the server's stems with zero sample error, so no AudioWorklet was needed. Walked the whole hands-on list against `--fake`, plus a real-model pass on MPS (drop to first audio about 1 s, far seek buffers about 0.5 s). `app.js` works unchanged with the real modules. Node 22 rejects a directory argument, so the JS lane is now `node --test tests/js/*.test.js` throughout this plan.

**2026-12-01 12:54** - M6 done (commit `731db15`, 5 min). `tests/test_api.py` adds 50 integration tests driven by a gated separator that releases chunks one at a time, so no sleep decides an outcome; the old sleep-based 409 smoke test was replaced. Covers every M6 item plus 413, multipart edge cases, bad priority bodies and shutdown with an open SSE stream. `TestClient` cannot stream SSE, so the file has an `SSEStream` helper M9 can reuse. No bugs in `server.py`. Fast lane 191 passed.

**2026-12-01 12:50** - M5 done (commit `f6a6eb6`, about 5 min). FastAPI server and `stem-player` command: background model load with uploads accepted before it is ready, streamed upload with hashing, every contract endpoint, SSE with a `state` event on connect, inline placeholder when the UI is missing, clean Ctrl+C. Checked by hand with `--fake` and with the real model on MPS (19 chunks of a 3 min track in about 7 s). Fast lane 141 passed in 8 s. SSE wire format and additive extras recorded in [Contracts](#contracts).

**2026-12-01 12:50** - M7 done (commit `0b55da3`, 20 min). UI shell in `stem_splitter/web/`: drop zone, transport over the peaks with separated regions shown, data-driven channel strips (fader, 64 px mute and solo, LED meter), master, every status, library drawer with in-page delete confirmation, all shortcuts. Walked every state at `?mock=1` in headless Chrome and fixed four layout bugs. `mock-api.js` fixes the `api.js` interface (recorded in [Contracts](#contracts)). Notes for M8: `getLevels()` is post-fader, pre-master; reopening from the library calls `getTrack` then `player.load`, so `load()` must make the track active.

**2026-12-01 12:46** - M4 done (commit `871d440`, about 3 min). Most checklist items were already covered by M2 and M3 tests; M4 mapped each one and added ffmpeg decode fixtures (WAV, MP3, FLAC, mono, 48 kHz), a decode-to-cache pipeline suite and slow chunked-quality tests on a 60 s excerpt of `1.m4a` (bit-identical to whole-file, seam ratio judged against the reference, out-of-order equals in-order, `stem-split` on MP3). Fast lane 134 passed in 7 s; slow lane 16 passed in 30 s. No source bugs found. `tests/test_chunked_quality.py` imports helpers from `scripts/seam_quality.py`.

**2026-12-01 12:45** - M2 done (commits `a9dfa8b`, `d434cf8`, `e8628b9`; 13 min). Engine, ffmpeg audio I/O and the CLI rebuild landed; `torch==2.6.0` and `torchaudio==2.6.0` pinned and the venv reinstalled (with `uv`; the venv has no pip). The 0.5 s and 1 s context margins failed the seam check (bass seam steps 5 to 15x), so `separate_chunk` now runs Demucs' own 7.8 s windows on a grid fixed from sample 0 and blends them with Demucs' weights: chunked output is bit-identical to the whole-file pass, at 0.35 s per 10 s chunk. The plan's literal seam criterion also fails on the whole-file reference, so it is now judged against the reference (`seam-quality.md`). Engine contract gained additions only (`PreparedTrack` fields, `ChunkPlan.for_track` and `chunk_at`, `get_device`, `PLAYER_MODEL`). Player separator uses `shifts=0`; the CLI keeps `shifts=1` and `htdemucs_ft`. Fast lane 113 passed in 3.4 s, slow lane 12 passed in 28 s.

**2026-12-01 12:36** - M3 done (commit `d06ff83`, about 7 min). `stem_splitter/cache.py` and `jobs.py` built on M2's real `engine.py` and `audio.py` (already committed, so no local fake was needed). 27 cache and 24 job tests pass in about 1 s, with no flakes over 15 repeats. Notes for M5: call `JobManager.start()` explicitly; `submit` decodes on the calling thread (run it in a threadpool); use `jobs.delete_track` for DELETE; check `complete` before streaming a stem WAV. Paused tracks resume most recent first.

**2026-12-01 12:30** - M1 done (commit `d75ebaf`, 24 min). Gate passed on `1.m4a` (339 s): MPS on torch 2.6.0 runs `htdemucs` at 51x realtime with a 0.35 s warm 10 s chunk; CPU only reaches 3.3x and 5.4 s, so MPS is required. Torch 2.5.1 fails on MPS with real weights; 2.6.0 to 2.15.0 work, fallback flag not needed. Recommended: pin `torch==2.6.0` plus `torchaudio==2.6.0`, 10 s chunks, 0.5 s margin, `htdemucs`, `shifts=0` for the player. `.python-version` now 3.12.13; `test-tracks/` ignored. Results in `benchmark-results.md`.

**2026-12-01 11:36** - Second pass done with the owner's answers to the [Follow Ups](#follow-ups). FU1 to FU4 and FU6 kept their defaults. Three answers changed the plan: FU5 (A/B loop is now the first item in [Later Phases](#later-phases)), FU7 (real songs in `test-tracks/` before M1, synthetic as fallback) and new FU8 (device decided by measurement in M1, after a quick test showed Demucs failing on MPS with torch 2.5.1). Edited [Summary](#summary), [Architecture and Decisions](#architecture-and-decisions) (diagram, Device row, environment line), the `DemucsSeparator` comment in [Contracts](#contracts), [M1](#m1-benchmark-spike), [M2](#m2-streaming-engine), [M3](#m3-stem-cache-and-job-manager), [M4](#m4-testing-engine-and-cache), [M10](#m10-docs-and-wrap-up) and [Parallel Development Recommendations](#parallel-development-recommendations).

**2026-12-01 11:24** - Plan created. Scope fixed at file drop only for v1; live audio and a native app deferred to [Later Phases](#later-phases). Environment checked on the Mac Studio (M3 Ultra, demucs 4.0.1, torch 2.5.1, MPS available, `ffmpeg` present). No code changed yet. Speed premise is unmeasured until [M1](#m1-benchmark-spike).

[Return to Top](#top)
