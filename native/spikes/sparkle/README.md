# Sparkle spike

Proves Sparkle 2 updates the Avalonia app through a Swift shim: a throwaway Avalonia app goes from 0.3.0 to 0.3.1 against a local appcast, through Sparkle's standard UI or silently. Findings and the design: `updater-spike.md` at the repo root. Kept for the record; not part of the solution or the gate.

## Files

| Path | What it is |
|---|---|
| `shim/StemUpdater.swift` | `libstemupdater.dylib`: C ABI (`ssu_*`) over `SPUStandardUpdaterController`, plus spike-only calls that list Sparkle's windows and click a button by title. |
| `SpikeApp/` | The Avalonia app (`SparkleSpike`). Scenarios `standard`, `auto`, and none (what the relaunched copy runs); see the header of `Program.cs`. |
| `build.sh` | Builds and signs N and N+1 (hardened runtime, `allow-jit`), embeds Sparkle.framework, makes the N+1 DMG, an EdDSA key (openssl, never the keychain) and the appcast. Options in its header. |
| `run.sh` | Serves the feed on 127.0.0.1, installs a fresh N, launches it with `open -n`, waits for N+1 to report in. |

## Running

```bash
out=$(mktemp -d)                       # holds the private key: keep it out of the repo
(cd "$out" && gh release download 2.10.1 -R sparkle-project/Sparkle -p 'Sparkle-2.10.1.tar.xz' \
  && mkdir sparkle && tar -xJf Sparkle-2.10.1.tar.xz -C sparkle)
SPIKE_OUT=$out/build SPARKLE_DIR=$out/sparkle native/spikes/sparkle/build.sh
SPIKE_OUT=$out/build native/spikes/sparkle/run.sh standard
```

The default bundle id is `net.iadev.stem-splitter.sparkle-spike`. `SPIKE_BUNDLE_ID=net.iadev.stem-splitter` reads the real app's microphone grant (never asks), but Sparkle then writes the real app's defaults domain: delete what it added afterwards.
