#!/usr/bin/env bash
# One app: afplay plays a 440 Hz, -20 dBFS tone (1.5 s of silence first, so the tap is in place before the tone starts);
# the probe taps afplay's pid, muted, and writes the WAV.
set -euo pipefail
source "$(dirname "$0")/common.sh"
mute="${1:-muted}"
afplay "$OUT/../afplay-tone.wav" & apid=$!
probe "afplay-$mute" tap --pid "$apid" --wait-for-pid-audio 3 --mute "$mute" --seconds 13 --freq 440 \
  --out "$OUT/afplay-$mute.wav" --json "$OUT/afplay-$mute.json"
wait "$apid" 2>/dev/null || true
