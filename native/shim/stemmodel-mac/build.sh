#!/usr/bin/env bash
# Builds libstemmodel.dylib (Core ML over a C ABI, for StemSplitter.Engine.Native) into
# native/shim/stemmodel-mac/build/<rid>/ (gitignored). StemSplitter.Engine.Native copies it next to its assembly.
#
#   native/shim/stemmodel-mac/build.sh           # incremental: nothing happens when the library is up to date
#   native/shim/stemmodel-mac/build.sh --force   # rebuild anyway
#
# Apple Silicon and macOS only (Core ML; the model is a macOS 15 ML Program). Anywhere else it prints why and exits
# 0, so native/gate.sh can run it on every machine; the engine then reports Capability(false, reason). No admin
# rights, no install step. A built binary is never committed.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
force=0
[[ "${1:-}" == "--force" ]] && force=1

if [[ "$(uname -s)" != "Darwin" ]]; then
  echo "stemmodel-mac: skipped, Core ML exists only on macOS (the native engine is unavailable on this OS)"
  exit 0
fi
if [[ "$(uname -m)" != "arm64" ]]; then
  echo "stemmodel-mac: skipped, the Core ML engine needs Apple Silicon (this Mac is $(uname -m))"
  exit 0
fi
if ! command -v swiftc >/dev/null 2>&1; then
  echo "stemmodel-mac: skipped, swiftc was not found (install the Xcode command line tools to build the native engine)"
  exit 0
fi

rid=osx-arm64
out_dir="$here/build/$rid"
out="$out_dir/libstemmodel.dylib"
src="$here/StemModel.swift"

if [[ $force -eq 0 && -f "$out" && "$out" -nt "$src" && "$out" -nt "$here/build.sh" ]]; then
  echo "libstemmodel ($rid) is up to date"
  exit 0
fi

mkdir -p "$out_dir"
tmp="$out.tmp.$$"
# -target macos15.0: the model is an ML Program for macOS 15 (iOS 18 opset).
swiftc -O -emit-library -module-name StemModel -target arm64-apple-macos15.0 \
  -Xlinker -install_name -Xlinker @rpath/libstemmodel.dylib \
  -o "$tmp" "$src"
mv -f "$tmp" "$out"
echo "built $out"
