#!/usr/bin/env bash
# Builds libstemupdater.dylib (Sparkle 2 over a C ABI, for the app's updater) into
# native/shim/stemupdater-mac/build/<rid>/ (gitignored). The library links Sparkle.framework from
# native/build/fetch-sparkle.sh (pinned version and SHA-256; only the first run needs the network) and finds it at run
# time through the rpath @executable_path/../Frameworks, which is where the app bundle carries it.
#
#   native/shim/stemupdater-mac/build.sh                   # this Mac's architecture; incremental
#   native/shim/stemupdater-mac/build.sh osx-x64           # Intel, built on either kind of Mac (swiftc cross-compiles)
#   native/shim/stemupdater-mac/build.sh osx-arm64 --force # rebuild anyway
#
# Sparkle's framework is universal, so one fetch serves both RIDs. macOS only: anywhere else it prints why and exits 0,
# so native/gate.sh can run it on every machine; the updater then reports Capability(false, reason). No admin rights,
# no install step. A built binary, the framework and the tarball are never committed.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
native="$(cd "$here/../.." && pwd)"
force=0
rid=""
for arg in "$@"; do
  case "$arg" in
    --force) force=1 ;;
    *) rid="$arg" ;;
  esac
done

if [[ "$(uname -s)" != "Darwin" ]]; then
  echo "stemupdater-mac: skipped, Sparkle exists only on macOS (updates come another way on this OS)"
  exit 0
fi
if ! command -v swiftc >/dev/null 2>&1; then
  echo "stemupdater-mac: skipped, swiftc was not found (install the Xcode command line tools to build the updater)"
  exit 0
fi

if [[ -z "$rid" ]]; then
  case "$(uname -m)" in
    arm64)  rid=osx-arm64 ;;
    x86_64) rid=osx-x64 ;;
    *) echo "stemupdater-mac: unsupported machine $(uname -m)" >&2; exit 2 ;;
  esac
fi
case "$rid" in
  osx-arm64) arch=arm64 ;;
  osx-x64)   arch=x86_64 ;;
  *) echo "stemupdater-mac: unsupported RID '$rid' (osx-arm64 or osx-x64)" >&2; exit 2 ;;
esac

sparkle="$("$native/build/fetch-sparkle.sh")"
out_dir="$here/build/$rid"
out="$out_dir/libstemupdater.dylib"
src="$here/StemUpdater.swift"

if [[ $force -eq 0 && -f "$out" && "$out" -nt "$src" && "$out" -nt "$here/build.sh" && "$out" -nt "$sparkle/.sha256" ]]; then
  echo "libstemupdater ($rid) is up to date"
  exit 0
fi

mkdir -p "$out_dir"
tmp="$out.tmp.$$"
# 14.2: the app's floor (process taps), and the appcast's minimumSystemVersion.
swiftc -O -emit-library -module-name StemUpdater -target "$arch-apple-macos14.2" \
  -F "$sparkle" -framework Sparkle \
  -Xlinker -rpath -Xlinker @executable_path/../Frameworks \
  -Xlinker -install_name -Xlinker @rpath/libstemupdater.dylib \
  -o "$tmp" "$src"
mv -f "$tmp" "$out"
echo "built $out"
