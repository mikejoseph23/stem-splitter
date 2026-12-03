#!/usr/bin/env bash
# The Windows seams lane (W4; W6 folds it into `native/gate.sh windows`): the Platform and Hosting tests on a Windows
# machine over SSH, for paths, the named pipe, ffmpeg lookup, shell integration, permissions and capture.
#
#   native/build/windows-seams-lane.sh beast [--fast|--hardware] [--clean]
#   native/build/windows-seams-lane.sh devbox1 --fast
#   native/build/windows-seams-lane.sh user@host ...
#
# --fast runs the tests not tagged Slow or Hardware (both projects); --hardware runs the Platform tests tagged Hardware
# (WASAPI output, app and system capture, an input device, recording). The default is both. The hardware tests are silent
# on Windows (master at 0) except the capture source, a 440 Hz tone at -70 dBFS that the app capture turns down a further
# 60 dB. Needs stemaudio.dll and stemcapturewin.dll in native/src/StemSplitter.Platform/runtimes/win-x64/native/ (built
# by native/shim/stemaudio/build-win.sh and native/shim/stemcapture-win/build-win.sh).
#
# Remote rules (BEAST is a shared server): one work folder %USERPROFILE%\stem-w4, nothing installed, TEMP and the data
# and library roots inside it, only processes this run starts. Logs and xUnit XML come back to
# native/artifacts/windows-seams/<machine>/.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
native="$(cd "$here/.." && pwd)"

machine="${1:-}"; shift || true
case "$machine" in
  beast)   target="michaeljoseph@192.168.50.39" ;;
  devbox1) target="michaeljoseph-work@192.168.50.42" ;;
  *@*)     target="$machine" ;;
  *) sed -n '2,17p' "$0" >&2; exit 2 ;;
esac
lanes="fast hardware"; clean=0
for arg in "$@"; do
  case "$arg" in
    --fast) lanes="fast" ;;
    --hardware) lanes="hardware" ;;
    --clean) clean=1 ;;
    *) echo "unknown option $arg" >&2; exit 2 ;;
  esac
done

for dll in stemaudio.dll stemcapturewin.dll; do
  [[ -f "$native/src/StemSplitter.Platform/runtimes/win-x64/native/$dll" ]] || {
    echo "No $dll for win-x64: build it with native/shim/*/build-win.sh first." >&2; exit 1; }
done

ssh_opts=(-o BatchMode=yes -o ConnectTimeout=10 -o LogLevel=ERROR)
remote_ps() {
  local enc
  enc="$(printf '%s' "\$ProgressPreference = 'SilentlyContinue'; $1" | iconv -f UTF-8 -t UTF-16LE | base64 | tr -d '\n')"
  ssh "${ssh_opts[@]}" "$target" "powershell -NoProfile -NonInteractive -EncodedCommand $enc"
}

name="$(echo "$machine" | tr '@.' '__')"
out="$native/artifacts/windows-seams/$name"
stage="$native/artifacts/windows-seams/.stage-$name"
rm -rf "$stage" && mkdir -p "$stage" "$out"
start=$SECONDS

projects=(StemSplitter.Platform.Tests StemSplitter.Hosting.Tests)
echo "== publish (win-x64, Debug, self-contained)"
for p in "${projects[@]}"; do
  "$native/dotnet.sh" publish "$native/tests/$p" -c Debug -r win-x64 --self-contained true -p:UseAppHost=true \
    -o "$stage/$p" --nologo -v q
  [[ -f "$stage/$p/$p.exe" ]] || { echo "the publish has no $p.exe" >&2; exit 1; }
done
tar -C "$stage" -cf "$stage/tests.tar" "${projects[@]}"
echo "   tests: $(du -h "$stage/tests.tar" | cut -f1)"

echo "== upload to %USERPROFILE%\\stem-w4 on $target"
remote_ps '$w = Join-Path $env:USERPROFILE "stem-w4"; foreach ($p in "StemSplitter.Platform.Tests","StemSplitter.Hosting.Tests") { if (Test-Path "$w\$p") { Remove-Item -Recurse -Force "$w\$p" } }; New-Item -ItemType Directory -Force "$w\tmp" | Out-Null; "ok"' >/dev/null
scp "${ssh_opts[@]}" -q "$stage/tests.tar" "$target:stem-w4/tests.tar"
remote_ps '$w = Join-Path $env:USERPROFILE "stem-w4"; Set-Location $w; tar -xf tests.tar; Remove-Item tests.tar; "ok"' >/dev/null

failed=0
run() { # lane project traits
  local lane="$1" project="$2" traits="$3" t=$SECONDS
  local log="lane-$lane-$project.log" xml="results-$lane-$project.xml"
  local script='$ErrorActionPreference = "Continue"
$w = Join-Path $env:USERPROFILE "stem-w4"
$env:TEMP = "$w\tmp"; $env:TMP = "$w\tmp"
$env:STEM_DATA_DIR = "$w\tmp\data"; $env:STEM_CACHE_DIR = "$w\tmp\library"
Set-Location "$w\'"$project"'"
& ".\'"$project"'.exe" -noColor -showLiveOutput -xml "$w\'"$xml"'" '"$traits"' 2>&1 | Out-File -Encoding utf8 "$w\'"$log"'"
$code = $LASTEXITCODE
Get-ChildItem "$w\tmp" -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
"exit $code"'
  local result
  result="$(remote_ps "$script" | tr -d '\r' | tail -n 1)"
  scp "${ssh_opts[@]}" -q "$target:stem-w4/$log" "$out/$log" || true
  scp "${ssh_opts[@]}" -q "$target:stem-w4/$xml" "$out/$xml" || true
  grep -E '\[FAIL\]|Total:|=== TEST EXECUTION' "$out/$log" 2>/dev/null | sed 's/^/   /' || true
  echo "   $lane $project: $result ($((SECONDS - t))s); log $out/$log"
  [[ "$result" == "exit 0" ]] || failed=1
}

for lane in $lanes; do
  echo "== $lane tests on $target"
  case "$lane" in
    fast)
      for p in "${projects[@]}"; do run fast "$p" '"-trait-" "Lane=Slow" "-trait-" "Lane=Hardware"'; done ;;
    hardware)
      run hardware StemSplitter.Platform.Tests '"-trait" "Lane=Hardware"' ;;
  esac
done

if [[ $clean -eq 1 ]]; then
  echo "== removing %USERPROFILE%\\stem-w4 test folders on $target"
  remote_ps '$w = Join-Path $env:USERPROFILE "stem-w4"; foreach ($p in "StemSplitter.Platform.Tests","StemSplitter.Hosting.Tests","tmp") { if (Test-Path "$w\$p") { Remove-Item -Recurse -Force "$w\$p" } }; "ok"' >/dev/null
fi
rm -rf "$stage"
printf '\nwindows seams lane %s on %s: %s in %ds\n' "$lanes" "$machine" "$([[ $failed -eq 0 ]] && echo GREEN || echo RED)" $((SECONDS - start))
exit "$failed"
