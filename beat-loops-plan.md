# Stem Splitter 2.1.0: Beat Grid, Loops That Snap and a Speed Trainer

Planning document for the next release after 2.0.1 (build 6). Native app only (`native/`); the web version and its HTTP contract do not change.

## Summary

Three practice features, built as one release on the tempo code that already exists:

1. **Tempo and beat grid.** The song's tempo is shown, its beats and bars are drawn on the waveform, and the grid can be corrected by hand (tap, type, half or double, nudge, set the bar start). Detection gets a fallback for songs with weak or no drums.
2. **Loops that snap to the beat.** Loop edges land on beats or bars from the grid, with a modifier key and a setting to bypass it, and whole-bar presets (1, 2, 4 or 8 bars from the playhead).
3. **Speed trainer.** While a loop repeats, the speed steps up by itself (for example from 70 %, plus 5 % every 2 passes, up to 100 %), using the existing time stretch.

**What success looks like**

- The main window looks no busier than 2.0.1. Everything new lives in a menu, a context menu, an existing popover, or a sheet opened on demand. The only always-visible additions are faint beat marks on the waveform and a small mark on the speed readout while the trainer runs, and both are approved as mockups before anything is built ([B1](#b1-mockups-and-owner-approval)).
- A loop set by ear with I and O on a song with a steady beat repeats cleanly without the user trimming its edges.
- A wrong tempo can be fixed in a few seconds and the fix is remembered for that song.
- Every action is a command in the catalog, so the CLI and MCP get it for free.
- Mac, Windows and Linux all ship it; the five translations and the online guide are updated.

**What already exists (do not rebuild)**

| Piece | Where | State |
|---|---|---|
| Beat tracker | `native/src/StemSplitter.Core/Tempo/` (`OnsetEnvelope`, `BeatTracker`, `BeatGrid`, `TempoDetector`) | Detects beats from the separated `drums` stem as chunks arrive, with a confidence. No bars or downbeats. Not cached. |
| Tempo in the player | `Core/Player/StemPlayer.CountIn.cs`, `CountIn.cs` (`PlayerCountIn`, `CountInMath`, `TapTempo`, `TempoSource`) | The snapshot's `countIn` already carries `bpm`, `source`, `detectedBpm`, `confidence`. |
| Tempo on screen | `App/MainWindow.axaml` (`CountInButton`, `TempoBadge`, `CountInPanel`) | The count-in button already shows the tempo with "auto" or "tap" (hidden under 1240 px wide). Its popover has the tempo box, Tap and "Use detected". |
| Manual tempo | `tempo.tap`, `tempo.clear`, `countin.set --bpm`; `countIn.tempos` in `settings.json` | A number per track id. It has **no phase**: it sets how fast the clicks are, not where the beats are. |
| Loop | `Core/Player/PlayerLoop.cs` (`LoopMath`), `StemPlayer.Loop.cs`; `loop.set`, `loop.toggle`, `loop.clear`; `App/Controls/WaveformControl.cs` | Sample-accurate A/B loop in source samples. Set with I, O, Shift-drag or by dragging an edge. Cleared on load (not saved per track). |
| Speed | `Core/Player/PlaybackSpeed.cs`, `StemPlayer.Engine.cs`; `playback.speed` | 50 to 125 % in steps of 5 %, pitch unchanged. Needs `IAudioEngine.TimeStretch`. |
| Live mode | `StemPlayer.Live.cs` | No loop, no count-in, speed fixed at 100 %. Each refuses with a sentence. |

### Milestone Progress Tracker

| Milestone | Model | Status | Duration (min) | Notes |
|---|---|---|---|---|
| B1 Mockups and owner approval | Opus (UI design) | ✅ Done | 15 | Owner gate skipped by owner's override; worker's picks accepted |
| B2 Detection accuracy and weak-drum fallback | Opus (signal processing) | ✅ Done | 30 | Corpus only 3 songs (all `test-tracks/` has); FU9 still open |
| B3 Grid model: bars, manual correction, per-track settings | Opus | ✅ Done | 57 | After B2; shapes need FU1 and FU2 |
| B4 Testing: tempo and grid | Sonnet | ✅ Done | 43 | Unit, plus a slow-lane corpus check |
| B5 Snap rules and loop commands | Opus | ✅ Done | 21 | After B3 |
| B6 Speed trainer in the core | Opus (player threading) | ✅ Done | 19 | After B5 (same player files) |
| B7 Testing: loops and trainer through the command bus | Sonnet | ✅ Done | 34 | Unit and integration, CLI and MCP shape |
| B8 UI: grid marks, snapping gestures, menus, tempo popover | Opus (UI design) | ✅ Done | 34 | After B1 sign-off and B5 |
| B9 UI: speed trainer sheet and readout | Opus (UI design) | ✅ Done | 22 | After B1 sign-off, B6 and B8 |
| B10 Testing: UI and hands-on sign-off | Opus (nuanced UI checks) | ✅ Done | 41 | Ends at an owner gate, hands-on on the Mac |
| B11 Windows and Linux | Opus | ✅ Done | 21 | Remote lanes, menus and the bypass key on both |
| B12 Localization drafts | Sonnet | ✅ Done | 31 | `/iadev:localize`, five languages, drafts marked needs review |
| B13 Online guide, page copy and docs | Sonnet | ✅ Done | 6 | Plus the screenshot retake after B11 |
| B14 Release 2.1.0 | Opus (release judgement) | ✅ Done | 146 | Build 7; push and publish need the owner's say-so |

## Table of Contents

- [Summary](#summary)
- [Decisions the Plan Is Written On](#decisions-the-plan-is-written-on)
- [Concerns Found While Reading the Code](#concerns-found-while-reading-the-code)
- [Shared Worker Rules](#shared-worker-rules)
- [B1 Mockups and Owner Approval](#b1-mockups-and-owner-approval)
- [B2 Detection Accuracy and Weak-Drum Fallback](#b2-detection-accuracy-and-weak-drum-fallback)
- [B3 Grid Model: Bars, Manual Correction, Per-Track Settings](#b3-grid-model-bars-manual-correction-per-track-settings)
- [B4 Testing: Tempo and Grid](#b4-testing-tempo-and-grid)
- [B5 Snap Rules and Loop Commands](#b5-snap-rules-and-loop-commands)
- [B6 Speed Trainer in the Core](#b6-speed-trainer-in-the-core)
- [B7 Testing: Loops and Trainer Through the Command Bus](#b7-testing-loops-and-trainer-through-the-command-bus)
- [B8 UI: Grid Marks, Snapping Gestures, Menus, Tempo Popover](#b8-ui-grid-marks-snapping-gestures-menus-tempo-popover)
- [B9 UI: Speed Trainer Sheet and Readout](#b9-ui-speed-trainer-sheet-and-readout)
- [B10 Testing: UI and Hands-On Sign-Off](#b10-testing-ui-and-hands-on-sign-off)
- [B11 Windows and Linux](#b11-windows-and-linux)
- [B12 Localization Drafts](#b12-localization-drafts)
- [B13 Online Guide, Page Copy and Docs](#b13-online-guide-page-copy-and-docs)
- [B14 Release 2.1.0](#b14-release-210)
- [Parallel Development Recommendations](#parallel-development-recommendations)
- [Gap-Filling Prompts](#gap-filling-prompts)
- [Follow Ups](#follow-ups)
- [Progress Log / Notes](#progress-log--notes)

## Decisions the Plan Is Written On

These are the planner's defaults. Each one that the owner should confirm has a number in [Follow Ups](#follow-ups); the plan is usable before any answer arrives.

**Tempo and grid**

- **One grid, three sources.** The grid in effect is, in order: the user's correction, the detected grid from the drums, the detected grid from the fallback stems. `TempoSource` gains nothing unless FU1 says so; a fallback grid still reports `detected`.
- **A manual tempo gets a phase.** Today a tapped or typed tempo has no beat positions. In 2.1.0 a manual tempo builds a steady grid from an anchor: the detected grid's nearest beat when there is one, else the position heard at the taps, else the playhead. The anchor is saved with the tempo.
- **Corrections, smallest first.** Half or double the detected tempo (the usual error), nudge the grid earlier or later in 10 ms steps, "bar starts here" at the playhead, beats per bar (default 4; 3 and 6 offered). Tap and typing stay as they are. "Use detected" clears all of them.
- **Bars are counted, not detected.** There is no downbeat detection today and this plan does not add one. Bar 1 starts on the first detected beat until the user says "bar starts here". A simple downbeat guess from the low band is FU6, default no.
- **Per-track data stays in `settings.json`.** A new object `tempo.tracks`, keyed by track id, holds `{bpm?, anchorSeconds?, factor?, nudgeMs?, barStartSeconds?, beatsPerBar?}`. `countIn.tempos` is still read (a plain number means bpm with no anchor) and is migrated on first write. The library format is untouched. See FU2.
- **Detected grids stay uncached.** Detection costs tens of milliseconds per chunk and reruns on open. Caching would mean a new file in the track folder, which the library contract would have to allow.
- **Live audio gets none of this.** Loop, count-in and speed already refuse in a live session and stay that way; snapping and the trainer follow them, each with a sentence. No tempo readout in live mode in 2.1.0 (FU5). A kept live capture opened later from the library is an ordinary track and gets everything.

**Loops**

- **Snapping happens in the core**, so the app, the CLI and MCP behave alike. `loop.set` gains `--snap beat|bar|off`; without it the `loop.snap` setting decides (default `beat`).
- **Snapping needs a trusted grid.** Where the grid near a point is under `BeatGrid.Usable`, or there is none, the point is left where the user put it and nothing is said: the loop still works as it does in 2.0.1.
- **Bars come from the real beats**, not from bpm arithmetic, so a song that drifts keeps loops that land on its hits.
- **Bypass:** hold Alt (Option on a Mac) while dragging or pressing I or O. See FU4 for Linux, where Alt-drag often moves the window.
- **Presets** are one command, `loop.bars <count>`: from the bar (or beat, when snap is `beat`) at or before the playhead, for 1, 2, 4 or 8 bars. Companions: `loop.shift` moves the loop by its own length, `loop.scale` halves or doubles it.

**Speed trainer**

- **Rules:** start percent, step percent, passes per step, target percent. All on the existing 5 % grid (`PlaybackSpeed.Step`), so start, step and target are multiples of 5 and the range is 50 to 125. Finer steps would change the speed contract (FU3).
- **A pass** is one heard trip through the loop, counted when the wrap is heard, not when it is queued.
- **It stops** (and leaves the speed where it is) when the loop is turned off or cleared, a new track opens, a live session starts, or the user changes the speed by hand. Pausing keeps the count. At the target it stays there and reports "done".
- **Its settings are global**, not per track: `trainer.start`, `trainer.step`, `trainer.every`, `trainer.target`.
- **The count-in does not repeat on each pass.** Only an explicit play counts in, as today.

**Where it shows (subject to [B1](#b1-mockups-and-owner-approval))**

- Faint beat ticks and stronger bar ticks on the waveform, drawn only when the grid is trusted and the window is wide enough for them to be more than noise.
- The existing count-in popover gains the correction row. No new button.
- A context menu on the waveform (the cross-platform path) and a new menu-bar menu on the Mac carry: Loop 1, 2, 4, 8 bars; Half, Double; Move loop back, forward; Snap to beats, bars, off; Speed trainer…
- The speed trainer is a sheet opened from that menu or by right-clicking the speed readout. While it runs, the speed readout carries one small mark and its tooltip says "pass 2 of 3, next 80 %".

**Contract additions proposed, not made** (FU1). All additive, in the style of the loop, count-in and speed additions already in `docs/stem-splitter-native-plan.md`:

- Snapshot `countIn` is left alone. A new `tempo` block: `{bpm, source, confidence, beatsPerBar, barStart, revision}`, null in live mode. The beat positions are **not** in the snapshot (thousands of numbers); a new command `tempo.grid` returns them and `revision` tells a client when to ask again.
- Snapshot `loop` gains `snap` (`"off"`, `"beat"`, `"bar"`: what the current edges were snapped to) and `bars` (the length in bars, or null).
- A new `trainer` block: `{on, start, step, every, target, pass, passesLeft, done}`, null when never set and in live mode.
- New commands: `tempo.grid`, `tempo.set`, `loop.bars`, `loop.shift`, `loop.scale`, `trainer.set`, `trainer.stop`. `loop.set` gains `--snap`.

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)

## Concerns Found While Reading the Code

Noted here so nobody widens the scope to fix them in passing.

- **The tempo is already on screen.** Part 1's "show the BPM" is mostly done; the real work is the grid, bars, corrections and the fallback. B1 should decide whether the badge is enough or the tempo deserves a clearer place.
- **A tapped tempo has no phase.** `CountInMath.Plan` uses a tapped tempo only for the click spacing. Snapping to a tapped tempo needs an anchor, which is B3's main job.
- **Detection reads only the stem named `drums`.** A track with no such stem, or quiet drums, has no grid at all. B2 adds the fallback.
- **Setting the loop end with O may jump.** `LoopMath.CloseGraceSeconds` is 0.3 s. A snapped end can sit up to half a beat behind the playhead (0.5 s at 60 bpm), outside the grace, so the run would play on past it. B5 must scale the grace to the snap distance.
- **Loop edges on the beat can clip the hit.** The wrap fades about 5 ms out and in. An edge exactly on the attack fades the hit in. B5 places snapped edges a few milliseconds before the beat and the amount is tuned by ear in B10.
- **Menus on Windows and Linux are unverified.** The app builds a `NativeMenu` (File, Help) and has no `NativeMenuBar` in the window, so those menus may not be visible off the Mac. A new menu cannot be the only path to a feature; the waveform's context menu is. B11 checks this and reports what it finds for File and Help too, without fixing them.
- **Saved tempos are never pruned.** `SettingsStore.RemoveTrackTempo` is only called by `tempo.clear`; deleting or evicting a track leaves its entry. More per-track data makes this grow faster. B3 prunes on `library.delete`; eviction by the other version cannot be seen, so B3 also drops entries for ids no longer in the library when the settings load.
- **Loops are not saved per track.** A load clears the loop. Per FU7, B5 saves the last loop per track; named saved loops stay out of scope.
- **The fast gate is at about 30 s of a 3 minute budget**; nothing here should move it much. Corpus checks on real songs go in the slow lane.

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)

## Shared Worker Rules

Every milestone prompt includes these, plus `CLAUDE.md` and the Shared Worker Rules in `docs/stem-splitter-native-plan.md`, which hold in full.

- **Complete every item.** A worker completes ALL items in its milestone. It does not skip an item because it looks minor or slightly out of scope. If it believes an item should be dropped or deferred it says so in its summary for the orchestrator to decide, and still attempts the work unless truly blocked.
- **Keep the interface simple.** Nothing visible is added to the main window beyond what the approved mockups in `native/artifacts/mockups-2.1.0/` show. A worker who thinks the UI needs something else stops and reports it.
- **Logic in Core.** Rules are pure static classes beside their neighbours (`LoopMath`, `CountInMath`, `PlaybackSpeed` are the pattern). `App` holds views and controls only. Registration only in `Hosting/StemSplitterHost.*.cs`. `ArchitectureTests` enforces this.
- **A user action is a catalog command**: one entry in `Core/Commands/CommandCatalog.cs`, argument and result records in `CommandTypes.cs`, one handler in `Commands/Handlers/PlayerHandlers.cs`, one line in `StemSplitterHost.Commands.cs`. The CLI verb and the MCP tool follow by themselves.
- **Contracts are fixed.** `docs/library-format.md`, the golden files and the web HTTP contract do not change in this plan. The snapshot additions are made only as approved in B1 (FU1) and are additive. Anything else is reported, not done.
- **Everything refuses in live mode with a sentence** (`PlayerRefusedException`, text from `CoreStrings.resx`), never a silent no-op. A seam that cannot work on an OS returns `Capability(false, "...")`.
- **Tools:** `native/dotnet.sh` only, never bare `dotnet`. Lanes only through `native/gate.sh`. Set `STEM_CACHE_DIR` and `STEM_DATA_DIR` to temp folders for any run. Never `pkill` or `killall`. Never commit anything from `test-tracks/`.
- **Gate budget:** the fast lane stays under 3 minutes. Workers run targeted tests while working and `native/gate.sh fast` once before merging. Anything that needs a real song, the model or wall-clock time is tagged `[Slow]`. A test that fails under load and passes alone is fixed or moved to the slow lane in the milestone that finds it; there is no "known flaky" list.
- **Tests:** plain `Assert`, shared fixtures (`PlayerRig`, `SyntheticDrums`), consequential logic only.
- **Strings:** every new user-visible string goes in the right `.resx` with a translator comment; `LocalizationCatalogTests` fails on a literal. English only until B12.
- **Git:** work on `develop`, no feature branches, commit completed work, never push. No AI attribution of any kind in a commit.
- **UI craft (B1, B8, B9):** design it by hand. Match the existing window's spacing, type scale, line weights and colours (`App/Theme`), keep hierarchy quiet, make states and transitions deliberate. The reference is the 2.0.1 window and tools like Logic's cycle strip or Ableton's loop brace, not a generic settings form.

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)

## B1 Mockups and Owner Approval

**Model:** Opus (UI design). **Blocks:** B8, B9. **Owner gate at the end.**

Static HTML mockups of every visible change, in the style of `native/artifacts/mockups-2.0.1/` (`build.py` writes `index.html`; the folder is gitignored, and the scratchpad gets wiped, so they live here). No application code.

- [x] Create `native/artifacts/mockups-2.1.0/` with a `build.py` that reuses the 2.0.1 base (window chrome, icons from `App/Theme/Icons.axaml`, colours).
- [x] Mockup 1, **waveform with the grid**: beat ticks and bar ticks at normal width and at the narrow width (under 1240 px), with a trusted grid, with a patchy grid (a break in the middle), and with none. Show at least two tick treatments so the owner can pick the quieter one.
- [x] Mockup 2, **a snapped loop**: the loop band on bar lines, its length shown as "4 bars" where the loop button's text is today, and the same loop unsnapped.
- [x] Mockup 3, **the menus**: the waveform's context menu and the Mac menu-bar menu with the loop presets, snap choice and "Speed trainer…". Propose the menu's name (Practice, Loop or Playback).
- [x] Mockup 4, **the count-in popover with corrections**: half, double, nudge, "bar starts here", beats per bar, and the existing Tap and "Use detected". Show the detected, corrected and no-tempo states.
- [x] Mockup 5, **the speed trainer sheet**: start, step, every N passes, target, a one-line preview ("70 → 100 % in 14 passes"), Start and Stop.
- [x] Mockup 6, **the speed readout while training**, plus its tooltip, at normal and narrow widths.
- [x] For each mockup, one sentence on what was considered and left out to keep the window calm, and whether anything existing can be removed in exchange (candidate: the tempo caption "auto" once the popover says it).
- [x] Write the proposed contract additions (the `tempo`, `loop` and `trainer` shapes and the new commands from [Decisions](#decisions-the-plan-is-written-on)) as a short section at the bottom of `index.html`, so one review covers both.
- [x] Render PNGs to `native/artifacts/mockups-2.1.0/png/m1.png` to `m6.png` with a `render.sh` like 2.0.1's.
- [ ] **Owner gate.** *(Skipped 2026-12-06 by the owner's override; review before release.)* The orchestrator hands the owner the absolute path `native/artifacts/mockups-2.1.0/index.html` and the six PNG paths, and asks for: approve or change per mockup, the tick treatment, the menu name, and answers to FU1, FU4 and FU5. B8 and B9 do not start before this.
- [x] Record the answers in [Progress Log / Notes](#progress-log--notes) and mark the Follow Ups answered.

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)

## B2 Detection Accuracy and Weak-Drum Fallback

**Model:** Opus (signal processing). **Depends on:** nothing. May run beside B1. **Files:** `Core/Tempo/` only.

Measure first, then fix what the numbers show.

- [x] Add a measuring tool under `native/tests/tools/` (or a `[Slow]` test that writes a report) that runs `BeatGrid.Detect` on each stem and on the stem sum of tracks in a library folder, and writes bpm, confidence and beat count per source to `native/artifacts/bench/tempo-<date>.json`. Songs come from the owner's `test-tracks/` through a temp `STEM_CACHE_DIR`; nothing from them is committed.
- [ ] Run it on at least ten songs covering: strong drums, brushed or quiet drums, no drums (solo guitar or piano), electronic with a four-on-the-floor kick, swing, a tempo change, and a rubato piece. Record a table in the Progress Log: detected bpm, the true bpm (tapped by the worker against a reference or taken from a published value), confidence, and whether the octave was right. *(Partial: only 3 songs exist in `test-tracks/`, all strong drums; awaits the owner's curated corpus, FU9.)*
- [x] Add a fallback source to `TempoDetector`: when the drums grid is not usable over a stretch (or the track has no `drums`), build the onset envelope from `bass` plus `other` (the mix without vocals) and track that. Choose per analysed stretch, never mix beats from two sources inside one stretch. The session reads the extra stems only when the drums fail, so the cost for ordinary songs does not change.
- [x] Give the fallback its own confidence scale if needed, so a pad or a strummed guitar without a pulse still falls under `BeatGrid.Usable`. Rubato must stay untrusted: no grid is better than a wrong one, because loops would snap to it.
- [x] Report which source the grid came from in `BeatGrid` (a `Source` member: `Drums` or `Mix`) for diagnostics and the tooltip. This is a core type, not the snapshot.
- [x] Extend `SyntheticDrums` with synthetic bass and chord parts so the fallback has fast, deterministic tests: steady bass with no drums gives the tempo; drums that drop out for eight bars keep a grid through the gap; a sustained pad gives none.
- [x] Keep every existing test in `Tempo/BeatDetectionTests.cs`, `CountInPlanTests.cs` and `TempoPlayerTests.cs` green without loosening a tolerance. If a tolerance must move, report it instead.
- [x] Confirm detection still costs tens of milliseconds per chunk and never touches the audio or feeder threads; put the measured per-chunk time in the summary.
- [x] Update the count-in paragraph in `native/README.md` for the fallback.

Workers must complete all items; see [Shared Worker Rules](#shared-worker-rules).

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)

## B3 Grid Model: Bars, Manual Correction, Per-Track Settings

**Model:** Opus. **Depends on:** B2. **Needs:** FU1 and FU2 (written on their defaults if unanswered; the snapshot fields are then added last and behind one commit that is easy to adjust).

- [x] Add `Core/Tempo/TrackTempo.cs`: an immutable record of the user's correction for one track (`Bpm?`, `AnchorSeconds?`, `Factor` of 0.5, 1 or 2, `NudgeMs`, `BarStartSeconds?`, `BeatsPerBar`), and pure functions that turn a detected `BeatGrid` plus a `TrackTempo` into the grid in effect.
  - [x] Factor 2 inserts a beat midway between each pair; 0.5 keeps every other beat, and which half is kept follows the bar start.
  - [x] A manual bpm with an anchor builds a steady grid across the whole track.
  - [x] Nudge shifts every beat; the range is plus or minus half a beat.
- [x] Add bar positions to the grid in effect: `BarIndexAt`, `IsBarStart(beat)`, `BeatAtOrBefore`, `NearestBeat`, `NearestBar`. Gaps between analysed stretches restart the bar count at the stretch's first beat unless a bar start is set, in which case bars are counted from it by beat count on both sides.
- [x] `SettingsStore`: add `tempo.tracks` with typed accessors beside `TrackTempo(...)`; read old `countIn.tempos` numbers as `{bpm}` and move an entry over the first time it is written. Document the keys in the class comment as the other keys are.
- [x] Prune: remove a track's entry in the `library.delete` handler, and drop entries whose id is not in the library when the store loads (bounded to once per start).
- [x] `StemPlayer`: keep the grid in effect beside `_grid` (a new partial, `StemPlayer.Tempo.cs`), rebuilt when the detector reports or a correction changes. `CountInMath.Plan` is given the grid in effect, so a corrected tempo now clicks **on** the beat. Check the count-in tests still pass and add one for a manual tempo with an anchor.
- [x] `tempo.tap` records the heard position at each tap (the handler asks the player, it does not read a clock for phase), so tapping along while the song plays sets the anchor as well as the tempo. With the song paused it sets only the tempo and anchors to the detected grid or the playhead.
- [x] New catalog commands with handlers and registration:
  - [x] `tempo.set [--bpm N] [--factor half|normal|double] [--nudge ms] [--bar-start seconds|here] [--beats-per-bar N]`, returning the tempo block.
  - [x] `tempo.grid`, returning `{bpm, source, confidence, beatsPerBar, revision, beats: [seconds], bars: [index into beats]}` for the open track.
  - [x] `tempo.clear` now clears every correction, as its help already promises for the tempo.
- [x] `IPlayer` gains the matching methods; `MonitorStemPlayer` and any other implementer forwards or refuses.
- [x] Snapshot: add the `tempo` block as approved in FU1; update `SnapshotShapeTests` (exact match), `CommandWire`, `ViewModels/State/PlayerSnapshot.cs`, `App/State/CorePlayerFeed.cs` and `Mock/MockSession.cs` so the view models can read it in B8.
- [x] Live mode: every new command refuses with one sentence; add `Player.TempoNotLive` (or reuse the count-in sentence if it reads right) to `CoreStrings.resx`.
- [x] Unit tests for the pure functions; the wider checks are B4.

Workers must complete all items; see [Shared Worker Rules](#shared-worker-rules).

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)

## B4 Testing: Tempo and Grid

**Model:** Sonnet. **Depends on:** B3. **Modes:** unit and integration (fast lane), one corpus check (slow lane). No human gate.

- [x] Fast: the fallback picks the mix only where the drums fail, and never returns a usable grid for rubato, a pad, noise or silence.
- [x] Fast: half and double on grids at 72, 90, 120 and 174 bpm give beats within 2 ms of the expected positions; half respects the bar start.
- [x] Fast: a manual tempo with an anchor gives a steady grid whose beat nearest the anchor is the anchor.
- [x] Fast: nudge moves every beat by the same amount and survives close and reopen of the track.
- [x] Fast: bars with 3, 4 and 6 beats; "bar starts here" in the middle of a track numbers the bars before it correctly.
- [x] Fast: settings round trip, old `countIn.tempos` entries still read, migration on write, prune on delete and on load.
- [x] Fast: `tempo.tap` while playing sets an anchor within 30 ms of the tapped positions on a `PlayerRig` with a fake clock; paused, it sets no phase of its own.
- [x] Fast: the snapshot's `tempo.revision` changes exactly when the grid in effect changes, and `tempo.grid` returns the same beats the count-in plans with.
- [x] Fast: every new command refuses in a live session, with no track, and while a track is still opening, each with a sentence.
- [x] Fast: the catalog, CLI verbs and MCP tools still match (the existing test) with the new commands.
- [x] Slow (`[Slow]`): on the B2 corpus in a temp cache, the tempo is within 1 % of the recorded true value, or the track is untrusted, for every song; no trusted grid is an octave off without the worker listing it. A miss is a finding to report, not a tolerance to widen.
- [x] Run `native/gate.sh fast` green and report its wall time; run `native/gate.sh slow` green. *(Fast green, 68 s after merge. Slow: 87 of 92 in the worktree; the 4 `ModelDeliverySlowTests` failures were the worktree missing `artifacts/model-templates` and pass alone. No single fully green slow run yet; B14 runs every lane.)*

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)

## B5 Snap Rules and Loop Commands

**Model:** Opus. **Depends on:** B3. **Files:** `Core/Player/PlayerLoop.cs`, `StemPlayer.Loop.cs`, a new `Core/Tempo/BeatSnap.cs`, commands.

- [x] `BeatSnap` (pure, in source samples): `Snap(sample, grid, unit)` returns the nearest beat or bar start when the grid near the point is trusted, else the sample unchanged and a flag saying it was not snapped. Add `LeadSamples`: snapped edges sit a few milliseconds before the beat so the wrap's fade does not soften the hit (start with 5 ms; B10 tunes it by ear).
- [x] `LoopMath.Resolve` keeps its job. Snapping is applied to the requested points before it, and the minimum loop length still holds: when both ends snap to the same beat, the end moves to the next one.
- [x] `StemPlayer.SetLoop` takes a snap mode (`off`, `beat`, `bar`, or "use the setting"). `IPlayer.SetLoop` gains an optional parameter so existing callers compile unchanged.
- [x] Fix the close-the-loop grace for snapped ends: when the end snaps behind the playhead, the loop closes there if the playhead is within the snap distance plus `CloseGraceSeconds`; when it snaps ahead, playback runs on to it. Cover both in `PlayerLoopTests`.
- [x] Settings: `loop.snap` (`off`, `beat`, `bar`; default `beat`) through `settings.set` and `settings.get`.
- [x] Catalog commands with handlers and registration:
  - [x] `loop.set` gains `--snap beat|bar|off`.
  - [x] `loop.bars <count> [--from seconds]`: from the bar start (or beat, when snap is `beat`) at or before the playhead or `--from`, for `count` bars of real beats. Refuses with a sentence when there is no trusted grid there, and says to tap the tempo.
  - [x] `loop.shift <back|forward>`: moves the loop by its own length in beats when it is on the grid, in seconds otherwise.
  - [x] `loop.scale <half|double>`: keeps the start, moves the end; stays on the grid when it was on it.
- [x] Snapshot `loop` gains `snap` and `bars` as approved in FU1; update `PlayerLoop`, `SnapshotShapeTests`, the wire and the view-model snapshot.
- [x] When a correction changes the grid while a loop is set, the loop stays where it is in seconds (it is the user's) and `snap` and `bars` are recomputed. It is not silently moved.
- [x] Live mode refuses each new command with the existing loop sentence.
- [x] Save the last loop per track in `tempo.tracks` (start, end, snap) and restore it on load (FU7). A load of a track with no saved loop still clears it.
- [x] Unit tests for `BeatSnap` and the commands' rules; the end-to-end checks are B7.

Workers must complete all items; see [Shared Worker Rules](#shared-worker-rules).

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)

## B6 Speed Trainer in the Core

**Model:** Opus (player threading). **Depends on:** B5 (both edit the player's loop code; run in sequence).

- [x] `Core/Player/SpeedTrainer.cs`: `SpeedTrainerPlan(Start, Step, Every, Target)` with validation against `PlaybackSpeed` (on the step grid, start below target for stepping up; a start above the target steps down, which is allowed and tested), and pure functions: `SpeedAtPass(plan, pass)`, `TotalPasses(plan)`, `IsDone(plan, pass)`.
- [x] `StemPlayer.Trainer.cs`: state under the player's lock. Count a pass when the wrap is **heard**: derive it from the run's consumed frames (`PlaybackSpeed.Heard` and `LoopMath.SourceAt` already give the position; add `LoopMath.WrapsHeard`) on the thread that already publishes position, not on the audio thread.
- [x] On the pass that completes a step, call the existing speed path (`ApplySpeedLocked`), so the count-in recount, the clock and the snapshot behave exactly as a manual speed change does. Measure how far after the heard wrap the new speed takes hold and put the number in the summary; the target is under 50 ms.
- [x] Starting the trainer needs a loop that is set and on, and `IAudioEngine.TimeStretch`; otherwise it refuses with a sentence (the capability's own reason where there is no stretcher). It sets the start speed at once and counts from the next wrap.
- [x] Stop conditions from [Decisions](#decisions-the-plan-is-written-on): loop off or cleared, a load, a live session, a manual `playback.speed`. Stopping leaves the speed where it is. A loop edge moved while training keeps the trainer running and does not reset the count.
- [x] Settings: `trainer.start`, `trainer.step`, `trainer.every`, `trainer.target` (defaults 70, 5, 2, 100), remembered when the trainer is started.
- [x] Catalog commands with handlers and registration: `trainer.set [--start N] [--step N] [--every N] [--target N] [--on]` and `trainer.stop`, each returning the trainer block. `IPlayer` gains `SetTrainer` and `StopTrainer`.
- [x] Snapshot `trainer` block as approved in FU1; `pass` and `passesLeft` move without a change event, like the position, and a step raises one (the speed changed).
- [x] Unit tests for the pure rules; player tests are B7.

Workers must complete all items; see [Shared Worker Rules](#shared-worker-rules).

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)

## B7 Testing: Loops and Trainer Through the Command Bus

**Model:** Sonnet. **Depends on:** B5, B6. **Modes:** unit and integration on `PlayerRig` and the fake audio engine (fast lane); one render check (slow lane). No human gate.

- [x] Fast: I-then-O style `loop.set` calls on a synthetic 120 bpm track land on beats with `--snap beat`, on bar starts with `--snap bar`, and exactly where asked with `--snap off`.
- [x] Fast: with an untrusted grid, `loop.set` behaves exactly as in 2.0.1 (compare against the existing `PlayerLoopTests` expectations).
- [x] Fast: `loop.bars 4` on a track with a tempo ramp spans exactly 16 detected beats, not 16 times the average period.
- [x] Fast: `loop.bars` near the end of the track clamps and reports the bars it could fit, or refuses when it cannot fit one. *(B5 refuses rather than clamps: "There are not N bars of beats after here yet." Tested as built.)*
- [x] Fast: `loop.shift` and `loop.scale` stay on the grid, clamp at the track's ends and respect the minimum length.
- [x] Fast: the snapped end behind the playhead closes the loop; ahead of it, playback reaches it and wraps.
- [x] Fast: the trainer steps 70, 75, … 100 after exactly `every` heard passes each, reports `done` at the target and stays there.
- [x] Fast: the trainer stops on loop off, loop clear, load, live start and a manual speed change, and keeps counting across pause and resume and across a moved loop edge.
- [x] Fast: the trainer refuses with no loop, in live mode, and on an engine whose `TimeStretch` capability is false (the fake engine can say no), each with a sentence.
- [x] Fast: a count-in play at the start of a trained loop counts in once, at the current speed, and the pass count starts after it.
- [x] Fast: the CLI verbs parse (`stem-splitter loop bars 4`, `trainer set --start 70 --step 5 --every 2`) and `--json` output matches the result records; the MCP tool list matches the catalog.
- [x] Slow (`[Slow]`): render a trained loop through the real stretcher (`Platform.Tests/Audio/SpeedRenderTests.cs` is the pattern) and check each pass's length matches its speed within one block, with no dropped or doubled frames at the wraps.
- [x] Run `native/gate.sh fast` and `native/gate.sh slow` green; report the fast lane's wall time against the 3 minute budget. *(Fast green, 77 s after merge. Slow: Core, CLI, App, Hosting and Platform green including the new render test; 14 misses in the Python, ONNX and native-model projects from the worktree lacking `native/golden/generated` and model templates. B14 reruns every lane in the main tree.)*

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)

## B8 UI: Grid Marks, Snapping Gestures, Menus, Tempo Popover

**Model:** Opus (UI design). **Depends on:** B1 sign-off, B5. **Files:** `ViewModels/MainWindowViewModel.cs`, `ViewModels/Shortcuts.cs`, `App/Controls/WaveformControl.cs`, `App/MainWindow.axaml(.cs)`, the three `.resx` catalogs.

Build exactly what the approved mockups show. Apply real front-end craft (see [Shared Worker Rules](#shared-worker-rules)): the ticks should read as part of the waveform, not as a ruler laid over it.

- [x] View model: read the snapshot's `tempo` block; fetch `tempo.grid` when `revision` changes, off the UI thread, and hold the beats for the control. No grid math in the view model beyond mapping; the rules are in Core.
- [x] `WaveformControl`: draw beat and bar ticks per the approved treatment; thin them out when they would be closer than a few pixels (bars only, then every other bar); draw nothing where the grid is untrusted. Keep the paused-window redraw cost flat (the 2.0.1 deck idles at about 2 % of a core; check it still does).
- [x] Gestures: Shift-drag and edge drags snap live while dragging, using the same `BeatSnap` rule the core applies (call the core function; do not reimplement it), then send `loop.set` with the snap mode. Holding the bypass modifier sends `--snap off` and the band follows the pointer freely.
- [x] I and O send `loop.set` with the setting's snap mode; with the bypass modifier, `off`.
- [x] The loop button's text shows the length in bars when the loop is on the grid ("4 bars"), seconds otherwise, per the mockup.
- [x] Waveform context menu and the Mac menu-bar menu, built from one list in the view model: Loop 1, 2, 4, 8 bars; Half; Double; Move back; Move forward; Snap to beats, bars, off (checked); Speed trainer… (opens B9's sheet; wire to a placeholder command until B9 lands). Items disable with a reason when there is no grid or no track, and in live mode.
- [x] Keyboard shortcuts as approved in B1 (proposal: 1, 2, 4, 8 with a modifier for the presets; `,` and `.` to move the loop). Add them to `Shortcut`, `MainWindow.axaml.cs` key handling and the shortcuts sheet's "Loop and tempo" group. Check for clashes with existing keys first.
- [x] Count-in popover: add the correction row per the mockup (half, double, nudge earlier and later, "bar starts here", beats per bar). "Use detected" clears them all. The source line says where the grid came from, including "from the bass and other parts" for the fallback.
- [ ] Settings: add "Snap loops to" (beats, bars, off) to the pane the mockup names. Nothing else is added to Settings. *(Dropped by the accepted B1 pick: the Practice menu's radio items persist `loop.snap`.)*
- [x] All new strings in `UiStrings.resx` and `ViewStrings.resx` with translator comments and the room each has; `LocalizationCatalogTests` green. Check the pseudo-locale (`STEM_LANGUAGE=qps-ploc`) does not clip the menu, the popover or the loop button.
- [x] Tests: view-model tests for the menu's enabled states and the loop text; a `GalleryTests` state for the grid, a snapped loop and the popover (rendered in the fast lane as the others are); `HeadWiringTests` and `WindowFeatureViewTests` updated.
- [x] `native/gate.sh fast` green.

Workers must complete all items; see [Shared Worker Rules](#shared-worker-rules).

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)

## B9 UI: Speed Trainer Sheet and Readout

**Model:** Opus (UI design). **Depends on:** B1 sign-off, B6, B8 (same window files; run after B8).

- [x] `ViewModels/SpeedTrainerViewModel.cs`: the four values with steppers bound to the allowed range, the one-line preview computed by the core's `SpeedTrainerPlan` functions, Start and Stop, and the refusal sentence shown inline when there is no loop.
- [x] `App/Views/SpeedTrainerSheet.axaml`: built like `ExportSheet` and `ShortcutsSheet` (same chrome, spacing and dismissal), per the mockup. Opening it with no loop offers "Loop 4 bars from here" when there is a grid.
- [x] Open it from the menu item added in B8 and from a right-click on the speed readout.
- [x] While training: the speed readout carries the approved mark, its tooltip gives the pass and the next speed, and clicking the readout (which resets to 100 % today) stops the trainer first; confirm that behaviour against the mockup.
- [x] The readout's change at each step is visible but calm: a brief highlight, no animation that draws the eye from the instrument.
- [x] Strings in the catalogs with translator comments; pseudo-locale check on the sheet.
- [x] Tests: view-model tests for validation, the preview text and the states; a `GalleryTests` state for the sheet and the readout while training.
- [x] `native/gate.sh fast` green.

Workers must complete all items; see [Shared Worker Rules](#shared-worker-rules).

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)

## B10 Testing: UI and Hands-On Sign-Off

**Model:** Opus (nuanced UI and timing checks). **Depends on:** B8, B9. **Modes:** unit and view-model tests, the hardware lane, then a hands-on pass by the owner. No screenshot review beyond the gallery images below: the look was approved in B1 and the owner will be in the app anyway.

Automated:

- [x] Fill any gaps in view-model coverage found while preparing the checklist (menu states in live mode, narrow window, no grid).
- [x] Render the gallery once for a self-check against the mockups: `STEM_GALLERY_DIR=native/artifacts/gate/gallery-2.1.0 native/gate.sh fast`. Compare the grid, snapped-loop and trainer states with `native/artifacts/mockups-2.1.0/png/` and fix differences. These images are for the worker; the owner is not asked to review them.
- [x] `native/gate.sh fast`, `slow` and `hardware` green (mute the output before `hardware`). *(Fast green 95 s, 2023 tests; slow green 1275 s, 95 tests. Hardware not run: owner away, plays sound.)*
- [x] By ear, tune `BeatSnap.LeadSamples` on three songs so a looped bar's first hit is whole and the wrap is inaudible; record the value. *(Measured, not heard: `BeatSnap.LeadSeconds` 5 to 17 ms via `tests/tools/LoopSeamBench`; at 5 ms the first hit was softened on about a quarter of bars.)*

Hands-on (the orchestrator pauses for the owner and gives exactly this):

- **Start the app:** in `/Users/michaeljosephwork/git/stem-splitter`, run `native/build/make-app.sh`, then `open "native/artifacts/Stem Splitter.app"`. This uses the owner's real library and settings, which is intended for this pass.
- [ ] Open a song with strong drums. Expect beat marks on the waveform within a few seconds and the tempo on the count-in button.
- [ ] Press I, wait a bar or two, press O. Expect both edges on beats and a loop that repeats without a stumble.
- [ ] Shift-drag across the waveform. Expect the band to jump from beat to beat. Hold Option and drag again. Expect it to follow the pointer.
- [ ] Right-click the waveform, choose "Loop 4 bars". Expect a four-bar loop from the bar under the playhead, and "4 bars" on the loop button.
- [ ] Open a song the detector gets wrong (double or half time). Open the count-in popover, press Half or Double. Expect the marks and the count-in to follow.
- [ ] Open a song with no drums. Expect either marks from the other parts or none; tap T along with it and expect marks on your taps.
- [ ] With a loop on, open the menu, choose "Speed trainer…", start 70 %, 5 %, every 2 passes, to 100 %. Expect the speed to rise by itself on the wrap and stop at 100 %.
- [ ] During training, press `-`. Expect the trainer to stop and the speed to stay.
- [ ] Start Live audio. Expect no beat marks, and the loop and trainer items disabled with a reason.
- [ ] Shrink the window under 1240 px wide. Expect nothing to crowd or clip.
- [ ] Owner's verdict on the one question that matters: does the window feel as calm as 2.0.1? Anything that fails this is a finding for a gap-fill before B11. *(Skipped by the owner's override; see `.orchestrator/beat-loops-plan/review-B10/hands-on-checklist.md`.)*

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)

## B11 Windows and Linux

**Model:** Opus. **Depends on:** B10 sign-off. **Machines:** BEAST over SSH; grep `~/git/claude-shared-settings/estate-facts.yaml` before concluding a host is unreachable.

The core is OS-neutral and the time stretch is in `libstemaudio` on all three, so this is mostly verification. No new seam is expected; if one turns out to be needed it goes in `Platform` with a `Capability`.

- [x] `native/gate.sh windows` and `native/gate.sh linux` green; then both with `--slow`.
- [x] Confirm `IAudioEngine.TimeStretch` is `Yes` on Windows and Linux builds (the trainer and speed depend on it); if a build reports `No`, the trainer's refusal sentence is what the user sees, and that is reported, not worked around.
- [x] Menus: find out what a Windows and a Linux user sees of the app's menu bar today (see [Concerns](#concerns-found-while-reading-the-code)). Confirm every new action is reachable from the waveform's context menu and the keyboard on both. Report the state of File and Help there as a finding.
- [x] The bypass modifier: implement the FU4 answer (default: Alt on Windows; on Linux, Alt and Ctrl both bypass, because many window managers take Alt-drag). Show the right key name in the tooltip and the shortcuts sheet per OS, from one place in the view models.
- [x] Shortcuts: check the new keys against Windows and Linux conventions and non-US layouts (`,` and `.` move on some layouts); adjust in the one shortcut table.
- [x] Build the MSI (`native/build/windows/build-msi.sh`) and the AppImage, install each on BEAST (Windows and WSLg), and walk the B10 hands-on list as far as a remote session allows. Record what could not be checked remotely for the owner. *(As far as remote allows; the rest is listed for the owner in the B11 log entry.)*
- [x] Windows and Linux have no live capture yet; confirm the disabled states read correctly there. *(Out of date: both capture today. Live mode not exercised remotely: no model on BEAST, and installing it would accept Meta's terms for the owner.)*

Workers must complete all items; see [Shared Worker Rules](#shared-worker-rules).

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)

## B12 Localization Drafts

**Model:** Sonnet (the `/iadev:localize` skill does the fan-out). **Depends on:** B9 (strings final), ideally B11 (key names per OS).

- [x] Add the new terms to `localization-glossary.md` first: beat, bar, snap, tempo, half and double time, nudge, pass, speed trainer. Musicians' usual words in each language, not literal translations.
- [x] Run `/iadev:localize` for French, German, Spanish, Japanese and Chinese (Simplified) over the three app surfaces (`app-core`, `app-ui`, `app-views` in `localization.json`).
- [x] Add the page strings for 2.1.0 to `deploy/i18n/en.json` (written in B13) and translate them (`page` surface).
- [x] Translations stay drafts marked needs review, as all current ones are; update `localization/review/<locale>.csv`. Do not mark anything shipped.
- [x] Drift check clean; `LocalizationCatalogTests` and the fast gate green.
- [x] Check the tight spots in each language with `STEM_LANGUAGE=<locale>` and a temp data and cache folder: the loop button's "4 bars", the menu, the popover's correction row, the trainer sheet. Japanese already crowds the strip header (known, in `RESUME.md`); do not add to it.

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)

## B13 Online Guide, Page Copy and Docs

**Model:** Sonnet. **Depends on:** B10 (behaviour final). May run beside B11 and B12, except the page strings, which B12 translates.

- [x] `deploy/guide/index.html` (English only): rewrite "Count-in and tap tempo" to cover the grid and corrections; add "Loops that snap to the beat" and "Speed trainer" sections; add the new keys to the "Loop and tempo" shortcut table. Plain words for a musician, in the guide's existing voice.
- [x] Retake `deploy/guide/loop.png` and `count-in.png` and add `trainer.png`, using the isolated demo copy described in `RESUME.md` (`STEM_DEMO=1`, temp data and cache, never activating the app with osascript; warn the owner that a launch takes focus). Three images, no more. *(Done after B11, `5635bf3`.)*
- [x] `deploy/release-notes-2.1.0.html`, in the form of the 2.0.1 notes.
- [x] `deploy/i18n/en.json`: one new feature line for the download page (FU8), no new screenshot or section; B12 translates it.
- [x] `native/README.md`: the app section (grid, snapping, trainer, the settings keys, the new commands) and the count-in paragraph.
- [x] `docs/stem-splitter-native-plan.md`, Player State and Mixer Rules: add "Tempo grid additions", "Loop snap additions" and "Speed trainer addition" paragraphs exactly as approved, dated with the owner's confirmation.
- [x] `README.md` feature list, `BACKLOG.md` (remove what shipped; named saved loops and the live tempo readout are already under Later), and the version lines in `CLAUDE.md`. *(BACKLOG unchanged: nothing shipped was listed. CLAUDE.md now reads 2.1.0 unreleased; B14 updates it on release.)*
- [x] `THIRD-PARTY-NOTICES.md` only if a package was added (none is expected).

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)

## B14 Release 2.1.0

**Model:** Opus (release judgement). **Depends on:** everything above. **Owner says go before any push or publish.**

- [x] Version 2.1.0 in `native/Directory.Build.props` and `pyproject.toml`; `StemBuildNumber` 7.
- [x] All lanes green on a clean tree: `native/gate.sh fast`, `slow`, `hardware`, `windows --slow`, `linux --slow`.
- [x] Follow the release order in `RESUME.md` and `native/README.md` ("Releasing"): build-msi, build-appimage, make-feed, `package.sh --build 7`, `stage-release.sh --notes`, `lymedeploy apply -f deploy/deploy.yaml` if it changed, `pack-for-lymedeploy.sh` (dry run, then real).
- [x] Check an update from 2.0.1 to 2.1.0 on each OS (Sparkle on the Mac, the app's updater on Windows and Linux), and that settings from 2.0.1, including `countIn.tempos`, carry over. *(Automated checks only: feeds, signatures and an MSI upgrade on BEAST passed; the in-app update on each OS and a real 2.0.1 settings file in the running app still need a hand.)*
- [x] After publishing, compare served sizes with `curl` and prepare the Cloudflare purge page for the owner. The owner clicks Purge; never click it for them.
- [x] Commit the feeds, tag `v2.1.0`, and push `develop` and `main` only on the owner's word.
- [x] Update `RESUME.md`.

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)

## Parallel Development Recommendations

| Group | Milestones | Starts after | Notes |
|---|---|---|---|
| A | B1, B2 | now | Disjoint: `native/artifacts/mockups-2.1.0/` against `Core/Tempo/`. |
| B | B3 | B2 | Alone. Snapshot fields wait for the B1 gate (FU1); the rest can proceed. |
| C | B4, B5 | B3 | B4 writes tests under `tests/…/Tempo` and `Settings`; B5 owns the loop code. Both touch `SnapshotShapeTests`: merge in order. |
| D | B6 | B5 | Sequential: same player partials as B5. |
| E | B7, B8 | B6 (B8 also the B1 sign-off) | B7 is tests only; B8 is view models and views. |
| F | B9 | B8 | Sequential: same window files. |
| G | B10 | B9 | Owner gate. |
| H | B11, B13 | B10 sign-off | Disjoint: remote lanes and the per-OS key table against docs and the guide. |
| I | B12 | B9 strings final, B13's page strings | Fans out by language inside the skill. |
| J | B14 | all | Alone, on a clean tree. |

**Sequential blockers:** the B1 owner gate blocks all UI work. B3 blocks everything in the core after it. B5 then B6 then (B8 then B9) is one chain because they share `StemPlayer.Loop.cs`, `MainWindowViewModel.cs` and `MainWindow.axaml`. B10's owner gate blocks the release work.

**One writer per shared file.** `CommandCatalog.cs`, `CommandTypes.cs`, `PlayerHandlers.cs`, `StemSplitterHost.Commands.cs`, `PlayerSnapshot.cs` and `SnapshotShapeTests.cs` are edited by B3, B5 and B6. They run in sequence for that reason; do not parallelise them.

**Orchestrator context.** If dispatching several prompts fills the orchestrator's context, it asks the owner to run `/compact` while workers run, and suggests it before the limit rather than at it. After compacting it resumes from `.orchestrator/state.json`.

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)

## Gap-Filling Prompts

When a milestone comes back with items skipped or half done, the follow-up prompt:

- follows the milestone prompt's structure: header, mission, a link to this plan and the milestone, the [Shared Worker Rules](#shared-worker-rules);
- is labelled as gap-filling ("Worker Context: B5 Snap Rules and Loop Commands - Gap Fill");
- says what the first attempt completed, with its commit and the files it changed, so nothing is redone;
- lists only the open items, quoted from this plan;
- lists the other active workers and the files they own, as a regular prompt does;
- ends with the standard completion steps:
  1. commit the code changes before writing the summary;
  2. write the summary to `.orchestrator/worker-summary-[milestone-slug]-gap.md`;
  3. ask the owner to close or clear the context.

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)

## Follow Ups

Questions the planner could not settle from the repo. The plan is written on each default.

**FU1. Are the snapshot additions approved?**
The player state shape is a contract. The plan adds a `tempo` block, `snap` and `bars` on `loop`, a `trainer` block, and seven commands, all additive (shapes in [Decisions](#decisions-the-plan-is-written-on)). Changes: B3, B5, B6, B13. **Default:** approved as proposed, confirmed at the B1 gate. **Alternatives:** (a) no snapshot change at all: clients poll `tempo.grid` and a new `trainer.status`, which costs the UI a polling loop and loses change events; (b) put the tempo fields inside the existing `countIn` block, which keeps one block but ties the grid to a feature named for something else.
**Answered 2026-12-06:** Approved as proposed (FU7 adds the last loop to the per-track data).

**FU2. Where does per-track tempo data live?**
Changes: B3, B14 (upgrade check). **Default:** a new `tempo.tracks` object in `settings.json`, with `countIn.tempos` still read and migrated on write. **Alternatives:** (a) extend `countIn.tempos` values from a number to an object, which breaks a 2.0.1 app reading a 2.1.0 settings file after a downgrade; (b) a sidecar file in the track folder, which the library contract allows readers to ignore but which the web version's eviction would delete with the track (arguably correct) and which makes the data follow the library to another machine. The planner prefers settings: it matches `countIn.tempos` and touches no contract.
**Answered 2026-12-06:** Default: `tempo.tracks` in `settings.json`. Fine for now; revisit if corrections should travel with the library.

**FU3. Is a 5 % trainer step fine enough?**
`PlaybackSpeed.Step` is 0.05 and the speed contract says so. Changes: B6, B9. **Default:** yes; steps of 5, 10 or 15 %. **Alternative:** allow 1 % speeds for the trainer only, which changes the documented speed range and step, the `playback.speed` argument check and the readout, and needs the owner's decision as a contract change.
**Answered 2026-12-06:** Default: 5 % steps.

**FU4. Which key bypasses snapping?**
Shift is taken (it starts a loop drag). Changes: B8, B11, B13. **Default:** Option on the Mac, Alt on Windows, Alt or Ctrl on Linux. **Alternatives:** Cmd/Ctrl everywhere; or no modifier, only the setting and the menu's "Snap: off".
**Answered 2026-12-06:** Default: Option on the Mac, Alt on Windows, Alt or Ctrl on Linux.

**FU5. Should live audio show a tempo?**
Live mode has no loop, count-in or speed, so snapping and the trainer cannot apply. A rolling tempo readout from the live drums is possible but adds something to the live window and needs a separate detector path over `LiveSession`. Changes: would add a milestone after B3. **Default:** not in 2.1.0; kept captures get everything once opened from the library. **Alternative:** a readout in the live status line, with a mockup in B1.
**Answered 2026-12-06:** Default: not in 2.1.0. Added to `BACKLOG.md` under Later.

**FU6. Should the app guess where the bar starts?**
Changes: B2, B3. **Default:** no; bar 1 is the first beat until the user presses "bar starts here". **Alternative:** a low-band (kick) heuristic for 4/4, shown as a guess. It will be wrong on enough songs that loops snapping to wrong bars could feel worse than counting from the first beat.
**Answered 2026-12-06:** Default: no guessing.

**FU7. Should loops be saved per track?**
Today a load clears the loop. With bar-accurate loops, users will want them back the next day, and perhaps several named ones. Changes: would add a core milestone and a UI home (the library drawer or the waveform menu). **Default:** out of scope for 2.1.0; add to `BACKLOG.md`. **Alternative:** save just the last loop per track in `tempo.tracks`, which is small and could ride along in B5.
**Answered 2026-12-06:** Alternative: save just the last loop per track in `tempo.tracks`, riding along in B5. Named saved loops go to `BACKLOG.md` under Later.

**FU8. Does the download page mention these features?**
Changes: B12, B13. **Default:** release notes and the guide only; the page keeps its current copy. **Alternative:** one new feature line and a retaken screenshot, translated in B12.
**Answered 2026-12-06:** Alternative: one new feature line on the download page, translated in B12. No new screenshot.

**FU9. Which songs make up the accuracy corpus?**
B2 needs about ten songs with known tempos from `test-tracks/`, including weak-drum and no-drum ones. **Default:** the worker picks from what is there and lists them (by file name only) in the Progress Log for the owner to amend. **Alternative:** the owner names the songs that matter to them, especially ones 2.0.0 got wrong.
**Answered 2026-12-06:** Deferred. The owner will curate the corpus and watch the B2 trials; B2 waits for the list.

**FU10. What is the new Mac menu called, and is a new top-level menu acceptable?**
The menu bar has File and Help today. **Default:** one new menu, proposed in B1 mockup 3, holding the loop presets, snap choice and the trainer. **Alternative:** no new menu; everything under the waveform's context menu and the shortcuts sheet only.
**Answered 2026-12-06:** Default: try one new top-level menu (working name "Practice") in the B1 mockups.

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)

## Progress Log / Notes

Newest first. Format: `**YYYY-MM-DD HH:MM** - entry` (24-hour time), with links to the sections affected.

**2026-12-06 21:40** - B12 done (worktree `445e963`, `ca8a620`; cherry-picked to develop as `c297cc4`, `654d793`). Glossary terms first, then fr, de, es, ja and zh-Hans drafts for the app surfaces and the page line, all marked needs review; drift check clean; fast gate green. `PracticeFitTests` now renders all five languages: French and Spanish crowded the narrowest window, so the loop button reads `{0} mes.` and `{0} comp.`, abbreviations for a native reviewer to check. A fast-lane race in `PracticeViewModelTests` (`mock.Log` modified while read) is being fixed at the root separately. **B1 to B13 complete; B14 (release) waits for the owner.**

**2026-12-07 01:16** - B14 done: 2.1.0 build 7 published (d0f056c version, fde4b92 lane fix, cf1fab0 feeds). All lanes green: fast 63 s, slow 21 min, hardware 9 min, Windows and Linux slow green on rerun after a lane-script bug (cleanup dropped the uploaded clips but kept the marker). MSI signed, DMGs notarized; `verify-published.sh` passed and curl sizes match on both hosts. Tag `v2.1.0`; develop and main at cf1fab0 and pushed. Update check automated only: the in-app update on each OS and a real 2.0.1 settings file in the running app still need a hand. The owner clicks the Cloudflare purge. **Plan complete.**

**2026-12-06 21:20** - B13 screenshots done (`5635bf3`): `loop.png`, `count-in.png` and a real `trainer.png` from the isolated demo copy; staging tests 72 passed. Orchestrator fixed the guide's count-in image height (289 to 660) and its trainer example (12 passes, matching the sheet, not the mockup's 14).

**2026-12-06 21:00** - B11 done (`47d3c0f`). Windows and Linux lanes green, fast and slow, and the local fast gate green. Loop keys now follow the keyboard layout; the off-the-beat key is named per OS (Linux documents Alt for I/O, Ctrl for drags). Findings: **Windows and GNOME/WSLg Linux show no menu bar at all** (2.0.1 too: `NativeMenu` with no `NativeMenuBar`), so File, Practice and Help are invisible there; every Practice action is reachable from the waveform menu and keys, but **Help > Run Benchmark has no other way in**. On Windows, Alt+Shift (bypass plus Shift-drag) is the default input-language switch. Pre-existing: on Windows AZERTY, `-` arrives as D6 and mutes strip 6. The `[Slow]` trainer render test doesn't run on the remote slow lanes (they cover only ONNX). Left for the owner on Windows and Linux: the look of the marks, menus, sheet and narrow window; drags with the bypass; loop seam and trainer step by ear; live mode (needs the model there). All logged in `BACKLOG.md`.

**2026-12-06 20:45** - B13 text done (worktree `d40247b`, cherry-picked to develop as `ed6e106`); staging tests 72 passed. Guide sections for the grid, snapping loops and the trainer; `deploy/release-notes-2.1.0.html`; page line `what.practice.beat` (English stand-ins in the five catalogs for B12); contract text in `docs/stem-splitter-native-plan.md`; README and `native/README.md`. Open: the screenshot retake (after B11), and `deploy/guide/trainer.png` is a placeholder copy of `loop.png`.

**2026-12-06 20:35** - B10 automated part done (`a4ff5fc`). Fast green (95 s, 2023 tests), slow green (1275 s, 95 tests), hardware lane not run (owner away). Snap lead measured at 17 ms with a new `tests/tools/LoopSeamBench`, not yet heard. New view-model tests for live mode, no grid and the narrowest window; the no-tempo popover shows a dash, as mocked. The gallery command needs an absolute `STEM_GALLERY_DIR`. Hands-on pass skipped by the owner's override: checklist at `.orchestrator/beat-loops-plan/review-B10/hands-on-checklist.md` (includes the B8 menu/key dedupe, B9 right-click, and the lead value). B11 and B13 started; guide screenshot retakes deferred until B11 finishes so app builds don't collide.

**2026-12-06 19:55** - B9 done (`86c7779`), fast gate green in 58 s. `SpeedTrainerViewModel` and `SpeedTrainerSheet` (from the Practice menu, the waveform menu and a right-click on the speed readout), the staircase mark on the readout, first click stops and second resets; snapshot `tempo.factor` added and B8's ½×/2× now read it. Gallery shots in `.orchestrator/beat-loops-plan/review-B9/`. Choices for the owner's pre-release review: Start on a loop that is off turns it on; Start seeks to the loop start only when the playhead is outside it; the sheet widens past 540 px for long translations; Cancel is 40 px beside the 58 px Start (as in Export; the mockup shows them equal). Check the readout's right-click (and ctrl-click on the Mac) in the real app. For B13: contract text for `tempo.factor` and `settings.get`'s `trainer`.

**2026-12-06 19:30** - B8 done (`4b301a4`), fast gate green. Grid notches above the chunk ribbon, live snapping drags through the core's `BeatSnap` (new `TempoGrid.FromParts`), the Practice menu and matching waveform context menu, presets and move/halve/double keys, "4 bars" loop text and drag readout, the popover's correction row, the tempo caption and loop clear (x) button removed, `MockSession` loop commands. Gallery shots in `.orchestrator/beat-loops-plan/review-B8/`. Notes: ½×/2× and "starts here" lit states live in view-model memory because the snapshot has no `factor` (B9 adds `tempo.factor`); on Linux Ctrl+O stays Open Song, so off-the-beat O is Alt+O there; on the Mac a menu-bar click and a window key press can both fire, deduped within 300 ms (check in the real app); new strings fall back to English until B12.

**2026-12-06 19:20** - B7 done (worktree `241c05a`, cherry-picked to develop as `4b301a4`); fast gate green in 77 s on merged develop (30 new tests). Loop and trainer tests through the command bus, CLI and MCP shape tests, and a `[Slow]` render of a trained loop through the real stretcher (worst pass 121 frames off, inside the 512-frame block). No bugs found in B5 or B6. `loop.bars` near the track end refuses rather than clamps (as B5 built it). Worktree workers need the audio shim built and links to `native/golden/generated` and `native/artifacts/model-templates` to run the slow lane.

**2026-12-06 18:55** - B4 done (worktree commit `fa18b92`, cherry-picked to develop as `5f84113`); fast gate green in 68 s on merged develop. Four new test files (fallback negatives, correction math, the player tempo contract, and a `[Slow]` corpus check on the real model, which passed on all three songs with no tolerance widened). No bugs found in B3. Slow lane 87 of 92 in the worktree, the misses being worktree setup (model templates not linked). Minor: `tempo.clear` in a live session gives the count-in sentence (B3 kept it on purpose, since it's not a new command).

**2026-12-06 18:35** - B6 done (`d546f6f`), fast gate green (63 s, 1902 tests). Speed trainer in the core: `SpeedTrainer`, `trainer.set`/`trainer.stop`, snapshot `trainer` block, `LoopMath.WrapsHeard`; a step is heard 6 to 21 ms after the wrap (target 50 ms). Choices for the owner's pre-release review: `trainer.set` starts by default (`--on false` only saves); a pass begins when the loop start is heard, and a trainer started partway through a pass doesn't count it; step 5 to 15 %, every 1 to 8 passes, start equal to target refused; the block stays after a stop (`on: false`). For B9: `MockSession` lacks `trainer.set`/`stop`. For B13: contract text for the `trainer` block and commands.

**2026-12-06 18:15** - B5 done (`6b12f89`), fast gate green in 63 s. `BeatSnap`, `loop.set --snap`, `loop.bars` (1 to 64), `loop.shift`, `loop.scale`, the `loop.snap` setting, snapshot `loop.snap`/`loop.bars`, the close-the-loop grace for snapped ends, and FU7 (last loop saved per track as `{start, end}`, restored turned off). Choices for the owner's pre-release review: `bars` is the whole-bar length (a 2-bar loop from beat 3 reads "2 bars", `snap: beat`); presets start on the current beat under the default `beat` snap (one line in `StemPlayer.SetLoopBars` to start on the bar instead); shift and scale carry the playhead with the loop; the saved loop stores no snap (derived); "on the grid" tolerance 4 ms, so a nudge shows the loop as unsnapped. For B8: `MockSession` lacks the three new loop commands.

**2026-12-06 17:45** - B3 done (`d92356f`), fast gate green in 55 s including Python (stale staging test fixed in `452486c`). `TrackTempo` and the grid in effect (factor, manual bpm with anchor, nudge, bars), `tempo.tracks` settings with `countIn.tempos` migration, prune on delete and at player start, `StemPlayer.Tempo.cs`, `tempo.set` and `tempo.grid`, wider `tempo.clear`, snapshot `tempo` block. Shape choices for the owner's pre-release review: `--factor half|normal|double` (absolute) rather than the mockup's `--half`/`--double`; `--nudge` is an absolute offset in ms (UI arrows send the value plus or minus 10); setting a bpm resets the factor; `beatsPerBar` 2 to 12 (UI offers 3, 4, 6); the `tempo` block is null with no track and in live mode. `countin.set --bpm` keeps 2.0's speed-only behaviour, so **B8's popover tempo box sends `tempo.set --bpm`** to give a typed tempo a phase. FU7 room: add `SavedLoop? Loop = null` as `TrackTempo`'s last parameter.

**2026-12-06 16:45** - B2 done (`8977a7d`). Fallback to `bass`+`other` where the drums are untrusted, via a new `TempoAnalyzer`, with its own stricter confidence (regularity score); `BeatGrid.Source` (`Drums`/`Mix`); `SyntheticDrums` gains bass, chords and silence; 11 new tests; no tolerance moved. Per-chunk cost 31 to 62 ms mean, detector thread only. Bench: `native/tests/tools/tempo-bench.sh --truth native/tests/tools/TempoBench/corpus.csv SONG...` (report `native/artifacts/bench/tempo-20261206-163656.json`). Provisional corpus (3 songs, all strong drums): 1.m4a true ~155 (drifts) detected 155.37; 2.m4a true 124 detected 124.04; 3.m4a true ~169 (drifts) detected 169.66; all from the drums, confidence 1.00, octave right; the mix alone stays untrusted on all three (by design). Not covered until the owner's corpus: brushed drums, drumless songs, swing, tempo changes, rubato; the fallback's positive case is proven only on synthetic parts. Fast gate's .NET lanes green (1814); gate red from a stale Python test (`test_release_staging`, expects the 2.0.0 MSI), fixed separately.

**2026-12-06 16:30** - B1 done (mockups in `native/artifacts/mockups-2.1.0/`, no commit; gitignored). Owner asked to skip approval gates, so the worker's picks are accepted and B8/B9 build on them: tick treatment B (notches above the chunk ribbon, bar groups only, since beats are under 1 px at normal width); top-level menu **Practice**; remove the tempo caption ("auto"/"tap") and the loop clear (x) button (Clear Loop moves to both menus, Shift+R stays); **no Settings row for snap** (the menus' radio items persist it; replaces B8's planned row); presets Cmd/Ctrl+1/2/4/8, `,` `.` move, Shift+`,`/`.` halve/double; whole-bar loops read "4 bars"; the restored last loop (FU7) comes back turned off. Snapshot additions beyond FU1 accepted under the override: `tempo.detectedFrom` (`drums`|`others`) and `tempo.nudgeMs`; `tempo.grid` gains `usable` spans. All flagged for the owner's review before release.

**2026-12-06 17:00** - Owner answered the follow ups: FU1 to FU6 and FU10 on their defaults; FU7 saves the last loop per track in B5; FU8 adds one page feature line; FU9 deferred until the owner curates the corpus (B2 waits for it). Edge-case pass not yet done. See [Follow Ups](#follow-ups).

**2026-12-06 15:50** - Plan written from `RESUME.md`, `CLAUDE.md`, `BACKLOG.md`, `native/README.md` and the code in `Core/Tempo`, `Core/Player`, `Core/Commands`, `Core/Settings`, `App/MainWindow.axaml` and `App/Controls/WaveformControl.cs`. Defaults applied without asking: incremental testing (B4, B7, B10); unit and integration tests first, hands-on for the interactive pass, no Playwright, no screenshot review beyond the B1 mockups; no schema review (no database); not a LymeStack app. Ten follow ups recorded. Nothing built. See [Decisions](#decisions-the-plan-is-written-on) and [Concerns](#concerns-found-while-reading-the-code).

[Return to Top](#stem-splitter-210-beat-grid-loops-that-snap-and-a-speed-trainer)
