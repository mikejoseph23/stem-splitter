#!/usr/bin/env bash
# Browser: an isolated Chrome instance (its own temporary profile) plays a 440 Hz, -40 dBFS tone. Tap it four ways:
# the main process pid, the helper pid that plays, the main bundle id, the helper bundle id. Args: <main pid> <helper pid>
set -euo pipefail
source "$(dirname "$0")/common.sh"
main="$1"; helper="$2"
probe browser-mainpid tap --pid "$main" --mute muted --seconds 4 --freq 440 --out "$OUT/browser-mainpid.wav" --json "$OUT/browser-mainpid.json" || true
probe browser-helperpid tap --pid "$helper" --mute muted --seconds 4 --freq 440 --out "$OUT/browser-helperpid.wav" --json "$OUT/browser-helperpid.json"
probe browser-bundle-main tap --bundle com.google.Chrome --mute muted --seconds 4 --freq 440 --out "$OUT/browser-bundle-main.wav" --json "$OUT/browser-bundle-main.json"
probe browser-bundle-helper tap --bundle com.google.Chrome.helper --mute muted --seconds 4 --freq 440 --out "$OUT/browser-bundle-helper.wav" --json "$OUT/browser-bundle-helper.json"
