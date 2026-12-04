# Worker summary: M4 Core Engine, Sidecar and Golden Files

- **Status:** Completed (full `native/gate.sh fast` was red only on files M4 does not own, see Test status)
- **Start / end:** 2026-12-01 17:05 / 2026-12-01 17:25
- **Commit:** c76b286 on develop (not pushed)

## Checklist

All nine items done.

1. `AudioBuffer`, `ChunkPlan`, normalization (`Core/Audio/Normalization.cs`, NumPy-style pairwise sums so mean/std match Python exactly). AudioBuffer unchanged.
2. Window grid as pure functions: `WindowGrid` (stride, floor-div first window, `WindowsForRange`, centered short-window input via `FillInput`, weights) and `WindowBlender` (accumulate/finish). Both are separate from inference so M16 can reuse them.
3. `GridSeparator` over any `IWindowModel`, stateless, thread-safe (model calls serialized by a lock).
4. `stem_splitter/sidecar.py` with `--fake`; `tests/test_sidecar.py` (10 fast, 1 slow).
5. `PythonWindowModel`, `PythonInterpreterLocator`, `PythonWindowModelOptions` in Engine.Python. Registered in `StemSplitterHost.Engines.cs` (production only; `ISeparator` registered in both modes).
6. `scripts/make_golden.py --small` (+ `--check`): `native/golden/engine/`, 43 files, 1.5 MB.
7. `make_golden.py --model`: `native/golden/generated/` (gitignored, about 350 MB): synthetic 20 s + first 60 s of each test-tracks file.
8. `native/golden/README.md`.
9. Fast tests (Core.Tests/Engine, Core.Tests/Audio, Engine.Python.Tests) and slow tests (`RealModelTests`, `[Slow]`).

## Test status

- Core.Tests 70/70 (last built before M13's App broke the solution; no source change since).
- Engine.Python.Tests fast 23/23 (6 repeat runs stable); slow 3/3 in about 21 s; max abs difference vs Python is 0 (checked with tolerance 0) on all four clips.
- pytest fast: 254 passed; JS 46 passed; `pytest -m slow tests/test_sidecar.py` passed.
- Full gate red only on files not owned by M4: `native/src/StemSplitter.App/App.axaml.cs:21` (M13 mid-edit, breaks the solution build) and `HostTests.Production_host_for_macos_builds_without_touching_a_device` (M9: MacAudioEngine now reports Output supported; the test still asserts the placeholder). Fast gate time not measured on a green run.

## Notes for the orchestrator

- **Contract/doc changes:** `PreparedTrack.Mix` is the normalized mix (as `engine.py`), M2's doc comment said otherwise; fixed the comment, record shape unchanged. `FakeWindowModel` gained optional `segmentSamples`. `WindowGrid.FloorDiv` is public. New `EngineException` in Core/Engine. Sidecar has an extra `--segment-samples` flag (only used with `--fake`).
- Stems from the model are denormalized as `out*std+mean` per stem (as Python), so fake stems sum to input + (S-1)*mean.
- `get_model("htdemucs")` is a bag of one; sidecar takes the window from the bag members.
- Interpreter: setting `engine.python.path` (via `PythonWindowModelOptions.PythonPath`, not wired: no settings store yet; M5/M7 should pass it), else `STEM_PYTHON`, else `.venv` found by walking up to `pyproject.toml`.
- Crash policy: per Infer call, one restart and retry; second failure throws `EngineException`. Hung sidecar is killed by a watchdog (120 s per window, 5 min startup).
- The sidecar starts on first resolve of `IWindowModel` in a production host, not at startup.
- Test project `Engine.Python.Tests` now references Platform and Hosting.
- No shared files edited; no packages added.

Review Materials: `/Users/michaeljosephwork/git/stem-splitter/native/golden/README.md`
