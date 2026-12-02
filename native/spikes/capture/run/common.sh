# Sourced by the run scripts. Launches the probe bundle with `open` (never the binary directly) and keeps each run's
# stdout, stderr, WAV and JSON under $M15_OUT.
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
native="$(cd "$here/../../.." && pwd)"
APP="$native/artifacts/capture-probe/Stem Splitter Probe.app"
TONE_APP="$native/artifacts/capture-probe/Tone Source.app"
OUT="${M15_OUT:?set M15_OUT to a scratch folder}"
mkdir -p "$OUT"

# probe <run name> <mode> [args...]: runs the bundle and waits for it to exit
probe() {
  local name="$1"; shift
  open -n -W --stdout "$OUT/$name.out" --stderr "$OUT/$name.err" "$APP" --args "$@"
}

# probe_bg <run name> <mode> [args...]: same, in the background; prints nothing
probe_bg() {
  local name="$1"; shift
  open -n --stdout "$OUT/$name.out" --stderr "$OUT/$name.err" "$APP" --args "$@"
}

# tone_source <freq> <dBFS> <seconds>: starts the Tone Source bundle, prints its pid
tone_source() {
  open -n "$TONE_APP" --args "$@"
  local pid=""
  for _ in $(seq 1 50); do pid="$(pgrep -n -x ToneSource || true)"; [[ -n "$pid" ]] && break; sleep 0.1; done
  echo "$pid"
}

probe_pid() { pgrep -n -x StemCaptureProbe || true; }

# ask <question> <button1> <button2> [button3]: a dialog for the owner; prints the button pressed
ask() {
  local q="$1"; shift
  local buttons; buttons="$(printf '"%s", ' "$@")"; buttons="{${buttons%, }}"
  local a=""
  for _ in 1 2 3 4 5 6 7 8 9 10; do
    a="$(osascript -e "button returned of (display dialog \"$q\" buttons $buttons with title \"Stem Splitter capture test\" giving up after 600)" 2>/dev/null)"
    [[ -n "$a" ]] && break
  done
  echo "${a:-(no answer)}"
}

# ask_text <question>: a dialog with a text field; prints what was typed
ask_text() {
  osascript -e "text returned of (display dialog \"$1\" default answer \"\" buttons {\"OK\"} default button 1 with title \"Stem Splitter capture test\")" 2>/dev/null || echo "(no answer)"
}

# wait_probe_exit: waits up to 20 s for every probe process to exit
wait_probe_exit() { for _ in $(seq 1 200); do pgrep -x StemCaptureProbe >/dev/null || return 0; sleep 0.1; done; }
