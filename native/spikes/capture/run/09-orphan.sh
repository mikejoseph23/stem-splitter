#!/usr/bin/env bash
# Orphaned taps: the probe creates a muted tap (public or private) on an inaudible Tone Source and is SIGKILLed; the
# tap list is read before and after from another process ($TAPLIST, a tiny lister built from the scratch folder).
set -uo pipefail
source "$(dirname "$0")/common.sh"
priv="${1:-}"
tp="$(tone_source 523 -60 60)"; sleep 1
rm -f "$OUT/kill"
probe_bg "orphan$priv" tap --pid "$tp" --mute muted $priv --seconds 30 --kill-file "$OUT/kill" --out "$OUT/orphan$priv.wav"
sleep 2; echo "while running:"; "$TAPLIST" | grep -E "^tap|taplist"
touch "$OUT/kill"; wait_probe_exit; rm -f "$OUT/kill"; sleep 1
echo "after SIGKILL:"; "$TAPLIST" | grep -E "^tap|taplist"
kill "$tp"; sleep 1
echo "after the source quit:"; "$TAPLIST" | grep -E "^tap|taplist"
