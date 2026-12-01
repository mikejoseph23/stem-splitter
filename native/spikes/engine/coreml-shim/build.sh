#!/bin/sh
# Builds libstemcoreml.dylib (route 3 shim) into native/spikes/engine/coreml-shim/build/.
set -eu
here=$(cd "$(dirname "$0")" && pwd)
mkdir -p "$here/build"
swiftc -O -emit-library -module-name StemCoreML -target arm64-apple-macos15.0 \
    -o "$here/build/libstemcoreml.dylib" "$here/StemCoreML.swift"
echo "built $here/build/libstemcoreml.dylib"
