# Worker Summary: M5 Local Server API

**Status:** Completed. Commit `f6a6eb6` on `develop`.

## Work completed

- [x] Dependencies: `fastapi`, `uvicorn`, `python-multipart`; dev `httpx` (installed: fastapi 0.165, starlette 1.10, uvicorn 0.55, python-multipart 0.0.34).
- [x] `stem-player` console script with `--port`, `--host`, `--model` (default `htdemucs`, choices from `cli.MODELS`), `--cache-dir`, `--fake`, `--fake-delay`, `--no-browser`.
- [x] Model loads on a background thread; `/api/health` reports `model_ready`. Verified: server answers immediately, an upload sent before the model was ready was accepted and separation began once it was.
- [x] Browser opens at the server URL unless `--no-browser` (after uvicorn startup completes).
- [x] Every contract endpoint, exact chunk layout and headers.
- [x] Upload streams to `<cache>/.uploads/` while hashing, cache hit returns at once, non-audio gives `422` with a readable message, 500 MB limit (`413`).
- [x] SSE sends `state` on connect, then live events, ends on disconnect.
- [x] Static UI from `stem_splitter/web/` at `/`; inline "UI not built yet" page if `index.html` is missing. `stem_splitter/web/*` is package data. I did not touch `web/`.
- [x] Ctrl+C: worker finishes its current chunk, `meta.json` consistent (verified mid-run, 6/42 chunks flagged, valid JSON). SSE streams end on shutdown so uvicorn does not hang.

## Start

`.venv/bin/stem-player --fake --fake-delay 0.3 --no-browser` then `http://127.0.0.1:8377/api/health`. Drop `--fake` for the real model (MPS confirmed: `htdemucs`, 19 chunks of a 3 min track in about 7 s).

## Endpoints

| Endpoint | Success | Errors |
|---|---|---|
| `GET /api/health` | `{model, model_ready, device}` (+ `model_error` only if loading failed). `device` is `null` until known, `"fake"` for `--fake`. | |
| `POST /api/tracks` multipart `file` | 200 `TrackInfo` | 413 too large, 422 non-audio / empty / no file field, 503 ffmpeg missing |
| `GET /api/tracks` | 200 `TrackInfo[]`, most recent first | |
| `GET /api/tracks/{id}` | 200 `TrackInfo` | 404 |
| `DELETE /api/tracks/{id}` | 204 | 404 |
| `GET /api/tracks/{id}/events` | 200 `text/event-stream` | 404 |
| `GET /api/tracks/{id}/chunks/{n}` | 200 binary, headers `X-Chunk-Samples`, `X-Stems`, `X-Channels` | 404 unknown track or n out of range, 409 not separated yet |
| `POST /api/tracks/{id}/priority` `{"chunk": n}` | 200 `TrackInfo` (n >= 0) | 404, 422 bad body |
| `GET /api/tracks/{id}/peaks` | 200 `{buckets, min[], max[]}` | 404 |
| `GET /api/tracks/{id}/stems/{name}.wav` | 200 `audio/wav`, Content-Length set, attachment filename | 404 unknown track or stem, 409 incomplete |

Error bodies are `{"detail": "..."}`.

## SSE wire format (for M8 `api.js`)

Standard `event:` / `data:` lines, one JSON object per event, blank line terminator:

```text
event: state
data: {"track": <TrackInfo>, "state": "active|queued|done|error|idle", "error": null|"msg"}

event: chunk_ready
data: {"index": 3}

event: done
data: {}

event: error
data: {"message": "..."}
```

- `state` is always first. It carries the full `TrackInfo` (so `chunks_ready` is current) plus any stored error. A track already complete reports `state: "done"`.
- `: keepalive` comment lines every ~15 s.
- The server never closes the stream on `done`/`error` (an `EventSource` would auto-reconnect and loop), so **the client should call `close()` after `done` or `error`**. The server closes streams only at shutdown.
- Events fire for the subscribed track only. An `error` event has no `index`.

## Notes for M8 and M6

- `POST /api/tracks` decodes with ffmpeg before returning, so a long file takes a moment; the response has `num_chunks` and an all-false `chunks_ready`.
- Track ids use the separator name (`<hash16>-htdemucs`, `<hash16>-fake`).
- A decode failure creates no cache entry, so `GET /api/tracks/{id}/events` for it is 404. Errors during separation arrive as `error` events and the track stays in the library as incomplete; `POST .../priority` or re-uploading restarts it.
- `create_app(cache=..., separator=..., chunk_samples=..., max_upload_bytes=...)` is the test seam; use `with TestClient(app)` so the lifespan starts the worker. Small `chunk_samples` (e.g. 44100) makes multi-chunk tests cheap.
- Contract additions (additive only, no change needed): `model_error` on `/api/health`; `POST priority` returns `TrackInfo`; `state` SSE event. Please record the SSE format in the plan's Contracts section.
- Sources for a track registered before the model loads come from a static list (`DEMUCS_SOURCES`, 6 for `htdemucs_6s`); after load they are compared with the real model and a mismatch is reported as `model_error` and the worker is not started.
- `htdemucs_ft` / `mdx_extra` via `--model` are accepted but untested with the grid-crossfade engine.
- Tests I did not write (M6): upload size limit (413), SSE stream contents, priority, shutdown behaviour, multipart edge cases. The 409 smoke test relies on a 0.5 s fake delay.
- A Starlette deprecation warning about `httpx` vs `httpx2` appears in test output; harmless.

## Files modified

`stem_splitter/server.py` (new), `pyproject.toml`, `tests/test_server.py` (new, 7 smoke tests).

## Test status

Fast lane: 141 passed, 16 deselected, about 8 s. Manual: fake run (upload, SSE, chunk length `4*2*441000*4` = 14112000 matches, 409s, 422, Ctrl+C with open SSE and mid-job), and real-model run on MPS including upload-before-ready. All servers stopped, scratch caches removed.

## Issues or blockers

None.

## Review Materials

Start: `cd /Users/michaeljosephwork/git/stem-splitter && .venv/bin/stem-player --fake --fake-delay 0.3 --no-browser`, then `http://127.0.0.1:8377/api/health`.

Start time 2026-12-01 12:20, end time 2026-12-01 12:48 (approximate start).
