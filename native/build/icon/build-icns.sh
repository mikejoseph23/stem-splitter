#!/usr/bin/env bash
# Rebuilds native/build/StemSplitter.icns from the SVG masters in this folder.
# Needs rsvg-convert (brew install librsvg) and iconutil (ships with macOS).
#   16 px        StemSplitter-16.svg     (pixel-drawn)
#   32 to 64 px  StemSplitter-small.svg  (heavier strokes, no glow)
#   128 px up    StemSplitter.svg        (the master)
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
out="$here/../StemSplitter.icns"
command -v rsvg-convert >/dev/null || { echo "rsvg-convert not found: brew install librsvg" >&2; exit 1; }

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
set_dir="$work/StemSplitter.iconset"
mkdir "$set_dir"

render() { rsvg-convert -w "$2" -h "$2" "$here/$1" -o "$set_dir/$3"; }
render StemSplitter-16.svg     16   icon_16x16.png
render StemSplitter-small.svg  32   icon_16x16@2x.png
render StemSplitter-small.svg  32   icon_32x32.png
render StemSplitter-small.svg  64   icon_32x32@2x.png
for s in 128 256 512; do
  render StemSplitter.svg "$s"         "icon_${s}x${s}.png"
  render StemSplitter.svg "$((s * 2))" "icon_${s}x${s}@2x.png"
done

iconutil -c icns "$set_dir" -o "$out"
echo "wrote $out"
