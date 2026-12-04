# Worker Summary: M9 Integration and Hands-On Sign-Off

## Status

Completed (everything up to the owner's sign-off). No server or Chrome left running; port 8377 is free.

## Work completed

- Wiring: `app.js` already works unchanged with the real `player.js` and `api.js`; `?mock=1` still loads the mocks (demo chip shown). No change to `app.js`.
- Slow end-to-end test: `tests/test_e2e_slow.py` runs `create_app` with the real `DemucsSeparator` (MPS) on a temp cache, uploads a 30 s excerpt of `test-tracks/1.m4a` (synthetic mix if missing), waits for `done` over SSE, fetches every chunk, checks stems sum to the original (relative residual 2.9%, limit 15%), then re-uploads the same bytes and checks an instant cache hit with no second track.
- Fast lane green and under 60 s; slow lane green.
- Measurements recorded below.
- Track labels: `probe_tags` and `track_label` in `stem_splitter/audio.py` (ffprobe, format and stream tags, case-insensitive keys, `album_artist` fallback, trimmed, blank means missing, never raises). `server.py` upload uses `track_label`. Ten fast unit tests (tags present, title only, artist only, no tags, album artist, case and whitespace, blank, junk file, missing ffprobe, bad ffprobe output) plus one API test with a tagged FLAC.
- Own checklist pass in headless Chrome over CDP against the real model on a temp cache. One defect fixed (below).

## Measurements

Method: real model on MPS, `stem-player --cache-dir <temp>`, tracks uploaded through the HTTP API with a Python timer (upload through `complete`), and for drop to first audio a headless Chrome CDP script (file set on `#file-input`, then Space, polling the status text every 50 ms).

- Drop to first audio, `1.m4a` (5:39), warm model: deck shown 0.95 s after drop, Space pressed then, status "Playing" at 1.38 s after drop (about 0.27 s after Space). Playback is a key press away; it does not autostart.

| Song | Length | First chunk | Total (upload to complete) | Speed |
|---|---|---|---|---|
| `1.m4a` | 339.0 s | 1.27 s | 13.2 s | 25.7x realtime |
| `2.m4a` | 183.2 s | 0.93 s | 7.4 s | 24.6x |
| `3.m4a` | 416.6 s | 1.09 s | 16.1 s | 25.9x |

The 30 s e2e excerpt separates in 1.4 s. Totals include decode and upload.

## Labels

None of `test-tracks/1.m4a`, `2.m4a`, `3.m4a` carry title or artist tags (only creation time and encoder info), so they show `1`, `2`, `3`. A ffmpeg-tagged test file (artist "Test Artist", title "Test Title") showed `Test Artist - Test Title`.

## Defects found and fixed

- A non-audio drop showed "Notes.txt is not a readable audio file" for `notes.txt`: `api.js` capitalises the first letter of server errors, which altered the filename. The server message now starts "The file notes.txt is not a readable audio file (...)" (`server.py`, commit 6b3c086).

Checked and fine (headless, no listening): no console errors or exceptions across the run; states progress Uploading, Reading, Separating the first chunk, Playing while separating, Fully separated; clock advances; meters change frame to frame; mute and solo keys update strips; fader drag moved Drums to -29.6 dB; mixer (Drums -29.6, Bass muted) persisted across reload and library reopen; far seek to 90 % showed Buffering then Playing within about 0.4 s; second drop mid-playback replaced the first song, which stayed in the library; library reopen took 54 ms; non-audio drop showed a readable alert and Space still worked.

## Anything the owner should expect or watch for

- Playback does not start by itself after a drop; press Space once the deck appears (about 1 s).
- Separation runs about 25x realtime, so the seek bar's separated region fills in seconds; the buffering state on a far seek is only visible for a fraction of a second.
- Dropping a second song mid-playback stops the first and loads the second paused; press Space to play it.
- Song titles come from tags when present, otherwise the filename without extension (your three test songs show `1`, `2`, `3`).
- Not checkable without ears: clicks on mute, zipper noise on faders, drift or gaps over a full song, whether meters match what you hear.
- The unrelated preview server on port 8390 was left alone.

## Files modified

- `stem_splitter/audio.py` (`probe_tags`, `track_label`)
- `stem_splitter/server.py` (use `track_label`; error message wording)
- `tests/test_audio.py`, `tests/test_api.py` (tag tests)
- `tests/test_e2e_slow.py` (new)

## Test status

- Fast lane (`.venv/bin/pytest && node --test tests/js/*.test.js`): 202 Python passed, 46 JS passed, about 19 s total.
- Slow lane (`.venv/bin/pytest -m slow`): 17 passed, about 35 s (includes the new e2e test, about 4.5 s).

## Issues or blockers

None. No contract changes needed.

## Review Materials

- Start: `cd ~/git/stem-splitter && source .venv/bin/activate && stem-player`
- URL: `http://127.0.0.1:8377/`
- Hands-on checklist: `stem-player-v1-plan.md`, section "M9 Integration and Hands-On Sign-Off", "Hands-on checklist (user)". The owner's real cache (`~/Library/Caches/stem-splitter/`) does not exist yet; all my runs used temp cache dirs.

## Start time and end time

Start 2026-12-01 13:19, end 2026-12-01 13:27

Commits: 38d1ed1 (tags, tests, e2e), 6b3c086 (error message).
