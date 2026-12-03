#!/usr/bin/env bash
# Signs an AppImage and writes the Linux update feed for it, latest-linux-x64.json, then checks the feed against the file
# and the key: what the app checks before it installs an update (size, SHA-256, Ed25519 signature). Local only.
#
#   native/build/linux/make-feed.sh APPIMAGE [--url URL] [--version V] [--build N] [--notes URL] [--out FILE]
#
#   --url      where the AppImage will be served (default: the public folder plus the file's name)
#   --version  default: the version in the AppImage's .build.json record (build-appimage.sh), else Directory.Build.props
#   --build    default: as --version
#   --notes    the release notes page (optional)
#   --out      default: native/artifacts/release/linux/latest-linux-x64.json
#
# The signature is Sparkle's EdDSA, made with the same key as the Mac appcasts: sign_update --account stem-splitter -p,
# which asks the login keychain (the owner clicks "Always Allow" once). With STEM_SPARKLE_TEST_KEY set to a THROWAWAY key
# file, that key signs instead, and pack-for-lymedeploy.sh must refuse the result (L4). No private key is ever printed.
set -euo pipefail

source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/linux-common.sh"

[[ $# -ge 1 && "$1" != -* ]] || { usage "$0"; exit 2; }
APPIMAGE="$1"; shift
URL=""; VERSION=""; BUILD=""; NOTES=""; OUT="$LINUX_RELEASE_DIR/$(linux_feed_filename)"
while [[ $# -gt 0 ]]; do
  case "$1" in
    --url) URL="$2"; shift 2 ;;
    --version) VERSION="$2"; shift 2 ;;
    --build) BUILD="$2"; shift 2 ;;
    --notes) NOTES="$2"; shift 2 ;;
    --out) OUT="$2"; shift 2 ;;
    -h|--help) usage "$0"; exit 0 ;;
    *) echo "Unknown arg: $1 (see --help)" >&2; exit 2 ;;
  esac
done
[[ -f "$APPIMAGE" ]] || die "$APPIMAGE is not a file."
record="$APPIMAGE.build.json"
from_record() { [[ -f "$record" ]] && python3 -I -c 'import json,sys; print(json.load(open(sys.argv[1]))[sys.argv[2]])' "$record" "$1"; }
VERSION="${VERSION:-$(from_record version || app_version)}"
BUILD="${BUILD:-$(from_record build || app_build)}"
URL="${URL:-${PUBLIC_BASE_URL}$(basename "$APPIMAGE")}"

if using_test_key; then
  SIG="$(python3 -I "$APPIMAGE_SUPPORT" sign --key-file "$STEM_SPARKLE_TEST_KEY" "$APPIMAGE")"
else
  require_real_key
  SIG="$("$(sparkle_dir)/bin/sign_update" --account "$SPARKLE_ACCOUNT" -p "$APPIMAGE" | tr -d ' \n\r')"
fi
KEY="$(release_public_key)"
notes_args=(); [[ -n "$NOTES" ]] && notes_args=(--notes "$NOTES")
python3 -I "$APPIMAGE_SUPPORT" feed "$OUT" --appimage "$APPIMAGE" --url "$URL" --version "$VERSION" --build "$BUILD" \
  --signature "$SIG" "${notes_args[@]+"${notes_args[@]}"}"
python3 -I "$APPIMAGE_SUPPORT" check-feed "$OUT" --appimage "$APPIMAGE" --public-key "$KEY" --url "$URL" --version "$VERSION" --build "$BUILD"
say "feed: $OUT (version $VERSION, build $BUILD, signed$(using_test_key && echo " with the THROWAWAY test key"))"
