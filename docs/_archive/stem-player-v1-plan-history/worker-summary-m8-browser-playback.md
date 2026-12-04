# M8 Browser Playback Engine: Worker Summary

## Status

Completed. AudioWorklet was not needed.

## Work completed

- [x] `api.js`: `health`, `uploadTrack` (XHR progress), `listTracks`, `getTrack`, `deleteTrack`, `getPeaks`, plus internal `fetchChunk` (Float32Array planes, `null` on 409), `postPriority`, `subscribeEvents` (EventSource wrapper), `setApiBase`. Readable `Error` messages from the server's `detail`.
- [x] `AudioContext` at 44.1 kHz created inside `play()` (the user gesture). Graph: stem gain, stem analyser, master gain, a 10 ms "fade" gain, destination. The fade node is extra to the contract; it only ramps the whole output around start, pause and seek so they never click.
- [x] Chunk scheduler: one source per stem per chunk, same context frame, chunks laid end to end in whole samples from one frame-quantized anchor; at least two chunks scheduled ahead.
- [x] Pause, resume, seek: 10 ms fade, scheduled stop, restart from the exact sample offset inside the chunk. Position comes from the context clock.
- [x] Buffering: a missing chunk gives `buffering`, a `priority` POST (deduplicated) and automatic resume. Seeking into an unseparated region does the same, also when paused. A 2 s poll of `getTrack` covers a dropped event stream.
- [x] Mute and solo as a pure function (`resolveGains`); gains ramp linearly over 15 ms.
- [x] Memory window: 30 s behind to 120 s ahead; evicts outside it (never scheduled chunks), aborts stale fetches, prefetches nearest-ahead first, 2 fetches at a time.
- [x] `getLevels()`: linear peak per stem from the analysers, post-fader, pre-master.
- [x] Mixer persisted to `localStorage` key `stem-player-mixer-v1`, restored by stem name; merge keeps stems from other tracks.
- [x] `ended` at the end; play after the end restarts from 0.
- [x] Node tests (46) in `tests/js/`.
- [x] AudioWorklet fallback: not needed (see below).

## Files modified

- `stem_splitter/web/player.js`, `api.js`, `mixer-logic.js` (new)
- `tests/js/mixer-logic.test.js`, `tests/js/api.test.js` (new)
- Commit `231d6e4`

## Test status

- `node --test tests/js/*.test.js`: 46 pass.
- `.venv/bin/pytest`: 191 pass (fast lane about 15 s).
- **Runner note:** on Node 22, `node --test tests/js/` fails ("Cannot find module .../tests/js"); a directory is not accepted. Use `node --test tests/js/*.test.js` (or plain `node --test`). Anything documenting the command (plan, README, CI) should use that.

## Gapless verification (no ears)

Headless Chrome over the DevTools protocol, against `stem-player --fake`, track `test-tracks/2.m4a`:

1. **Offline render.** `OfflineAudioContext` driven with the player's own `startChunkSources` and the same frame maths, four anchor cases (start at 0, mid-chunk, 3 samples before a boundary, 1 sample before a boundary). Rendered output equals the sum of the stems from the server's chunks with **max error exactly 0** over 880k to 1.76M samples each, silence before the anchor.
2. **Real-time capture.** The real `createPlayer` on a real 44.1 kHz `AudioContext` (`ctx.sampleRate` was 44100), seeked to 7.3 s so the first chunk starts mid-chunk, playing 16 s across two chunk boundaries. An AudioWorklet recorder on the output node (so no dropped blocks) matched the reference exactly: **max error 0 over 593,850 samples, 0 within 64 samples of each boundary**. Schedule log: consecutive chunks exactly 441,000 frames apart. A first attempt with `ScriptProcessorNode` showed errors; that was dropped main-thread blocks in the recorder, not the player.
3. Position reporting tracked the context clock to within 1 ms per second over 16 s.

## UI walk (real `player.js` and `api.js`, fake separator, 0.3 s per chunk)

Drop `3.m4a`, Space, mute bass (`2`), solo (`Shift+3`), clear (`0`): recorded output RMS steps to 0.75x, 0.25x and back as expected, with no jump larger than normal programme material. Far seek into an unseparated region: `Buffering` then `Playing` in about 0.5 s. Also checked: seek to the end, `ended`, Space restarts at 0:00, fader keys, reload then reopen from the library in about 0.4 s with bass still muted and drums at -3 dB, second song dropped mid-playback (library keeps both), non-audio drop shows "Notes.txt is not a readable audio file (...)" and playback continues.

Real model (`stem-player`, MPS, temp cache): drop to first audio about 1.0 s; far seek into unseparated audio buffered about 0.5 s then resumed; fully separated 3:03 track within the walk.

## Issues or blockers

None. Servers and Chrome processes are stopped; port 8377 is free.

## Notes for orchestrator (M9)

- `app.js` needed nothing it could not get. It works unchanged with the real modules, so M9's wiring is only: keep `?mock=1` as is, no edits required.
- `getLevels()` analysers mix to mono, so a hard-panned stem reads lower than its true peak. Fine for these stems; revisit only if a meter looks low.
- Output latency is not subtracted from the position (a few ms to 20 ms); the clock is the context clock.
- If separation fails mid-song, playback continues through ready chunks and only goes to `error` when the playhead needs a chunk that will never come (or while `loading`). The message is the server's.
- `player._debug` exposes the context, output node, schedule log and loaded chunks for diagnostics. Not part of the contract.
- Suggest recording the gapless check as a repeatable browser test later (needs Chrome); the driver scripts are in the session scratchpad only, not in the repo.

## Review Materials

- Start: `cd /Users/michaeljosephwork/git/stem-splitter && .venv/bin/stem-player --fake --fake-delay 0.3 --no-browser` (or without `--fake` for the real model)
- URL: `http://127.0.0.1:8377/` (no `?mock=1`)
- Click path: drop `test-tracks/2.m4a`, press Space, press `2` (bass drops out), `Shift+3` (solo "other"), `0` (clear), click far right on the seek bar (brief Buffering, then play), play to the end and press Space again (restarts), reload, press `L` and open the song (mixer still has bass muted).
- Files: `/Users/michaeljosephwork/git/stem-splitter/stem_splitter/web/player.js`, `/Users/michaeljosephwork/git/stem-splitter/stem_splitter/web/api.js`, `/Users/michaeljosephwork/git/stem-splitter/stem_splitter/web/mixer-logic.js`, `/Users/michaeljosephwork/git/stem-splitter/tests/js/`

## Start time and end time

2026-12-01 12:48 to 2026-12-01 13:01
