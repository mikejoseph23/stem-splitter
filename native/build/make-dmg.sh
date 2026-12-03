#!/usr/bin/env bash
# Builds the laid-out, drag-to-install DMG from a signed (and, for a release, stapled) .app. package.sh calls it,
# then signs, notarizes and staples the DMG it writes; the layout is inside the image, so those bytes are final.
# Adapted from MikeDown's packages/desktop/deploy/make-dmg.sh (itself from LymeScribe's).
#
# The window: app icon on the left, an /Applications link on the right, the background from native/build/dmg/
# (graphite header, the arrow, the instruction line), no toolbar or status bar, a fixed size, 128 pt icons.
#
# Method: hdiutil plus one AppleScript pass in Finder (no create-dmg dependency). The layout (.DS_Store and
# .background/) is written into a read-write image, read back to confirm it stuck, then the image is converted to a
# compressed read-only one. The pass runs under a unique temporary volume name and the volume is renamed just before
# detaching, so Finder never confuses it with a same-named volume that is already mounted (an older release, say).
#
# Needs a logged-in GUI session, and the first run asks to let the terminal control Finder (System Settings >
# Privacy & Security > Automation). It cannot run headless or over a bare SSH session.
#
# The ".app" extension: Finder already treats an application's extension as hidden (its "extension hidden" reads true
# for the bundle in this window with nothing set), so a default Finder shows "Stem Splitter". A Finder set to "Show all
# filename extensions" shows ".app" on every app, Apple's own included (Calculator.app, Safari.app), and no per-item
# setting overrides that preference: there is no .DS_Store record for extension display, and setting the flag on the
# bundle writes com.apple.FinderInfo into it, which makes `codesign --verify --strict` fail. So nothing is set; the
# layout pass only reads Finder's value back and reports it.
#
# Usage: native/build/make-dmg.sh --app <App.app> --output <out.dmg> [--volname NAME]
#   --background <png>  1x art (600 x 400). A sibling <name>@2x.png is fused with it into a HiDPI TIFF so Finder
#                       reads it at the right point size. Default: native/build/dmg/background.png
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

APP=""; OUTPUT=""; VOLNAME=""; BACKGROUND="$here/dmg/background.png"
ICON_SIZE=128
WIN_W=600; WIN_H=400
APP_X=150; APP_Y=210     # must match the app slot in dmg/background.svg
APPS_X=450; APPS_Y=210   # must match the Applications slot in dmg/background.svg

while [[ $# -gt 0 ]]; do
  case "$1" in
    --app) APP="$2"; shift 2 ;;
    --output) OUTPUT="$2"; shift 2 ;;
    --volname) VOLNAME="$2"; shift 2 ;;
    --background) BACKGROUND="$2"; shift 2 ;;
    -h|--help) sed -n '2,/^set -euo/p' "$0" | sed '$d' | sed 's/^# \{0,1\}//'; exit 0 ;;
    *) echo "make-dmg: unknown option: $1 (see --help)" >&2; exit 2 ;;
  esac
done
[[ -n "$APP" && -d "$APP" ]] || { echo "make-dmg: --app must name an existing .app" >&2; exit 1; }
[[ -n "$OUTPUT" ]] || { echo "make-dmg: --output is required" >&2; exit 1; }
[[ -f "$BACKGROUND" ]] || { echo "make-dmg: background not found: $BACKGROUND" >&2; exit 1; }
APP_NAME="$(basename "$APP")"
[[ -n "$VOLNAME" ]] || VOLNAME="${APP_NAME%.app}"

# Finder's bounds include the title bar; add it so the whole 600 x 400 art shows below it.
TITLEBAR_H=28
WIN_LEFT=200; WIN_TOP=120
WIN_RIGHT=$((WIN_LEFT + WIN_W)); WIN_BOTTOM=$((WIN_TOP + WIN_H + TITLEBAR_H))
LAYOUT_NAME="$VOLNAME-layout-$$"

STAGING=""; RW_DMG=""; DEVICE=""
AS_ERR="$(mktemp -t make-dmg-aserr)"
cleanup() {
  rm -f "$AS_ERR"
  if [[ -n "$DEVICE" ]] && hdiutil info 2>/dev/null | grep -q "$DEVICE"; then
    hdiutil detach "$DEVICE" -quiet 2>/dev/null || hdiutil detach "$DEVICE" -force -quiet 2>/dev/null || true
  fi
  [[ -n "$RW_DMG" ]] && rm -f "$RW_DMG"
  [[ -n "$STAGING" ]] && rm -rf "$STAGING"
  return 0
}
trap cleanup EXIT

# ---- 1. Stage: the app, an /Applications link, the background ----
STAGING="$(mktemp -d -t make-dmg)"
ditto "$APP" "$STAGING/$APP_NAME"
ln -s /Applications "$STAGING/Applications"
mkdir "$STAGING/.background"
BG_AT2X="${BACKGROUND%.png}@2x.png"
if [[ "$BACKGROUND" != *@2x.png && -f "$BG_AT2X" ]]; then
  BG_NAME="background.tiff"
  tiffutil -cathidpicheck "$BACKGROUND" "$BG_AT2X" -out "$STAGING/.background/$BG_NAME" >/dev/null 2>&1
else
  BG_NAME="background.png"
  cp "$BACKGROUND" "$STAGING/.background/$BG_NAME"
fi

# ---- 2. A read-write image sized to the contents, plus slack ----
SIZE_MB=$(( $(du -sm "$STAGING" | cut -f1) + 40 ))
RW_DMG="$(mktemp -u -t make-dmg-rw).dmg"
hdiutil create -quiet -srcfolder "$STAGING" -volname "$LAYOUT_NAME" -fs HFS+ -fsargs "-c c=64,a=16,e=16" \
  -format UDRW -size "${SIZE_MB}m" "$RW_DMG"

# ---- 3. Mount it, hidden, without opening a window ----
ATTACH_OUT="$(hdiutil attach "$RW_DMG" -readwrite -noverify -noautoopen -nobrowse)"
DEVICE="$(grep -Eo '^/dev/disk[0-9]+' <<<"$ATTACH_OUT" | head -1)"
[[ -d "/Volumes/$LAYOUT_NAME" ]] || { echo "make-dmg: mount point /Volumes/$LAYOUT_NAME missing" >&2; exit 1; }
sleep 1

# ---- 4. Finder lays out the window; the close and reopen commits .DS_Store, then the positions are read back ----
LAYOUT_OK=false
for attempt in 1 2 3; do
  POS="$(osascript 2>"$AS_ERR" <<EOF || true
tell application "Finder"
    tell disk "$LAYOUT_NAME"
        open
        delay 0.5
        set current view of container window to icon view
        set toolbar visible of container window to false
        set statusbar visible of container window to false
        set the bounds of container window to {$WIN_LEFT, $WIN_TOP, $WIN_RIGHT, $WIN_BOTTOM}
        set theViewOptions to the icon view options of container window
        set arrangement of theViewOptions to not arranged
        set icon size of theViewOptions to $ICON_SIZE
        set text size of theViewOptions to 13
        set background picture of theViewOptions to file ".background:$BG_NAME"
        set position of item "$APP_NAME" of container window to {$APP_X, $APP_Y}
        set position of item "Applications" of container window to {$APPS_X, $APPS_Y}
        delay 0.5
        update without registering applications
        delay 0.5
        close
        open
        delay 0.5
        set p1 to position of item "$APP_NAME" of container window
        set p2 to position of item "Applications" of container window
        set hx to extension hidden of item "$APP_NAME" of container window
        close
        return (item 1 of p1 as text) & " " & (item 2 of p1 as text) & " " & (item 1 of p2 as text) & " " & (item 2 of p2 as text) & " " & (hx as text)
    end tell
end tell
EOF
)"
  read -r GOT_AX GOT_AY GOT_SX GOT_SY GOT_HX <<<"$POS" || true
  if [[ -n "${GOT_AX:-}" && -n "${GOT_SX:-}" ]] \
    && (( ${GOT_AX%.*} >= APP_X - 8 && ${GOT_AX%.*} <= APP_X + 8 )) \
    && (( ${GOT_SX%.*} >= APPS_X - 8 && ${GOT_SX%.*} <= APPS_X + 8 )); then
    LAYOUT_OK=true
    echo "make-dmg: layout verified, app at ($GOT_AX,$GOT_AY), Applications at ($GOT_SX,$GOT_SY)"
    if [[ "${GOT_HX:-}" == true ]]; then
      echo "make-dmg: Finder hides the .app extension in this window (unless the viewer's Finder shows all extensions)"
    else
      echo "make-dmg: warning: Finder reports the .app extension as shown ('${GOT_HX:-?}'); left as is (see the note above)" >&2
    fi
    break
  fi
  echo "make-dmg: layout attempt $attempt did not stick (got '$POS'), retrying" >&2
  [[ -s "$AS_ERR" ]] && echo "  AppleScript: $(tr '\n' ' ' < "$AS_ERR")" >&2
  sleep 2
done
if [[ "$LAYOUT_OK" != true ]]; then
  echo "make-dmg: the Finder layout failed after 3 attempts. It needs a logged-in GUI session and permission for" >&2
  echo "          this terminal to control Finder (System Settings > Privacy & Security > Automation)." >&2
  exit 1
fi

# The final volume name, after Finder has closed the window so it does not rewrite .DS_Store afterwards.
sleep 1
diskutil rename "/Volumes/$LAYOUT_NAME" "$VOLNAME" >/dev/null || { echo "make-dmg: could not rename the volume to '$VOLNAME'" >&2; exit 1; }
sync

# ---- 5. Detach, then convert to a compressed read-only image ----
hdiutil detach "$DEVICE" -quiet || { sleep 2; hdiutil detach "$DEVICE" -force -quiet; }
DEVICE=""
mkdir -p "$(dirname "$OUTPUT")"
rm -f "$OUTPUT"
hdiutil convert "$RW_DMG" -quiet -format ULMO -o "$OUTPUT"
echo "make-dmg: wrote $OUTPUT"
