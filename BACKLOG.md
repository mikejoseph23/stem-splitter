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
- Family Hub integration (`~/git/familyhub`), in place of a public hosted web version: offer stem splitting to family and friends through Family Hub's sign-in. Same route as House AI, which already calls oMLX on the Mac Studio. The engine runs on the Mac Studio as a service; Family Hub handles accounts, upload and the player page and passes jobs through. Needs a library per user, a job queue (today one worker and one shared library), and compressed streaming (Opus) for listeners outside the house, since raw stems are about 5.6 Mbps per listener and depend on the Mac Studio's upload. The weights' research-only terms still apply to a private circle, at lower risk than a public service. Write it as its own plan in the `familyhub` repo after the native build.
- Native app auto-update: today only the `IUpdateService` seam with a no-op `NoUpdates` (see `stem-splitter-native-plan.md`, Later Phases). Build it with `/iadev:ship-it` (Paddle desktop mode: Sparkle 2.x with an appcast and `latest.json` on Mac, an in-app updater on Windows, AppImage self-update on Linux, as LymeScribe and Quietlight do) and `/iadev:macos-dmg-notarize` for signing and the DMG. Sparkle itself is a native Mac framework, so for an Avalonia app check the .NET options first (from memory, not verified): NetSparkleUpdater (a .NET port of Sparkle with an Avalonia UI package, same appcast and EdDSA signatures, so the ship-it pipeline carries over; the leaning choice) or Velopack (one updater for all three desktops with delta updates, but its own packaging).

- Intel Mac support for the native app. The engine works on a 2017 iMac (i7-7700K, Radeon Pro 580, macOS 15.7) at 3.4x realtime with correct output, but the shipped code refuses it. Needed: relax the Arm64 check in `NativeWindowModelFactory.PlatformProblem()`; an `osx-x64` mode in `native/shim/stemmodel-mac/build.sh` (`-target x86_64-apple-macos15.0`); make `StemAudioRid` and `StemModelRid` follow `RuntimeIdentifier` (an `osx-x64` publish silently ships the arm64 dylib today); `install-cli.sh` and `gate.sh` for x64. The Python fallback cannot run there (no torch 2.6 for Intel Macs). Details in `hardware-benchmarks.md`.

## Deferred from the build

- Meters read a mono mix, so a hard-panned stem reads low. Decide whether meters should follow each stem's channels.
- Output latency is not subtracted from the playback position, so the displayed position can run slightly ahead of what you hear.
- Playback does not start by itself after a track is dropped. Decide whether it should.
- Dropping a second track during playback stops the first and loads the second paused.
- Things only ears can check, not automated tests: clicks on mute, zipper noise on faders, drift or gaps over a full song, and whether the meters match what you hear.
