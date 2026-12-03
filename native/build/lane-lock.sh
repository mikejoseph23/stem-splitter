#!/usr/bin/env bash
# A lock for the shared remote machines (BEAST, DevBox1). Source it; it does nothing until lane_lock is called.
#
#   source native/build/lane-lock.sh
#   lane_lock michaeljoseph@192.168.50.39 "windows lane"   # waits its turn, then holds the lock until this script exits
#
# Why: the remote lanes and builds keep fixed work folders on the machine (%USERPROFILE%\stem-gate, ~/stem-gate-linux, the
# shim and AppImage build folders), and two runs at once overwrote each other's files (L1 and L2 both ran the Windows lane
# on BEAST and both went red). It is also a courtesy: the timing tests mean nothing while a second run loads the machine.
#
# How: one lock per machine (the ssh target, user@host), taken from this Mac with an atomic mkdir under
# $STEM_LANE_LOCK_DIR (default ~/.cache/stem-splitter/lane-locks), so it holds across every checkout and worktree on this
# Mac. The lock names its owner's pid and what it is doing. A lock whose process is gone is stale and is taken over. The
# lock is released when the holding script exits, however it ends (the EXIT trap; kill -9 leaves a stale lock that the next
# run takes over). Re-entrant: a lane that calls a builder that also takes the lock does not wait for itself, because the
# holder's key travels in STEM_LANE_LOCK_HELD.
#
# STEM_LANE_LOCK_POLL=<seconds> (default 5) is how often a waiting run looks again.
# STEM_LANE_LOCK_WAIT=<seconds> (default 3600) is how long to wait before giving up with exit 75 (a busy machine is a
# temporary failure, not a red lane).

lane_lock() {
  local key="$1" what="${2:-a run}"
  local safe dir
  safe="$(printf '%s' "$key" | tr -c 'A-Za-z0-9._-' '_')"
  case ":${STEM_LANE_LOCK_HELD:-}:" in *":$safe:"*) return 0 ;; esac
  dir="${STEM_LANE_LOCK_DIR:-$HOME/.cache/stem-splitter/lane-locks}"
  mkdir -p "$dir"
  local lock="$dir/$safe.lock" waited=0 limit="${STEM_LANE_LOCK_WAIT:-3600}" announced=-1
  while ! mkdir "$lock" 2>/dev/null; do
    local pid="" holder=""
    pid="$(sed -n 1p "$lock/owner" 2>/dev/null || true)"
    holder="$(sed -n 2p "$lock/owner" 2>/dev/null || true)"
    # No owner file yet means the holder is between mkdir and writing it; give it a moment before calling it stale.
    if [[ -n "$pid" ]] && ! kill -0 "$pid" 2>/dev/null; then
      echo "lane lock: $key was held by pid $pid ($holder), which is gone; taking over" >&2
      rm -rf "$lock"
      continue
    fi
    if (( waited >= limit )); then
      echo "lane lock: $key is still busy after ${limit}s (pid ${pid:-?}: ${holder:-unknown}). Try again later." >&2
      return 75
    fi
    if (( waited / 60 != announced )); then
      announced=$((waited / 60))
      echo "lane lock: $key is in use by pid ${pid:-?} (${holder:-starting}); waiting (${waited}s so far)" >&2
    fi
    sleep "${STEM_LANE_LOCK_POLL:-5}"
    waited=$((waited + ${STEM_LANE_LOCK_POLL:-5}))
  done
  printf '%s\n%s (started %s)\n' "$$" "$what" "$(date '+%H:%M:%S')" > "$lock/owner"
  LANE_LOCK_PATH="$lock"
  LANE_LOCK_PID="$$"
  export STEM_LANE_LOCK_HELD="${STEM_LANE_LOCK_HELD:+$STEM_LANE_LOCK_HELD:}$safe"
  # Chain onto any EXIT trap the caller already set: only the process that took the lock releases it.
  local prev
  prev="$(trap -p EXIT | sed -n "s/^trap -- '\(.*\)' EXIT$/\1/p")"
  # shellcheck disable=SC2064
  trap "lane_unlock; $prev" EXIT
  (( waited == 0 )) || echo "lane lock: $key acquired after ${waited}s" >&2
  return 0
}

lane_unlock() {
  if [[ -n "${LANE_LOCK_PATH:-}" && "${LANE_LOCK_PID:-}" == "$$" ]]; then
    rm -rf "$LANE_LOCK_PATH"
    LANE_LOCK_PATH=""
  fi
}
