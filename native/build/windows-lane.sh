#!/usr/bin/env bash
# The Windows lane (W1; W6 turns it into `native/gate.sh windows`): the ONNX engine's tests on a Windows machine over SSH.
#
#   native/build/windows-lane.sh beast     BEAST, RTX 4070 Ti Super: DirectML (expects "directml")
#   native/build/windows-lane.sh devbox1   DevBox1, a 4 vCPU Hyper-V guest with no GPU: the CPU provider (expects "cpu")
#   native/build/windows-lane.sh user@host [expect]   any other Windows machine with OpenSSH
#
# Options (after the machine): --fast (only the tests not tagged Slow), --slow (only Slow), --clean (delete the remote
# work folder afterwards; the data upload is kept otherwise, so the next run sends only the tests).
#
# What it does: publishes tests/StemSplitter.Engine.Onnx.Tests self-contained for win-x64 (Release, so speed is what a
# user gets; the Windows machine needs no .NET SDK), sends it with the inputs to %USERPROFILE%\stem-w1 on the machine,
# runs the fast tests (the engine on a tiny graph, hosting, and the committed engine golden files: chunk plan, window
# grid, normalization, blend, spectral) and the slow tests (the real model against the Python reference, repeatability,
# the load self-check, speed), and copies the log and xUnit XML back to native/artifacts/windows-lane/<machine>/.
#
# Inputs, all gitignored (never committed): the network-only model htdemucs.net.onnx (STEM_LANE_MODEL, default
# native/artifacts/test-data/onnx/ or native/spikes/engine/models/), the generated golden clips (STEM_LANE_GENERATED,
# default native/golden/generated/, from scripts/make_golden.py --model) and the decoded 339 s track for the whole-file
# speed run (STEM_LANE_WHOLE, default native/spikes/engine/ref/whole1.mix.f32; optional, a synthetic clip stands in).
#
# Remote rules (BEAST is a shared server): one work folder, nothing installed, nothing system-wide, TEMP and the data and
# library roots inside the work folder, only processes this script starts.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
native="$(cd "$here/.." && pwd)"
out_root="$native/artifacts/windows-lane"

machine="${1:-}"; shift || true
expect=""
case "$machine" in
  beast)   target="michaeljoseph@192.168.50.39"; expect="directml" ;;
  devbox1) target="michaeljoseph-work@192.168.50.42"; expect="cpu" ;;
  *@*)     target="$machine"; if [[ "${1:-}" != --* && -n "${1:-}" ]]; then expect="$1"; shift; fi ;;
  *) sed -n '2,22p' "$0" >&2; exit 2 ;;
esac
lanes="fast slow"; clean=0
for arg in "$@"; do
  case "$arg" in
    --fast) lanes="fast" ;;
    --slow) lanes="slow" ;;
    --clean) clean=1 ;;
    *) echo "unknown option $arg" >&2; exit 2 ;;
  esac
done

first_existing() { for f in "$@"; do [[ -e "$f" ]] && { echo "$f"; return 0; }; done; return 1; }
model="${STEM_LANE_MODEL:-$(first_existing "$native/artifacts/test-data/onnx/htdemucs.net.onnx" "$native/spikes/engine/models/htdemucs.net.onnx" || true)}"
generated="${STEM_LANE_GENERATED:-$native/golden/generated}"
whole="${STEM_LANE_WHOLE:-$native/spikes/engine/ref/whole1.mix.f32}"
if [[ "$lanes" == *slow* ]]; then
  [[ -f "$model" ]] || { echo "No htdemucs.net.onnx: set STEM_LANE_MODEL or export one (scripts/export_native_model.py --target onnx-net)." >&2; exit 1; }
  [[ -d "$generated" ]] || { echo "No generated golden clips at $generated: set STEM_LANE_GENERATED or run scripts/make_golden.py --model." >&2; exit 1; }
fi

ssh_opts=(-o BatchMode=yes -o ConnectTimeout=10 -o LogLevel=ERROR)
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

echo "== publish (win-x64, Release, self-contained)"
"$native/dotnet.sh" publish "$native/tests/StemSplitter.Engine.Onnx.Tests" -c Release -r win-x64 --self-contained true \
  -p:UseAppHost=true -o "$stage/native/bin" --nologo -v q
for f in onnxruntime.dll DirectML.dll StemSplitter.Engine.Onnx.Tests.exe; do
  [[ -f "$stage/native/bin/$f" ]] || { echo "the publish has no $f" >&2; exit 1; }
done

# Committed golden files (small) go with every run, so the remote never checks stale vectors.
mkdir -p "$stage/native/golden"
for d in "$native"/golden/*/; do
  [[ "$(basename "$d")" == generated ]] && continue
  cp -R "${d%/}" "$stage/native/golden/"
done
tar -C "$stage" -cf "$stage/tests.tar" native
echo "   tests: $(du -h "$stage/tests.tar" | cut -f1)"

echo "== $target: work folder %USERPROFILE%\\stem-w1"
remote_ps '$w = Join-Path $env:USERPROFILE "stem-w1"; if (Test-Path "$w\native\bin") { Remove-Item -Recurse -Force "$w\native\bin" }; New-Item -ItemType Directory -Force "$w\tmp" | Out-Null; New-Item -ItemType Directory -Force "$w\model" | Out-Null; "ok"' >/dev/null

# Data: sent once per machine (about 0.6 GB), kept between runs unless --clean; a marker names what was sent.
if [[ "$lanes" == *slow* ]]; then
  marker="$(printf '%s %s %s\n' "$(stat -L -f '%z %m' "$model")" "$(du -skL "$generated/" | cut -f1)" "$( [[ -f "$whole" ]] && stat -L -f '%z' "$whole" || echo none)")"
  have="$(remote_ps '$m = Join-Path $env:USERPROFILE "stem-w1\data.marker"; if (Test-Path $m) { Get-Content $m -Raw } else { "" }' | tr -d '\r' | sed '/^$/d' || true)"
  if [[ "$have" != "$(printf '%s' "$marker" | sed '/^$/d')" ]]; then
    echo "== data upload (model, generated clips, whole track)"
    mkdir -p "$stage/data/native/golden" "$stage/data/native/spikes/engine/ref" "$stage/data/model"
    ln -s "$generated" "$stage/data/native/golden/generated"
    [[ -f "$whole" ]] && ln -s "$whole" "$stage/data/native/spikes/engine/ref/whole1.mix.f32"
    ln -s "$model" "$stage/data/model/htdemucs.net.onnx"
    for w in "$(dirname "$model")"/*.weights; do [[ -f "$w" ]] && ln -s "$w" "$stage/data/model/$(basename "$w")"; done
    tar -C "$stage/data" -chf "$stage/data.tar" native model
    echo "   data: $(du -h "$stage/data.tar" | cut -f1)"
    scp "${ssh_opts[@]}" -q "$stage/data.tar" "$target:stem-w1/data.tar"
    remote_ps '$w = Join-Path $env:USERPROFILE "stem-w1"; Set-Location $w; tar -xf data.tar; Remove-Item data.tar; "ok"' >/dev/null
    printf '%s' "$marker" > "$stage/data.marker"
    scp "${ssh_opts[@]}" -q "$stage/data.marker" "$target:stem-w1/data.marker"
  fi
fi

echo "== tests upload"
scp "${ssh_opts[@]}" -q "$stage/tests.tar" "$target:stem-w1/tests.tar"
remote_ps '$w = Join-Path $env:USERPROFILE "stem-w1"; Set-Location $w; tar -xf tests.tar; Remove-Item tests.tar; "ok"' >/dev/null

failed=0
for lane in $lanes; do
  case "$lane" in
    fast) traits='"-trait-" "Lane=Slow" "-trait-" "Lane=Hardware"' ;;
    slow) traits='"-trait" "Lane=Slow"' ;;
  esac
  echo "== $lane tests on $target (expect ${expect:-any provider})"
  t=$SECONDS
  script='$ErrorActionPreference = "Continue"
$w = Join-Path $env:USERPROFILE "stem-w1"
$env:TEMP = "$w\tmp"; $env:TMP = "$w\tmp"
$env:STEM_DATA_DIR = "$w\tmp\data"; $env:STEM_CACHE_DIR = "$w\tmp\library"
$env:STEM_ONNX_TEST_MODEL = "$w\model\htdemucs.net.onnx"
$env:STEM_ONNX_TEST_EXPECT = "'"$expect"'"
$env:STEM_ONNX_PROVIDER = ""
Set-Location "$w\native\bin"
& ".\StemSplitter.Engine.Onnx.Tests.exe" -noColor -showLiveOutput -xml "$w\results-'"$lane"'.xml" '"$traits"' 2>&1 | Out-File -Encoding utf8 "$w\lane-'"$lane"'.log"
$code = $LASTEXITCODE
Get-ChildItem "$w\tmp" -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
"exit $code"'
  result="$(remote_ps "$script" | tr -d '\r' | tail -n 1)"
  scp "${ssh_opts[@]}" -q "$target:stem-w1/lane-$lane.log" "$out/lane-$lane.log" || true
  scp "${ssh_opts[@]}" -q "$target:stem-w1/results-$lane.xml" "$out/results-$lane.xml" || true
  grep -E '^(MACHINE|FIRST LOAD|CACHED LOAD|QUALITY|CHUNKED|REPEAT|SPEED|FUSION|DOCTOR)|\[FAIL\]|Total:|=== TEST EXECUTION' "$out/lane-$lane.log" 2>/dev/null | sed 's/^/   /' || true
  echo "   $lane: $result ($((SECONDS - t))s); log $out/lane-$lane.log"
  [[ "$result" == "exit 0" ]] || failed=1
done

if [[ $clean -eq 1 ]]; then
  echo "== removing %USERPROFILE%\\stem-w1 on $target"
  remote_ps '$w = Join-Path $env:USERPROFILE "stem-w1"; if (Test-Path $w) { Remove-Item -Recurse -Force $w }; "ok"' >/dev/null
fi
rm -rf "$stage"
printf '\nwindows lane %s on %s: %s in %ds\n' "$lanes" "$machine" "$([[ $failed -eq 0 ]] && echo GREEN || echo RED)" $((SECONDS - start))
exit "$failed"
