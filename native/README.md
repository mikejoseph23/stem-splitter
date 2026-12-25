# Native Stem Splitter

The C# solution behind the desktop app, the `stem-splitter` CLI and (later) the MCP server. The plan is `../docs/stem-splitter-native-plan.md`. The Python and web version live outside this folder and are untouched.

## Run it

Every .NET command goes through `native/dotnet.sh`, never a bare `dotnet`. On this Mac the `dotnet` on PATH is an x64 build under Rosetta; the script picks the arm64 SDK and says so clearly if only an x64 one exists. It also switches off build-time telemetry.

```bash
native/dotnet.sh build native/StemSplitter.slnx
native/dotnet.sh run --project native/src/StemSplitter.App      # opens the (empty) window
native/dotnet.sh run --project native/src/StemSplitter.Cli
native/dotnet.sh test --project native/tests/StemSplitter.Core.Tests -- --filter-not-trait "Lane=Slow"
```

Set `STEM_CACHE_DIR` and `STEM_DATA_DIR` to temp folders for any experiment: the defaults are the real library and settings. `STEM_CACHE_DIR` is a plain folder of songs; `STEM_LIBRARY_DIR` instead opens a folder as a format 3 library (`docs/library-format.md`, Part 2). `STEM_CACHE_DIR` wins when both are set. With only `STEM_DATA_DIR` set, the library is a plain folder in it (`library`). With none of the three, it is the shared one (`~/Music/Shared Song Library` on a Mac), and the window app and `stem-splitter host` of a **released** build move the songs of versions up to 2.1.1 there when they start (`Core/Library/LibraryMover.cs`, `LibraryPlace.cs`; "Moving older libraries" in `docs/library-format.md`). A build from source leaves them alone unless `STEM_MOVE_LIBRARY=1` is set: `make-app.sh` with `STEM_RELEASE=1`, `build-msi.sh` and `build-appimage.sh` mark a release with the MSBuild property `StemReleaseBuild`. So never start a release build on a real account just to try it, without one of the folder variables.

## Layout

```text
native/
  dotnet.sh  gate.sh  global.json  Directory.Build.props  Directory.Packages.props  xunit.runner.json
  StemSplitter.slnx
  src/StemSplitter.Core/            engine grid, library, jobs, player, commands, platform interfaces
  src/StemSplitter.Engine.Python/   IWindowModel over the Python sidecar (M4)
  src/StemSplitter.Engine.Native/   IWindowModel on the route the engine spike picks (M6)
  src/StemSplitter.Engine.Onnx/     IWindowModel on ONNX Runtime: DirectML with a load self-check, CPU fallback (W1; registered on Windows)
  src/StemSplitter.Platform/        per-OS seam implementations (macOS real; Windows: audio output real, the rest stubs until W4; Linux stubs)
  src/StemSplitter.Hosting/         the composition root (StemSplitterHost), the AppHost that starts and stops the app, and the control server (Control/) and the local API (Api/)
  src/StemSplitter.ViewModels/      CommunityToolkit.Mvvm view models, no Avalonia
  src/StemSplitter.App/             the Avalonia head: views, controls, converters, theme
  src/StemSplitter.Cli/             the `stem-splitter` executable: one verb per catalog command, plus `host`
  tests/                            one xUnit v3 project per src project, plus tests/TestSupport (shared)
  shim/                             C and Swift shims (M9, M15); gate.sh runs shim/*/build.sh
  golden/                           language-neutral golden files (golden/generated/ is gitignored)
  spikes/                           engine and capture spikes, outside the solution, with their own build props
  build/                            install-cli.sh and make-app.sh (both work, either Mac architecture), package.sh (the signed-installer stub)
  artifacts/                        build output, gitignored (ArtifactsPath in Directory.Build.props)
```

**The local API** (`docs/local-api.md`) is how Play Music Online asks for a split: the server in `Hosting/Api/`, the transports and caller checks in `Platform/Mac/Api/` and `Platform/Windows/Api/`, `libstemcaller` in `shim/stemcaller-mac/`, and approvals and the connection to the library (`LibrarySongSplitter`) in `Core/LocalApi/`. Only the window app starts it, and only on a shared library. Released apps register the link type `stem-splitter`; `make-app.sh` gives a dev build `stem-splitter-dev`, or what `STEM_LINK_SCHEME` says (`stem-splitter-<something>`).

## Dependency rules

```text
App ──► ViewModels ──► Core
 └────► Hosting ──► Platform ──► Core
            ├────► Engine.Python ──► Core
            └────► Engine.Native ──► Core
Cli ──► Hosting
```

- **Core** references no other project and no UI or native package: the BCL plus logging and DI abstractions only.
- **Engine.\*** and **Platform** reference Core and nothing else.
- **Hosting** is the only place services are registered (`StemSplitterHost.Create(HostOptions)`). The app, the CLI, the headless host and the tests all start there. `HostOptions.ForTests(tempDir)` swaps in the fakes and points the library and data roots at `tempDir`.
- **ViewModels** references Core and no Avalonia. `IUiDispatcher` lives there and the App implements it.
- **App** holds views, controls, converters and theme. It defines no type whose name ends in `Service`, `Manager` or `Engine`; that logic belongs in Core.
- Constructor injection only. No static mutable state, no service locator, no `.Install()` seams. A seam that cannot work on this OS reports `Capability(false, "a sentence a user can read")`.

`StemSplitter.Core.Tests/ArchitectureTests.cs` fails the build when any of this breaks.

## The app

```bash
native/build/make-app.sh                       # publishes for this Mac (osx-arm64 here), builds and signs native/artifacts/Stem Splitter.app
open "native/artifacts/Stem Splitter.app"      # always launch with `open`, never the binary inside it
STEM_APP_RID=osx-x64 native/build/make-app.sh  # the Intel app, into native/artifacts/app-osx-x64/
```

**Intel Macs and macOS 14 (M23).** The app runs on Apple Silicon and Intel Macs with macOS 14.2 or later (`LSMinimumSystemVersion` 14.2; process taps need 14.2). They are two builds, not one universal app: .NET publishes a self-contained program per RID, and a universal bundle would mean hand-merging two runtimes and doubling every download. `install-cli.sh --rid osx-x64` and `STEM_APP_RID=osx-x64 make-app.sh` cross-build the Intel one here (the shim scripts take a RID: `native/shim/*/build.sh osx-x64`), and the fast gate builds it on every merge (build only). A head built for a RID passes it to every project below it as `StemNativeRid` (`native/Directory.Build.props`), so `Platform` and `Engine.Native` copy that RID's dylibs (`StemAudioRid`, `StemModelRid`). The model manifest can hold one entry per macOS range (`macos_min`, `macos_below`): the macOS 14 export (`scripts/export_native_model.py --macos 14`, package `htdemucs.macos14.net.mlpackage`) beside today's one for 15 and later; each Mac sees and downloads only its own.

**The model, built on the user's Mac (D7, "option 3").** The first-run manifest offers `htdemucs` on `coreml` as a `build` entry per macOS range: after the user agrees (`ModelConsentStore`, `<data>/model-consent.json`), the model store downloads Meta's checkpoint, fills a weightless template bundled in the app (`Contents/Resources/templates/`) with `TemplateFiller`, and checks the tree hash `DefaultManifest.cs` pins. The templates are generated, not committed: build them once (about a minute per target, reproducible byte for byte) with `native/spikes/engine/.venv-export/bin/python scripts/make_template.py --out native/artifacts/model-templates`, and `make-app.sh` bundles them for either RID (a dev build without them warns; a release stops). A new toolchain or template means new pins in `DefaultManifest.cs`; `make_template.py --real … --compare` is the gate (see its docstring). `scripts/export_native_model.py` stays the developer route and the oracle.

**Help > Run Benchmark.** Runs `bench` through the command catalog and builds a short report (hardware and timing only) that "Email Results" opens in the mail app, addressed to the build setting `BenchmarkReportEmail` (empty by default, so the To: line is blank; set it in `native/Directory.Build.props` or as an environment variable for one build: `BenchmarkReportEmail=you@example.com native/build/make-app.sh`). `stem-splitter bench --report <file>` writes the same report. See "How to send a benchmark" in `hardware-benchmarks.md`.

**Stem Splitter > Check for Updates… (D4).** The app's updater is `IUpdateService`: `MacSparkleUpdates` (Platform, over `libstemupdater` and Sparkle 2) for the app only, `NoUpdates("Updates come through the app.")` for the CLI, MCP and tests. `App` starts it through the lifecycle hook `AppHost.StartWithUi()` once Avalonia is up. Settings has one "Check for updates automatically" switch (Sparkle's own alert offers automatic download, which installs on quit). It is available only in a bundle whose Info.plist has an https `SUFeedURL` and an `SUPublicEDKey` and that carries the shim and `Sparkle.framework` (a release, D5). A dev build (no `STEM_RELEASE=1`) uses the bundle id `net.iadev.stem-splitter.dev`, so it never takes the permission grants of an installed tester build, and has no feed: the menu item is greyed out and its tooltip says "This build has no update feed."

`make-app.sh` signs with the first "Apple Development" identity in the keychain (`STEM_CODESIGN_IDENTITY` overrides it), so macOS keeps the microphone and system-audio grants across rebuilds. With no identity it signs ad hoc and prints a warning that the prompts will come back after every rebuild. For a try-out on other folders, `open --env STEM_CACHE_DIR=<dir> --env STEM_DATA_DIR=<dir> "native/artifacts/Stem Splitter.app"` (the defaults are the real library and settings). Keep the checkout where it is: the Python engine's `.venv` is found by walking up from the bundle to `pyproject.toml`.

**The count-in and the detected tempo.** C turns the count-in on or off; with it on, Space (and a loop restart from play) counts in on the song's own beat. `Core/Tempo` detects the beat grid from the separated `drums` stem as the chunks arrive (`TempoDetector`, a below-normal thread per open track, registered in `StemSplitterHost.Player.cs`): an onset envelope (`OnsetEnvelope`), windowed autocorrelation that follows a drifting tempo and a dynamic-programming beat tracker (`BeatTracker`), giving a `BeatGrid` with a confidence. Where the drums fail for three seconds or more (an intro or a break without drums, drums too faint to follow, or no `drums` stem at all), `TempoAnalyzer` tracks the mix of the other stems without vocals (`bass` plus `other`) over that stretch and takes its beats only if they are regular, trusted and in step with the drums either side; each stretch is one source or the other, and `BeatGrid.Source` says which gave most of the beats (`Drums` or `Mix`). The mix is read only where the drums fail, and its confidence is stricter, so a pad, free strumming or rubato stays untrusted: no grid is better than a wrong one. `CountInMath.Plan` places the clicks on the local grid around the play or loop point; under 0.35 confidence (no pulse anywhere, rubato, a break with nothing steady in it) play starts two seconds early with no clicks instead. T taps a tempo that overrides the detected one for that track; tapped along with the playing song it also sets where the beats are. The corrections (typed or tapped tempo, half or double, nudge, bar start, beats per bar) and the track's last loop live in `settings.json` under `tempo.tracks`, keyed by track id (2.0's `countIn.tempos` numbers are still read and move over on the first write; an entry goes when its track is deleted, and entries for tracks no longer in the library are dropped at start); "Use detected" in the count-in popover or `stem-splitter tempo clear` forgets all of them. Detected grids are not cached. The clicks follow the song's tempo at any speed and bypass the stretcher. To try detection without the app: `BeatGrid.Detect(drums, mix, sampleRate)` (or `BeatGrid.Detect(mono, sampleRate)` for one signal with no fallback); to measure it on real songs, `native/tests/tools/tempo-bench.sh --truth native/tests/tools/TempoBench/corpus.csv SONG...` splits them into a temp library and writes `native/artifacts/bench/tempo-<date>.json` plus a table.

**The beat grid, snapping and the speed trainer (2.1.0).** `Core/Tempo/TrackTempo` turns the detected grid plus the user's correction into the grid in effect (`TempoGrid`: beats, bars, the stretches where it is trusted); `StemPlayer.Tempo.cs` keeps it and raises `tempo.revision` when it changes. The snapshot's `tempo` block carries the tempo, where it was detected (`drums` or `others`), the nudge, the bar start and `factor`; `tempo.grid` returns the beats, which the window fetches off the UI thread when the revision moves and draws as notches above the chunk ribbon (bar groups, thinned as the window narrows, only where the grid is trusted). `tempo.set` corrects the grid: `--bpm`, `--factor half|normal|double`, `--nudge ms` (absolute), `--bar-start here|seconds`, `--beats-per-bar`; the count-in popover's tempo box, half and double, nudge, "Starts here" and beats per bar all send it. `BeatSnap` (Core, pure) snaps loop edges to the nearest beat or bar start where the grid is trusted, and the window's drags call the same function; edges sit `BeatSnap.LeadSeconds` (17 ms, measured with `tests/tools/LoopSeamBench`) before the beat so the wrap's fade keeps the hit whole. `loop.set --snap beat|bar|off` (the `loop.snap` setting decides without it; the Practice menu's Snap items persist it), `loop.bars <1..64> [--from]`, `loop.shift back|forward` and `loop.scale half|double` are the presets; the snapshot's `loop` gains `snap` and `bars` (the button reads "4 bars"), and the last loop of each track is restored, turned off, on load. Holding Option (Mac), Alt (Windows) or Alt or Ctrl (Linux) sends `--snap off` (`Display/SnapBypass`, one place for the key names). The Practice menu (a top-level menu on the Mac, built from the same list as the waveform's right-click menu, which is the path on Windows and Linux) holds the loop presets, snap choice and Speed Trainer. The speed trainer (`Core/Player/SpeedTrainer.cs`, `StemPlayer.Trainer.cs`) counts a pass when the loop's wrap is heard and steps the speed through the ordinary speed path, so the count-in, clock and snapshot behave as for a hand change; `trainer.set [--start --step --every --target --on]` and `trainer.stop` are its commands, the snapshot's `trainer` block its state, and `trainer.start`, `trainer.step`, `trainer.every` and `trainer.target` in `settings.json` the last plan (`settings.get` returns it as `trainer`, `loop.snap` as `loopSnap`). It needs a loop that is on and a time stretcher. The contract text is in `docs/stem-splitter-native-plan.md` (Player State and Mixer Rules). Tools: `native/tests/tools/tempo-bench.sh` measures detection on real songs (above), and `native/tests/tools/LoopSeamBench` measures the snap lead (`dotnet run --project` it through `native/dotnet.sh`, with `--library DIR` of already-split songs, such as the folder `tempo-bench.sh --keep` leaves).

**The window gallery.** The headless UI tests save PNGs of the window's states when `STEM_GALLERY_DIR` is set, for example `STEM_GALLERY_DIR=/absolute/path/gallery native/gate.sh fast`. It must be an **absolute** path: a relative one does not work.

**Crash log:** `~/Library/Application Support/stem-splitter/logs/crash.log` (`<data>/logs/crash.log`; with `STEM_DATA_DIR` set, under that folder). It records any exception that escapes (UI thread, other threads, tasks nobody awaited, the event loop stopping) and a quit asked for by a signal such as SIGTERM, which leaves no macOS crash report. A normal quit writes nothing. An exception on the UI thread is shown in the alert bar and the app keeps running.

**Languages (I1).** The window's words come from three `.resx` catalogs, English only for now, every entry with a translator `<comment>` and `{0}` placeholders: `Core/Localization/CoreStrings.resx` (what the core, platform layer, engines and host say to a user), `ViewModels/Localization/UiStrings.resx` (what view models compute) and `App/Localization/ViewStrings.resx` (what views say, as `{l:Tr Key}`). Translations go beside each (`UiStrings.fr.resx`). Counted text has `Key.One` and `Key.Other`. The core always speaks English (`CoreText`, invariant formatting), so the CLI, MCP, control socket and logs stay English and machine-stable; the app shows a core sentence in the user's language by matching it to its catalog template (`SentenceTranslator`, used by `BusClient` and `UiText.Core`). The language is chosen once at launch: `STEM_LANGUAGE`, else Settings > Language (`ui.language`, `settings set --language`), else the system's; a change takes effect after a restart. The pseudo-locale `qps-ploc` (accented, about 40 percent longer, bracketed, generated from English) shows hard-coded and clipped text: `open -n --env STEM_LANGUAGE=qps-ploc --env STEM_DATA_DIR=<dir> --env STEM_CACHE_DIR=<dir> "native/artifacts/Stem Splitter.app"`; `STEM_DEVELOPER=1` also lists it in Settings, and `STEM_SHOW=settings|picker|library` opens that sheet at launch for screenshots. `STEM_DEMO=1` is the demo mode for screenshots: a silent audio device on real time (playback and meters behave as if playing), granted permissions, and a source picker listing Google Chrome, Safari and Music whose capture streams the song in `STEM_DEMO_AUDIO=<file>`, separated live by the real model (`HostOptions.Demo`); without `STEM_DEMO_AUDIO` the song is the most recently used one in the library. On macOS the developer switch (`STEM_DEVELOPER=1`, or `"developer": true` in `settings.json`) adds a Debug menu that restarts the app in or out of the demo mode and stages its two demos (listening to Google Chrome, playing the demo song). `LocalizationCatalogTests` fails on a literal string in a view or view model and on a key that is not in its catalog. CJK text falls back to the system's fonts (`DisplayLanguage.Fonts`); nothing is bundled.

The window comes up at once and the host starts behind it (`AppHost.StartWithControlAsync`: refuse a second copy, load the model, measure the machine on the first launch, open the control socket). The status window and the first-run sheet say what it is doing; the first command that needs the model waits for it. A second copy opens a window that says another one is running and does nothing else. The head's wiring is `App/State/`: `CorePlayerFeed` (the core player's state as the view models read it, the one place the core track is mapped to the UI's) and `GatedCommandBus`.

## Reading song files (the decoder)

`ffmpeg` is optional. The `decoder` setting (Settings > Decoder, `settings set --decoder auto|builtin|ffmpeg`) picks how a song becomes 44.1 kHz stereo float32: `auto` (default) uses the operating system's decoder and ffmpeg only for a file that decoder cannot open and only when ffmpeg is installed; `builtin` never starts ffmpeg; `ffmpeg` always does, as before. The OS decoders are in `libstemaudio` (`sa_decode_*`: AudioToolbox on macOS, Media Foundation on Windows, miniaudio's WAV, FLAC and MP3 on Linux), wrapped by `Platform/Audio/ShimPlatformDecoder.cs`; `Core/Audio/ConfiguredAudioDecoder.cs` makes the choice on every decode, and `BuiltInAudioDecoder` does the mono-to-stereo copy and the resampling. Media Foundation does not trim an encoder's priming, so `GaplessInfo` reads the LAME header or the M4A edit list and `TrimmedPcmReader` trims it (macOS and miniaudio trim it themselves). When a file needs ffmpeg and there is none, `load` fails with the code `decoder.needsFfmpeg` and the app shows its install guide (`FfmpegGuideViewModel`) with a Check again button.

Resume safety: two decoders can start a few hundred samples apart, which would shift a track's chunks. A native track made with the built-in decoder has a `decoder` file (`builtin`) in its folder; with no file it is an ffmpeg track. A track with any separated chunk is only resumed with its own decoder (`JobManager`), even if the setting changed; a track with no chunk yet can switch.

## The command line

`stem-splitter` is generated from the command catalog (`Core/Commands/CommandCatalog.cs`): one verb per command, `.` in a name is a space (`stem mute bass on`, `library list`), every verb takes `--json`, failures exit non-zero with one sentence on stderr, progress goes to stderr.

```bash
native/build/install-cli.sh          # publishes to native/artifacts/cli/ and links ~/.local/bin/stem-splitter (no admin)
native/build/install-cli.sh --rid osx-x64   # an Intel build in native/artifacts/cli-osx-x64/ to copy to that Mac (not linked)
stem-splitter doctor                 # decoder, ffmpeg (optional), model, tier, audio, library, socket
stem-splitter split song.mp3 -o stems [--mp3] [-m htdemucs]
stem-splitter host                   # headless host in the foreground; other terminals then control it
stem-splitter status --json          # answered by the running host (or the app)
stem-splitter capture sources        # what can be captured here, and the permission states
stem-splitter capture start --simulate song.mp3   # play a file into a live session as if it were captured
stem-splitter capture start --app "<name>"        # capture one app (the app bundle is the host for this: it holds the permission)
stem-splitter capture stop           # back to the track that was open; a session that keeps its stems joins the library
```

**The live delay.** A live session plays the stems `D` after the capture: the 7.8 s model window plus twice the calibrated window p99 plus half a second, 8.46 to 8.48 s on the Mac Studio (the app shows it). Measured end to end (`docs/live-capture-results.md`), a session starts about 0.06 to 0.1 s later than `D` says, and a restart at the live edge (a `play` after a `pause`, a seek past the edge, a monitor toggle) adds 0.02 to 0.05 s, because the output starts after the edge is read. To time a session yourself, start the app with `open --env STEM_LIVE_TRACE=<file> ...`: the session then logs its capture reads and playhead reports to that file (`Core/Live/LiveTrace.cs`), and `native/tests/StemSplitter.Core.Tests/Live/LiveTraceAnalysis.cs` reads it. The 30 minute capture test runs only with `STEM_LONG_RUN=1` in `native/gate.sh hardware`.

Batch commands (`split`, `export`, `library ...`, `models ...`, `bench`, `doctor`) go to a running host or app when there is one and run in this process when there is not. Remote commands (`status`, `load`, `play`, the mixer, `devices list`, `settings`, ...) need a host, and say how to start one when there is none. The wire is newline-delimited JSON-RPC 2.0 on `<data>/ctl.sock` (mode 0600): `execute(name, args)` and `subscribe()`; a client that is not the CLI can speak it with `nc -U`.

## Where a milestone puts its files

Each later milestone owns its own folders, so parallel workers do not edit the same file: Core code under `Core/<area>/`, a seam's macOS implementation in its own file under `Platform/Mac/`, a head's views under `App/`. Shared files are few and settled in M2: `Directory.Packages.props` already pins every package the plan names, registrations go in the per-area partial files `Hosting/StemSplitterHost.<Engines|Library|Player|Commands|Live>.cs` (still the one composition root), each macOS seam has its own file under `Platform/Mac/`, and `tests/TestSupport` holds the lane tags.

## The gate

```bash
native/gate.sh fast       # every merge; budget 3 minutes
native/gate.sh slow       # real model, sidecar, real ffmpeg fixtures (built-in decoder against ffmpeg), wall-clock assertions
native/gate.sh hardware   # needs an audio device, a granted permission or a person
```

- **fast** builds the shims, builds the solution with warnings as errors, runs every test not tagged `Slow` or `Hardware`, cross-builds the app and CLI for `win-x64` and `linux-x64`, builds them for the other Mac architecture (`osx-x64` on Apple Silicon; it checks the dylibs that came along are x86_64), and runs `.venv/bin/pytest` and the JS tests alongside. No model, no device, no permission, no network.
- **slow** and **hardware** run only the tagged tests (plus `pytest -m slow` for slow), and fail if nothing carries the tag, so a broken filter cannot pass silently.
- Tag a test with `[Slow]` or `[Hardware]` (from `StemSplitter.Tests`, in `tests/TestSupport/Lanes.cs`). Under the hood they set the trait `Lane`, and the gate passes `--filter-trait` and `--filter-not-trait` to the xUnit v3 test executables through `dotnet test --solution` (Microsoft.Testing.Platform mode is switched on in `global.json`). Exit code 8 (a project with no tests) is ignored.
- Test settings are shared: `xunit.runner.json` caps `maxParallelThreads` at 8 with the conservative algorithm. Classes that open a socket, a process or a device share one named collection per resource.
- Plain `Assert`, no assertion libraries.

Logs of the Python and JS lane are in `native/artifacts/gate/`.

**The Windows lane:** `native/gate.sh windows [--machine beast|devbox1|user@host] [--slow] [--hardware] [--clean]` is the only way to run it (`build/windows-lane.sh` refuses to start outside the gate). It rebuilds the Windows shims on BEAST when their sources changed, publishes the test projects that apply on Windows (Core, ViewModels, Platform, Hosting, Engine.Onnx, Cli) for win-x64, runs them over SSH in `%USERPROFILE%\stem-gate` and copies the logs and xUnit XML to `native/artifacts/windows-lane/<machine>/`. The default is the fast tests on BEAST (DirectML); `--machine devbox1` is the 4 vCPU VM with no GPU or audio device (the CPU provider, and the slow machine that finds timing bugs). `--slow` runs the engine's real-model tests (they need the gitignored `htdemucs.net.onnx` and `golden/generated/`; the script header says where it looks); `--hardware` runs WASAPI output and capture on BEAST (silent but for a -70 dBFS tone). Each test program runs under a time limit, so a hang is a failure, not a stuck SSH session. The Python sidecar and Core ML tests, and the Avalonia head's own, run on the Mac only. Set `STEM_RECORDINGS_DIR` (or `STEM_DATA_DIR`, which moves recordings under `<data>/recordings`) for any experiment, so nothing lands in the real `Music` folder.

**The Linux lane:** `native/gate.sh linux [--machine beast|user@host] [--slow] [--hardware] [--clean]` (`build/linux-lane.sh`, gate only). Same shape as the Windows lane, into BEAST's WSL (Ubuntu 24.04): it builds `libstemaudio.so` there when its sources changed, publishes Core, ViewModels, Platform, Hosting, Engine.Onnx and Cli tests for linux-x64, unpacks them in `~/stem-gate-linux` and runs each program under `timeout` with the CPU provider (`STEM_ONNX_TEST_EXPECT=cpu`). `--slow` is the real model against the Python reference; `--hardware` is PulseAudio listing, a monitor and an input delivering frames, output at gain 0 (WSLg's one sink and one source; silent). Logs and XML come back to `native/artifacts/linux-lane/<machine>/`. No Docker lane: linux/amd64 under emulation on Apple Silicon is too slow and too unlike a real machine.

**One run per machine:** both remote lanes, `build-appimage.sh` and `build-linux.sh` take `build/lane-lock.sh`'s lock for their ssh target (an atomic `mkdir` under `~/.cache/stem-splitter/lane-locks`, so it holds across checkouts on this Mac), wait their turn (`STEM_LANE_LOCK_WAIT`, default one hour, then exit 75) and release on exit; a lock whose process died is taken over. A lane that calls a builder is not blocked by its own lock. Two runs used to share `%USERPROFILE%\stem-gate` and both went red.

## Releasing

A release is two notarized DMGs (`StemSplitter-<version>-arm64.dmg` and `-x64.dmg`), the signed Windows installer (`StemSplitter-<version>-x64.msi`, see "Windows installer" below), the Linux AppImage (`StemSplitter-<version>-x86_64.AppImage`, see "Linux AppImage" below) and one download page at `https://www.iadev.net/stem-splitter/` that lists all four, published through LymeDeploy (project `stem-splitter-downloads`, `deploy/deploy.yaml`). Everything is built by script on this Mac, into `native/artifacts/release/` (gitignored).

The sequence, in order (`X` is the new version; run each step from the repo root, on `develop`, with a clean tree):

```bash
# 1. Bump <Version> in native/Directory.Build.props and version in pyproject.toml, then commit.
native/build/package.sh --build <N>              # build, sign, notarize, staple and verify both DMGs (about 15 to 20 minutes); needs a GUI session
native/build/windows/build-msi.sh                # build and sign the MSI on BEAST, checked before it is accepted
native/build/linux/build-appimage.sh             # build the AppImage (packed on BEAST's WSL), checked inside before it is accepted
native/build/linux/make-feed.sh native/artifacts/release/linux/StemSplitter-X-x86_64.AppImage   # sign it with the stem-splitter key, write latest-linux-x64.json
native/build/stage-release.sh [--notes FILE]     # check the DMGs, MSI and AppImage, sign the DMGs for Sparkle, write the feeds and every language page, stage upload/ (it rm -rf's native/artifacts/release/upload/ first)
lymedeploy apply -f deploy/deploy.yaml --dry-run # then without --dry-run; only needed when deploy.yaml changed
native/build/pack-for-lymedeploy.sh --version X --package-version X --release-version X --dry-run   # build and verify the .nupkg, print the LymeDeploy commands
native/build/pack-for-lymedeploy.sh --version X --package-version X --release-version X             # push, create the release, deploy, then verify-published.sh
```

After the publish:

1. Commit the four feeds `pack-for-lymedeploy.sh` copied into `deploy/` (both appcasts, `latest-win-x64.json`, `latest-linux-x64.json`). The next release builds on them.
2. Purge Cloudflare by hand in the dashboard, by Prefix: `www.iadev.net/stem-splitter` and `iadev.net/stem-splitter`. The `CloudflareToken` secret is not on the LymeDeploy server, so the deploy's own purge step is off.
3. Tag the feeds commit with an annotated tag `vX`, fast-forward `main` to it, and push `develop`, `main` and the tag.
4. Update test: install the previous build (N), open Settings and press "Check for updates now". It must offer N+1 and keep the microphone and system-audio grants.

Rules that bite:

- **Dirty tree:** `build-msi.sh` and `build-appimage.sh` refuse uncommitted changes (exit 10) unless `--allow-dirty`, which makes a `-NOT-SHIPPABLE` build.
- **Versions are never reused:** a LymeDeploy package or release version, and a DMG name, can be published once. A republish of the same app version takes `<version>.<N>` (below).
- **Never probe an installer URL that is not published yet:** Cloudflare caches the 404 for 30 days. Check only after the deploy, or use `verify-published.sh`.
- **The update key:** the Sparkle EdDSA key lives in the login keychain, account `stem-splitter`, and also signs the Linux feed. It is never committed or copied into the repo (the repo holds only the public half, `native/build/sparkle-public-ed-key.txt`). The backup is in the password manager.
- **Owner's go:** pushing, creating a release and deploying publish to a public site.
- **Versions:** the LymeDeploy package and release take the app version (`1.1.0`) for a new release. Neither is ever reused, so to republish an app version that is already live with new content (a Windows build added, the page changed), use `<version>.<N>`: `--package-version 1.1.0.1 --release-version 1.1.0.1`, then `.2`. App versions and build numbers do not change. (`<version>-<suffix>` is still accepted, but sorts before `<version>`.) 1.1.0.1 is the release that added Windows to 1.1.0, 1.1.0.2 the page's modes section, 1.1.0.3 Linux; 1.2.0 is the first with the six languages in every build and on the page.
- **Same Mac release, plus Windows:** `stage-release.sh --mac-published` keeps the live Mac release byte for byte: the DMGs as they are and the appcasts copied unchanged from `deploy/` (their newest item must already be this version and build, and verify the DMG under the pinned key). It signs nothing and needs no keychain. `--win-published` does the same for Windows: the MSI as it is and `latest-win-x64.json` byte for byte from `deploy/` (the published copy). `--dmg-dir DIR`, `--msi FILE`, `--appimage FILE` and `--linux-feed FILE` take the installers from elsewhere.
- **The AppImage on the page:** `stage-release.sh` trusts `build-appimage.sh`'s record beside it (`<appimage>.build.json`, written after the builder checked inside the image), tied to the file by SHA-256 and size, for this version and build, the public Linux feed and the pinned key; a `NOT-SHIPPABLE` build or record is refused. The feed is make-feed.sh's, taken as it is (staging signs nothing for Linux) and checked against the staged AppImage: URL, size, SHA-256, version, build and an `edSignature` that verifies under the pinned key.
- **Page languages:** `stage-release.sh --languages en` renders only the listed pages (English at the root) while `deploy/i18n/languages.json` keeps every language; pass the same `--languages` to `pack-for-lymedeploy.sh`. A language that is not rendered is not checked, so English can gain keys before the translations catch up (`/iadev:localize` finds the drift). Without it every listed language is rendered and must be complete: that is the normal release from 1.2.0 on (L4's 1.1.0.3 was the last English-only page). `verify-published.sh` checks every served language page on its own too: its `lang`, the hreflang links and switcher, and each download's link, size and SHA-256 (`release_staging.py check-page`). Each language's page shows the app in that language: `deploy/screenshot.png` (English) and `deploy/screenshot-<lang>.png` (2400x1500, the 1440x900 window at 2x scaled down), staged at the folder root for the rendered languages only (`release_staging.py images`).
- **The guide:** `deploy/guide/` holds the user guide (`index.html`, one page, English) and the screenshots it shows (PNG, 1600 px wide, from the app in the demo mode). It is staged as it is at `guide/` (`release_staging.py guide` lists the files; `check-staged` wants exactly the pictures the page shows) and served at `https://www.iadev.net/stem-splitter/guide/`, the address the app's Help menu opens, so it never moves. Every language's page links it (`guide.link`), and `verify-published.sh` compares the served guide and its pictures with the staged ones.
- **The MSI on the page:** `stage-release.sh` takes the MSI as it is when it runs and trusts `build-msi.sh`'s record beside it (`<msi>.build.json`: Authenticode `Valid` by the pinned publisher and ProductVersion `<version>.<build>`, both checked on BEAST, since this Mac cannot verify Authenticode), tied to the file by SHA-256 and size; a `NOT-SHIPPABLE` build or record is refused. It writes `latest-win-x64.json` (`msi_support.py feed`, no notes page) and checks it against the MSI. The page marks the download that fits the visitor's computer with a script; every download stays listed and works without it. The checks of the staged folder, the page and the Windows feed are in `native/build/release_staging.py` (tests in `tests/test_release_staging.py`).

**One-time owner step before the first release with updates:** the EdDSA key that signs updates. `package.sh` and `stage-release.sh` stop and print these lines until it exists (`B` is `native/artifacts/sparkle/2.10.1/bin`, from `native/build/fetch-sparkle.sh`):

```bash
$B/generate_keys --account stem-splitter                      # creates the key in the login keychain (never the default account: LymeScribe's)
$B/generate_keys --account stem-splitter -x <file>            # backup: into the password manager, then delete the file
$B/generate_keys --account stem-splitter -p > native/build/sparkle-public-ed-key.txt   # pin the public key, then commit it
```

- **Version** is `<Version>` in `native/Directory.Build.props`; the **build number** (`CFBundleVersion`) is `<StemBuildNumber>` beside it, stamped by `package.sh --build N`. DMG names are never reused (the host caches them for 30 days), so a new release needs a new version.
- **Signing:** `make-app.sh` with `STEM_RELEASE=1` signs every Mach-O inside out with the first "Developer ID Application" identity, the hardened runtime, a timestamp and `native/build/StemSplitter.entitlements` (`allow-jit` for .NET, `audio-input` for the microphone; system-audio capture needs only `NSAudioCaptureUsageDescription`), in a fixed order: Sparkle's `Autoupdate` and `Updater.app`, `Sparkle.framework`, every library beside the program, the program, the bundle. It thins universal dylibs and Sparkle to the one architecture. A release never falls back to ad hoc.
- **Updates (Sparkle):** a release bundle carries `libstemupdater` beside the program, `Sparkle.framework` in `Contents/Frameworks` without its XPC services, Sparkle's licence, `SUFeedURL` for its architecture (`https://www.iadev.net/stem-splitter/appcast-osx-arm64.xml` or `-x64.xml`, fixed forever) and `SUPublicEDKey` from `native/build/sparkle-public-ed-key.txt`; `package.sh` checks all of it. `stage-release.sh` signs each DMG with `sign_update --account stem-splitter` (the keychain may ask), adds an item to each feed on top of the earlier items in `deploy/appcast-osx-<arch>.xml`, and checks the newest item's URL, length and signature against the DMG under the key the app carries. The appcasts and then `index.html` go live last (`publishLast`); `verify-published.sh` checks both feeds. After a real publish `pack-for-lymedeploy.sh` copies the published feeds (both appcasts, `latest-win-x64.json`, `latest-linux-x64.json`) to `deploy/`: commit them. Purge Cloudflare after every publish (see the steps above).
- **Dry run without the real key:** set `STEM_SPARKLE_TEST_KEY` to a throwaway key file (base64 of a 32-byte Ed25519 seed: `openssl genpkey -algorithm ed25519 -out k.pem && openssl pkey -in k.pem -outform DER | tail -c 32 | base64 > throwaway.key`) for all three scripts. The DMGs and feeds then carry that key, and `pack-for-lymedeploy.sh` refuses to publish them. `STEM_SU_FEED_URL` points a `make-app.sh` release bundle at a local test feed (`package.sh` refuses it). The appcast logic is `native/build/appcast.py` (standard library only; tests in `tests/test_release_appcast.py`).
- **Notarization** uses the account's existing `mikedown-notary` keychain profile (`NOTARIZE_PROFILE` overrides). The app is notarized and stapled before it goes into the DMG, then the DMG is too.
- **DMG window:** `make-dmg.sh` (adapted from MikeDown's) lays out the app, the Applications link and the background from `native/build/dmg/` with one Finder AppleScript pass. Edit `background.svg`, then run `dmg/make-background.sh` and commit the PNGs. It needs a logged-in GUI session and lets the terminal control Finder (Automation permission). The `.app` extension is already hidden there for a default Finder; one set to show all extensions shows it on every app, and nothing in the DMG can override that (`make-dmg.sh` has the details).
- **Never in a DMG:** a model or weights (`package.sh` fails if one is in the bundle). The model is set up separately.
- `--skip-notarize` makes a `-NOT-SHIPPABLE` DMG for a local try-out; `stage-release.sh` refuses it.

### Windows installer (W5)

`native/build/windows/build-msi.sh` builds `StemSplitter-<version>-x64.msi` into `native/artifacts/release/windows/` from one commit (clean tree): `stemaudio.dll` by MSVC on BEAST, the app published self-contained for win-x64 on this Mac with the two pinned ONNX templates in `templates\` and `update.json` (feed, build number, pinned publisher), then the MSI built with WiX 5.0.2 (pinned in `installer/StemSplitter.Installer.wixproj`, restored from NuGet; nothing installed system-wide) and signed on BEAST. The returned MSI is checked before it is accepted: Authenticode `Valid` and signed by "Interapp Development, Inc.", ProductVersion `<version>.<build>`, a per-user package (no `ALLUSERS`, no elevation), the copy's SHA-256 equal to BEAST's.

- **Per user, no admin prompt:** `%LOCALAPPDATA%\Programs\Stem Splitter` and one Start menu shortcut. Uninstall removes only that; the library, settings and models under `%LOCALAPPDATA%\stem-splitter` stay. One component per folder keyed by an HKCU value (`msi_support.py files-wxs`), so Windows Installer's per-user checks pass.
- **Signing** runs inside the scheduled task `StemSplitterRemoteMsiBuild` (Azure Artifact Signing needs a password logon; SSH has none). The owner registers it once; `build-msi.sh` prints the command when it is missing. `--unsigned` builds over SSH and names the MSI `-NOT-SHIPPABLE`, as do `--version`, `--build`, `--feed-url` and `--allow-dirty`.
- **Updates:** the app reads `latest-win-x64.json` (`msi_support.py feed`; shape in `deploy/latest-win-x64.template.json`), downloads a higher build into `<data>\updates\`, checks its size, SHA-256 and Authenticode signer, and runs `msiexec /passive` once the app has quit (`FeedUpdates` in Core, `AuthenticodeTrust` and `MsiInstallerLauncher` in `Platform/Windows/Updates`). A dev build has no `update.json` and says "This build has no update feed."

### Linux AppImage (L2)

`native/build/linux/build-appimage.sh` builds `StemSplitter-<version>-x86_64.AppImage` into `native/artifacts/release/linux/` from one commit (clean tree): the app published self-contained for linux-x64 on this Mac into an AppDir (`usr/bin`) with the two pinned ONNX templates in `templates/`, `libstemaudio.so` (rebuilt from the commit by `native/shim/stemaudio/build.sh linux-x64 --force`, L1) and `libonnxruntime.so` (both required: the build stops without either, and `pack-appimage.sh` checks them inside the image), `libICE.so.6` and `libSM.so.6` (Avalonia's X11 backend needs them and WSLg lacks them), `update.json` (feed, build number, the pinned Ed25519 key), AppRun, the desktop entry and the icon. appimagetool then packs it on BEAST's WSL (`STEM_LINUX_HOST=local` on a Linux machine): every file time is the commit's time, so the same commit gives the same bytes (checked: two builds, one SHA-256). The packing tools and the two libraries are pinned by SHA-256 in `fetch-appimage-tools.sh` (gitignored cache, like Sparkle). `--version`, `--build`, `--feed-url`, `--unsigned`, `--allow-dirty`, or `STEM_SPARKLE_TEST_KEY` name it `-NOT-SHIPPABLE`.

```bash
native/build/linux/build-appimage.sh                                   # the AppImage and its .build.json record
native/build/linux/make-feed.sh native/artifacts/release/linux/StemSplitter-<version>-x86_64.AppImage   # sign it, write and check latest-linux-x64.json
```

- **Updates:** the app reads `latest-linux-x64.json` (shape in `deploy/latest-linux-x64.template.json`), downloads a higher build into `<data>/updates/`, checks its size, SHA-256 and `edSignature`, and when the app quits copies it next to the running AppImage with the same permissions and renames it over it (`FeedUpdates` in Core, `Ed25519Trust` and `AppImageInstaller` in `Platform/Linux/Updates`). The next start runs the new version from the same path; the file name keeps the version it was downloaded as. An AppImage in a folder the user cannot write to (`/opt`, a read-only mount) says so in Settings instead of updating; a copy not started from an AppImage says "Updates install into the AppImage, and this copy was not started from one."
- **Update signature:** Ed25519 over the AppImage's bytes, made by Sparkle's `sign_update --account stem-splitter -p` with the same key as the Mac appcasts (no new key), checked in the app by `Ed25519.cs` (RFC 8032, tested against RFC vectors and a `sign_update` signature). `make-feed.sh` signs, writes the feed and checks it under the key the AppImage carries; `STEM_SPARKLE_TEST_KEY` signs with a throwaway key instead.
- **Menu entry and icon:** the first start of an AppImage writes `~/.local/share/applications/net.iadev.stem-splitter.desktop` (pointing at the AppImage) and `~/.local/share/icons/hicolor/256x256/apps/net.iadev.stem-splitter.png` (`$XDG_DATA_HOME` if set), and rewrites them when the AppImage moves. `STEM_NO_DESKTOP_ENTRY=1` turns this off. To remove the app, delete the AppImage and those two files; the library and settings are in `~/.cache/stem-splitter` and `~/.local/share/stem-splitter`.
- **Needs on the user's machine:** a Linux x64 distribution .NET 10 supports, an X11 or XWayland session, `libbsd.so.0` and `libuuid.so.1` (for the bundled libICE and libSM; present on desktop distributions), and FUSE (`fusermount3` or `fusermount`) or `--appimage-extract-and-run`.

## Packages and licenses

Versions live only in `Directory.Packages.props`. Adding a package is one line there and one line in `../THIRD-PARTY-NOTICES.md`. Permissive licenses only.
