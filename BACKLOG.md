# Backlog

## Now

- A/B loop: loop a section of the track to learn a part.
- Slow down without changing pitch.
- Count-in.

## Next

- Six-stem model with guitar and piano strips.
- Transpose.
- Record yourself over the mix and export it.
- Drop the `ffmpeg` requirement by using the OS's own decoder.
- Family Hub integration: stem splitting for family and friends.

## Later

- Other models (`htdemucs_ft`).
- Lower-delay live mode.
- Live capture on Windows and Linux.
- Karaoke mode: one big vocals control for whatever is playing.
- Mobile app.
- Use from another machine on the LAN, with sign-in.
- One-button benchmark upload.
- Licensing (blocked by the licence gate, G1 in `distribution-plan.md`).

## Bugs

- The "Choose a device" placeholder is cut off in every language, English included.
- Meters read a mono mix, so a hard-panned stem reads low.
- The playback position runs slightly ahead of what you hear (output latency isn't subtracted).
- High GPU use while playing (about 40 percent on the Mac Studio), mostly from the blurred shadows behind the meters.
- Restarting at the live edge adds 20 to 50 ms of delay.
- A crash during a live session leaves a `.live-*` folder in the library that nothing cleans up.
