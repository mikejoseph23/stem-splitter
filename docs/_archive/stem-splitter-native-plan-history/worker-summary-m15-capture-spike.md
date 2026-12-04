# Worker Summary: M15 Capture Spike

**Status: Completed. The gate passes.** One-app and whole-system capture both deliver correct audio into a .NET process with the original silenced, confirmed by the owner's ears, on the non-admin account.

Three items were only partly done and are left for the M21 sign-off, as the lead asked:

- changing the output device mid-capture
- a denied permission giving silence (the owner's "off" never took effect)
- the exact wording of the two prompts (not read out before Allow was clicked).

Times:

- Start: 2026-12-01 23:44 (local)
- End: 2026-12-02 00:30 (local)

## Machine state at the end

- Nothing is running (no probe, tone, dialog or Chrome).
- `tapctl list` shows 0 public taps, and there is no aggregate device.
- Default output is Mac Studio Speakers, not muted.
- The owner confirmed the sound is normal (last dialog: "Yes").
- The probe bundle stays in `native/artifacts/capture-probe/` (gitignored), with the real app's bundle id.

## Owner sessions

- **Session 1** (`run/08-owner-session.sh`): the app-tap mute checks are valid. From test 7 on, the answers are void: a force-killed probe's leftover public `CATapMuted` taps muted the source, and then all Mac audio for about two minutes, until I destroyed them. The permission-off step didn't take effect, and the switch then would not turn back on. "Quit this debugging process" was the owner asking to stop.
- **Session 2:** never started (closed by the lead).
- **Session 3** (`run/11-owner-session-3.sh`, about 3 minutes, approved). There were no taps before it started, and every kill was followed by a reap. All answers are valid:
  - Whole system, `CATapMuted`, with the probe beeping: owner heard "beeps only". Sound came back after a normal stop.
  - Whole system, `CATapMutedWhenTapped`: silenced while read.
  - After a SIGKILL, these leave the source audible: a muted-when-tapped tap, app or whole system (it stays listed but mutes nothing), and a private muted tap.
  - A public muted tap stays muted after a kill, until another process destroys it (`tapctl reap`). Then sound returns.

## Items

1. **Probe:** done.
   - `libstemcaptureprobe` (Objective-C, C ABI).
   - .NET program writing WAV files.
   - `Stem Splitter Probe.app`, bundle id `net.iadev.stem-splitter`, Apple Development identity, launched with `open`.
2. **Permission:** partial.
   - The non-admin account approved alone, no password.
   - Settings: "Screen & System Audio Recording > System Audio Recording Only", plus Microphone.
   - While the prompt is up, the IO proc and start calls block (60 s and 30 s) and no callbacks arrive until Allow.
   - The grant survived four rebuilds, and a renamed copy inherited it.
   - Wording not captured. Denied-means-silence not verified; a detection method is written up.
3. **One app:** done. afplay was exact (-20.00 dBFS, 440 Hz, no gaps). Chrome plays from `com.google.Chrome.helper` processes. Tap them by process object; `bundleIDs` taps give no IO for Chrome.
4. **Whole system:** done. Our own process is excluded and our own playback is absent from the capture.
5. **Silencing:** done (above). Recommendation: `CATapMutedWhenTapped` with private taps.
6. **Format:** partial. 48 kHz, 2 channels, float32 interleaved, 512-frame callbacks. **Device change not measured** (left for the sign-off).
7. **Source restart:** done. A bundle-id app is followed in every variant. afplay isn't followed, but retargeting through `kAudioTapPropertyDescription` restores it with no gap.
8. **Input device:** done. `libstemaudio` in the probe bundle; the microphone prompt appeared and was allowed.
9. **Latency:** done. Source render to .NET read p50 22.2 ms, p95 33.0 ms, max 33.3 ms. Callbacks are 512 frames (10.67 ms).
10. **`live-capture-results.md`:** done. "Capture spike (M15)" section with the calls, permission findings, pitfalls, the shim design for M17 and minimum macOS 14.2.
11. **Gate:** passed.

## Files and commits

- `700da1d`: the spike and the first write-up.
- `666bc36`: session 3 and the updated results.
- Files: `native/spikes/capture/**`, `live-capture-results.md`.

## Tests

`native/gate.sh fast`: GREEN in 31 s, 991 .NET tests passed, Python and JS lane passed. Run under the merge lock before `700da1d`. The follow-up touches only the spike and the docs. The spike is not in the solution.

## Notes for the orchestrator

- **M17 part B must:**
  - use `CATapMutedWhenTapped` with `privateTap = YES`
  - resolve app targets to process objects itself, including helpers, owned by the current user, and retarget on process-list changes
  - never call `AudioDeviceCreateIOProcID` or `AudioDeviceStart` on the UI thread
  - reap our own public taps at startup.

  Full design in `live-capture-results.md`.
- **Plan updates:**
  - "What Is Verified": non-admin approval works alone; there is no public permission check; the calls block while the prompt is up.
  - M17's `--app`: tap helper processes by process object, not by `bundleIDs`.
- **For the M21 sign-off:**
  - change the output device mid-capture
  - a denied permission, and why the switch would not turn back on
  - the prompts' wording
  - whether the real app gets its own row in Settings.
- `TCCAccessPreflight` (private) reads 0 when granted in a fresh process. Whether a private API is acceptable is the owner's call.

## Review Materials

- `/Users/michaeljosephwork/git/stem-splitter/live-capture-results.md` ("Capture spike (M15)")
- `/Users/michaeljosephwork/git/stem-splitter/native/spikes/capture/README.md`
- Raw runs and owner answers: `/private/tmp/claude-503/-Users-michaeljosephwork-git-stem-splitter/6927a9bc-8e38-492f-aa92-7e7eb200dc2c/scratchpad/m15/runs/`
