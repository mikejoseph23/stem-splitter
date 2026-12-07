#!/usr/bin/env bash
# The Windows lane. Run it only through the gate:
#
#   native/gate.sh windows [--machine beast|devbox1|user@host] [--slow] [--hardware] [--clean]
#
# One lane for every Windows test (it replaces W1's windows-lane.sh and W4's windows-seams-lane.sh): the test projects
# that apply on Windows are published self-contained for win-x64 (Release, so speed is what a user gets; the Windows
# machine needs no .NET SDK), sent over SSH to a Windows machine, run there, and their logs and xUnit XML come back to
# native/artifacts/windows-lane/<machine>/.
#
#   (no option)  the fast tests, on every project that applies: Core (engine grid, library, player, commands, golden
#                files), ViewModels, Platform (paths, pipe, ffmpeg lookup, shell, capture, updates), Hosting (the real
#                composition root with fakes), Engine.Onnx (the engine on a tiny graph) and Cli. Not tagged Slow or Hardware.
#   --slow       Engine.Onnx's slow tests: the real model against the Python reference, repeatability, the load
#                self-check and speed (needs the inputs below; the data upload is kept between runs).
#   --hardware   Platform's Hardware tests: WASAPI output, app and system capture, an input device, recording. They are
#                silent (master at 0) except the capture source, a 440 Hz tone at -70 dBFS. BEAST only in practice.
#   --machine    beast (default; Windows bare metal, RTX 4070 Ti Super, DirectML), devbox1 (a 4 vCPU Hyper-V guest with no
#                GPU or audio device, the CPU provider) or user@host for any other Windows machine with OpenSSH.
#   --clean      delete the remote work folder afterwards.
#
# Engine.Onnx.Tests, Core.Tests and Platform.Tests also need the Windows shims; this script builds stemaudio.dll and
# stemcapturewin.dll first through their own build-win.sh (incremental: nothing happens when they are current).
#
# Slow-lane inputs, all gitignored (never committed): the network-only model htdemucs.net.onnx (STEM_LANE_MODEL, default
# native/artifacts/test-data/onnx/ or native/spikes/engine/models/), the generated golden clips (STEM_LANE_GENERATED,
# default native/golden/generated/, from scripts/make_golden.py --model) and the decoded 339 s track for the whole-file
# speed run (STEM_LANE_WHOLE, default native/spikes/engine/ref/whole1.mix.f32; optional, a synthetic clip stands in).
#
# Remote rules (BEAST is a shared server): one work folder %USERPROFILE%\stem-gate, nothing installed, nothing
# system-wide, TEMP, the data, library and recordings roots inside the work folder, only processes this script starts.
# One run per machine at a time: the run takes lane-lock.sh's lock for its target (two runs at once shared that folder and
# both went red) and waits its turn; the lock is released when the script exits.
set -euo pipefail

if [[ "${STEM_GATE:-}" != "1" ]]; then
  echo "Run the Windows lane through the gate: native/gate.sh windows [--machine beast|devbox1|user@host] [--slow] [--hardware] [--clean]" >&2
  exit 2
fi

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
native="$(cd "$here/.." && pwd)"
out_root="$native/artifacts/windows-lane"
source "$here/lane-lock.sh"

machine="beast"; lanes=""; clean=0
while [[ $# -gt 0 ]]; do
  case "$1" in
    --machine) machine="${2:?--machine needs beast, devbox1 or user@host}"; shift ;;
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

expect=""
case "$machine" in
  beast)   target="michaeljoseph@192.168.50.39"; expect="directml" ;;
  devbox1) target="michaeljoseph-work@192.168.50.42"; expect="cpu" ;;
  *@*)     target="$machine" ;;
  *) echo "unknown machine $machine: beast, devbox1 or user@host" >&2; exit 2 ;;
esac

# Which projects each lane runs. Engine.Python and Engine.Native are the Mac's (the Python sidecar and Core ML); App.Tests
# are the Avalonia head's own and run on the Mac.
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

lane_lock "$target" "windows lane ($lanes) from $native" || exit $?

first_existing() { for f in "$@"; do [[ -e "$f" ]] && { echo "$f"; return 0; }; done; return 1; }
model="${STEM_LANE_MODEL:-$(first_existing "$native/artifacts/test-data/onnx/htdemucs.net.onnx" "$native/spikes/engine/models/htdemucs.net.onnx" || true)}"
generated="${STEM_LANE_GENERATED:-$native/golden/generated}"
whole="${STEM_LANE_WHOLE:-$native/spikes/engine/ref/whole1.mix.f32}"
if [[ " $lanes " == *" slow "* ]]; then
  [[ -f "$model" ]] || { echo "No htdemucs.net.onnx: set STEM_LANE_MODEL or export one (scripts/export_native_model.py --target onnx-net)." >&2; exit 1; }
  [[ -d "$generated" ]] || { echo "No generated golden clips at $generated: set STEM_LANE_GENERATED or run scripts/make_golden.py --model." >&2; exit 1; }
fi

ssh_opts=(-o BatchMode=yes -o ConnectTimeout=10 -o ServerAliveInterval=30 -o LogLevel=ERROR)
# Windows OpenSSH lands in cmd.exe; anything non-trivial goes through PowerShell as UTF-16LE base64.
remote_ps() {
  local enc
  enc="$(printf '%s' "\$ProgressPreference = 'SilentlyContinue'; $1" | iconv -f UTF-8 -t UTF-16LE | base64 | tr -d '\n')"
  ssh "${ssh_opts[@]}" "$target" "powershell -NoProfile -NonInteractive -EncodedCommand $enc"
}

name="$(echo "$machine" | tr '@.' '__')"
out="$out_root/$name"
stage="$out_root/.stage-$name"
rm -rf "$stage" && mkdir -p "$stage" "$out"
start=$SECONDS

echo "== Windows shims (stemaudio.dll, stemcapturewin.dll)"
"$native/shim/stemaudio/build-win.sh"
"$native/shim/stemcapture-win/build-win.sh"

echo "== publish (win-x64, Release, self-contained): ${publish_projects[*]}"
for p in "${publish_projects[@]}"; do
  # One shared folder: every project's program, runtimeconfig and deps file are named for it, and the rest is shared.
  "$native/dotnet.sh" publish "$native/tests/$p" -c Release -r win-x64 --self-contained true -p:UseAppHost=true \
    -o "$stage/native/bin" --nologo -v q
  [[ -f "$stage/native/bin/$p.exe" ]] || { echo "the publish has no $p.exe" >&2; exit 1; }
done
if [[ " ${publish_projects[*]} " == *" StemSplitter.Cli.Tests "* ]]; then
  # The MCP test starts the real program (there is no dotnet on the Windows machine to run the CLI's dll with).
  "$native/dotnet.sh" publish "$native/src/StemSplitter.Cli" -c Release -r win-x64 --self-contained true -p:UseAppHost=true \
    -o "$stage/native/bin" --nologo -v q
  [[ -f "$stage/native/bin/stem-splitter.exe" ]] || { echo "the publish has no stem-splitter.exe" >&2; exit 1; }
fi
if [[ " ${publish_projects[*]} " == *" StemSplitter.Engine.Onnx.Tests "* ]]; then
  for f in onnxruntime.dll DirectML.dll; do
    [[ -f "$stage/native/bin/$f" ]] || { echo "the publish has no $f" >&2; exit 1; }
  done
fi
for dll in stemaudio.dll stemcapturewin.dll; do
  [[ -f "$stage/native/bin/$dll" ]] || { echo "the publish has no $dll" >&2; exit 1; }
done

# Committed golden files (small) go with every run, so the remote never checks stale vectors.
mkdir -p "$stage/native/golden"
for d in "$native"/golden/*/; do
  [[ "$(basename "$d")" == generated ]] && continue
  cp -R "${d%/}" "$stage/native/golden/"
done
for f in "$native"/golden/*; do [[ -f "$f" ]] && cp "$f" "$stage/native/golden/"; done
tar -C "$stage" -cf "$stage/tests.tar" native
echo "   tests: $(du -h "$stage/tests.tar" | cut -f1)"

echo "== $target: work folder %USERPROFILE%\\stem-gate"
# Removing native\golden also removes the generated clips the slow data put there, so the marker goes with it and the next
# slow run sends the data again; a kept marker over deleted clips made every slow test after a fast run fail.
remote_ps '$w = Join-Path $env:USERPROFILE "stem-gate"; if (Test-Path "$w\native\bin") { Remove-Item -Recurse -Force "$w\native\bin" }; if (Test-Path "$w\native\golden") { Remove-Item -Recurse -Force "$w\native\golden"; Remove-Item -Force -ErrorAction SilentlyContinue "$w\data.marker" }; New-Item -ItemType Directory -Force "$w\tmp" | Out-Null; New-Item -ItemType Directory -Force "$w\model" | Out-Null; "ok"' >/dev/null

# Slow data: sent once per machine (about 0.6 GB), kept between runs unless --clean; a marker names what was sent.
if [[ " $lanes " == *" slow "* ]]; then
  marker="$(printf '%s %s %s\n' "$(stat -L -f '%z %m' "$model")" "$(du -skL "$generated/" | cut -f1)" "$( [[ -f "$whole" ]] && stat -L -f '%z' "$whole" || echo none)")"
  have="$(remote_ps '$m = Join-Path $env:USERPROFILE "stem-gate\data.marker"; if (Test-Path $m) { Get-Content $m -Raw } else { "" }' | tr -d '\r' | sed '/^$/d' || true)"
  if [[ "$have" != "$(printf '%s' "$marker" | sed '/^$/d')" ]]; then
    echo "== data upload (model, generated clips, whole track)"
    mkdir -p "$stage/data/native/golden" "$stage/data/native/spikes/engine/ref" "$stage/data/model"
    ln -s "$generated" "$stage/data/native/golden/generated"
    [[ -f "$whole" ]] && ln -s "$whole" "$stage/data/native/spikes/engine/ref/whole1.mix.f32"
    ln -s "$model" "$stage/data/model/htdemucs.net.onnx"
    for w in "$(dirname "$model")"/*.weights; do [[ -f "$w" ]] && ln -s "$w" "$stage/data/model/$(basename "$w")"; done
    tar -C "$stage/data" -chf "$stage/data.tar" native model
    echo "   data: $(du -h "$stage/data.tar" | cut -f1)"
    scp "${ssh_opts[@]}" -q "$stage/data.tar" "$target:stem-gate/data.tar"
    remote_ps '$w = Join-Path $env:USERPROFILE "stem-gate"; Set-Location $w; tar -xf data.tar; Remove-Item data.tar; "ok"' >/dev/null
    printf '%s' "$marker" > "$stage/data.marker"
    scp "${ssh_opts[@]}" -q "$stage/data.marker" "$target:stem-gate/data.marker"
  fi
fi

echo "== tests upload"
scp "${ssh_opts[@]}" -q "$stage/tests.tar" "$target:stem-gate/tests.tar"
remote_ps '$w = Join-Path $env:USERPROFILE "stem-gate"; Set-Location $w; tar -xf tests.tar; Remove-Item tests.tar; "ok"' >/dev/null

failed=0
tests_total=0; tests_failed=0; tests_skipped=0
# usage: run <lane> <project> <traits>
run() {
  local lane="$1" project="$2" traits="$3" t=$SECONDS
  local log="lane-$lane-$project.log" xml="results-$lane-$project.xml"
  # The program runs as a child this script started, with a time limit, so a test that hangs ends the run as a failure
  # (exit 124) and kills only that process, instead of holding the SSH session and the machine for good.
  local limit=600
  [[ "$lane" == slow ]] && limit=2400
  local list="${traits// /,}" # PowerShell wants the arguments comma separated
  local script='$ErrorActionPreference = "Continue"
$w = Join-Path $env:USERPROFILE "stem-gate"
$env:TEMP = "$w\tmp"; $env:TMP = "$w\tmp"
$env:STEM_DATA_DIR = "$w\tmp\data"; $env:STEM_CACHE_DIR = "$w\tmp\library"; $env:STEM_RECORDINGS_DIR = "$w\tmp\recordings"
$env:STEM_ONNX_TEST_MODEL = "$w\model\htdemucs.net.onnx"
$env:STEM_ONNX_TEST_EXPECT = "'"$expect"'"
$env:STEM_ONNX_PROVIDER = ""
Set-Location "$w\native\bin"
$a = @("-noColor", "-showLiveOutput", "-longRunning", "120", "-xml", "$w\'"$xml"'", '"$list"')
$p = Start-Process -FilePath ".\'"$project"'.exe" -ArgumentList $a -RedirectStandardOutput "$w\'"$log"'" -RedirectStandardError "$w\'"$log"'.err" -PassThru -WindowStyle Hidden
$null = $p.Handle # without this a process started with -PassThru reports no exit code
if ($p.WaitForExit('"$((limit * 1000))"')) { $code = $p.ExitCode } else { Stop-Process -Id $p.Id -Force; $code = 124 }
Get-Content "$w\'"$log"'.err" -ErrorAction SilentlyContinue | Add-Content "$w\'"$log"'"
Get-ChildItem "$w\tmp" -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
"exit $code"'
  local result
  result="$(remote_ps "$script" | tr -d '\r' | tail -n 1)"
  scp "${ssh_opts[@]}" -q "$target:stem-gate/$log" "$out/$log" || true
  scp "${ssh_opts[@]}" -q "$target:stem-gate/$xml" "$out/$xml" || true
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
  # Exit 8 is "no tests ran" (a project with nothing tagged for this lane); it is not a failure.
  [[ "$result" == "exit 0" || "$result" == "exit 8" ]] || failed=1
}

for lane in $lanes; do
  echo "== $lane tests on $target (expect ${expect:-any provider})"
  case "$lane" in
    fast) for p in "${fast_projects[@]}"; do run fast "$p" '"-trait-" "Lane=Slow" "-trait-" "Lane=Hardware"'; done ;;
    slow) run slow StemSplitter.Engine.Onnx.Tests '"-trait" "Lane=Slow"' ;;
    hardware) run hardware StemSplitter.Platform.Tests '"-trait" "Lane=Hardware"' ;;
  esac
done

if [[ $clean -eq 1 ]]; then
  echo "== removing %USERPROFILE%\\stem-gate on $target"
  remote_ps '$w = Join-Path $env:USERPROFILE "stem-gate"; if (Test-Path $w) { Remove-Item -Recurse -Force $w }; "ok"' >/dev/null
fi
rm -rf "$stage"
printf '\ntests: %d total, %d failed, %d skipped (logs in %s)\n' "$tests_total" "$tests_failed" "$tests_skipped" "$out"
printf 'windows lane (%s) on %s: %s in %ds\n' "$lanes" "$machine" "$([[ $failed -eq 0 ]] && echo GREEN || echo RED)" $((SECONDS - start))
exit "$failed"
