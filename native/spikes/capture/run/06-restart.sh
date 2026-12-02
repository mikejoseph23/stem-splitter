#!/usr/bin/env bash
# The source quits and restarts mid-capture. Tone Source A (523 Hz) plays; the probe taps it (by pid or by bundle id,
# with or without process restore); A is killed at about 4 s and a new instance B (659 Hz) starts at about 6 s.
# Arg: a label, then the probe's selector options.
set -euo pipefail
source "$(dirname "$0")/common.sh"
label="$1"; shift
a="$(tone_source 523 -40 60)"; sleep 1
sel=("$@"); sel=("${sel[@]//PID_A/$a}")
probe_bg "restart-$label" tap "${sel[@]}" --mute muted --seconds 12 --freq 523 --freq 659 \
  --out "$OUT/restart-$label.wav" --json "$OUT/restart-$label.json"
sleep 4.5; kill "$a"; echo "killed A ($a)"
sleep 2; b="$(tone_source 659 -40 60)"; echo "started B ($b)"
sleep 8; kill "$b" 2>/dev/null || true
