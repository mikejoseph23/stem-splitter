#!/usr/bin/env bash
# Third owner session (about 3 minutes): whole-system silencing by ear with no leftover taps, and the force-kill
# cleanup checks (muted-when-tapped, private, public then reaped, global muted-when-tapped). Every kill is followed by
# a reap, and the script reaps and stops the tone on exit whatever happens. Answers: $OUT/owner-answers-3.txt.
set -uo pipefail
source "$(dirname "$0")/common.sh"
TAPCTL="$native/artifacts/capture-probe/tapctl"
ANS="$OUT/owner-answers-3.txt"; STOP="$OUT/stop"; KILL="$OUT/kill"
rm -f "$STOP" "$KILL"; : > "$ANS"
note() { echo "$(date '+%H:%M:%S') $*" | tee -a "$ANS"; }
cleanup() { pkill -x StemCaptureProbe 2>/dev/null; pkill -x afplay 2>/dev/null; "$TAPCTL" reap >> "$ANS"; rm -f "$STOP" "$KILL"; }
trap cleanup EXIT
TONE="$OUT/../tone440.wav"
start_tone() { pkill -x afplay 2>/dev/null; afplay "$TONE" & APID=$!; sleep 0.8; }
end_probe() { touch "$STOP"; wait_probe_exit; rm -f "$STOP"; sleep 0.5; }
kill_probe() { touch "$KILL"; wait_probe_exit; rm -f "$KILL"; sleep 1; }
taps() { "$TAPCTL" list | head -1 | awk '{print $1}'; }
Q="Can you hear the steady tone right now?"

"$TAPCTL" reap >> "$ANS"; note "public taps at start: $(taps)"
go=$(ask "Part 2, about 3 minutes, 9 short questions. Speakers on at a quiet level, then click Start." "Start" "Skip")
note "start: $go"; [[ "$go" == "Start" ]] || exit 0
start_tone
note "R0 baseline, no taps ($(taps)): $(ask "Check. $Q" Yes No)"

probe_bg own3-sys-muted tap --system --exclude-self --own beeps --own-freq 660 --own-db -26 --mute muted --seconds 900 --until "$STOP" --freq 440 --out "$OUT/own3-sys-muted.wav" --json "$OUT/own3-sys-muted.json"; sleep 2
note "S1 system tap excluding the probe, muted, probe beeping: $(ask "Question 1 of 9. What do you hear right now?" "Steady tone only" "Beeps only" "Both or neither")"
end_probe; note "S1 stopped, public taps: $(taps)"
note "S1b after the system tap stopped: $(ask "Question 2 of 9. $Q" Yes No "Not sure")"

probe_bg own3-sys-wt tap --system --exclude-self --mute whentapped --seconds 900 --until "$STOP" --freq 440 --out "$OUT/own3-sys-wt.wav" --json "$OUT/own3-sys-wt.json"; sleep 2
note "S2 system tap, muted when tapped, reading: $(ask "Question 3 of 9. $Q" Yes No "Not sure")"
end_probe; note "S2 stopped, public taps: $(taps)"

probe_bg own3-kill-wt tap --pid "$APID" --mute whentapped --seconds 900 --kill-file "$KILL" --out "$OUT/own3-kill-wt.wav"; sleep 2
kill_probe; note "K1 app muted-when-tapped killed, public taps: $(taps)"
note "K1 after kill: $(ask "Question 4 of 9. The capture program was just force-killed. $Q" Yes No "Not sure")"
"$TAPCTL" reap >> "$ANS"; start_tone

probe_bg own3-kill-priv tap --pid "$APID" --mute muted --private --seconds 900 --kill-file "$KILL" --out "$OUT/own3-kill-priv.wav"; sleep 2
kill_probe; note "K2 app private muted killed, public taps: $(taps)"
note "K2 after kill: $(ask "Question 5 of 9. Force-killed again. $Q" Yes No "Not sure")"
"$TAPCTL" reap >> "$ANS"; start_tone

probe_bg own3-kill-pub tap --pid "$APID" --mute muted --seconds 900 --kill-file "$KILL" --out "$OUT/own3-kill-pub.wav"; sleep 2
kill_probe; note "K3 app public muted killed, public taps: $(taps)"
note "K3 after kill: $(ask "Question 6 of 9. Force-killed again. $Q" Yes No "Not sure")"
"$TAPCTL" reap >> "$ANS"; sleep 1; note "K3 reaped, public taps: $(taps)"
note "K3b after another process destroyed the tap: $(ask "Question 7 of 9. After a cleanup step. $Q" Yes No "Not sure")"

probe_bg own3-kill-syswt tap --system --exclude-self --mute whentapped --seconds 900 --kill-file "$KILL" --out "$OUT/own3-kill-syswt.wav"; sleep 2
kill_probe; note "K4 system muted-when-tapped killed, public taps: $(taps)"
note "K4 after kill: $(ask "Question 8 of 9. Force-killed with a whole-system capture. $Q" Yes No "Not sure")"
"$TAPCTL" reap >> "$ANS"; sleep 1; note "K4 reaped, public taps: $(taps)"
note "K4b after cleanup: $(ask "Question 9 of 9. $Q" Yes No "Not sure")"
pkill -x afplay
note "END: $(ask "Done, thank you. The tone has stopped. Is the Mac's sound normal?" Yes No)"
