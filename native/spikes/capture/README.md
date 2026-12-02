# Capture spike (M15)

Proves Core Audio process taps end to end on the Mac Studio: a native library creates a tap and a private aggregate device and fills a ring; a .NET console program loads it and writes WAV files. Findings and the recommended shim design are in `live-capture-results.md` at the repo root. Kept for the record; not part of the solution or the gate.

## Files

| Path | What it is |
|---|---|
| `probe/StemCaptureProbe.m` | `libstemcaptureprobe.dylib`: Objective-C, flat C ABI (`scp_*`). Tap and aggregate device, IO proc into a lock-free ring plus a timing record per callback, property listeners, live retargeting of the tap's processes, process listing, and a small output generator (tone, beeps, clicks) for the probe's own playback. |
| `ProbeApp/` | The .NET 10 console program (`StemCaptureProbe`). Modes: `list`, `tap`, `input` (through `libstemaudio`), `tcc`, plus the file-only `gen-tone` and `analyze`. The usage is in the header of `Program.cs`. |
| `tone-source/ToneSource.c` | A test source with a bundle id (`net.iadev.stem-splitter.tone-source`), for the quit-and-restart checks. |
| `build.sh` | Builds everything into `native/artifacts/capture-probe/` (gitignored): `Stem Splitter Probe.app`, which has the real app's bundle id and Apple Development identity, and `Tone Source.app` (ad hoc). |
| `run/*.sh` | The experiments as they were run. `M15_OUT` names a scratch folder. `08-owner-session.sh` asks the owner its questions in dialogs. |

## Running

```bash
native/spikes/capture/build.sh
export M15_OUT=/some/scratch/folder
native/spikes/capture/run/02-afplay-app.sh muted      # tap afplay by pid, write WAV and JSON
```

Always launch the probe with `open` (the scripts do this). macOS attributes the permission prompt to whatever launched the binary, so running `Contents/MacOS/StemCaptureProbe` from a terminal would ask on behalf of the terminal. `gen-tone` and `analyze` touch no audio API and can run from `artifacts/capture-probe/publish/`.

## Warning

`08-owner-session.sh`, `09-orphan.sh` and `11-owner-session-3.sh` SIGKILL the probe while a muted tap runs. A killed probe leaves its tap behind, still muting, and a leftover whole-system tap mutes every app on the Mac. Run `native/artifacts/capture-probe/tapctl reap` afterwards, and check that `tapctl list` shows no taps. Don't run the owner sessions unattended.
