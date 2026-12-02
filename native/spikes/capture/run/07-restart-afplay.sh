#!/usr/bin/env bash
# Same as 06 with afplay, which has no bundle id: tap by pid, kill it at about 4 s, start another afplay at about 6 s.
set -euo pipefail
source "$(dirname "$0")/common.sh"
afplay "$OUT/../tone523-quiet.wav" & a=$!; sleep 1
probe_bg restart-afplay${FOLLOW:+-follow} tap --pid "$a" ${FOLLOW:+--follow-name afplay} --mute muted --seconds 12 --freq 523 --freq 659 --out "$OUT/restart-afplay${FOLLOW:+-follow}.wav" --json "$OUT/restart-afplay${FOLLOW:+-follow}.json"
sleep 4.5; kill "$a"; sleep 2
afplay "$OUT/../tone659-quiet.wav" & b=$!; sleep 8; kill "$b" 2>/dev/null || true
