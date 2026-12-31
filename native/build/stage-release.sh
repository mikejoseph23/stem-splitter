#!/usr/bin/env bash
# Stages the complete download folder in native/artifacts/release/upload/ (never a delta):
#   StemSplitter-<version>-arm64.dmg   the notarized, stapled Apple Silicon DMG
#   StemSplitter-<version>-x64.dmg     the notarized, stapled Intel DMG
#   StemSplitter-<version>-x64.msi     the signed Windows installer (per user), from native/build/windows/build-msi.sh
#   appcast-osx-arm64.xml              the Apple Silicon update feed: every earlier item plus this release's, newest first
#   appcast-osx-x64.xml                the Intel update feed, the same way
#   latest-win-x64.json                the Windows update feed: this release's MSI, its URL, SHA-256 and size
#   StemSplitter-<version>-x86_64.AppImage  the Linux download, from native/build/linux/build-appimage.sh
#   latest-linux-x64.json              the Linux update feed, signed by native/build/linux/make-feed.sh
#   index.html                         deploy/index.html with the version, file names, sizes and SHA-256s stamped in
#                                      (the default language, from deploy/i18n/en.json; see release_staging.py)
#   <lang>/index.html                  the same page in each further language in deploy/i18n/languages.json (or in
#                                      --languages)
#   screenshot.png, icon.png           deploy/screenshot.png and deploy/icon.png, unchanged (the page's images)
#   screenshot-live.png                deploy/screenshot-live.png: the app listening live, shown by every page
#   screenshot-<lang>.png              the app in each further rendered language (deploy/), shown by <lang>/index.html
#   demo-live.mp4                      deploy/demo-live.mp4: the short silent loop behind the Live tab, every page
#   demo-window.js, demo-window.css    deploy/demo-window.*: the working copy of the window behind the File tab, written by
#                                      scripts/build-web-demo.mjs. Staging stops when they are out of date.
#   guide/index.html, guide/*.png      deploy/guide/: the user guide (English) and the screenshots it shows, unchanged
#   web.config                         deploy/web.config, unchanged
#
# Appcasts (Sparkle): each DMG is signed with `sign_update --account stem-splitter` (the EdDSA key in the login
# keychain; it may ask to use it). The earlier items come from deploy/appcast-osx-<arch>.xml, the published feed as
# committed after the last real publish (pack-for-lymedeploy.sh copies it there); a first release starts a new feed.
# The new item: CFBundleVersion compared (always rising), the version shown, minimumSystemVersion, the versioned DMG
# as the enclosure with its length and sparkle:edSignature. The staged copy is written; deploy/ is never touched here.
#
# The MSI: the Authenticode signature cannot be verified on this Mac (no tool for it), so the check is build-msi.sh's
# record beside the MSI (<msi>.build.json, written only after BEAST found the signature Valid by the pinned publisher,
# ProductVersion <version>.<build> and a per-user package), tied to these bytes by SHA-256 and size, for this version,
# build and the public feed, and not NOT-SHIPPABLE. The MSI is taken as it is when this runs (it may have been rebuilt),
# never by a hash written down earlier. latest-win-x64.json is written in the shape the app reads (UpdateFeedItem;
# msi_support.py feed) and checked against the staged MSI.
#
# The AppImage: build-appimage.sh's record beside it (<appimage>.build.json, written only after the builder checked
# inside the image: both native libraries, no weights, no unresolved library), tied to these bytes by SHA-256 and size,
# for this version, build, the public Linux feed and the pinned update key, and not NOT-SHIPPABLE. Its feed is taken as
# make-feed.sh wrote it (signed with the stem-splitter key: nothing is signed here) and checked against the staged
# AppImage: public URL, size, SHA-256, version, build, and an edSignature that verifies under the pinned key.
#
# Then verifies the staged folder: exactly these files; each download link points at its staged file, and the sizes
# and SHA-256s on the page match its bytes; each appcast's newest item has the DMG's public URL, its size as the
# length, an EdDSA signature that verifies the DMG's bytes under the SUPublicEDKey the app inside it carries (Sparkle's
# own check), whose SUFeedURL is that feed. Refuses a DMG that is not signed, notarized and stapled, holds the wrong
# version or build, or the wrong architecture (so a --skip-notarize build can never be staged).
#
# Usage: native/build/stage-release.sh [--notes FILE] [--mac-published] [--win-published] [--dmg-dir DIR] [--msi FILE]
#                                      [--appimage FILE] [--linux-feed FILE] [--languages LIST]
#   --notes FILE      An HTML fragment shown as the release notes in Sparkle's update alert (both feeds). Optional.
#   --mac-published   Restage the Mac release that is already live, unchanged, beside a new Windows build or page:
#                     the DMGs as they are and the appcasts byte for byte from deploy/ (the published copies). Their
#                     newest item must already be this version and build, and its signature must verify the DMG under
#                     the pinned key. Nothing is signed (no keychain prompt, no Sparkle tools). Not with --notes.
#   --win-published   Restage the Windows release that is already live, unchanged: the MSI as it is (still checked
#                     against its record) and latest-win-x64.json byte for byte from deploy/ (the published copy, which
#                     pack-for-lymedeploy.sh keeps there), checked against the MSI. Nothing is rewritten.
#   --dmg-dir DIR     Where the DMGs are (default native/artifacts/release/).
#   --msi FILE        The Windows installer, with FILE.build.json beside it (default
#                     native/artifacts/release/windows/StemSplitter-<version>-x64.msi).
#   --appimage FILE   The Linux AppImage, with FILE.build.json beside it (default
#                     native/artifacts/release/linux/StemSplitter-<version>-x86_64.AppImage).
#   --linux-feed FILE Its signed feed (default native/artifacts/release/linux/latest-linux-x64.json, make-feed.sh's).
#   --languages LIST  Render only these page languages, e.g. en (comma-separated codes from deploy/i18n/languages.json,
#                     the default among them). Default: every language listed there. Pass the same list to
#                     pack-for-lymedeploy.sh.
# Version and build come from native/Directory.Build.props. Every release ships the two DMGs, the MSI and the AppImage.
# STEM_SPARKLE_TEST_KEY (a throwaway key file) signs instead of the keychain key, for a dry run (package.sh's notes).
# Without the real key and without a test key it stops and prints the one-time owner step.
# Nothing here contacts any server. Next: native/build/pack-for-lymedeploy.sh --dry-run
set -euo pipefail

source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/windows/windows-common.sh"
source "$BUILD_DIR/linux/linux-common.sh"
NOTES=""; MAC_PUBLISHED=0; WIN_PUBLISHED=0; DMG_DIR="$RELEASE_DIR"; MSI=""; APPIMAGE=""; LINUX_FEED_SRC=""; LANGUAGES=""
while [[ $# -gt 0 ]]; do
  case "$1" in
    -h|--help) usage "$0"; exit 0 ;;
    --notes) NOTES="$2"; [[ -f "$NOTES" ]] || die "--notes: $NOTES not found."; shift 2 ;;
    --mac-published) MAC_PUBLISHED=1; shift ;;
    --dmg-dir) DMG_DIR="$(cd "$2" && pwd)" || die "--dmg-dir: $2 is not a folder."; shift 2 ;;
    --msi) MSI="$2"; shift 2 ;;
    --win-published) WIN_PUBLISHED=1; shift ;;
    --appimage) APPIMAGE="$2"; shift 2 ;;
    --linux-feed) LINUX_FEED_SRC="$2"; shift 2 ;;
    --languages) LANGUAGES="$2"; shift 2 ;;
    *) echo "Unknown arg: $1 (see --help)" >&2; exit 2 ;;
  esac
done
[[ "$MAC_PUBLISHED" == 1 && -n "$NOTES" ]] && die "--notes changes the appcasts; --mac-published keeps them as published."

VERSION="$(app_version)"
BUILD="$(app_build)"
MSI="${MSI:-$WIN_RELEASE_DIR/$(msi_filename "$VERSION")}"
MSI_NAME="$(basename "$MSI")"
WIN_FEED="$(win_feed_filename)"
APPIMAGE="${APPIMAGE:-$LINUX_RELEASE_DIR/$(appimage_filename "$VERSION")}"
APPIMAGE_NAME="$(basename "$APPIMAGE")"
LINUX_FEED="$(linux_feed_filename)"
LINUX_FEED_SRC="${LINUX_FEED_SRC:-$LINUX_RELEASE_DIR/$LINUX_FEED}"
LANG_ARGS=(); [[ -n "$LANGUAGES" ]] && LANG_ARGS=(--languages "$LANGUAGES")

# ---- the update key: the keychain's stem-splitter key (pinned), or a throwaway test key ----
if [[ "$MAC_PUBLISHED" == 1 ]]; then
  using_test_key && die "--mac-published restages feeds signed with the pinned key; unset STEM_SPARKLE_TEST_KEY."
  SU_KEY="$(pinned_public_key)"
  [[ -n "$SU_KEY" ]] || die "no pinned update key (${SPARKLE_PUBLIC_KEY_FILE#"$REPO_ROOT/"}) to check the published feeds with."
elif using_test_key; then
  SIGN_UPDATE="$(sparkle_dir)/bin/sign_update"
  SU_KEY="$(release_public_key)" || die "could not read STEM_SPARKLE_TEST_KEY."
  SIGN_ARGS=(--ed-key-file "$STEM_SPARKLE_TEST_KEY")
else
  SIGN_UPDATE="$(sparkle_dir)/bin/sign_update"
  require_real_key
  SU_KEY="$(pinned_public_key)"
  SIGN_ARGS=(--account "$SPARKLE_ACCOUNT")
fi

[[ -f "$DEPLOY_DIR/index.html" ]] || die "deploy/index.html not found."
[[ -f "$DEPLOY_DIR/i18n/languages.json" ]] || die "deploy/i18n/languages.json not found (the page's languages)."
python3 -I "$STAGING_PY" check-i18n --i18n "$DEPLOY_DIR/i18n" --template "$DEPLOY_DIR/index.html" "${LANG_ARGS[@]+"${LANG_ARGS[@]}"}" \
  || die "the page's catalogs in deploy/i18n are not right (see above)."
[[ -f "$DEPLOY_DIR/web.config" ]] || die "deploy/web.config not found."
# The page's images and clips: icon.png, screenshot-live.png, one screenshot per rendered language (screenshot.png
# for English, screenshot-<lang>.png for the others), the Live tab's clip and the File tab's demo, all at the folder root.
IMAGES=()
while IFS= read -r img; do [[ -n "$img" ]] && IMAGES+=("$img"); done \
  < <(python3 -I "$STAGING_PY" images --i18n "$DEPLOY_DIR/i18n" "${LANG_ARGS[@]+"${LANG_ARGS[@]}"}")
[[ ${#IMAGES[@]} -gt 1 ]] || die "could not list the page's images (release_staging.py images)."
for img in "${IMAGES[@]}"; do [[ -f "$DEPLOY_DIR/$img" ]] || die "deploy/$img not found (the page shows it)."; done
command -v node >/dev/null || die "node not found (it checks that the page's demo is up to date)."
node "$REPO_ROOT/scripts/build-web-demo.mjs" --check || die "the page's demo cannot be staged (see above)."
# The user guide: deploy/guide/index.html and every picture it shows, staged as they are in guide/.
GUIDE=()
while IFS= read -r f; do [[ -n "$f" ]] && GUIDE+=("$f"); done < <(python3 -I "$STAGING_PY" guide --deploy "$DEPLOY_DIR")
[[ ${#GUIDE[@]} -ge 1 ]] || die "deploy/guide/index.html not found (the user guide the page and the app link)."
for f in "${GUIDE[@]}"; do [[ -f "$DEPLOY_DIR/$f" ]] || die "deploy/$f not found (the guide shows it)."; done

step "Staging $PRODUCT $VERSION (build $BUILD) into ${UPLOAD_DIR#"$REPO_ROOT/"}/"
[[ "$MAC_PUBLISHED" == 1 ]] && say "Mac: the published release, unchanged (DMGs from $DMG_DIR, appcasts from deploy/)"
[[ "$WIN_PUBLISHED" == 1 ]] && say "Windows: the published release, unchanged (the MSI as it is, $WIN_FEED from deploy/)"
[[ -n "$LANGUAGES" ]] && say "page languages: $LANGUAGES (of $(python3 -I -c 'import json,sys; print(", ".join(l["code"] for l in json.load(open(sys.argv[1], encoding="utf-8"))["languages"]))' "$DEPLOY_DIR/i18n/languages.json"))"

# ---- each DMG must be what package.sh promised ----
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
for rid in "${RIDS[@]}"; do
  f="$(dmg_filename "$VERSION" "$rid")"
  src="$DMG_DIR/$f"
  [[ -f "$src" ]] || die "$src not found. Run native/build/package.sh first."
  codesign --verify --strict "$src" || die "$f is not validly signed."
  xcrun stapler validate -q "$src" || die "$f has no valid stapled notarization ticket."
  spctl --assess --type open --context context:primary-signature "$src" 2>/dev/null || die "Gatekeeper rejects $f."
  mnt="$WORK/mnt-$rid"; mkdir -p "$mnt"
  hdiutil attach "$src" -readonly -nobrowse -noautoopen -mountpoint "$mnt" >/dev/null 2>&1
  cp "$mnt/$PRODUCT.app/Contents/Info.plist" "$WORK/$rid-Info.plist" 2>/dev/null || true
  got_arch="$(lipo -archs "$mnt/$PRODUCT.app/Contents/MacOS/$EXE" 2>/dev/null || true)"
  stapled_app=0; xcrun stapler validate -q "$mnt/$PRODUCT.app" && stapled_app=1
  hdiutil detach "$mnt" -quiet
  [[ -f "$WORK/$rid-Info.plist" ]] || die "no $PRODUCT.app/Contents/Info.plist inside $f."
  [[ "$stapled_app" == 1 ]] || die "the app inside $f carries no stapled ticket."
  [[ "$got_arch" == "$(lipo_arch "$rid")" ]] || die "the app inside $f is '$got_arch', expected $(lipo_arch "$rid")."
  v="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleShortVersionString' "$WORK/$rid-Info.plist")"
  b="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleVersion' "$WORK/$rid-Info.plist")"
  [[ "$v" == "$VERSION" && "$b" == "$BUILD" ]] || die "the app inside $f is $v ($b); Directory.Build.props says $VERSION ($BUILD)."
  feed="$(/usr/libexec/PlistBuddy -c 'Print :SUFeedURL' "$WORK/$rid-Info.plist" 2>/dev/null || true)"
  key="$(/usr/libexec/PlistBuddy -c 'Print :SUPublicEDKey' "$WORK/$rid-Info.plist" 2>/dev/null || true)"
  [[ "$feed" == "$(feed_url "$rid")" ]] || die "the app inside $f has SUFeedURL '$feed', expected $(feed_url "$rid")."
  [[ "$key" == "$SU_KEY" ]] || die "the app inside $f has SUPublicEDKey '$key', but this staging signs with $SU_KEY."
  say "$f: signed, notarized, stapled (DMG and app), $got_arch, $VERSION (build $BUILD), feed $(feed_filename "$rid")"
done

# ---- the MSI must be what build-msi.sh accepted ----
python3 -I "$STAGING_PY" check-msi "$MSI" --version "$VERSION" --build "$BUILD" --publisher "$WIN_PUBLISHER" \
  --feed-url "$(win_feed_url)" || die "$MSI_NAME cannot be staged (see above)."
[[ "$MSI_NAME" == "$(msi_filename "$VERSION")" ]] || die "$MSI_NAME is not named $(msi_filename "$VERSION")."
record_field() { python3 -I -c 'import json,sys; print(json.load(open(sys.argv[1], encoding="utf-8"))[sys.argv[2]])' "$MSI.build.json" "$1"; }
MSI_SHA="$(record_field sha256)"
say "$MSI_NAME: Authenticode Valid by $WIN_PUBLISHER, ProductVersion $VERSION.$BUILD, per user (checked on BEAST by build-msi.sh; its record matches these bytes), commit $(record_field commit | cut -c1-10), SHA-256 ${MSI_SHA:0:12}…"

# ---- the AppImage must be what build-appimage.sh packed and checked ----
LINUX_KEY="$(release_public_key)" || die "could not read the update key."
[[ -n "$LINUX_KEY" ]] || die "no pinned update key (${SPARKLE_PUBLIC_KEY_FILE#"$REPO_ROOT/"}) to check the Linux feed with."
python3 -I "$STAGING_PY" check-appimage "$APPIMAGE" --version "$VERSION" --build "$BUILD" --feed-url "$(linux_feed_url)" \
  --public-key "$LINUX_KEY" || die "$APPIMAGE_NAME cannot be staged (see above)."
[[ "$APPIMAGE_NAME" == "$(appimage_filename "$VERSION")" ]] || die "$APPIMAGE_NAME is not named $(appimage_filename "$VERSION")."
[[ -f "$LINUX_FEED_SRC" ]] || die "$LINUX_FEED_SRC not found. Sign the AppImage and write its feed: native/build/linux/make-feed.sh $APPIMAGE"
appimage_field() { python3 -I -c 'import json,sys; print(json.load(open(sys.argv[1], encoding="utf-8"))[sys.argv[2]])' "$APPIMAGE.build.json" "$1"; }
APPIMAGE_SHA="$(appimage_field sha256)"
say "$APPIMAGE_NAME: $VERSION (build $BUILD), feed $(linux_feed_url), update key pinned, packed and checked by build-appimage.sh (its record matches these bytes), commit $(appimage_field commit | cut -c1-10), SHA-256 ${APPIMAGE_SHA:0:12}…"

# ---- stage ----
rm -rf "$UPLOAD_DIR"
mkdir -p "$UPLOAD_DIR"
for rid in "${RIDS[@]}"; do cp "$DMG_DIR/$(dmg_filename "$VERSION" "$rid")" "$UPLOAD_DIR/"; done
cp "$MSI" "$UPLOAD_DIR/$MSI_NAME"
chmod 644 "$UPLOAD_DIR/$MSI_NAME"
cp "$APPIMAGE" "$UPLOAD_DIR/$APPIMAGE_NAME"
chmod 644 "$UPLOAD_DIR/$APPIMAGE_NAME"   # a download; the user's chmod +x makes it runnable
cp "$DEPLOY_DIR/web.config" "$UPLOAD_DIR/web.config"
for img in "${IMAGES[@]}"; do cp "$DEPLOY_DIR/$img" "$UPLOAD_DIR/$img"; done
mkdir -p "$UPLOAD_DIR/guide"
for f in "${GUIDE[@]}"; do cp "$DEPLOY_DIR/$f" "$UPLOAD_DIR/$f"; done
# The copy must be the bytes the record vouches for (the source may be rebuilt while this runs).
[[ "$(sha256_of "$UPLOAD_DIR/$MSI_NAME")" == "$MSI_SHA" ]] \
  || die "the staged $MSI_NAME differs from the one its record vouches for (rebuilt while staging?). Run again."
[[ "$(sha256_of "$UPLOAD_DIR/$APPIMAGE_NAME")" == "$APPIMAGE_SHA" ]] \
  || die "the staged $APPIMAGE_NAME differs from the one its record vouches for (rebuilt while staging?). Run again."

# ---- appcasts ----
for rid in "${RIDS[@]}"; do
  f="$(dmg_filename "$VERSION" "$rid")"; dmg="$UPLOAD_DIR/$f"
  feed_name="$(feed_filename "$rid")"; feed="$UPLOAD_DIR/$feed_name"
  if [[ "$MAC_PUBLISHED" == 1 ]]; then
    # The published feed, byte for byte: its newest item is already this DMG.
    [[ -f "$DEPLOY_DIR/$feed_name" ]] || die "deploy/$feed_name not found: nothing is published for --mac-published to keep."
    cp "$DEPLOY_DIR/$feed_name" "$feed"
    python3 -I "$APPCAST_PY" check --feed "$feed" --dmg "$dmg" --url "$PUBLIC_BASE_URL$f" --public-key "$SU_KEY" \
      --version "$VERSION" --build "$BUILD" --min-macos "$MIN_MACOS" \
      || die "deploy/$feed_name's newest item is not $f (build $BUILD) under the pinned key; --mac-published needs the published release."
    say "$feed_name: deploy/$feed_name unchanged ($(grep -c '<item>' "$feed") item(s)); newest is $f, length and signature verified"
    continue
  fi
  # Sign each staged DMG, add its item to the feed, check the item against the DMG.
  sig="$("$SIGN_UPDATE" "${SIGN_ARGS[@]}" -p "$dmg")" || die "sign_update could not sign $f$(using_test_key || echo " with the keychain key (account $SPARKLE_ACCOUNT); was the keychain prompt declined?")."
  [[ -n "$sig" ]] || die "sign_update printed no signature for $f."
  if [[ -f "$DEPLOY_DIR/$feed_name" ]]; then
    cp "$DEPLOY_DIR/$feed_name" "$feed"
    earlier="$(grep -c '<item>' "$feed" || true) earlier item(s) from deploy/$feed_name"
  else
    earlier="a new feed (no deploy/$feed_name yet)"
  fi
  write_args=(write --feed "$feed" --version "$VERSION" --build "$BUILD" --url "$PUBLIC_BASE_URL$f"
              --length "$(size_of "$dmg")" --signature "$sig" --min-macos "$MIN_MACOS" --title "$PRODUCT" --link "$PUBLIC_BASE_URL")
  [[ -n "$NOTES" ]] && write_args+=(--notes "$NOTES")
  python3 -I "$APPCAST_PY" "${write_args[@]}" || die "could not write $feed_name."
  python3 -I "$APPCAST_PY" check --feed "$feed" --dmg "$dmg" --url "$PUBLIC_BASE_URL$f" --public-key "$SU_KEY" \
    --version "$VERSION" --build "$BUILD" --signature "$sig" --min-macos "$MIN_MACOS" \
    || die "$feed_name does not match $f (see above)."
  say "$feed_name: $earlier + build $BUILD; URL, length $(size_of "$dmg"), signature checked against $f and the app's key"
done

# ---- the Windows feed ----
if [[ "$WIN_PUBLISHED" == 1 ]]; then
  # The published feed, byte for byte: it already names this MSI.
  [[ -f "$DEPLOY_DIR/$WIN_FEED" ]] || die "deploy/$WIN_FEED not found: nothing is published for --win-published to keep."
  cp "$DEPLOY_DIR/$WIN_FEED" "$UPLOAD_DIR/$WIN_FEED"
  python3 -I "$STAGING_PY" check-win-feed "$UPLOAD_DIR/$WIN_FEED" --msi "$UPLOAD_DIR/$MSI_NAME" --base-url "$PUBLIC_BASE_URL" \
    --version "$VERSION" --build "$BUILD" || die "deploy/$WIN_FEED does not name $MSI_NAME (build $BUILD); --win-published needs the published release."
  say "$WIN_FEED: deploy/$WIN_FEED unchanged; names $MSI_NAME, size and SHA-256 checked"
else
  python3 -I "$STAGING_PY" win-feed "$UPLOAD_DIR/$WIN_FEED" --msi "$UPLOAD_DIR/$MSI_NAME" --base-url "$PUBLIC_BASE_URL" \
    --version "$VERSION" --build "$BUILD" --minimum-os "$MIN_WINDOWS" || die "could not write $WIN_FEED."
  python3 -I "$STAGING_PY" check-win-feed "$UPLOAD_DIR/$WIN_FEED" --msi "$UPLOAD_DIR/$MSI_NAME" --base-url "$PUBLIC_BASE_URL" \
    --version "$VERSION" --build "$BUILD" || die "$WIN_FEED does not match $MSI_NAME (see above)."
  say "$WIN_FEED: $VERSION (build $BUILD), $PUBLIC_BASE_URL$MSI_NAME, size $(size_of "$UPLOAD_DIR/$MSI_NAME"), SHA-256 checked, Windows $MIN_WINDOWS or later"
fi

# ---- the Linux feed (signed by make-feed.sh; taken as it is) ----
cp "$LINUX_FEED_SRC" "$UPLOAD_DIR/$LINUX_FEED"
chmod 644 "$UPLOAD_DIR/$LINUX_FEED"
python3 -I "$STAGING_PY" check-linux-feed "$UPLOAD_DIR/$LINUX_FEED" --appimage "$UPLOAD_DIR/$APPIMAGE_NAME" --base-url "$PUBLIC_BASE_URL" \
  --version "$VERSION" --build "$BUILD" --public-key "$LINUX_KEY" \
  || die "$LINUX_FEED does not match $APPIMAGE_NAME under the update key; run native/build/linux/make-feed.sh $APPIMAGE again."
say "$LINUX_FEED: $VERSION (build $BUILD), $PUBLIC_BASE_URL$APPIMAGE_NAME, size $(size_of "$UPLOAD_DIR/$APPIMAGE_NAME"), SHA-256 and Ed25519 signature checked under $LINUX_KEY"

# ---- the page ----
DOWNLOADS=(--download "arm64=$(dmg_filename "$VERSION" osx-arm64)" --download "x64=$(dmg_filename "$VERSION" osx-x64)"
           --download "win-x64=$MSI_NAME" --download "linux-x64=$APPIMAGE_NAME")
python3 -I "$STAGING_PY" stamp-page "$DEPLOY_DIR/index.html" "$UPLOAD_DIR/index.html" --upload "$UPLOAD_DIR" \
  --i18n "$DEPLOY_DIR/i18n" --base-url "$PUBLIC_BASE_URL" "${LANG_ARGS[@]+"${LANG_ARGS[@]}"}" \
  --version "$VERSION" --build "$BUILD" --min-macos "$MIN_MACOS" "${DOWNLOADS[@]}" || die "could not stamp index.html."

# ---- verify the staged folder ----
FEEDS=(--feed "$(feed_filename osx-arm64)" --feed "$(feed_filename osx-x64)" --feed "$WIN_FEED" --feed "$LINUX_FEED")
python3 -I "$STAGING_PY" check-staged "$UPLOAD_DIR" --version "$VERSION" "${DOWNLOADS[@]}" "${FEEDS[@]}" --i18n "$DEPLOY_DIR/i18n" \
  "${LANG_ARGS[@]+"${LANG_ARGS[@]}"}" \
  || die "the staged folder is not right (see above)."
say "page: each download's link, size and SHA-256 match its file; images, clip and demo present; the guide and its pictures present; web.config comment-free, no mimeMap"

step "Staged"
(cd "$UPLOAD_DIR" && find . -type f ! -name .DS_Store | sed 's|^\./||' | sort | while read -r f; do printf "  %-40s %s bytes\n" "$f" "$(size_of "$f")"; done)
say "Next: native/build/pack-for-lymedeploy.sh --dry-run${LANGUAGES:+ --languages $LANGUAGES}"
