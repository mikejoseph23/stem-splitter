#!/usr/bin/env bash
# Second owner session, after session 1 found that a SIGKILLed probe leaves its public tap behind (still muting):
# restore check, a private tap killed, a public tap killed and then reaped from another process, the output device
# change (checked against the actual default device), and the permission switched off and on (checked with the probe's
# TCC preflight). Answers go to $OUT/owner-answers-2.txt.
set -uo pipefail
source "$(dirname "$0")/common.sh"
TAPCTL="$native/artifacts/capture-probe/tapctl"
ANS="$OUT/owner-answers-2.txt"; STOP="$OUT/stop"; KILL="$OUT/kill"
rm -f "$STOP" "$KILL"; : > "$ANS"
note() { echo "$(date '+%H:%M:%S') $*" | tee -a "$ANS"; }
TONE="$OUT/../tone440.wav"
start_tone() { pkill -x afplay 2>/dev/null; afplay "$TONE" & APID=$!; sleep 0.8; }
end_probe() { touch "$STOP"; wait_probe_exit; rm -f "$STOP"; }
kill_probe() { touch "$KILL"; wait_probe_exit; rm -f "$KILL"; sleep 1; }
tcc_state() { probe tcc-check tcc >/dev/null 2>&1; grep -o "AudioCapture = -\?[0-9]*" "$OUT/tcc-check.out" | awk '{print $3}'; }
Q="Can you hear the steady tone right now?"

"$TAPCTL" reap >> "$ANS"
go=$(ask "Part 2 (about 4 minutes). Part 1 left the Mac's sound silenced near the end because of a bug in the test program; that is cleaned up now. Speakers on at a quiet level, then click Start." "Start" "Skip")
note "start: $go"; [[ "$go" == "Start" ]] || exit 0
start_tone
note "R0 restored after the orphaned taps were reaped: $(ask "Check. $Q" Yes No)"

probe_bg own2-priv tap --pid "$APID" --mute muted --private --seconds 900 --kill-file "$KILL" --freq 440 --out "$OUT/own2-priv.wav" --json "$OUT/own2-priv.json"; sleep 2
note "P1 private app tap, muted, running: $(ask "Test 1 of 4. $Q" Yes No "Not sure")"
kill_probe; "$TAPCTL" list >> "$ANS"
note "P1b private tap, after SIGKILL: $(ask "Test 1, after the capture program was force-killed. $Q" Yes No "Not sure")"
"$TAPCTL" reap >> "$ANS"; start_tone

probe_bg own2-pub tap --pid "$APID" --mute muted --seconds 900 --kill-file "$KILL" --freq 440 --out "$OUT/own2-pub.wav" --json "$OUT/own2-pub.json"; sleep 2
note "P2 public app tap, muted, running: $(ask "Test 2 of 4. $Q" Yes No "Not sure")"
kill_probe; "$TAPCTL" list >> "$ANS"
note "P2b public tap, after SIGKILL: $(ask "Test 2, after the capture program was force-killed. $Q" Yes No "Not sure")"
"$TAPCTL" reap >> "$ANS"; sleep 1
note "P2c public tap, after another process destroyed it: $(ask "Test 2, after a cleanup step. $Q" Yes No "Not sure")"

# output device change, app tap unmuted
start_tone
probe_bg own2-dev tap --pid "$APID" --mute unmuted --seconds 900 --until "$STOP" --freq 440 --out "$OUT/own2-dev.wav" --json "$OUT/own2-dev.json"; sleep 2
for _ in 1 2 3; do
  ask "Test 3 of 4. Please switch the sound output to 'Scarlett 2i2 USB' (Control Center, Sound, or System Settings, Sound, Output), then click Done." Done >/dev/null
  dev="$("$TAPCTL" defout)"; note "DEV output now: $dev"
  [[ "$dev" == Scarlett* ]] && break
  ask "The output still reads '$dev'. Please choose 'Scarlett 2i2 USB' as the output and try again." OK >/dev/null
done
sleep 4
note "DEV heard on Scarlett: $(ask "Do you hear the tone from what is plugged into the Scarlett?" Yes No "Nothing plugged in")"
for _ in 1 2 3; do
  ask "Now switch the output back to 'Mac Studio Speakers', then click Done." Done >/dev/null
  dev="$("$TAPCTL" defout)"; note "DEV output now: $dev"
  [[ "$dev" == "Mac Studio Speakers" ]] && break
done
sleep 3
note "DEV back on speakers: $(ask "$Q" Yes No "Not sure")"
end_probe; pkill -x afplay

# permission off and on
note "PERM before: preflight $(tcc_state)"
ask "Test 4 of 4. Open System Settings, Privacy & Security, Screen & System Audio Recording. Under 'System Audio Recording Only', turn 'Stem Splitter Probe.app' OFF, then come back and click Done." Done >/dev/null
note "PERM off message: $(ask_text "Did macOS show any message or ask for a password when you turned it off? Type what it said, or 'none'.")"
note "PERM after off: preflight $(tcc_state)"
start_tone
probe own2-denied tap --pid "$APID" --mute muted --seconds 6 --freq 440 --out "$OUT/own2-denied.wav" --json "$OUT/own2-denied.json"
note "PERM denied: tone during the capture: $(ask "A muted capture just ran with the permission off. Did the tone keep playing the whole time?" Yes No "Not sure")"
pkill -x afplay; "$TAPCTL" reap >> "$ANS"
ask "Now turn 'Stem Splitter Probe.app' back ON in the same place, then click Done." Done >/dev/null
note "PERM on message: $(ask_text "Did macOS show any message or ask for a password when you turned it on? Type what it said, or 'none'.")"
note "PERM after on: preflight $(tcc_state)"
start_tone
probe own2-regranted tap --pid "$APID" --mute muted --seconds 5 --freq 440 --out "$OUT/own2-regranted.wav" --json "$OUT/own2-regranted.json"
pkill -x afplay; "$TAPCTL" reap >> "$ANS"
note "END: $(ask "All done, thank you. Is the Mac's sound normal now?" "Yes" "No")"
