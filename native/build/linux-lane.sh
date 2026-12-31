#!/usr/bin/env bash
# The Linux lane. Run it only through the gate:
#
#   native/gate.sh linux [--machine beast|user@host] [--slow] [--hardware] [--clean]
#
# The Linux twin of windows-lane.sh: the test projects that apply on Linux are published self-contained for linux-x64
# (Release), sent over SSH to a Linux x64 machine, run there, and their logs and xUnit XML come back to
# native/artifacts/linux-lane/<machine>/. There is no real Linux desktop; the machine is BEAST's WSL (Ubuntu 24.04, WSLg
# gives a display and a PulseAudio server with one sink and one source). Docker on the Mac is not used: linux/amd64 under
# emulation on Apple Silicon is too slow and too unlike the real thing to be a lane.
#
#   (no option)  the fast tests, on every project that applies: Core, ViewModels, Platform (paths, XDG, the Unix socket,
#                ffmpeg lookup, shell, PulseAudio capture rules, the AppImage updater and its Ed25519 check), Hosting,
#                Engine.Onnx (the engine on a tiny graph, CPU provider) and Cli. Not tagged Slow or Hardware.
#   --slow       Engine.Onnx's slow tests: the real model against the Python reference on the CPU provider (the inputs are
#                the ones windows-lane.sh lists; the data upload is kept between runs).
#   --hardware   Platform's Hardware tests against WSLg's PulseAudio: listing, a monitor and an input delivering frames,
#                output with the master gain at 0. Silent.
#   --machine    beast (default) or user@host for another Linux x64 machine with SSH, WSL not assumed (then set
#                STEM_LINUX_WSL_DISTRO= empty). On BEAST SSH lands in cmd.exe and the lane enters WSL from there.
#   --clean      delete the remote work folder afterwards.
#
# Remote rules (BEAST is a shared server): one work folder ~/stem-gate-linux in WSL (and %USERPROFILE%\stem-gate-linux for
# the transfer), nothing installed, no sudo, TMPDIR, the data, library and recordings roots inside the work folder, only
# processes this script starts, no change to volume or devices. One run per machine at a time (lane-lock.sh).
set -euo pipefail

if [[ "${STEM_GATE:-}" != "1" ]]; then
  echo "Run the Linux lane through the gate: native/gate.sh linux [--machine beast|user@host] [--slow] [--hardware] [--clean]" >&2
  exit 2
fi

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
native="$(cd "$here/.." && pwd)"
out_root="$native/artifacts/linux-lane"
source "$here/lane-lock.sh"

machine="beast"; lanes=""; clean=0
while [[ $# -gt 0 ]]; do
  case "$1" in
    --machine) machine="${2:?--machine needs beast or user@host}"; shift ;;
    --fast) lanes="$lanes fast" ;;
    --slow) lanes="$lanes slow" ;;
    --hardware) lanes="$lanes hardware" ;;
    --clean) clean=1 ;;
    *) echo "unknown option $1 (see native/gate.sh)" >&2; exit 2 ;;
  esac
  shift
done
lanes="${lanes:- fast}"
lanes="${lanes# }"

distro="${STEM_LINUX_WSL_DISTRO-Ubuntu}"
case "$machine" in
  beast) target="michaeljoseph@192.168.50.39" ;;
  *@*)   target="$machine" ;;
  *) echo "unknown machine $machine: beast or user@host" >&2; exit 2 ;;
esac
[[ "$machine" == beast || "${STEM_LINUX_WSL_DISTRO+set}" == set ]] || distro=""

fast_projects=(StemSplitter.Core.Tests StemSplitter.ViewModels.Tests StemSplitter.Platform.Tests StemSplitter.Hosting.Tests StemSplitter.Engine.Onnx.Tests StemSplitter.Cli.Tests)
declare -a publish_projects=()
for lane in $lanes; do
  case "$lane" in
    fast) publish_projects+=("${fast_projects[@]}") ;;
    slow) publish_projects+=(StemSplitter.Engine.Onnx.Tests) ;;
    hardware) publish_projects+=(StemSplitter.Platform.Tests) ;;
  esac
done
publish_projects=($(printf '%s\n' "${publish_projects[@]}" | awk '!seen[$0]++'))

lane_lock "$target" "linux lane ($lanes) from $native" || exit $?

first_existing() { for f in "$@"; do [[ -e "$f" ]] && { echo "$f"; return 0; }; done; return 1; }
model="${STEM_LANE_MODEL:-$(first_existing "$native/artifacts/test-data/onnx/htdemucs.net.onnx" "$native/spikes/engine/models/htdemucs.net.onnx" || true)}"
generated="${STEM_LANE_GENERATED:-$native/golden/generated}"
whole="${STEM_LANE_WHOLE:-$native/spikes/engine/ref/whole1.mix.f32}"
if [[ " $lanes " == *" slow "* ]]; then
  [[ -f "$model" ]] || { echo "No htdemucs.net.onnx: set STEM_LANE_MODEL or export one (scripts/export_native_model.py --target onnx-net)." >&2; exit 1; }
  [[ -d "$generated" ]] || { echo "No generated golden clips at $generated: set STEM_LANE_GENERATED or run scripts/make_golden.py --model." >&2; exit 1; }
fi

ssh_opts=(-o BatchMode=yes -o ConnectTimeout=10 -o ServerAliveInterval=30 -o LogLevel=ERROR)
winuser="${target%@*}"
# A bash script on the Linux machine. On BEAST, SSH lands in cmd.exe, so the script travels base64-encoded into WSL.
remote_sh() {
  local b64
  b64="$(printf '%s' "$1" | base64 | tr -d '\n')"
  if [[ -n "$distro" ]]; then
    ssh "${ssh_opts[@]}" "$target" "wsl -d $distro -e bash -c \"echo $b64 | base64 -d | bash\"" | tr -d '\r'
  else
    ssh "${ssh_opts[@]}" "$target" "echo $b64 | base64 -d | bash"
  fi
}
# Files travel through the Windows profile folder, which WSL sees as /mnt/c/Users/<user>/ (the same folder name there).
if [[ -n "$distro" ]]; then
  xfer_remote="stem-gate-linux-xfer"
  xfer_in_linux="/mnt/c/Users/$winuser/$xfer_remote"
  ssh "${ssh_opts[@]}" "$target" "if not exist $xfer_remote mkdir $xfer_remote" >/dev/null
else
  xfer_remote="stem-gate-linux-xfer"; xfer_in_linux="\$HOME/$xfer_remote"
  ssh "${ssh_opts[@]}" "$target" "mkdir -p $xfer_remote" >/dev/null
fi

name="$(echo "$machine" | tr '@.' '__')"
out="$out_root/$name"
stage="$out_root/.stage-$name"
rm -rf "$stage" && mkdir -p "$stage" "$out"
start=$SECONDS

echo "== Linux shim (libstemaudio.so)"
"$native/shim/stemaudio/build.sh" linux-x64

echo "== publish (linux-x64, Release, self-contained): ${publish_projects[*]}"
for p in "${publish_projects[@]}"; do
  "$native/dotnet.sh" publish "$native/tests/$p" -c Release -r linux-x64 --self-contained true -p:UseAppHost=true \
    -o "$stage/native/bin" --nologo -v q
  [[ -f "$stage/native/bin/$p" ]] || { echo "the publish has no $p" >&2; exit 1; }
done
if [[ " ${publish_projects[*]} " == *" StemSplitter.Cli.Tests "* ]]; then
  # The MCP test starts the real program (there is no dotnet on the Linux machine to run the CLI's dll with).
  "$native/dotnet.sh" publish "$native/src/StemSplitter.Cli" -c Release -r linux-x64 --self-contained true -p:UseAppHost=true \
    -o "$stage/native/bin" --nologo -v q
  [[ -f "$stage/native/bin/stem-splitter" ]] || { echo "the publish has no stem-splitter" >&2; exit 1; }
fi
if [[ " ${publish_projects[*]} " == *" StemSplitter.Core.Tests "* ]]; then
  # The library tests start LibraryProbe as a second program. They look for it where the solution build puts it, under the
  # folder that holds stem_splitter/cache.py.
  probe="$stage/native/artifacts/bin/LibraryProbe/release"
  "$native/dotnet.sh" publish "$native/tests/tools/LibraryProbe" -c Release -r linux-x64 --self-contained true -p:UseAppHost=true \
    -o "$probe" --nologo -v q
  [[ -f "$probe/LibraryProbe" ]] || { echo "the publish has no LibraryProbe" >&2; exit 1; }
fi
mkdir -p "$stage/stem_splitter" && cp "$native/../stem_splitter/cache.py" "$stage/stem_splitter/"
[[ -f "$stage/native/bin/libstemaudio.so" ]] || { echo "the publish has no libstemaudio.so" >&2; exit 1; }
if [[ " ${publish_projects[*]} " == *" StemSplitter.Engine.Onnx.Tests "* ]]; then
  [[ -f "$stage/native/bin/libonnxruntime.so" ]] || { echo "the publish has no libonnxruntime.so" >&2; exit 1; }
fi

mkdir -p "$stage/native/golden"
for d in "$native"/golden/*/; do
  [[ "$(basename "$d")" == generated ]] && continue
  cp -R "${d%/}" "$stage/native/golden/"
done
for f in "$native"/golden/*; do [[ -f "$f" ]] && cp "$f" "$stage/native/golden/"; done
COPYFILE_DISABLE=1 tar --no-xattrs --no-mac-metadata -C "$stage" -cf "$stage/tests.tar" native stem_splitter
echo "   tests: $(du -h "$stage/tests.tar" | cut -f1)"

echo "== $target: work folder ~/stem-gate-linux"
# Removing native/ also removes the slow data inside it (generated clips, whole track), so the marker goes with it and the
# next slow run sends the data again; a kept marker over deleted data made every slow test after a fast run fail.
remote_sh 'w="$HOME/stem-gate-linux"; rm -rf "$w/native" "$w/stem_splitter" "$w/results" "$w/data.marker"; mkdir -p "$w/tmp" "$w/model" "$w/results"; echo ok' >/dev/null

if [[ " $lanes " == *" slow "* ]]; then
  marker="$(printf '%s %s %s\n' "$(stat -L -f '%z %m' "$model")" "$(du -skL "$generated/" | cut -f1)" "$( [[ -f "$whole" ]] && stat -L -f '%z' "$whole" || echo none)")"
  have="$(remote_sh 'cat "$HOME/stem-gate-linux/data.marker" 2>/dev/null || true' | sed '/^$/d' || true)"
  if [[ "$have" != "$(printf '%s' "$marker" | sed '/^$/d')" ]]; then
    echo "== data upload (model, generated clips, whole track)"
    mkdir -p "$stage/data/native/golden" "$stage/data/native/spikes/engine/ref" "$stage/data/model"
    ln -s "$generated" "$stage/data/native/golden/generated"
    [[ -f "$whole" ]] && ln -s "$whole" "$stage/data/native/spikes/engine/ref/whole1.mix.f32"
    ln -s "$model" "$stage/data/model/htdemucs.net.onnx"
    for w in "$(dirname "$model")"/*.weights; do [[ -f "$w" ]] && ln -s "$w" "$stage/data/model/$(basename "$w")"; done
    COPYFILE_DISABLE=1 tar --no-xattrs --no-mac-metadata -C "$stage/data" -chf "$stage/data.tar" native model
    echo "   data: $(du -h "$stage/data.tar" | cut -f1)"
    scp "${ssh_opts[@]}" -q "$stage/data.tar" "$target:$xfer_remote/data.tar"
    remote_sh "w=\"\$HOME/stem-gate-linux\"; cd \"\$w\" && tar -xf '$xfer_in_linux/data.tar' && rm -f '$xfer_in_linux/data.tar'; echo ok" >/dev/null
    printf '%s' "$marker" > "$stage/data.marker"
    scp "${ssh_opts[@]}" -q "$stage/data.marker" "$target:$xfer_remote/data.marker"
    remote_sh "cp '$xfer_in_linux/data.marker' \"\$HOME/stem-gate-linux/data.marker\"; rm -f '$xfer_in_linux/data.marker'; echo ok" >/dev/null
  fi
fi

echo "== tests upload"
scp "${ssh_opts[@]}" -q "$stage/tests.tar" "$target:$xfer_remote/tests.tar"
remote_sh "w=\"\$HOME/stem-gate-linux\"; cd \"\$w\" && tar -xf '$xfer_in_linux/tests.tar' && rm -f '$xfer_in_linux/tests.tar'; chmod +x native/bin/StemSplitter.*.Tests native/bin/stem-splitter native/artifacts/bin/LibraryProbe/release/LibraryProbe 2>/dev/null; echo ok" >/dev/null

failed=0
tests_total=0; tests_failed=0; tests_skipped=0
# usage: run <lane> <project> <traits>
run() {
  local lane="$1" project="$2" traits="$3" t=$SECONDS
  local log="lane-$lane-$project.log" xml="results-$lane-$project.xml"
  # The program runs under timeout, so a test that hangs ends the run as a failure (exit 124) and kills only that process.
  local limit=600
  [[ "$lane" == slow ]] && limit=2400
  local script='w="$HOME/stem-gate-linux"
export TMPDIR="$w/tmp" TMP="$w/tmp" TEMP="$w/tmp"
export STEM_DATA_DIR="$w/tmp/data" STEM_CACHE_DIR="$w/tmp/library" STEM_RECORDINGS_DIR="$w/tmp/recordings"
export STEM_ONNX_TEST_MODEL="$w/model/htdemucs.net.onnx"
export STEM_ONNX_TEST_EXPECT=cpu
export STEM_NO_DESKTOP_ENTRY=1
unset STEM_ONNX_PROVIDER
cd "$w/native/bin"
timeout --kill-after=20 '"$limit"' ./'"$project"' -noColor -showLiveOutput -longRunning 120 -xml "$w/results/'"$xml"'" '"$traits"' >"$w/results/'"$log"'" 2>&1
code=$?
rm -rf "$w/tmp"; mkdir -p "$w/tmp"
echo "exit $code"'
  local result
  result="$(remote_sh "$script" | tail -n 1)"
  remote_sh "cat \"\$HOME/stem-gate-linux/results/$log\"" > "$out/$log" || true
  remote_sh "cat \"\$HOME/stem-gate-linux/results/$xml\"" > "$out/$xml" 2>/dev/null || true
  grep -E '^(MACHINE|FIRST LOAD|CACHED LOAD|QUALITY|CHUNKED|REPEAT|SPEED|FUSION|DOCTOR)|\[FAIL\]' "$out/$log" 2>/dev/null | sed 's/^/   /' || true
  local summary
  summary="$(grep -E 'Total: [0-9]+' "$out/$log" 2>/dev/null | tail -n 1 | sed 's/^ *//' || true)"
  if [[ -n "$summary" ]]; then
    echo "   $summary"
    tests_total=$((tests_total + $(sed -n 's/.*Total: \([0-9]*\).*/\1/p' <<<"$summary")))
    tests_failed=$((tests_failed + $(sed -n 's/.*Failed: \([0-9]*\).*/\1/p' <<<"$summary")))
    tests_skipped=$((tests_skipped + $(sed -n 's/.*Skipped: \([0-9]*\).*/\1/p' <<<"$summary")))
  fi
  echo "   $lane $project: $result ($((SECONDS - t))s)"
  [[ "$result" == "exit 0" || "$result" == "exit 8" ]] || failed=1
}

for lane in $lanes; do
  echo "== $lane tests on $target (WSL ${distro:-none})"
  case "$lane" in
    fast) for p in "${fast_projects[@]}"; do run fast "$p" '-trait- Lane=Slow -trait- Lane=Hardware'; done ;;
    slow) run slow StemSplitter.Engine.Onnx.Tests '-trait Lane=Slow' ;;
    hardware) run hardware StemSplitter.Platform.Tests '-trait Lane=Hardware' ;;
  esac
done

if [[ $clean -eq 1 ]]; then
  echo "== removing ~/stem-gate-linux on $target"
  remote_sh 'rm -rf "$HOME/stem-gate-linux"; echo ok' >/dev/null
fi
if [[ -n "$distro" ]]; then
  ssh "${ssh_opts[@]}" "$target" "rmdir $xfer_remote" >/dev/null 2>&1 || true
else
  ssh "${ssh_opts[@]}" "$target" "rmdir $xfer_remote" >/dev/null 2>&1 || true
fi
rm -rf "$stage"
printf '\ntests: %d total, %d failed, %d skipped (logs in %s)\n' "$tests_total" "$tests_failed" "$tests_skipped" "$out"
printf 'linux lane (%s) on %s: %s in %ds\n' "$lanes" "$machine" "$([[ $failed -eq 0 ]] && echo GREEN || echo RED)" $((SECONDS - start))
exit "$failed"
