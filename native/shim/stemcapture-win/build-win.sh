#!/usr/bin/env bash
# Builds stemcapturewin.dll (win-x64) from a Mac, the same way as ../stemaudio/build-win.sh: copies the sources to a
# Windows machine with MSVC, runs build.ps1 there, and copies the DLL back into
# native/src/StemSplitter.Platform/runtimes/win-x64/native/ (gitignored) and the capctl.exe probe into
# native/artifacts/stemcapture-win/ (gitignored; never in runtimes/, which every build copies into its output).
#
#   native/shim/stemcapture-win/build-win.sh             # incremental: does nothing when the DLL is newer than its sources
#   native/shim/stemcapture-win/build-win.sh --force
#
#   STEM_WIN_BUILD_HOST   default michaeljoseph@192.168.50.39 (BEAST); any Windows machine with OpenSSH and MSVC works
#   STEM_WIN_BUILD_DIR    default stem-w4/capture-build, a folder under that account's home; holds only the sources
#
# Nothing here needs admin rights or installs anything.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
native="$(cd "$here/../.." && pwd)"
platform="$native/src/StemSplitter.Platform"
host="${STEM_WIN_BUILD_HOST:-michaeljoseph@192.168.50.39}"
dir="${STEM_WIN_BUILD_DIR:-stem-w4/capture-build}"
wdir="${dir//\//\\}"   # cmd.exe and PowerShell want backslashes
sdir="${dir//\\//}"     # scp wants forward slashes (a backslash in STEM_WIN_BUILD_DIR breaks it otherwise)

force=""
for arg in "$@"; do
  case "$arg" in
    --force) force="-Force" ;;
    *) echo "build-win.sh: unknown argument '$arg'" >&2; exit 2 ;;
  esac
done

out_dir="$platform/runtimes/win-x64/native"
out="$out_dir/stemcapturewin.dll"
tool_dir="$native/artifacts/stemcapture-win"
if [[ -z "$force" && -f "$out" && "$out" -nt "$here/stemcapturewin.c" && "$out" -nt "$here/capctl.c" && "$out" -nt "$here/build.ps1" ]]; then
  echo "stemcapturewin.dll (win-x64) is up to date"
  exit 0
fi

ssh_opts=(-o BatchMode=yes -o ConnectTimeout=15 -o LogLevel=ERROR)
ssh "${ssh_opts[@]}" "$host" "if not exist $wdir mkdir $wdir" >/dev/null
scp "${ssh_opts[@]}" -q "$here/stemcapturewin.c" "$here/capctl.c" "$here/build.ps1" "$host:$sdir/"
ssh "${ssh_opts[@]}" "$host" "powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $wdir\\build.ps1 -OutDir $wdir\\out -Force"

mkdir -p "$out_dir" "$tool_dir"
tmp="$out.tmp.$$"
scp "${ssh_opts[@]}" -q "$host:$sdir/out/stemcapturewin.dll" "$tmp"
mv -f "$tmp" "$out"
scp "${ssh_opts[@]}" -q "$host:$sdir/out/capctl.exe" "$tool_dir/capctl.exe"
echo "built $out"
