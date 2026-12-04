# Worker Summary: M7 Library, Decode and Jobs in the Core

**Status:** Completed

**Start:** 2026-12-01 17:26  **End:** 2026-12-01 17:49

**Commit:** `f37411b` on `develop` (not pushed). Merge lock taken and released.

## Checklist

- [x] **`IToolLocator` implementation.** `SystemToolLocator` (the M2 file, now owned by M7) searches `STEM_FFMPEG` (generally `STEM_<TOOL>`), then PATH, then `/opt/homebrew/bin`, `/usr/local/bin`, `/usr/bin` (plus `/opt/local/bin` on macOS and `/snap/bin` on Linux). `ffprobe` is also found next to the file `STEM_FFMPEG` names. A wrong override is an explicit error, not a silent fallback. A missing tool says: `ffmpeg was not found. Install it with "brew install ffmpeg", or set STEM_FFMPEG to its path.` (Windows and Linux variants too). The 1-arg and 2-arg constructors keep their old meaning (the 2-arg one reads no environment); a new 3-arg one takes an environment reader.
- [x] **`FfmpegDecoder`, `FfmpegProbe`, `FfmpegEncoder`** in `Core/Audio`. Decode uses the exact arguments of `audio.py::decode` (mono `pan` rule, `-ac 2` otherwise), streams stdout into planar blocks and joins them into one `AudioBuffer`, drops a trailing partial frame, and reports the last stderr line (`could not decode name: reason`). `ProbeTags` never throws; `TrackLabel` is `Artist - Title`, the tag title alone, else the file stem (Python `Path.stem` rules in `FileNames`). MP3 export: `EncodeMp3(AudioBuffer, ...)` and a streaming overload fed by `StemLibrary.ReadStemBlocks`; written to a temp name then renamed.
- [x] **`StemLibrary`** (`Core/Library`, partial class over five files): streamed track ids, capture ids, create (exclusive lock settles two creators, waits for an in-flight creator, replaces debris), info, list with rescan, chunk write (samples, `FlushToDisk`, then the flag; the flag is reverted if the save fails), chunk read, peaks (same edges and half-even 4-decimal rounding as numpy, verified against the golden `peaks.json`), `used` touch, writer lock with heartbeat timer and stale takeover, `SetPinned`, delete, eviction (pinned, any live lock including our own, 5 minute window, caller's protect set), full-stem WAV export streamed from disk (`WriteStemWav`, `ExportStemWav`, `StemWavSize`), unknown `meta.json` keys preserved, format higher than 2 is readable but refused for writes.
- [x] **`JobManager`** (`Core/Jobs`) with the `jobs.py` rules: one worker; first missing chunk at or after the priority index, wrapping; `SetPriority` after the chunk in flight; track switching and automatic resume; error isolation; follower mode with takeover; `Stop` commits the chunk in flight. Also `IJobManager` (for M10 and the commands), `SubmitAsync`, `WaitIdle`, `FlushEvents`, `IsFollowing`, `Status`, `ActiveTrack`, `DeleteTrack`.
- [x] **Events** `ChunkReady`, `Done`, `Error` per track, through a queue to one dedicated thread: in order, a slow or throwing subscriber never holds up the worker (tested).
- [x] **Fast tests** (below): golden library loads and matches `expected.json` (info and every chunk hash), golden round trip byte for byte, int16 rounding against numpy, crash safety, lock protocol, eviction, job ordering, priority, wrap, switching, error isolation, follower mode and takeover, label rules.
- [x] **ffmpeg fixtures** (WAV, MP3, FLAC, mono, 48 kHz, tagged MP3, a text file) generated once into `native/artifacts/test-fixtures/ffmpeg/` (gitignored) and reused. Tagged `Slow`. A non-audio file gives `could not decode notaudio.txt: <ffprobe's line>`.
- [x] **Cross-language test (Slow)**, minimal: C# and Python's `StemCache` share one temp root. C# writes and Python reads, sees the live lock and cannot take it; Python finishes the track and C# reads it; Python creates and C# reads (and finishes); a lock held by a running Python process blocks C# until it exits; C# decode equals `audio.decode` byte for byte on four fixtures; both sides hash a file to the same id.
- [x] **Host registration** in `StemSplitterHost.Library.cs`: `StemLibrary` (root from `IAppPaths`, `IClock`), `IAudioDecoder` as `FfmpegDecoder`, `FfmpegProbe`, `FfmpegEncoder`, `JobManager` and `IJobManager`. The worker does not start until `Start()`.

## Files

Created: `Core/Audio/{FfmpegDecoder,FfmpegEncoder,FfmpegExceptions,FfmpegTags,FfmpegTools,FileNames}.cs`, `Core/Library/*` (10 files), `Core/Jobs/*` (5 files). Modified: `Platform/SystemToolLocator.cs`, `Hosting/StemSplitterHost.Library.cs`. Tests: `Core.Tests/Library/*`, `Core.Tests/Jobs/*`, `Core.Tests/Audio/{FakeFfmpeg,FfmpegDecoderTests,FfmpegFixtures,FfmpegSlowTests,FfmpegTagsAndEncodeTests}.cs`, and one new file in M9's tree, `Platform.Tests/SystemToolLocatorSearchTests.cs` (the existing `SystemToolLocatorTests.cs` is untouched and still passes). No package added, no shared file edited.

## Tests

- Fast lane in `Core.Tests`: 353 pass (about 3.5 s), no failures, ran stable 6 times in parallel under load.
- `native/gate.sh fast`: **GREEN in 27 s** (520 tests across all projects, win-x64 and linux-x64 cross-builds, Python and JS lane).
- Slow lane in `Core.Tests`: 22 pass (14 ffmpeg, 8 cross-language), about 8 s with cached fixtures (about 15 s the first time).
- The golden library round-trips byte for byte: both complete tracks (`stems_file_sha256`) and the partial one (every ready chunk hash, the rest stays zero).

## Notes for the orchestrator

1. **`writer.lock` gained one key, `token`.** .NET has no portable inode, so a lock's identity is a random token written into its JSON next to `pid`, `app`, `started` (Unix seconds, float). Python never reads the content, so it is unaffected, and a lock Python made simply never matches ours. Suggest one line in `library-format.md` (M3's file, not edited): "A writer MAY add keys to the lock content; the content is informational."
2. **Stale takeover race.** The format says hard-link a moved live lock back. .NET has no hard-link call, so the code renames it back to `writer.lock` if the name is free (same effect, one syscall).
3. **`SystemProcessRunner.Start` (M2, Platform) can drop early stderr lines:** it begins reading stderr in the constructor, before a caller can subscribe to `ErrorLine`. The decoder works around it (on a failure with no captured line it re-runs ffmpeg to a null output to get the message) and the encoder names a missing `libmp3lame`. A proper fix is to buffer lines until the first subscriber; I did not touch the file. Worth doing before M11 or M14 depend on sidecar stderr.
4. **`WriteChunk` after a takeover throws `WriterLockHeldException`, not `WriterLockLost`,** because it re-acquires first (as `cache.py` does); `WriterLockLost` only arises if the file changes between that check and the save. The job manager follows on either.
5. **API notes for M10 and M11:** `JobManager.Subscribe(trackId?, handler)` returns an `IDisposable`; handlers run on the `stem-events` thread. `SetPriority(trackId, chunk)` is the buffering hook. Chunk layout everywhere is planar `[S][2][n]`, the same as `ISeparator.SeparateChunk`'s `dest`, so a player can read straight into its own buffer with `ReadChunk(id, index, span)`. `StemLibrary` takes an `IClock`; in a fake host that is the `ManualClock`, which makes lock ages and "used" times frozen.
6. **Plan text to apply:** tick all seven M7 items; the library, jobs and decode are covered by `Core.Tests` (fast 353, slow 22). M8 can build on `CrossLanguageTests` (script is an embedded Python string, run with `-I` from the repo `.venv`, read only).
7. Nothing touched the real library or port 8377; every test sets a temp root.

## Review Materials

none
