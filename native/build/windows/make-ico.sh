#!/usr/bin/env bash
# Rebuilds native/build/windows/installer/StemSplitter.ico (the Start menu shortcut's and Apps & features' icon) from
# the SVG masters in native/build/icon, the same sizes-to-master split as build-icns.sh. Needs rsvg-convert
# (brew install librsvg). The .ico is committed, like StemSplitter.icns.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
icons="$here/../icon"
out="$here/installer/StemSplitter.ico"
command -v rsvg-convert >/dev/null || { echo "rsvg-convert not found: brew install librsvg" >&2; exit 1; }
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
render() { rsvg-convert -w "$2" -h "$2" "$icons/$1" -o "$work/$2.png"; }
render StemSplitter-16.svg 16
for s in 24 32 48 64; do render StemSplitter-small.svg "$s"; done
for s in 128 256; do render StemSplitter.svg "$s"; done
python3 -I "$here/msi_support.py" ico "$out" "$work"/*.png
echo "wrote $out ($(stat -f%z "$out") bytes)"
