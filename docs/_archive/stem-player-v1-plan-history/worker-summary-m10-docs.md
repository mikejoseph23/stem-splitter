# M10 Docs and Wrap-Up: Worker Summary

## Status

Complete. Commit `79f6017` on `develop`, not pushed.

## Work completed

- `README.md`: rewritten for the player and the splitter. Covers install with the torch pin, `stem-player` flags, keyboard shortcuts, formats, ffmpeg requirement, cache location and 20 GB cap, models, device, both test lanes.
- `CLAUDE.md`: added the `stem-player` command, test commands, benchmark command, module layout, device and torch pin. MPS claims kept, with the torch 2.6.0 requirement stated.
- MPS claims: kept, because M1 chose MPS. Both files say MPS needs `torch==2.6.0` and that 2.5.1 fails.
- `pyproject.toml`: version `0.2.0`. Description now reads "Audio stem splitter and local stem player using Demucs with Apple Silicon acceleration".
- `BACKLOG.md`: created in the repo root from Later Phases, plus the next items and the deferred notes from the build (including the untested `--model` choices and the things only ears can check).
- Skipped by instruction: the tracker Duration column and the closing Progress Log entry (orchestrator's job).
- Planning document: not edited.

## Files modified

- `/Users/michaeljosephwork/git/stem-splitter/README.md`
- `/Users/michaeljosephwork/git/stem-splitter/CLAUDE.md`
- `/Users/michaeljosephwork/git/stem-splitter/pyproject.toml`
- `/Users/michaeljosephwork/git/stem-splitter/BACKLOG.md` (new)

## Test status

Fast lane after the version bump: `.venv/bin/pytest` 202 passed, 17 deselected (slow), in 19.7 s. `node --test tests/js/*.test.js` 46 passed, 0 failed. Slow lane not run (no code changed).

## Issues

- The worker prompt says the README should cover the MPS device as "the device the model runs on"; verified against `engine.py` (`MIN_MPS_TORCH = (2, 6)`), so no discrepancy.
- Throughput figures differ by design: the player runs about 25x realtime end to end (M9 measurement including decode), while `benchmark-results.md` reports 51x for the model alone. The README states both.
- The `--model` choices `htdemucs_ft` and `mdx_extra` are accepted by `stem-player` but untested with the chunked engine; recorded in README and BACKLOG.
- The commit subject and body contain the file name `CLAUDE.md`. It is a repo fixture name, not attribution.

## Review Materials

- `/Users/michaeljosephwork/git/stem-splitter/README.md`
- `/Users/michaeljosephwork/git/stem-splitter/CLAUDE.md`
- `/Users/michaeljosephwork/git/stem-splitter/BACKLOG.md`
- `/Users/michaeljosephwork/git/stem-splitter/pyproject.toml`

## Start and end time

Start: 2026-12-01 14:10
End: 2026-12-01 14:12
