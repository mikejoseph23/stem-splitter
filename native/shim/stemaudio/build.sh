#!/usr/bin/env bash
# Builds libstemaudio for one runtime identifier into native/src/StemSplitter.Platform/runtimes/<rid>/native/.
#
#   native/shim/stemaudio/build.sh             # this machine's RID (osx-arm64 on the Mac Studio)
#   native/shim/stemaudio/build.sh osx-arm64
#   native/shim/stemaudio/build.sh --force     # rebuild even when the library is newer than its sources
#
# Incremental: nothing happens when the library is newer than stemaudio.c, miniaudio.h and this script, so
# native/gate.sh can call it on every run for free. A full build takes a few seconds (miniaudio is one large header).
# No admin rights, no install step. The output is gitignored: a built binary is per architecture and is never committed.
#
# win-x64 is built by MSVC on a Windows machine: `build.sh win-x64` hands over to build-win.sh (Mac: copies the sources
# to the Windows build box over SSH, runs build.ps1 there, copies stemaudio.dll back); on Windows itself run build.ps1.
# The Linux target is documented here and deliberately not run:
#
#   linux-x64 (on a Linux x64 machine or container; headers from libasound2-dev and libpulse-dev):
#     clang -std=c11 -O2 -fPIC -shared -pthread -Wl,-soname,libstemaudio.so -o libstemaudio.so stemaudio.c -ldl -lm
#     (miniaudio dlopen()s libpulse and libasound at run time, so the .so has no hard dependency on either)
#
# Do not cross-compile the Linux library from macOS: build each RID on that architecture.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
platform="$(cd "$here/../../src/StemSplitter.Platform" && pwd)"

force=0
rid=""
for arg in "$@"; do
  case "$arg" in
    --force) force=1 ;;
    *) rid="$arg" ;;
  esac
done

if [[ -z "$rid" ]]; then
  case "$(uname -s)-$(uname -m)" in
    Darwin-arm64)  rid=osx-arm64 ;;
    Darwin-x86_64) rid=osx-x64 ;;
    Linux-x86_64)  rid=linux-x64 ;;
    *) echo "build.sh: unrecognised host $(uname -s)-$(uname -m); pass a RID" >&2; exit 2 ;;
  esac
fi

case "$rid" in
  osx-arm64) arch=arm64 ;;
  osx-x64)   arch=x86_64 ;;
  win-x64)
    [[ $force -eq 1 ]] && exec "$here/build-win.sh" --force
    exec "$here/build-win.sh" ;;
  linux-x64)
    echo "build.sh: $rid is documented in this script's header but not built here" >&2
    exit 2 ;;
  *) echo "build.sh: unsupported RID '$rid'" >&2; exit 2 ;;
esac

if [[ "$(uname -s)" != "Darwin" ]]; then
  echo "build.sh: $rid must be built on macOS" >&2
  exit 2
fi

out_dir="$platform/runtimes/$rid/native"
out="$out_dir/libstemaudio.dylib"

if [[ $force -eq 0 && -f "$out" && "$out" -nt "$here/stemaudio.c" && "$out" -nt "$here/miniaudio.h" && "$out" -nt "$here/build.sh" ]]; then
  echo "libstemaudio ($rid) is up to date"
  exit 0
fi

mkdir -p "$out_dir"
cc="${CC:-clang}"
# -O2: miniaudio is a large single header; -O3 costs compile time for nothing measurable here.
# -fvisibility=hidden: only the SA_API (sa_*) functions are exported.
# -mmacosx-version-min=14.0: the app's floor (process taps need 14.2; playback alone would run lower).
tmp="$out.tmp.$$"
"$cc" -std=c11 -O2 -fPIC -shared -arch "$arch" -mmacosx-version-min=14.0 \
  -fvisibility=hidden -Wall -Wextra -Wno-unused-function -Wno-unused-parameter \
  -install_name @rpath/libstemaudio.dylib \
  -o "$tmp" "$here/stemaudio.c" \
  -framework CoreFoundation -framework CoreAudio -framework AudioToolbox
mv -f "$tmp" "$out"
echo "built $out"
