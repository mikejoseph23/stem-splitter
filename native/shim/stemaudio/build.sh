#!/usr/bin/env bash
# Builds libstemaudio for one runtime identifier into native/src/StemSplitter.Platform/runtimes/<rid>/native/.
#
#   native/shim/stemaudio/build.sh             # this machine's RID (osx-arm64 on the Mac Studio)
#   native/shim/stemaudio/build.sh osx-arm64
#   native/shim/stemaudio/build.sh --force     # rebuild even when the library is newer than its sources
#
# Incremental: nothing happens when the library is newer than its sources (stemaudio.c, miniaudio.h, stretch.cpp, the
# vendored Signalsmith headers in signalsmith/) and this script, so
# native/gate.sh can call it on every run for free. A full build takes a few seconds (miniaudio is one large header).
# No admin rights, no install step. The output is gitignored: a built binary is per architecture and is never committed.
#
# win-x64 is built by MSVC on a Windows machine: `build.sh win-x64` hands over to build-win.sh (Mac: copies the sources
# to the Windows build box over SSH, runs build.ps1 there, copies stemaudio.dll back); on Windows itself run build.ps1.
#
# linux-x64 is built with the C compiler of a Linux x64 machine: on Linux, `build.sh` (or `build.sh linux-x64`) builds
# libstemaudio.so here; on a Mac, `build.sh linux-x64` hands over to build-linux.sh (copies the sources to a Linux box,
# by default WSL on BEAST, builds there with this script and copies the .so back). No audio headers are needed: miniaudio
# dlopen()s libpulse and libasound at run time, so the .so links only libc, libm and libpthread.
# STEM_AUDIO_OUT_DIR puts the library somewhere else (build-linux.sh uses it on the remote side).
#
# Do not cross-compile the Linux library from macOS: build each RID on that architecture.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# (A copy of this folder on a build box has no Platform project beside it; STEM_AUDIO_OUT_DIR says where to write there.)
platform="$(cd "$here/../../src/StemSplitter.Platform" 2>/dev/null && pwd || echo "$here/../../src/StemSplitter.Platform")"

force=0
rid=""

# The sources the library is built from; it is up to date when it is newer than every one of them.
sources=("$here/stemaudio.c" "$here/miniaudio.h" "$here/stretch.cpp" "$here/build.sh"
         "$here/signalsmith/signalsmith-stretch.h" "$here/signalsmith/signalsmith-linear/stft.h" "$here/signalsmith/signalsmith-linear/fft.h")
up_to_date() {
  [[ -f "$1" ]] || return 1
  local src
  for src in "${sources[@]}"; do [[ "$1" -nt "$src" ]] || return 1; done
}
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
    if [[ "$(uname -s)-$(uname -m)" != "Linux-x86_64" ]]; then
      [[ $force -eq 1 ]] && exec "$here/build-linux.sh" --force
      exec "$here/build-linux.sh"
    fi
    out_dir="${STEM_AUDIO_OUT_DIR:-$platform/runtimes/$rid/native}"
    out="$out_dir/libstemaudio.so"
    if [[ $force -eq 0 ]] && up_to_date "$out"; then
      echo "libstemaudio ($rid) is up to date"
      exit 0
    fi
    mkdir -p "$out_dir"
    cc="${CC:-cc}"
    cxx="${CXX:-c++}"
    tmp="$out.tmp.$$"
    objs="$(mktemp -d)"
    trap 'rm -rf "$objs"' EXIT
    # -O2 -fPIC as on the Mac; -fvisibility=hidden exports only sa_*. -ffile-prefix-map keeps the build folder out of the
    # binary and --build-id=none drops the one value that differs between builds, so the same compiler gives the same
    # bytes. -Wl,-z,noexecstack and -z,relro,-z,now are the distributions' usual hardening. The C++ runtime is linked in
    # statically (stretch.cpp), so the library needs no particular libstdc++ on the machine that runs it.
    "$cc" -std=c11 -O2 -fPIC -pthread \
      -fvisibility=hidden -Wall -Wextra -Wno-unused-function -Wno-unused-parameter \
      -ffile-prefix-map="$here"=stemaudio \
      -c -o "$objs/stemaudio.o" "$here/stemaudio.c"
    "$cxx" -std=c++17 -O2 -fPIC -pthread -fvisibility=hidden -I"$here/signalsmith" \
      -ffile-prefix-map="$here"=stemaudio \
      -c -o "$objs/stretch.o" "$here/stretch.cpp"
    "$cxx" -shared -pthread -static-libstdc++ -static-libgcc \
      -Wl,-soname,libstemaudio.so -Wl,--build-id=none -Wl,-z,noexecstack -Wl,-z,relro,-z,now \
      -o "$tmp" "$objs/stemaudio.o" "$objs/stretch.o" -ldl -lm
    mv -f "$tmp" "$out"
    echo "built $out"
    exit 0 ;;
  *) echo "build.sh: unsupported RID '$rid'" >&2; exit 2 ;;
esac

if [[ "$(uname -s)" != "Darwin" ]]; then
  echo "build.sh: $rid must be built on macOS" >&2
  exit 2
fi

out_dir="$platform/runtimes/$rid/native"
out="$out_dir/libstemaudio.dylib"

if [[ $force -eq 0 ]] && up_to_date "$out"; then
  echo "libstemaudio ($rid) is up to date"
  exit 0
fi

mkdir -p "$out_dir"
cc="${CC:-clang}"
cxx="${CXX:-clang++}"
# -O2: miniaudio is a large single header; -O3 costs compile time for nothing measurable here.
# -fvisibility=hidden: only the SA_API (sa_*) functions are exported.
# -mmacosx-version-min=14.0: the app's floor (process taps need 14.2; playback alone would run lower).
# stretch.cpp is C++17 over the vendored Signalsmith Stretch; the system's libc++ comes with macOS.
tmp="$out.tmp.$$"
objs="$(mktemp -d)"
trap 'rm -rf "$objs"' EXIT
"$cc" -std=c11 -O2 -fPIC -arch "$arch" -mmacosx-version-min=14.0 \
  -fvisibility=hidden -Wall -Wextra -Wno-unused-function -Wno-unused-parameter \
  -c -o "$objs/stemaudio.o" "$here/stemaudio.c"
"$cxx" -std=c++17 -O2 -fPIC -arch "$arch" -mmacosx-version-min=14.0 -fvisibility=hidden -I"$here/signalsmith" \
  -c -o "$objs/stretch.o" "$here/stretch.cpp"
"$cxx" -shared -arch "$arch" -mmacosx-version-min=14.0 \
  -install_name @rpath/libstemaudio.dylib \
  -o "$tmp" "$objs/stemaudio.o" "$objs/stretch.o" \
  -framework CoreFoundation -framework CoreAudio -framework AudioToolbox
mv -f "$tmp" "$out"
echo "built $out"
