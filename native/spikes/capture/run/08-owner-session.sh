#!/usr/bin/env bash
# The owner session: silencing checks for each mute behavior (app and system), restore after a stop and after a kill,
# an output device change mid-capture, and the permission switched off and on. Every question is a dialog on screen;
# answers go to $OUT/owner-answers.txt. afplay plays a steady 440 Hz tone at -20 dBFS throughout.
set -uo pipefail
source "$(dirname "$0")/common.sh"
ANS="$OUT/owner-answers.txt"; STOP="$OUT/stop"
rm -f "$STOP" "$OUT/kill"; : > "$ANS"
note() { echo "$(date '+%H:%M:%S') $*" | tee -a "$ANS"; }
TONE="$OUT/../tone440.wav"
start_tone() { pkill -x afplay 2>/dev/null; afplay "$TONE" & APID=$!; sleep 0.8; }
end_probe() { touch "$STOP"; wait_probe_exit; rm -f "$STOP"; }
Q="Can you hear the steady tone right now?"

go=$(ask "First UNMUTE the Mac's speakers and set the volume to about a quarter (a level you would play music at quietly). This test plays a quiet steady tone and asks short questions (about 5 minutes). Click Start when the speakers are on." "Start" "Skip")
start_tone
note "T0 speakers on: $(ask "Check: a steady tone is playing now. Can you hear it? (If not, raise the volume a little and click Yes once you hear it.)" Yes No)"
note "start: $go"; [[ "$go" == "Start" ]] || exit 0

note "T1 baseline (no tap): $(ask "Test 1 of 10. $Q" Yes No "Not sure")"

probe_bg own-t2 tap --pid "$APID" --mute unmuted --seconds 900 --until "$STOP" --freq 440 --out "$OUT/own-t2.wav" --json "$OUT/own-t2.json"; sleep 2
note "T2 app tap, unmuted, reading: $(ask "Test 2 of 10. $Q" Yes No "Not sure")"; end_probe

probe_bg own-t3 tap --pid "$APID" --mute muted --seconds 900 --until "$STOP" --freq 440 --out "$OUT/own-t3.wav" --json "$OUT/own-t3.json"; sleep 2
note "T3 app tap, muted, reading: $(ask "Test 3 of 10. $Q" Yes No "Not sure")"; end_probe
note "T3b after the muted tap was stopped and destroyed: $(ask "Test 3, after. $Q" Yes No "Not sure")"

probe_bg own-t4 tap --pid "$APID" --mute muted --no-read --seconds 900 --until "$STOP"; sleep 2
note "T4 app tap, muted, created but not read: $(ask "Test 4 of 10. $Q" Yes No "Not sure")"; end_probe

probe_bg own-t5 tap --pid "$APID" --mute whentapped --seconds 900 --until "$STOP" --freq 440 --out "$OUT/own-t5.wav" --json "$OUT/own-t5.json"; sleep 2
note "T5 app tap, muted when tapped, reading: $(ask "Test 5 of 10. $Q" Yes No "Not sure")"; end_probe
note "T5b after that tap was stopped: $(ask "Test 5, after. $Q" Yes No "Not sure")"

probe_bg own-t6 tap --pid "$APID" --mute whentapped --no-read --seconds 900 --until "$STOP"; sleep 2
note "T6 app tap, muted when tapped, created but not read: $(ask "Test 6 of 10. $Q" Yes No "Not sure")"; end_probe

probe_bg own-t7 tap --pid "$APID" --mute muted --seconds 900 --kill-file "$OUT/kill" --freq 440 --out "$OUT/own-t7.wav" --json "$OUT/own-t7.json"; sleep 2
note "T7 app tap, muted, before the probe is killed: $(ask "Test 7 of 10. $Q" Yes No "Not sure")"
touch "$OUT/kill"; wait_probe_exit; rm -f "$OUT/kill"; sleep 1
note "T7b after the probe was killed (SIGKILL) with the muted tap running: $(ask "Test 7, after the capture program was force-killed. $Q" Yes No "Not sure")"

probe_bg own-t8 tap --system --exclude-self --own beeps --own-freq 660 --own-db -26 --mute muted --seconds 900 --until "$STOP" --freq 440 --out "$OUT/own-t8.wav" --json "$OUT/own-t8.json"; sleep 2
note "T8 system tap excluding the probe, muted, probe plays beeps: $(ask "Test 8 of 10. What do you hear right now?" "Steady tone only" "Beeps only" "Both or neither")"
end_probe
note "T8b after the system tap stopped: $(ask "Test 8, after. $Q" Yes No "Not sure")"

probe_bg own-t9 tap --system --exclude-self --mute muted --seconds 900 --kill-file "$OUT/kill" --freq 440 --out "$OUT/own-t9.wav" --json "$OUT/own-t9.json"; sleep 2
note "T9 system tap, muted, before kill: $(ask "Test 9 of 10. $Q" Yes No "Not sure")"
touch "$OUT/kill"; wait_probe_exit; rm -f "$OUT/kill"; sleep 1
note "T9b after the probe was killed with the muted system tap running: $(ask "Test 9, after the capture program was force-killed. $Q" Yes No "Not sure")"

probe_bg own-t10 tap --system --exclude-self --mute whentapped --seconds 900 --until "$STOP" --freq 440 --out "$OUT/own-t10.wav" --json "$OUT/own-t10.json"; sleep 2
note "T10 system tap, muted when tapped, reading: $(ask "Test 10 of 10. $Q" Yes No "Not sure")"; end_probe

# output device change mid-capture (app tap, unmuted so the owner can follow the tone)
probe_bg own-dev tap --pid "$APID" --mute unmuted --seconds 900 --until "$STOP" --freq 440 --out "$OUT/own-dev.wav" --json "$OUT/own-dev.json"; sleep 2
note "DEV start: $(ask "Device change. Please switch the sound output to 'Scarlett 2i2 USB' (Control Center, Sound), wait about 5 seconds, then click Done." Done "Cannot")"
sleep 3
note "DEV switched back: $(ask "Now switch the sound output back to 'Mac Studio Speakers', wait about 5 seconds, then click Done." Done "Cannot")"
sleep 2; end_probe
note "DEV heard on Scarlett: $(ask "While the output was the Scarlett, did you hear the tone from whatever is connected to it?" Yes No "Nothing connected")"
pkill -x afplay

# permission off, capture, back on
note "PERM off: $(ask "Permission check. Open System Settings, Privacy & Security, Screen & System Audio Recording. Under 'System Audio Recording Only', turn Stem Splitter OFF. Click Done when it is off." Done "Cannot find it")"
note "PERM off password: $(ask "Did turning it off ask for a password?" "No password" "My password" "Admin password")"
note "PERM location: $(ask_text "Where exactly did you find Stem Splitter? (the section names, as written)")"
start_tone
probe own-denied tap --pid "$APID" --mute muted --seconds 6 --freq 440 --out "$OUT/own-denied.wav" --json "$OUT/own-denied.json"
note "PERM denied capture heard: $(ask "While permission was off, a muted capture just ran. Did the tone keep playing the whole time?" Yes No "Not sure")"
pkill -x afplay
note "PERM on: $(ask "Now turn Stem Splitter back ON in the same place, then click Done." Done "Cannot")"
note "PERM on password: $(ask "Did turning it on ask for a password, or show any other message?" "No password" "My password" "Admin password")"
start_tone
probe own-regranted tap --pid "$APID" --mute muted --seconds 6 --freq 440 --out "$OUT/own-regranted.wav" --json "$OUT/own-regranted.json"
pkill -x afplay
note "SETTINGS rows: $(ask "In System Settings, Privacy & Security, Screen & System Audio Recording, System Audio Recording Only: how many Stem Splitter rows are listed now?" "One" "Two" "Other")"
note "END: $(ask "All done, thank you. Anything odd (a prompt, a message, sound that did not come back)?" "All fine" "Something odd")"
