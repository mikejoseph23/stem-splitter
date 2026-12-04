#!/usr/bin/env bash
# Builds libstemaudio.so (linux-x64) from a Mac: copies the sources and build.sh to a Linux x64 machine, runs
# `build.sh linux-x64` there with that machine's C compiler, and copies the library back into
# native/src/StemSplitter.Platform/runtimes/linux-x64/native/ (gitignored; a built binary is never committed).
#
#   native/shim/stemaudio/build-linux.sh             # incremental: does nothing when the .so is newer than its sources
#   native/shim/stemaudio/build-linux.sh --force
#
# Which machine:
#
#   STEM_LINUX_BUILD_HOST    default michaeljoseph@192.168.50.39 (BEAST)
#   STEM_LINUX_BUILD_DISTRO  default Ubuntu: the host is Windows and the build runs in that WSL distro. Set it empty when
#                            the host is a Linux x64 machine itself.
#   STEM_LINUX_BUILD_DIR     default stem-audio-build-linux, a folder under that account's home (on Windows its
#                            %USERPROFILE%, which WSL sees under /mnt/c); holds only the sources and the output
#
# The box needs a C compiler (gcc or clang) and nothing else: no audio headers, no sudo, no install. On a Linux machine
# itself, run build.sh directly. The reference build is WSL Ubuntu 24.04 with gcc 13.3; the same compiler gives the same
# bytes (build.sh strips the build path and the build id).
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
platform="$(cd "$here/../../src/StemSplitter.Platform" && pwd)"
host="${STEM_LINUX_BUILD_HOST:-michaeljoseph@192.168.50.39}"
distro="${STEM_LINUX_BUILD_DISTRO-Ubuntu}"
dir="${STEM_LINUX_BUILD_DIR:-stem-audio-build-linux}"

force=""
for arg in "$@"; do
  case "$arg" in
    --force) force="--force" ;;
    *) echo "build-linux.sh: unknown argument '$arg'" >&2; exit 2 ;;
  esac
done

out_dir="$platform/runtimes/linux-x64/native"
out="$out_dir/libstemaudio.so"
if [[ -z "$force" && -f "$out" && "$out" -nt "$here/stemaudio.c" && "$out" -nt "$here/miniaudio.h" && "$out" -nt "$here/build.sh" && "$out" -nt "$here/stretch.cpp" && "$out" -nt "$here/signalsmith/signalsmith-stretch.h" ]]; then
  echo "libstemaudio (linux-x64) is up to date"
  exit 0
fi

# One build at a time on the shared machine: the work folder on it is fixed (build/lane-lock.sh; a lane that calls this
# already holds the lock).
source "$here/../../build/lane-lock.sh"
lane_lock "$host" "libstemaudio.so build" || exit $?

ssh_opts=(-o BatchMode=yes -o ConnectTimeout=15 -q)
if [[ -n "$distro" ]]; then
  # Windows host: SSH lands in cmd.exe, so every remote command is one line with no pipe or semicolon.
  wdir="${dir//\//\\}"
  ssh "${ssh_opts[@]}" "$host" "if not exist $wdir mkdir $wdir" >/dev/null
  scp -r "${ssh_opts[@]}" "$here/stemaudio.c" "$here/miniaudio.h" "$here/stretch.cpp" "$here/build.sh" "$here/signalsmith" "$host:${dir//\\//}/" >/dev/null
  # The same folder as WSL sees it (/mnt/c/Users/<user>/<dir>); cmd.exe expands %USERPROFILE%.
  linux_dir="$(ssh "${ssh_opts[@]}" "$host" "wsl -d $distro -e wslpath -u %USERPROFILE%\\$wdir" | tr -d '\r')"
  [[ "$linux_dir" == /* ]] || { echo "build-linux.sh: could not find $dir inside WSL ($linux_dir)" >&2; exit 1; }
  ssh "${ssh_opts[@]}" "$host" "wsl -d $distro --cd $linux_dir -e env STEM_AUDIO_OUT_DIR=$linux_dir/out bash ./build.sh linux-x64 --force"
else
  ssh "${ssh_opts[@]}" "$host" "mkdir -p '$dir'"
  scp -r "${ssh_opts[@]}" "$here/stemaudio.c" "$here/miniaudio.h" "$here/stretch.cpp" "$here/build.sh" "$here/signalsmith" "$host:$dir/" >/dev/null
  ssh "${ssh_opts[@]}" "$host" "cd '$dir' && STEM_AUDIO_OUT_DIR=\"\$PWD/out\" bash ./build.sh linux-x64 --force"
fi

mkdir -p "$out_dir"
tmp="$out.tmp.$$"
scp "${ssh_opts[@]}" "$host:${dir//\\//}/out/libstemaudio.so" "$tmp" >/dev/null
mv -f "$tmp" "$out"
echo "built $out"
