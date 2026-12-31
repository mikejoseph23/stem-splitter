# Backlog

## Now

## Next

- **MP3 export in the app is built and waits for the next release.** With that release: the changelog, the README's Export line ("Linux writes WAV only" is no longer true with ffmpeg), the online guide's export section and `export.png` (`deploy/guide/`), and the MP3 button in the mockups kit and download page demo.
- **Cache management, visibility and settings.** Found 2026-12-07 on the Mac Studio: Core ML's compiled-model cache (`com.apple.e5rt.e5bundlecache`, ~236 MB a bundle) piles up under `~/Library/Caches/<process name>/` for every process that loads the model, and nothing evicts it. In one week (macOS build 26B131): `StemSplitter.Engine.Native.Tests` 30 GB (139 bundles), `python` 21 GB (196), `StemSplitter.Cli.Tests` 11 GB (53), `dotnet` 6.7 GB, `StemSplitter.Core.Tests` 5.4 GB, the app itself (`net.iadev.stem-splitter`) 4.8 GB (23), `Harness` 3 GB (214); about 82 GB in all, plus the app's own library cache `~/Library/Caches/stem-splitter` (1.6 GB of `stems.i16`). Every model load seems to compile a fresh bundle, likely because the model is compiled into a new temp path each time, so Core ML never gets a cache hit. To do:
  - Find why each load makes a new bundle (stable compiled-model path? load from the app's own compile cache?) and stop the growth at the source.
  - Tests: point Core ML at a temp cache or clean the e5 bundle cache in teardown, so the test runners stop leaving GBs behind.
  - Settings: show how much the library cache and the Core ML cache use, a "Clear cache" button, and a size cap (oldest tracks' stems evicted first).
  - Uninstall notes (README, Linux too) list every cache folder, including the per-process Core ML ones.
- Windows without a visible desktop: the app keeps starting threads (thousands within seconds), because Avalonia seems to make a new graphics device for every frame when Windows refuses it a drawing surface. The same in 2.1.1; normal in a real or Remote Desktop session. Try software drawing when there is no desktop (`Program.cs`), and report the retry to Avalonia. Found 2026-12-25.
- Menu bar on Windows and Linux: neither shows one (`NativeMenu` without a `NativeMenuBar`), so File, Practice and Help are invisible, and Help > Run Benchmark has no other way in. Found in the 2.1.0 work (B11).
- Windows: Alt+Shift (snap bypass during a Shift-drag) is the default input-language switch; pick another bypass there.
- Windows AZERTY: `-` arrives as D6 and mutes strip 6 instead of slowing down; `=`/`+` and `[` `]` likely similar. Map 2.0 keys by layout, as 2.1.0 does for the loop keys.
- Six-stem model with guitar and piano strips (planned in `six-stem-plan.md`, not started).
- Record yourself over the mix and export it.
- Drop the `ffmpeg` requirement by using the OS's own decoder.
- Family Hub integration: stem splitting for family and friends.

## Later

- Live tempo readout: a rolling BPM from the live drums in the live status line. Deferred from 2.1.0: live mode has no loop, count-in or speed to use it, and it needs its own detector over `LiveSession`. Kept captures already get the full grid once opened from the library.
- Named saved loops per track (2.1.0 saves only the last loop).
- Other models (`htdemucs_ft`).
- Lower-delay live mode.
- Live capture on Windows and Linux.
- Karaoke mode: one big vocals control for whatever is playing.
- Download page demo: show 2.3.0. Fold concept 01 (one mixed file) into `mockups/shared/`, set `RELEASED` to 2.3.0, run `node scripts/build-web-demo.mjs`; goes out with the next publish. Later, real sound, if the owner has a song with vocals (20 to 30 seconds) that may be published.
- Translation clean-up found 2026-12-31: German "In dem Finder zeigen" should be "Im Finder zeigen"; French spacing before punctuation in five `Library.*` strings and the page's `sister.body`; Japanese half-width punctuation in `Library.Unreadable`; 10 older `app-core` translations per language have no source record.
- CLI: `export --mix` still ends with "Stems saved to", though it wrote one mixed file.
- Mobile app.
- Use from another machine on the LAN, with sign-in.
- One-button benchmark upload.
- Licensing (blocked by the licence gate, G1 in `distribution-plan.md`).
