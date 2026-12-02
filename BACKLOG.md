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

- Intel Mac support for the native app: moved into the native plan as M23.

- Benchmark upload endpoint (from M23): the Run Benchmark window and `stem-splitter bench --report` only email or copy the short report in v1; there is no server. A later phase could add an https endpoint that takes the same JSON (hardware and timing only), so testers press one button and the rows in `hardware-benchmarks.md` can be gathered without a mailbox.

## Later Phases, native app (from `stem-splitter-native-plan.md`)

- Practice tools beyond the A/B loop: slow down without pitch change (Signalsmith Stretch is the MIT option; SoundTouch is LGPL and Rubber Band is GPL, so neither), transpose, part transcription.
- Karaoke product: a head of its own on the same foundation (`native-foundation-blueprint.md`): pick whatever is playing on this computer, one big vocals control. If the source app shows its own lyrics, they run ahead of the delayed audio; the delayed window mirror is the candidate answer.
- Delayed window mirror: evaluated in M20 (`live-capture-results.md`) and not recommended for v1: it needs the Screen Recording permission, which macOS only grants with administrator approval, protected video shows as black, the live window stays visible, and 255 frames of raw video is 2 to 9 GB. Revisit only if karaoke needs it.
- Live stream re-mixing: capture a stream, cut a part, add your own, send the result out. Needs an output-to-virtual-device or streaming sink behind `IAudioEngine`.
- Other local-AI audio apps: anything that needs a windowed model plus a player. `IWindowModel` and the model manifest are the entry points.
- Windows and Linux, finished: capture (Windows per-process loopback from build 20348 has no documented way to silence the source; PipeWire link rerouting on Linux), the audio shim built per OS, an accelerated engine (ONNX Runtime with DirectML or CUDA), packaging. Both compile today and the gate cross-builds them on every merge; they have no native engine, so they run on the Python sidecar at best.
- Mobile app.
- SwiftUI edition (iPhone, iPad, Mac App Store, possibly a separate paid tier), built after the Avalonia UI matures. Its contract with this code base is `native/golden/`, `library-format.md` and the model manifest.
- Hosted web version. An always-on Azure T4 VM is about \$384 a month per third-party trackers (not verified); serverless GPU and in-browser inference (WebGPU, see `native-engine-spike.md`) are the cheaper routes. The Family Hub item above is the likelier route.
- Licensing and a signed installer: real implementations behind `ILicenseService` and `native/build/package.sh` (a stub today). The owner's licensing server (`~/git/licensing-server`) is the natural backend. Auto-update is the entry above.
- Model licensing and hosting before anyone else runs the app: the Demucs weights have no clear license and are research use (`THIRD-PARTY-NOTICES.md`). Options: host converted files yourself (takes on the license risk), point users at a community export (their license tags contradict the author), or train or license a model that can be shipped.
- Drop the `ffmpeg` requirement: a platform decoder (AudioToolbox on macOS reads MP3, AAC, ALAC, FLAC, WAV and AIFF) behind the decoder seam, with the library contract's trim-or-pad rule covering length differences.
- Published hardware requirements, once `stem-splitter bench` has been run on more machines than the three in `hardware-benchmarks.md`.
- `htdemucs_ft` and `htdemucs_6s` natively (only `htdemucs` is measured and gated; the UI is data driven, so a six-stem export works).
- A lower-delay live mode that trades quality for a shorter `D`.
- An in-app HTTP MCP endpoint (today `stem-splitter mcp` is stdio and needs the app or a host running).
- Shared mixer settings between the web and native versions (each keeps its own today).
- Optional structured output (an output schema) for MCP tool results; they are pretty-printed JSON text today.

## Deferred from the build

- Meters read a mono mix, so a hard-panned stem reads low. Decide whether meters should follow each stem's channels.
- Output latency is not subtracted from the playback position, so the displayed position can run slightly ahead of what you hear.
- Playback does not start by itself after a track is dropped. Decide whether it should.
- Dropping a second track during playback stops the first and loads the second paused.
- Things only ears can check, not automated tests: clicks on mute, zipper noise on faders, drift or gaps over a full song, and whether the meters match what you hear.
- Native app GPU use while playing (about 40 percent of the Mac Studio's GPU, down from about 80 percent; idle is under 1 percent). Not the model: file playback and a live session cost the same. Found by taking out parts of the UI: the six level meters redraw the recessed wells and the bay behind them (inset blurred `BoxShadow`s) up to 60 times a second. M21b moved the meters to plain controls at 30 updates a second. Taking out the shadows behind the meters too would reach about 14 percent: replace the inset blurs on the strip wells and the bay with a cheap gradient, or draw them once into a cached bitmap. A look change, so for the owner to decide.
- Live restart at the live edge adds 20 to 50 ms (the player reads the edge, then the output takes that long to start). The fix would be to read the edge after the output has started, which means starting the device on a silent first queue and priming it; that is a change to the start sequence in `Core/Player/StemPlayer.Live.cs` (`BeginLiveRunLocked`), too big for an optional item. A learned skip would misplace the playhead for a rewound kept session, so it was not done.
- Loopback checks for live delay and monitor round trip: needs a cable from the Scarlett's output to its input, then `Whether_the_scarletts_input_hears_its_own_output_loopback_probe` should report a loopback and a click-alignment check can be added.
- Benchmark window follow-ups (M23): the report address is a build setting (`BenchmarkReportEmail`, empty for now, so the To: line is blank until the owner sets it); a tester on battery or with a busy Mac gets a floor, and the window does not ask about either (the email can say). A Sonoma Mac has never run the macOS 14 model: the first tester report from macOS 14 is its first real check.
- Crash recovery for kept live sessions: a crash during a session leaves a `.live-*` folder in the library root that nothing recovers or deletes. Both libraries ignore it, but it uses disk space (M16 follow-up).
- Device changes mid-capture (output device switched while a session runs) and a denied or revoked permission were carried from M15 to the M21 sign-off, which the owner signed off by hand; no agent checked them, and they are worth an automated check if a seam can fake them.
- Not checked by hand: the Run Benchmark window in the real app bundle, "Email Results" against a real mail app, and an Intel app bundle built end to end (`STEM_APP_RID=osx-x64 native/build/make-app.sh`; the gate builds the Intel app but does not bundle or run it).
- Sonoma (macOS 14) has not run on a real Mac; the macOS 14 model was checked on the Mac Studio only (bit-identical to the macOS 15 model on the golden clips).
- The Mac Studio's live delay was measured end to end; the MacBook Air's and iMac's live delay are computed by calibration, not measured, and no Intel Mac has run a live session.
