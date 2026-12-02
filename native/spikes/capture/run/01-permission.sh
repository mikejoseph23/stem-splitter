#!/usr/bin/env bash
# First launch: the system-audio prompt (a tap on an inaudible -60 dBFS tone), then the microphone prompt
# (libstemaudio input). Each run stops a few seconds after non-zero audio arrives, i.e. after the owner clicks Allow.
set -euo pipefail
source "$(dirname "$0")/common.sh"
tpid="$(tone_source 440 -60 1800)"
echo "tone source pid $tpid"
probe perm-tap tap --pid "$tpid" --wait-for-pid-audio 5 --mute unmuted --seconds 1800 --stop-after-signal 5 \
  --out "$OUT/perm-tap.wav" --json "$OUT/perm-tap.json"
kill "$tpid" 2>/dev/null || true
probe perm-input input --seconds 1800 --stop-after-signal 3 --out "$OUT/perm-input.wav" --json "$OUT/perm-input.json"
echo "permission runs finished"
