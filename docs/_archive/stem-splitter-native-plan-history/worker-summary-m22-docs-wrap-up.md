# M22 Docs, Blueprint and Wrap-Up: worker summary

- **Status:** Completed, with one lane skipped on purpose (slow lane: output not muted). The hardware lane was not run: the milestone names fast and slow only.
- **Start:** 2026-12-02 11:49  **End:** 2026-12-02 11:54 (the clock `date` reports)
- **Commit:** `c81b5e7` on `develop`, not pushed. Merge lock taken and released.

## Checklist

- [x] `README.md`: rewritten around both versions. Native app beside the web version, requirements (macOS 14.2 from `live-capture-results.md`, Apple Silicon or Intel, `ffmpeg`, .NET 10 SDK and Xcode to build), build and run for the app and CLI, the model export, engine and its measured speed (sources named), the shared library, live capture and its measured delay, monitoring and recording, the CLI verbs, the MCP setup line (M19's draft), the three test lanes, a plain "which machines have been measured" table (three Macs) and how a tester sends a benchmark (M23). Web version sections kept; the Install section moved below the native part.
- [x] `CLAUDE.md`: native overview, native commands (`dotnet.sh` and why, the gate, `make-app.sh`, `install-cli.sh`), layout and where-code-goes rules, contracts' locations (`library-format.md`, `native/golden/README.md`, `engine.py`, the plan's Contracts), the engine decision. Web sections kept (the Commands heading is now "Python Commands").
- [x] `native-foundation-blueprint.md`: new, plain prose. Foundation versus product, composition root, seams and how to add one, the three shims, the command catalog as the single surface (how to add a command), adding an engine or a model, hardware tiers, golden files and how a Swift port would use them, the library as a contract, LymeScribe lessons plus lessons from this build, and an ordered start for a second product.
- [x] `BACKLOG.md`: every Later Phases item from the plan added (a new "Later Phases, native app" section), plus deferred items (the delayed window mirror result, `.live-*` crash leftovers, unchecked device change and permission cases, unchecked benchmark window and Intel bundle, Sonoma and non-Mac-Studio live delay not measured, MCP structured output). All existing entries kept.
- [x] `THIRD-PARTY-NOTICES.md`: the "later milestones" table is now direct packages (all three are referenced); added vendored files (miniaudio 0.11.26), the Apple frameworks the shims link, Python packages with licenses read from installed metadata (web version and export venv), the spike's ONNX Runtime, and a section saying `ffmpeg` and the model weights are obtained by the user and not distributed.
- [x] `pyproject.toml` 0.2.0 to 0.3.0 (matches `native/Directory.Build.props`).
- [x] Final lanes: see below.
- [ ] Tracker Duration column and closing Progress Log entry: not mine; text below for the orchestrator.

## Tests

- `native/gate.sh fast`: GREEN in 29 s (limit 3 min), run twice under the merge lock. **1107 .NET tests passed, 0 failed**; win-x64, linux-x64 and osx-x64 builds clean; Python 254 passed (34 deselected); JS 46 passed.
- `native/gate.sh slow`: **skipped: output not muted** (`output muted` read `false`, checked before and after the fast run; I did not change it). The orchestrator should run it with the output muted. Last full slow lane: M21b, 985 s, 71 .NET and 34 Python tests, green.
- Hardware lane: not run (not named).

## Notes for the orchestrator

- Docs edit only; no code changed except the version string. No contract change.
- README states the slow lane takes "about 16 minutes" (M21b's 985 s) and the fast lane "about 30 s".
- README's model section tells the reader to create `native/spikes/engine/.venv-export` themselves (commands from `native-engine-spike.md`) and run `scripts/export_native_model.py`; not executed here.
- Python package versions in the notices are those installed in `.venv` and the export venv today, not pins (only torch and torchaudio are pinned).
- The M23 plan text updates listed in its summary (Engine Decision macOS 14+, Intel in scope, Hardware row, manifest `macos_min`/`macos_below` contract) are still the orchestrator's to apply.

### Tracker row (M22)

`| M22 Docs, blueprint and wrap-up | Sonnet | ✅ Complete | 5 | `c81b5e7`; README, CLAUDE.md, new native-foundation-blueprint.md, BACKLOG, notices, version 0.3.0; fast gate 1107 .NET + 254 Python + 46 JS green in 29 s; slow lane left for the orchestrator (output not muted) |`

(Duration is the wall clock between this worker's start and end stamps; adjust if the orchestrator measures from dispatch.)

### Closing Progress Log entry

`**2026-12-02 11:55** - [M22](#m22-docs-blueprint-and-wrap-up) complete (`c81b5e7`), and with it the native build: M1 to M23 are done. README now covers the native app, CLI, MCP and the three tested Macs with each number's source; CLAUDE.md gained the native layout, dotnet.sh, the gate and the engine decision; `native-foundation-blueprint.md` explains how to build a second product on the core; BACKLOG holds the later phases and the deferred items; THIRD-PARTY-NOTICES lists every package, the vendored miniaudio, and says ffmpeg and the model weights are the user's to obtain; version 0.3.0 in `pyproject.toml`. Final fast lane green in 29 s (1107 .NET, 254 Python, 46 JS tests). The slow lane was not run because the Mac's output was not muted; run `native/gate.sh slow` with it muted. Nothing is pushed.`

## Review Materials

- `/Users/michaeljosephwork/git/stem-splitter/README.md`
- `/Users/michaeljosephwork/git/stem-splitter/native-foundation-blueprint.md`
- `/Users/michaeljosephwork/git/stem-splitter/CLAUDE.md`
- `/Users/michaeljosephwork/git/stem-splitter/BACKLOG.md`
- `/Users/michaeljosephwork/git/stem-splitter/THIRD-PARTY-NOTICES.md`
