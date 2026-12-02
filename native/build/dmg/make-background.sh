#!/usr/bin/env bash
# Renders the DMG window background from background.svg: background.png (600 x 400) and background@2x.png
# (1200 x 800), both committed beside it. make-dmg.sh fuses the pair into a HiDPI TIFF.
# Needs rsvg-convert (brew install librsvg); text is Avenir Next, which ships with macOS.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
command -v rsvg-convert >/dev/null || { echo "rsvg-convert not found: brew install librsvg" >&2; exit 1; }
rsvg-convert -w 600 -h 400 "$here/background.svg" -o "$here/background.png"
rsvg-convert -w 1200 -h 800 "$here/background.svg" -o "$here/background@2x.png"
echo "wrote $here/background.png and background@2x.png"
