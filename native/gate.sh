#!/usr/bin/env bash
# The test gate. Milestones name these modes, never raw test filters.
#
#   native/gate.sh fast      per-merge gate, no model, no device, no permission, no network. Budget: 3 minutes.
#                            Builds the shims (the updater shim fetches Sparkle once, pinned by SHA-256, into
#                            native/artifacts/sparkle/; later runs need no network), builds the solution (warnings are
#                            errors), runs every test not
#                            tagged Slow or Hardware, cross-builds the app and CLI for win-x64 and linux-x64, builds
#                            them for the other Mac architecture (osx-x64 on Apple Silicon; build only, and checks the
#                            shim libraries that came along are that architecture), and runs the Python and JS fast
#                            lane alongside.
#   native/gate.sh slow      real model, the Python sidecar, real ffmpeg fixtures, wall-clock assertions. Serial.
#   native/gate.sh hardware  needs an audio device, a granted permission or a person. The 30 minute live capture (M20) is
#                            skipped unless STEM_LONG_RUN=1 is set, because it takes about 33 minutes; the other live
#                            measurements (about 6 minutes in all) always run, keep the output quiet, and leave their
#                            timing traces and results in native/artifacts/gate/live-delay/.
#                            STEM_RELEASE=1 native/gate.sh hardware runs it against the hardened, Developer ID signed
#                            bundle testers get (make-app.sh's release signing). That identity holds its own microphone and
#                            system-audio grants, so the first such run asks for both again, and so does the next ordinary run.
#
#   native/gate.sh windows [--machine beast|devbox1|user@host] [--slow] [--hardware] [--clean]
#                            the Windows lane, over SSH (build/windows-lane.sh, which only runs from here). Publishes the
#                            test projects that apply on Windows (Core, ViewModels, Platform, Hosting, Engine.Onnx, Cli)
#                            for win-x64, runs them on BEAST (default; DirectML) or DevBox1 (the CPU provider, no audio
#                            device), and copies the logs to native/artifacts/windows-lane/<machine>/. The fast tests are
#                            the default; --slow adds the real ONNX model against the Python reference (needs the inputs
#                            listed in build/windows-lane.sh); --hardware adds WASAPI output and capture (BEAST; silent
#                            except a -70 dBFS tone). It builds the Windows shims on BEAST first (incremental). Not part of
#                            `fast`: it needs the network and the Windows machines, so run it before a Windows release.
#
#   native/gate.sh linux [--machine beast|user@host] [--slow] [--hardware] [--clean]
#                            the Linux lane, over SSH into BEAST's WSL (build/linux-lane.sh, which only runs from here).
#                            Publishes the same test projects for linux-x64, runs them under WSL Ubuntu (the CPU provider),
#                            and copies the logs to native/artifacts/linux-lane/<machine>/. --slow adds the real ONNX model
#                            against the Python reference; --hardware adds PulseAudio listing and capture against WSLg
#                            (silent). Not part of `fast`: it needs the network and BEAST.
#
#   Both remote lanes take a per-machine lock (build/lane-lock.sh) and wait their turn, so two runs never share a work
#   folder or load the machine under each other's timing tests.
#
# Test lanes are an xUnit trait: [Slow] and [Hardware] (tests/TestSupport/Lanes.cs) put "Lane=Slow" or
# "Lane=Hardware" on a test. xUnit v3 on Microsoft.Testing.Platform filters traits with --filter-trait and
# --filter-not-trait, passed after the "--" so `dotnet test` hands them to the test executable. Exit code 8 means a
# test project ran no tests (placeholder projects, or a lane with nothing tagged yet); that is not a failure.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo="$(cd "$here/.." && pwd)"
dotnet="$here/dotnet.sh"
solution="$here/StemSplitter.slnx"
logs="$here/artifacts/gate"
mkdir -p "$logs"
cd "$here"

mode="${1:-}"
case "$mode" in
  fast|slow|hardware) [[ $# -le 1 ]] || { echo "usage: native/gate.sh fast|slow|hardware|windows|linux [options]" >&2; exit 2; } ;;
  windows|linux) shift ;;
  *) echo "usage: native/gate.sh fast|slow|hardware|windows|linux [options]" >&2; exit 2 ;;
esac

# No test may find the real library of whoever runs this, not even one that forgets to say where its own is (the remote
# lanes do the same on their machines). The slow and hardware lanes use the installed model, so they keep the data folder.
gate_home="$(mktemp -d "${TMPDIR:-/tmp}/stem-gate.XXXXXX")"
trap 'rm -rf "$gate_home"' EXIT
export STEM_CACHE_DIR="$gate_home/library"
[[ "$mode" != fast ]] || export STEM_DATA_DIR="$gate_home/data" STEM_RECORDINGS_DIR="$gate_home/recordings"
unset STEM_LIBRARY_DIR STEM_MOVE_LIBRARY

start_all=$SECONDS
step() { printf '\n== %s ==\n' "$*"; }
took() { printf '   (%ds)\n' $((SECONDS - $1)); }

build_shims() {
  step "shims"
  local t=$SECONDS built=0
  for dir in "$here"/shim/*/; do
    [[ -f "$dir/build.sh" ]] || continue
    echo "building $(basename "$dir")"
    "$dir/build.sh" || return 1
    built=1
  done
  [[ $built -eq 1 ]] || echo "no shims to build yet"
  took "$t"
}

build_solution() {
  step "build (warnings are errors)"
  local t=$SECONDS
  "$dotnet" build "$solution" --nologo -v q || return 1
  took "$t"
}

# Functions end every command with "|| return 1": set -e is off inside "||" contexts, so a failure would
# otherwise be swallowed and the gate would report green.

# usage: run_tests <label> <trait args...>; --no-build because build_solution just ran.
run_tests() {
  local label="$1"; shift
  step "tests: $label"
  local t=$SECONDS
  "$dotnet" test --solution "$solution" --no-build -- --ignore-exit-code 8 "$@" || return 1
  took "$t"
}

# usage: run_lane <label> <trait> : run one lane's tests once, serially (one test project at a time, so wall-clock
# assertions are not measured under load from a sibling project), and fail if the trait filter matched no test at all
# (the filter would be silently broken). The check reads the one run's own summary; it does not run the tests twice.
run_lane() {
  local label="$1" trait="$2" log="$logs/lane-$1.log"
  step "tests: $label"
  local t=$SECONDS
  "$dotnet" test --solution "$solution" --no-build --max-parallel-test-modules 1 -- --ignore-exit-code 8 --filter-trait "$trait" 2>&1 | tee "$log" || return 1
  grep -Eq 'total: [1-9]' "$log" || { echo "gate: no test is tagged $trait; the lane filter is broken" >&2; return 1; }
  took "$t"
}

# The hardware lane's capture tests drive Stem Splitter.app (the permissions belong to the bundle), so the lane builds it,
# and it looks for leftover capture taps before and after: the shim's taps are private and vanish with their creator, but
# a Mac that is silent for no reason is the one failure here that cannot be tolerated.
build_app_bundle() {
  step "app bundle (the capture tests start it with open)"
  local t=$SECONDS
  "$here/build/make-app.sh" | sed -n 's/^Signed /   signed /p' || return 1
  took "$t"
}

check_taps() {
  local tapctl="$here/artifacts/stemcapture/tapctl"
  [[ -x "$tapctl" ]] || return 0
  step "capture taps ($1)"
  "$tapctl" reap net.iadev || return 1
}

cross_build() {
  step "cross-builds (win-x64, linux-x64)"
  local t=$SECONDS rid proj
  for rid in win-x64 linux-x64; do
    for proj in StemSplitter.App StemSplitter.Cli; do
      # UseAppHost=false: the apphost pack for another OS is a download, and the fast lane has no network.
      "$dotnet" build "$here/src/$proj" -r "$rid" --no-self-contained -p:UseAppHost=false --nologo -v q || return 1
    done
  done
  took "$t"
}

# The other Mac architecture (M23): build only, the lanes still run on this Mac. The shims are cross-compiled for it, and
# the check fails if a build for it picked up this Mac's libraries (the trap the 2017 iMac found: the arm64 dylibs
# shipped in an osx-x64 publish).
other_mac_build() {
  [[ "$(uname -s)" == "Darwin" ]] || return 0
  local other arch
  case "$(uname -m)" in arm64) other=osx-x64; arch=x86_64 ;; *) other=osx-arm64; arch=arm64 ;; esac
  step "other Mac architecture ($other, build only)"
  local t=$SECONDS proj lib
  "$here/shim/stemaudio/build.sh" "$other" >/dev/null || return 1
  "$here/shim/stemmodel-mac/build.sh" "$other" >/dev/null || return 1
  "$here/shim/stemcapture-mac/build.sh" "$other" >/dev/null || return 1
  "$here/shim/stemcaller-mac/build.sh" "$other" >/dev/null || return 1
  "$here/shim/stemupdater-mac/build.sh" "$other" >/dev/null || return 1
  for proj in StemSplitter.App StemSplitter.Cli; do
    "$dotnet" build "$here/src/$proj" -r "$other" --no-self-contained -p:UseAppHost=false --nologo -v q || return 1
  done
  for lib in libstemaudio.dylib libstemmodel.dylib libstemcapture.dylib libstemcaller.dylib; do
    local path="$here/artifacts/bin/StemSplitter.Cli/debug_$other/$lib"
    [[ "$(lipo -archs "$path" 2>/dev/null)" == "$arch" ]] || { echo "gate: $path is not $arch ($(lipo -archs "$path" 2>&1))" >&2; return 1; }
  done
  # The updater shim is not in the CLI's output (only the app bundle carries it), so check its own build folder.
  lib="$here/shim/stemupdater-mac/build/$other/libstemupdater.dylib"
  [[ "$(lipo -archs "$lib" 2>/dev/null)" == "$arch" ]] || { echo "gate: $lib is not $arch ($(lipo -archs "$lib" 2>&1))" >&2; return 1; }
  took "$t"
}

# Python and JS fast lane, started in the background so it overlaps the .NET work.
start_python_fast() {
  (
    cd "$repo"
    { .venv/bin/pytest -q && node --test tests/js/*.test.js; } >"$logs/python-js-fast.log" 2>&1
    echo $? >"$logs/python-js-fast.exit"
  ) &
  py_pid=$!
}

wait_python_fast() {
  step "python and js fast lane"
  wait "$py_pid" || true
  tail -n 6 "$logs/python-js-fast.log"
  if [[ "$(cat "$logs/python-js-fast.exit")" != "0" ]]; then
    echo "gate: python/js fast lane FAILED (full log: $logs/python-js-fast.log)" >&2
    return 1
  fi
}

case "$mode" in
  windows)
    # The Windows lane has its own logs and prints its own verdict; it does not build the Mac solution.
    STEM_GATE=1 "$here/build/windows-lane.sh" "$@"
    exit $?
    ;;
  linux)
    STEM_GATE=1 "$here/build/linux-lane.sh" "$@"
    exit $?
    ;;
  fast)
    rm -f "$logs/python-js-fast.exit"
    start_python_fast
    failed=0
    # Explicit returns: set -e is off inside "||" contexts, so a bare group would swallow failures.
    fast_dotnet() {
      build_shims || return 1
      build_solution || return 1
      run_tests "fast (not Slow, not Hardware)" --filter-not-trait "Lane=Slow" --filter-not-trait "Lane=Hardware" || return 1
      cross_build || return 1
      other_mac_build || return 1
    }
    fast_dotnet || failed=1
    wait_python_fast || failed=1
    ;;
  slow)
    failed=0
    slow_lane() {
      build_shims || return 1
      build_solution || return 1
      run_lane "slow" "Lane=Slow" || return 1
      step "python slow lane (real model on MPS)"
      (cd "$repo" && .venv/bin/pytest -m slow -q) || return 1
    }
    slow_lane || failed=1
    ;;
  hardware)
    failed=0
    hardware_lane() {
      build_shims || return 1
      build_solution || return 1
      build_app_bundle || return 1
      check_taps "before" || return 1
      run_lane "hardware" "Lane=Hardware" || { check_taps "after a failed run"; return 1; }
      check_taps "after" || return 1
    }
    hardware_lane || failed=1
    ;;
esac

printf '\ngate %s: %s in %ds\n' "$mode" "$([[ $failed -eq 0 ]] && echo GREEN || echo RED)" $((SECONDS - start_all))
exit "$failed"
