#!/usr/bin/env bash
# Builds stemaudio.dll (win-x64) from a Mac: copies the sources to a Windows machine that has Visual Studio (or the
# Build Tools) with the C++ workload, runs build.ps1 there, and copies the DLL back into
# native/src/StemSplitter.Platform/runtimes/win-x64/native/ (gitignored; a built binary is never committed).
#
#   native/shim/stemaudio/build-win.sh             # incremental: does nothing when the DLL is newer than its sources
#   native/shim/stemaudio/build-win.sh --force
#
# No cross compiler exists on the Mac (no zig, mingw or clang-cl), and the Windows SDK headers are not redistributable
# there, so the DLL is compiled by MSVC on a Windows box. Which box:
#
#   STEM_WIN_BUILD_HOST   default michaeljoseph@192.168.50.39 (BEAST); any Windows machine with OpenSSH and MSVC works
#   STEM_WIN_BUILD_DIR    default stem-audio-build, a folder under that account's home; holds only the sources
#
# SSH lands in cmd.exe, so every remote command is one line with no pipe or semicolon; build.ps1 does the real work.
# On a Windows machine itself, run build.ps1 directly. Nothing here needs admin rights or installs anything.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
platform="$(cd "$here/../../src/StemSplitter.Platform" && pwd)"
host="${STEM_WIN_BUILD_HOST:-michaeljoseph@192.168.50.39}"
dir="${STEM_WIN_BUILD_DIR:-stem-audio-build}"

force=""
for arg in "$@"; do
  case "$arg" in
    --force) force="-Force" ;;
    *) echo "build-win.sh: unknown argument '$arg'" >&2; exit 2 ;;
  esac
done

out_dir="$platform/runtimes/win-x64/native"
out="$out_dir/stemaudio.dll"
if [[ -z "$force" && -f "$out" && "$out" -nt "$here/stemaudio.c" && "$out" -nt "$here/miniaudio.h" && "$out" -nt "$here/build.ps1" && "$out" -nt "$here/stretch.cpp" && "$out" -nt "$here/signalsmith/signalsmith-stretch.h" ]]; then
  echo "stemaudio.dll (win-x64) is up to date"
  exit 0
fi

ssh_opts=(-o BatchMode=yes -o ConnectTimeout=15 -q)
scp_dir="${dir//\\//}"  # scp wants forward slashes; cmd.exe (mkdir, build.ps1) wants backslashes
wdir="${dir//\//\\}"   # so each side gets its own spelling whichever one STEM_WIN_BUILD_DIR uses
ssh "${ssh_opts[@]}" "$host" "if not exist $wdir mkdir $wdir" >/dev/null
scp -r "${ssh_opts[@]}" "$here/stemaudio.c" "$here/miniaudio.h" "$here/stretch.cpp" "$here/build.ps1" "$here/signalsmith" "$host:$scp_dir/" >/dev/null
ssh "${ssh_opts[@]}" "$host" "powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $wdir\\build.ps1 -OutDir $wdir\\out -Force"

mkdir -p "$out_dir"
tmp="$out.tmp.$$"
scp "${ssh_opts[@]}" "$host:$scp_dir/out/stemaudio.dll" "$tmp" >/dev/null
mv -f "$tmp" "$out"
echo "built $out"
