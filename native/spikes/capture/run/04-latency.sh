#!/usr/bin/env bash
# Control for 03 (the own beeps are captured when not excluded), then latency: the probe plays clicks every 0.25 s and
# taps its own process (muted); each click's render time is compared with the tap callback and the .NET read.
set -euo pipefail
source "$(dirname "$0")/common.sh"
probe system-include-self tap --system --own beeps --own-freq 660 --own-db -40 --mute muted --seconds 5 --freq 440 \
  --out "$OUT/system-include-self.wav" --json "$OUT/system-include-self.json"
probe latency tap --pid self --own clicks --own-db -30 --click-period 0.25 --mute muted --seconds "${1:-20}" \
  --out "$OUT/latency.wav" --json "$OUT/latency.json"
