# Backlog

## Next

- A/B loop: loop a section of the track to learn a part. A modest addition to the scheduler and seek bar. First item after v1.
- Make the headless-Chrome gapless check a repeatable browser test. The driver scripts currently live only in a session scratchpad.
- Test `htdemucs_ft` and the other `--model` choices with the chunk crossfade engine. They are accepted but untested.

## Later Phases

- Live or system audio (Spotify, YouTube): capture system output, separate with a few seconds of delay, play the delayed mix. The stateless chunk engine is the piece this would reuse.
- Native Mac app: wrap or replace the browser UI once the workflow has proved itself.
- Other practice tools: slow down without pitch change, transpose, count-in.
- 6-stem model polish (guitar and piano strips).
- Record yourself over the mix and export.
- Use from another machine on the LAN, with proper access control. The server has no authentication today and binds to localhost.

## Deferred from the build

- Meters read a mono mix, so a hard-panned stem reads low. Decide whether meters should follow each stem's channels.
- Output latency is not subtracted from the playback position, so the displayed position can run slightly ahead of what you hear.
- Playback does not start by itself after a track is dropped. Decide whether it should.
- Dropping a second track during playback stops the first and loads the second paused.
- Things only ears can check, not automated tests: clicks on mute, zipper noise on faders, drift or gaps over a full song, and whether the meters match what you hear.
