#!/usr/bin/env bash
# Builds libstemcapture (macOS process taps) into native/src/StemSplitter.Platform/runtimes/osx-arm64/native/ (gitignored),
# and the small tap inspector `tapctl` into native/artifacts/stemcapture/ (also gitignored).
#
#   native/shim/stemcapture-mac/build.sh
#   native/shim/stemcapture-mac/build.sh --force     # rebuild even when the library is newer than its sources
#
# Incremental: nothing happens when the library is newer than its source and this script, so native/gate.sh can call it on
# every run. No admin rights, no install step. Needs the Xcode command line tools (clang). macOS 14.2 is the first release
# with process taps; the product's own floor is higher. Other platforms have no capture shim (see StemSplitter.Platform).
#
# `tapctl list` shows PUBLIC taps (this library makes private ones, which no other process can see and which vanish with
# their creator); `tapctl reap [prefix]` destroys public taps whose name starts with the prefix. The hardware tests run
# `tapctl list` after every run, and the owner can run it if a Mac ever sounds silent.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
native="$(cd "$here/../.." && pwd)"
force=0
for arg in "$@"; do [[ "$arg" == "--force" ]] && force=1; done

if [[ "$(uname -s)" != "Darwin" ]]; then
  echo "stemcapture-mac: macOS only; nothing to build on $(uname -s)"
  exit 0
fi
case "$(uname -m)" in
  arm64)  rid=osx-arm64; arch=arm64 ;;
  x86_64) rid=osx-x64;   arch=x86_64 ;;
  *) echo "stemcapture-mac: unsupported machine $(uname -m)" >&2; exit 2 ;;
esac

out_dir="$native/src/StemSplitter.Platform/runtimes/$rid/native"
out="$out_dir/libstemcapture.dylib"
tools="$native/artifacts/stemcapture"
tapctl="$tools/tapctl"
spike_tapctl="$native/spikes/capture/probe/tapctl.m"

if [[ $force -eq 0 && -f "$out" && "$out" -nt "$here/StemCapture.m" && "$out" -nt "$here/build.sh" && -x "$tapctl" ]]; then
  echo "libstemcapture ($rid) is up to date"
  exit 0
fi

mkdir -p "$out_dir" "$tools"
cc="${CC:-clang}"
tmp="$out.tmp.$$"
"$cc" -fobjc-arc -O2 -shared -arch "$arch" -mmacosx-version-min=14.2 -fvisibility=hidden -Wall -Wextra -Wno-unused-parameter \
  -install_name @rpath/libstemcapture.dylib -o "$tmp" "$here/StemCapture.m" \
  -framework Foundation -framework CoreAudio -framework AudioToolbox -framework AVFoundation
mv -f "$tmp" "$out"
echo "built $out"

if [[ -f "$spike_tapctl" ]]; then
  "$cc" -fobjc-arc -O2 -arch "$arch" -mmacosx-version-min=14.2 -Wall -o "$tapctl" "$spike_tapctl" \
    -framework Foundation -framework CoreAudio
  echo "built $tapctl"
fi
