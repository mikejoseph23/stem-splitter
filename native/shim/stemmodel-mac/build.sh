#!/usr/bin/env bash
# Builds libstemmodel.dylib (Core ML over a C ABI, for StemSplitter.Engine.Native) into
# native/shim/stemmodel-mac/build/<rid>/ (gitignored). StemSplitter.Engine.Native copies the one for the RID being built
# next to its assembly.
#
#   native/shim/stemmodel-mac/build.sh                   # this Mac's architecture; incremental
#   native/shim/stemmodel-mac/build.sh osx-x64           # Intel, built on either kind of Mac (swiftc cross-compiles)
#   native/shim/stemmodel-mac/build.sh osx-arm64 --force # rebuild anyway
#
# macOS only (Core ML). Both architectures target macOS 14.0: the macOS 15 model needs 15 at run time, the Sonoma
# model (exported with `scripts/export_native_model.py --macos 14`) runs on 14, and the manifest picks one per Mac.
# Anywhere else it prints why and exits 0, so native/gate.sh can run it on every machine; the engine then reports
# Capability(false, reason). No admin rights, no install step. A built binary is never committed.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
force=0
rid=""
for arg in "$@"; do
  case "$arg" in
    --force) force=1 ;;
    *) rid="$arg" ;;
  esac
done

if [[ "$(uname -s)" != "Darwin" ]]; then
  echo "stemmodel-mac: skipped, Core ML exists only on macOS (the native engine is unavailable on this OS)"
  exit 0
fi
if ! command -v swiftc >/dev/null 2>&1; then
  echo "stemmodel-mac: skipped, swiftc was not found (install the Xcode command line tools to build the native engine)"
  exit 0
fi

if [[ -z "$rid" ]]; then
  case "$(uname -m)" in
    arm64)  rid=osx-arm64 ;;
    x86_64) rid=osx-x64 ;;
    *) echo "stemmodel-mac: unsupported machine $(uname -m)" >&2; exit 2 ;;
  esac
fi
case "$rid" in
  osx-arm64) arch=arm64 ;;
  osx-x64)   arch=x86_64 ;;
  *) echo "stemmodel-mac: unsupported RID '$rid' (osx-arm64 or osx-x64)" >&2; exit 2 ;;
esac

out_dir="$here/build/$rid"
out="$out_dir/libstemmodel.dylib"
src="$here/StemModel.swift"

if [[ $force -eq 0 && -f "$out" && "$out" -nt "$src" && "$out" -nt "$here/build.sh" ]]; then
  echo "libstemmodel ($rid) is up to date"
  exit 0
fi

mkdir -p "$out_dir"
tmp="$out.tmp.$$"
swiftc -O -emit-library -module-name StemModel -target "$arch-apple-macos14.0" \
  -Xlinker -install_name -Xlinker @rpath/libstemmodel.dylib \
  -o "$tmp" "$src"
mv -f "$tmp" "$out"
echo "built $out"
