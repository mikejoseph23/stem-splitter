# Worker Summary: M7 UI Design and Shell

## Status

Completed. Commit `0b55da3` on `develop` (not pushed).

## Work completed

- [x] Empty state: the whole window is the drop target. A recessed bay lights up on drag-over, a full-window overlay appears when a song is already open, and there is a "Choose a file" picker plus an "Open again" list of recent songs.
- [x] Transport: 84 px play/pause, back and forward 5 s buttons, a large elapsed clock and the total time. The seek bar is drawn over the waveform peaks: separated regions are solid, unseparated ones are ghosted and hatched, a ribbon of chunks runs underneath, and hovering shows the time plus "not separated yet". Click or drag to seek; the seek is sent on release.
- [x] One strip per entry in `sources`, built from `TrackInfo.sources` and never hard-coded. Each strip has an LCD name strip in the stem's color, a vertical fader in dB (drag, Shift for fine moves, wheel, arrow keys, double-click to reset to 0, a soft detent at 0), 64 px Mute and Solo buttons, and an LED meter on the same scale as the fader ticks. Muted strips go dark and hatched. When another strip is soloed, the rest dim and say so.
- [x] Master strip with its own fader, an estimated meter, and a Clear button (key `0`).
- [x] Status display with a lamp and two lines for each state: uploading ("Opening x"), warming up the model, separating the first chunk, playing while separating ("Ready to m:ss of m:ss" plus a progress bar), buffering (the play button ring spins and the waited-on chunk pulses on the waveform), fully separated, and error (red lamp plus a banner with the message and "Choose another file").
- [x] Library drawer (button or `L`): recent songs with separation progress and an "Open now" badge; click a row to open it. Delete asks for confirmation inside the row (Remove / Keep, focus starts on Keep, Esc cancels). The open song can't be deleted.
- [x] Keyboard: Space, Left/Right, `1` to `9`, Shift+`1` to `9` (matched on `e.code`, so Shift+digit works), `0`, `L`, Esc. Keycaps appear on the buttons and in a footer legend. Space never also clicks the focused button.
- [x] Hit targets and layout: buttons are 56 to 88 px depending on viewport height. Checked at 1024x680, 1280x720, 1440x900 and 2560x1440 with no overflow; a large-display breakpoint widens and enlarges the strips.
- [x] `mock-player.js` implements the full Player contract: simulated warm-up, about 0.9 s per 10 s chunk, priority on seek, buffering, `ended`, an error path, fake post-fader levels, and mix persistence under its own storage key.
- [x] `app.js` imports only `createPlayer` and the API module (`./player.js` + `./api.js`, or the mocks with `?mock=1`).

## Files modified

- /Users/michaeljosephwork/git/stem-splitter/stem_splitter/web/index.html
- /Users/michaeljosephwork/git/stem-splitter/stem_splitter/web/styles.css
- /Users/michaeljosephwork/git/stem-splitter/stem_splitter/web/app.js
- /Users/michaeljosephwork/git/stem-splitter/stem_splitter/web/mock-player.js
- /Users/michaeljosephwork/git/stem-splitter/stem_splitter/web/mock-api.js

## Test status

- `node --check` passes on all three JS files.
- Node smoke test of the mock modules (upload, rejecting a non-audio file, statuses going loading > playing > buffering > playing, mute, levels, peaks, error track) passed.
- The Claude-in-Chrome extension was not connected, so I drove headless Chrome over the DevTools protocol instead. I walked every state at `?mock=1` with screenshots and assertions: drop, warm-up, Space, mute `2`, Shift+`4` solo, `0` clear, fader drag and double-click reset, seeking far ahead (buffering, then resume), Left/Right, fully separated, library delete with confirmation, the error track, and a non-audio drop. I also loaded the page without `?mock=1`. Bugs found and fixed along the way: a grid row collapsing when the alert is hidden, meter canvas overflow, the meter scale not matching the fader ticks, and the busy ring selector.
- No Python was touched, so I didn't run pytest.

## Issues or blockers

None.

## Notes for orchestrator

**API module interface (M8's `api.js` must export exactly these):**

```text
health() -> Promise<{ model, model_ready, device }>                    GET /api/health
uploadTrack(file, { onProgress? }) -> Promise<TrackInfo>               POST /api/tracks (multipart "file"); onProgress(0..1) optional
listTracks() -> Promise<TrackInfo[]>                                   GET /api/tracks, most recent first
getTrack(id) -> Promise<TrackInfo>                                     GET /api/tracks/{id}
deleteTrack(id) -> Promise<void>                                       DELETE /api/tracks/{id}
getPeaks(id) -> Promise<{ buckets, min[], max[] }>                     GET /api/tracks/{id}/peaks
```

Every function must reject with an `Error` whose `message` a person can read; it is shown verbatim (for example, the server's detail for a non-audio upload). Chunk, priority and SSE calls are internal to the player, so `app.js` never calls them.

Assumptions M8 must match (none of these change a contract):

- `getLevels()` returns linear peak amplitude 0..1, post-fader and pre-master. The master meter is estimated in the UI from the stem levels and `masterDb`.
- `app.js` reads `getState()` every animation frame for position, status and `chunksReady`, so events only need to be best-effort. `load()` may return a promise; the UI awaits it.
- Reopening from the library calls `api.getTrack(id)` and then `player.load(info)`, so the real `load()` must make the track active and resume separation (for example, POST `priority` with the current chunk).
- The UI calls `play()` during `loading` and expects playback to start once the first chunk is ready.
- `getState().error` should be a readable sentence.
- Without `?mock=1` and without `player.js`/`api.js`, the page shows a banner: "The playback engine isn't installed yet…" with an "Open the demo" link.

For M5: the UI expects the server to serve `stem_splitter/web/` at `/`. Fonts are DIN and Avenir Next from macOS; nothing loads from a CDN.

## Review Materials

Start: `/Users/michaeljosephwork/git/stem-splitter/.venv/bin/python -m http.server 8390 --bind 127.0.0.1 --directory /Users/michaeljosephwork/git/stem-splitter/stem_splitter/web`

URL: `http://127.0.0.1:8390/?mock=1`

Click path:

- **Empty**: load the URL. Drag any file over the window to see the drag-over state.
- **Playing while separating**: drop any audio file (or Choose a file). You see "Warming up the model" for about 2 s, then press Space.
- **Buffering**: while it plays, click near the end of the waveform. Or use `?mock=1&slow=1` and just let it play.
- **Done**: wait about 25 s, or open "Night drive (rough mix)" from Open again or the Library.
- **Error**: open "Broken export (error demo)" and wait about a second. Or drop a non-audio file such as a PDF.
- **Library drawer**: press `L` or click Library, then click the bin icon on a row to see the in-page Remove/Keep confirmation.

## Start time and end time

2026-12-01 12:28 to 2026-12-01 12:48
