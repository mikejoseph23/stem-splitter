#!/usr/bin/env bash
# Whole system: a global tap that excludes the probe's own process, muted. afplay plays 440 Hz; the probe itself plays
# 660 Hz beeps (-40 dBFS). The WAV should hold 440 Hz and no 660 Hz.
set -euo pipefail
source "$(dirname "$0")/common.sh"
mute="${1:-muted}"
afplay "$OUT/../afplay-tone.wav" & apid=$!
probe "system-$mute" tap --system --exclude-self --own beeps --own-freq 660 --own-db -40 --mute "$mute" --seconds 12 \
  --freq 440 --out "$OUT/system-$mute.wav" --json "$OUT/system-$mute.json"
wait "$apid" 2>/dev/null || true
