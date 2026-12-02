#!/usr/bin/env bash
# Runs one update from N (0.3.0) to N+1 (0.3.1) on a fresh copy of the spike app built by ./build.sh.
#
#   SPIKE_OUT=/tmp/x native/spikes/sparkle/run.sh standard     # Sparkle's standard UI, buttons clicked by the spike
#   SPIKE_OUT=/tmp/x native/spikes/sparkle/run.sh auto         # silent download, immediate install, relaunch
#
# Serves $SPIKE_OUT/feed on 127.0.0.1:$SPIKE_PORT with python's http.server, copies v0.3.0 to $SPIKE_OUT/install,
# launches it with `open -n`, waits for a copy reporting 0.3.1 to log its start and quit, then stops the server. Only
# pids this script started (the server) or that wrote to the spike log (the app) are ever signalled.
set -euo pipefail

out="${SPIKE_OUT:?set SPIKE_OUT to the folder build.sh used}"
scenario="${1:?standard or auto}"
port="${SPIKE_PORT:-8399}"
bundle_id="${SPIKE_BUNDLE_ID:-net.iadev.stem-splitter.sparkle-spike}"
log="$out/spike.log"
install="$out/install/Sparkle Spike.app"

rm -rf "$out/install"; mkdir -p "$out/install"
ditto "$out/v0.3.0/Sparkle Spike.app" "$install"
: > "$log"
# Sparkle keeps its state (last check, skipped version) in the bundle id's defaults; start clean. The spike's own
# bundle id only: never the real app's.
[[ "$bundle_id" == *sparkle-spike* ]] && defaults delete "$bundle_id" >/dev/null 2>&1 || true

python3 -m http.server "$port" --bind 127.0.0.1 --directory "$out/feed" >"$out/http.log" 2>&1 &
server=$!
cleanup() {
  kill "$server" 2>/dev/null || true
  # The app quits by itself; if a copy is still up after the wait, stop only pids that logged to this run's log
  # and whose executable lives in this run's install folder.
  local pid
  for pid in $(sed -n 's/.*\[\([0-9]*\)\] started.*/\1/p' "$log" | sort -u); do
    if ps -o command= -p "$pid" 2>/dev/null | grep -qF "$out/install/"; then kill "$pid" 2>/dev/null || true; fi
  done
}
trap cleanup EXIT
sleep 1

start=$(date +%s)
open -n "$install" --args "$scenario"

for _ in $(seq 1 150); do
  sleep 1
  if grep -q "started version=0.3.1" "$log" && grep -q "quitting (no scenario)" "$log"; then break; fi
  if grep -q "gave up after" "$log"; then break; fi
done
echo "elapsed $(( $(date +%s) - start )) s"
echo "--- log"; cat "$log"
echo "--- http"; cat "$out/http.log"
echo "--- installed version: $(/usr/libexec/PlistBuddy -c 'Print :CFBundleShortVersionString' "$install/Contents/Info.plist")"
codesign -dvv "$install" 2>&1 | grep -E "^Authority=|^TeamIdentifier|flags=" || true
grep -q "started version=0.3.1" "$log" && echo "RESULT: updated to 0.3.1 and relaunched" || echo "RESULT: no update"
