# M8 Testing: Engine and Library: worker summary

**Status:** Completed (all seven items). Fast gate red only on three tests of M11 and M16 work in progress, listed below.

**Start:** 2026-12-01 18:19. **End:** 2026-12-01 18:50. **Commit:** `a420dfc` on `develop` (not pushed).

## Work, item by item

1. **`LibraryProbe`: done.** `native/tests/tools/LibraryProbe/` (in `StemSplitter.slnx` under a `/tests/tools/` folder, so the gate builds it; its own `tests/tools/Directory.Build.props` keeps the xUnit settings of `tests/` away). Commands: `create` (track, optional peaks, chosen chunks, `--delay-ms`, `--await-go`, `--keep-lock`), `write`, `list`, `dump` (TrackInfo, raw int16 chunk hashes, library-read chunk hashes, whole-file hashes, peaks, lock state) and `follow` (the real `JobManager` as a follower over a separator that records any chunk it is asked to compute). One JSON object per line. Its Python mirror is `native/tests/tools/library_peer.py`: same commands, same options, same JSON, plus `split` (real model on MPS). Either program can take any role.
2. **Cross-language conformance, both directions, pytest and xUnit: done.** `tests/test_library_contract.py` (16 new slow tests) and `native/tests/StemSplitter.Core.Tests/Conformance/ConformanceTests.cs` (16 tests). Five shapes (ragged last chunk, complete, pinned capture partial, shorter than a chunk, nothing ready) times each creator language: both languages' dumps must be equal, and equal to hashes computed in the test from the sample formula (not by either program). Also: handover (one language starts, the other finishes, first chunks untouched) and refusal while the writer lives. M7's `CrossLanguageTests` are untouched.
3. **Two processes, one track: done**, both directions, both drivers: writer in one language, follower (real job manager) in the other. The follower gets `chunk_ready` for 0 to 7 in order then `done`, `computed` is empty, the writer wrote each chunk once, hashes match the formula.
4. **Resume across languages: done.** `PythonEngineEndToEndTests` (Python engine) and `NativeEngineEndToEndTests` (native engine): Python splits chunks 0 to 2 of the first minute of `1.m4a` (a float32 WAV clip, so decode equals the song's decode), C# finishes 3 to 5 from the stored source. Only chunks 3 to 5 are computed; Python's chunks are byte for byte unchanged. Python engine: finished `stems.i16` differs from an all-Python run by 0 int16 steps (limit 1). Native: drums 91.6, bass 98.9, other 93.3, vocals 99.4 dB against the Python reference on the native chunks (gate 40 dB).
5. **End to end in C#: done**, on both engines: first 60 s of each of the three test songs, 6 chunks each, stems sum to the original at 30.7, 33.8, 32.4 dB SNR (test asserts at least 20 dB), a second submit is a 9 to 19 ms cache hit with zero decodes, zero separated chunks and no events, also from a second `StemLibrary` on the same folder.
6. **`native-benchmark-results.md`: done** (repo root), with date, machine, build (Debug and Release, twice each), load average per run, the Python figures from `benchmark-results.md`, a same-day re-run of `scripts/benchmark.py` (50.2x, warm chunk 0.347 s) and Python end to end (`library_peer.py split`, 24.5x and 26.1x). Headline, 339 s `1.m4a`, end to end: **native 33.1x to 34.8x Release, 27.4x Debug, first chunk 1.10 to 1.16 s; Python engine behind the sidecar 22.5x to 23.1x Release, 19.2x to 19.6x Debug; Python itself about 25x.** All taken under contention (load average 17 to 21; the machine runs about 10 on its own); the M6 whole-file figures (68x Release) are the quiet ones. Chunking runs 101 model windows against 58 for one pass, which is why end to end is lower than whole file.
7. **Gates: done** (see below).

## Files and commit

`a420dfc`: `native/tests/tools/**` (Directory.Build.props, LibraryProbe, `library_peer.py`), `native/tests/StemSplitter.Core.Tests/Conformance/**`, `native/tests/StemSplitter.Engine.Native.Tests/EndToEnd/NativeEngineEndToEndTests.cs`, `tests/test_library_contract.py`, `native-benchmark-results.md`.

Two shared-file edits, both one small addition: `native/StemSplitter.slnx` (the `/tests/tools/` folder) and `native/tests/StemSplitter.Engine.Native.Tests/StemSplitter.Engine.Native.Tests.csproj` (one `Compile Include` linking `Core.Tests/Conformance/Support/*.cs`, the same way `GoldenFiles.cs` is already linked, so the native tests reuse the peers, clips, measurements and checks instead of copying them). No other test file was touched.

## Test status

- **Fast gate** (`native/gate.sh fast`, under the merge lock): 27 s wall. .NET 779 tests, 776 pass, 3 fail; Python and JS green (node 46 pass). Failures, none in M8 files:
  - `StemSplitter.Core.Tests.SnapshotShapeTests.The_small_records_match_field_for_field` (player snapshot fields changed in the working tree; M16's live hooks in `Core/Player`)
  - `StemSplitter.Cli.Tests.CliRunTests.Doctor_prints_one_line_per_check_and_the_same_in_JSON` (M11)
  - `StemSplitter.Core.Tests.FfmpegDecoderTests.When_the_error_line_slipped_past_the_reader_ffmpeg_is_asked_again_for_the_reason` (M11 has `Audio/FfmpegDecoder.cs` modified)
- **Slow gate** (`native/gate.sh slow`): GREEN in 233 s: .NET 56 slow tests (Core 62 s, Native 87 s, Python engine 24 s), pytest 34 slow tests in 53 s. M8 adds 16 Python and 16 + 3 + 3 .NET slow tests. Fast lane additions: none (everything new is tagged `Slow`, or is pytest-marked `slow`).

## Notes for the orchestrator

- **`native/gate.sh` runs the .NET slow tests twice.** `require_ran` executes the whole `Lane=Slow` set once just to check the filter matches something, then `run_tests` runs it again: about 88 s wasted, so the slow lane reads 233 s where 145 s would do. A `--list-tests` check (or counting from the first run) would fix it; I did not edit `gate.sh`.
- **Benchmarks were contended.** If a quiet-machine figure matters, rerun the commands at the end of `native-benchmark-results.md` on an idle machine; the tests record load average with each run.
- **Plan text to apply:** M8 tracker row: Complete, `a420dfc`, native end to end 34.8x Release (first chunk 1.1 s) beside Python 25x; notes: LibraryProbe and `library_peer.py` are drop-in mirrors; resume across languages passes with 0 int16 steps (Python engine) and at least 91.6 dB (native).
- **Test-only assumptions:** `.venv/bin/python` and the owner's `test-tracks/` (missing tracks fail with the reason, not skip); `ffmpeg` on the machine; `native/artifacts/test-fixtures/m8/` holds the cached 60 s clips (about 42 MB each, gitignored).
- Python test runs set `STEM_CACHE_DIR` to a temp folder, remove `STEM_ENGINE`, and never touch the real library or port 8377. The merge lock was held only for the fast gate and the commit and has been released.

## Review Materials

`/Users/michaeljosephwork/git/stem-splitter/native-benchmark-results.md`
