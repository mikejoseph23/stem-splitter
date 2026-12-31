#!/usr/bin/env bash
# Post-publish check of what the internet sees for one release. Read-only: it only fetches. Run it after every publish
# (pack-for-lymedeploy.sh runs it after a deploy).
#
#   native/build/verify-published.sh <version> [--upload DIR] [--base-url URL] [--no-apex]
#
# Through the www form (redirects followed, cache-busted) it checks:
#   - the page answers 200 and is byte-identical to the staged index.html, and so does each language's page
#     (<lang>/, from the staged <lang>/index.html); each served page also says its own language (<html lang>), carries
#     the hreflang links and the switcher for every staged language, and links each installer with the staged file's
#     size and SHA-256 (release_staging.py check-page);
#   - the page's images (icon.png, screenshot.png and each language's screenshot-<lang>.png) answer 200 with the
#     staged bytes, and its clip (demo-live.mp4) too, served as video/mp4 (IIS's own mapping);
#   - the File tab's demo (demo-window.js, demo-window.css) answers 200 with the staged bytes at the address the page uses
#     (?v=<version>), as a script and a style sheet;
#   - the user guide (guide/) answers 200 with the staged guide/index.html, and each of its pictures with the staged
#     bytes;
#   - each installer (the arm64 and x64 DMGs, the x64 MSI, the x86_64 AppImage) answers 200 with a Content-Length equal
#     to the staged size,
#     and the downloaded bytes have the staged SHA-256;
#   - each update feed (appcast-osx-arm64.xml, appcast-osx-x64.xml) answers 200, is byte-identical to the staged feed,
#     and its newest item names that architecture's DMG at the public URL, with the staged DMG's size as its length and
#     an EdDSA signature that verifies the staged DMG under the update key (the pinned key, or STEM_SPARKLE_TEST_KEY's
#     for a local test). A feed that is not there (404: the site predates the updater, or the feeds were not
#     published) fails with that said plainly;
#   - the Windows feed (latest-win-x64.json) answers 200, is byte-identical to the staged feed, and names the MSI at its
#     public URL with the staged MSI's size and SHA-256, this version and build (a 404 is said plainly, as above);
#   - the Linux feed (latest-linux-x64.json) the same way for the AppImage, and its edSignature verifies the staged
#     AppImage under the update key (what the app checks before it replaces itself).
# Then the apex form (iadev.net 301s to www) must serve the same page. Exits non-zero on any failure.
#
# --upload DIR   staged folder to compare with (default: native/artifacts/release/upload)
# --base-url URL public folder URL (default: from release-common.sh); for a test against a local server. The apex check
#                is skipped then. The feed items always name the public URL, so they are compared with that.
set -euo pipefail

source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/windows/windows-common.sh"   # release-common.sh plus the Windows names
source "$BUILD_DIR/linux/linux-common.sh"                                          # and the Linux names

case "${1:-}" in
  -h|--help) usage "$0"; exit 0 ;;
  ""|-*) echo "usage: verify-published.sh <version> [--upload DIR] [--base-url URL] [--no-apex]" >&2; exit 2 ;;
esac
VERSION="$1"; shift
UPLOAD="$UPLOAD_DIR"; BASE="$PUBLIC_BASE_URL"; APEX="$APEX_BASE_URL"; DO_APEX=1
while [[ $# -gt 0 ]]; do
  case "$1" in
    --upload) UPLOAD="$2"; shift 2 ;;
    --base-url) BASE="$2"; DO_APEX=0; shift 2 ;;
    --no-apex) DO_APEX=0; shift ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done
BASE="${BASE%/}/"; APEX="${APEX%/}/"

STAGED_PAGE="$UPLOAD/index.html"
[[ -f "$STAGED_PAGE" ]] || die "staged index.html not found in $UPLOAD."

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT
FAILS=0
bad() { echo "  FAIL  $*" >&2; FAILS=$((FAILS + 1)); }
ok()  { echo "  ok    $*"; }
CB="cb=$(date +%s)"
CURL=(curl -sS -L --max-time 300 -A "StemSplitter-verify/1")

step "Verifying $PRODUCT $VERSION at $BASE"

MSI_FILE="$(msi_filename "$VERSION")"; WIN_FEED="$(win_feed_filename)"
APPIMAGE_FILE="$(appimage_filename "$VERSION")"; LINUX_FEED="$(linux_feed_filename)"
PAGE_DOWNLOADS=(--download "arm64=$(dmg_filename "$VERSION" osx-arm64)" --download "x64=$(dmg_filename "$VERSION" osx-x64)"
                --download "win-x64=$MSI_FILE" --download "linux-x64=$APPIMAGE_FILE")

check_page() { # <label> <url> [<staged page> [<language folder>]]
  local code out want="${3:-$STAGED_PAGE}" path="${4:-}"
  code="$("${CURL[@]}" -o "$TMP/page.html" -w '%{http_code}' "$2?$CB" 2>"$TMP/err" || true)"
  if [[ "$code" != 200 ]]; then bad "$1 page: HTTP $code $(cat "$TMP/err")"; return; fi
  if [[ "$(sha256_of "$TMP/page.html")" == "$(sha256_of "$want")" ]]; then ok "$1 page: 200, identical to the staged ${want#"$UPLOAD/"}"
  else bad "$1 page: 200 but differs from the staged ${want#"$UPLOAD/"} (stale edge cache or an old release?)"; fi
  # What the served page says, read on its own: its language, the hreflang set and switcher for every staged language,
  # and each download link with the staged file's size and SHA-256.
  if out="$(python3 -I "$STAGING_PY" check-page "$TMP/page.html" --upload "$UPLOAD" --path "$path" --version "$VERSION" \
              "${PAGE_DOWNLOADS[@]}" --i18n "$DEPLOY_DIR/i18n" 2>&1)"; then
    ok "$1 page: lang $(sed -n 's/.*<html[^>]* lang="\([^"]*\)".*/\1/p' "$TMP/page.html" | head -1), hreflang links and downloads match the staged files"
  else
    bad "$1 page: $(tr '\n' ' ' <<<"$out")"
  fi
}
check_page www "$BASE"
# The page in each further language (deploy/i18n/languages.json): <lang>/index.html in the staged folder.
for lang_page in "$UPLOAD"/*/index.html; do
  [[ -f "$lang_page" ]] || continue
  lang_dir="$(basename "$(dirname "$lang_page")")"
  [[ "$lang_dir" == guide ]] && continue   # the user guide, checked below: it is not a language's page
  check_page "www $lang_dir/" "$BASE$lang_dir/" "$lang_page" "$lang_dir"
done

# icon.png and every staged screenshot (screenshot.png, and screenshot-<lang>.png for each further language).
IMGS=(icon.png); for img in "$UPLOAD"/screenshot*.png; do [[ -f "$img" ]] && IMGS+=("$(basename "$img")"); done
[[ -f "$UPLOAD/screenshot.png" ]] || IMGS+=(screenshot.png)
for img in "${IMGS[@]}"; do
  if [[ ! -f "$UPLOAD/$img" ]]; then bad "staged $img not found in $UPLOAD"; continue; fi
  code="$("${CURL[@]}" -o "$TMP/img.bin" -w '%{http_code}' "$BASE$img?$CB" 2>"$TMP/err" || true)"
  if [[ "$code" != 200 ]]; then bad "$img: HTTP $code $(cat "$TMP/err")"
  elif [[ "$(sha256_of "$TMP/img.bin")" == "$(sha256_of "$UPLOAD/$img")" ]]; then ok "$img: 200, identical to the staged file"
  else bad "$img: 200 but differs from the staged file (stale edge cache?)"; fi
done

# The clip behind the Live tab and the demo behind the File tab: the staged bytes, under a type a browser accepts. The
# demo is asked for as the page does, by its version, so a stale copy at the edge shows here.
for want in "demo-live.mp4 video/mp4" "demo-window.js javascript" "demo-window.css text/css"; do
  clip="${want% *}"; kind="${want#* }"
  if [[ ! -f "$UPLOAD/$clip" ]]; then bad "staged $clip not found in $UPLOAD"; continue; fi
  query="$CB"; [[ "$clip" == *.mp4 ]] || query="v=$(sha256_of "$UPLOAD/$clip" | cut -c1-12)"
  out="$("${CURL[@]}" -o "$TMP/clip.bin" -w '%{http_code} %{content_type}' "$BASE$clip?$query" 2>"$TMP/err" || true)"
  code="${out%% *}"; type="${out#* }"
  if [[ "$code" != 200 ]]; then bad "$clip: HTTP $code $(cat "$TMP/err")"
  elif [[ "$type" != *"$kind"* ]]; then bad "$clip: served as '$type', not $kind"
  elif [[ "$(sha256_of "$TMP/clip.bin")" == "$(sha256_of "$UPLOAD/$clip")" ]]; then ok "$clip: 200, $type, identical to the staged file"
  else bad "$clip: 200 but differs from the staged file (stale edge cache?)"; fi
done

# The user guide: its page and every staged picture beside it, byte for byte.
if [[ ! -f "$UPLOAD/guide/index.html" ]]; then bad "staged guide/index.html not found in $UPLOAD"
else
  code="$("${CURL[@]}" -o "$TMP/guide.html" -w '%{http_code}' "${BASE}guide/?$CB" 2>"$TMP/err" || true)"
  if [[ "$code" != 200 ]]; then bad "guide page: HTTP $code $(cat "$TMP/err")"
  elif [[ "$(sha256_of "$TMP/guide.html")" == "$(sha256_of "$UPLOAD/guide/index.html")" ]]; then ok "guide page: 200, identical to the staged guide/index.html"
  else bad "guide page: 200 but differs from the staged guide/index.html (stale edge cache?)"; fi
  for img in "$UPLOAD"/guide/*.png; do
    [[ -f "$img" ]] || continue
    name="guide/$(basename "$img")"
    code="$("${CURL[@]}" -o "$TMP/img.bin" -w '%{http_code}' "$BASE$name?$CB" 2>"$TMP/err" || true)"
    if [[ "$code" != 200 ]]; then bad "$name: HTTP $code $(cat "$TMP/err")"
    elif [[ "$(sha256_of "$TMP/img.bin")" == "$(sha256_of "$img")" ]]; then ok "$name: 200, identical to the staged file"
    else bad "$name: 200 but differs from the staged file (stale edge cache?)"; fi
  done
fi

INSTALLERS=()
for rid in "${RIDS[@]}"; do INSTALLERS+=("$(dmg_filename "$VERSION" "$rid")"); done
INSTALLERS+=("$MSI_FILE" "$APPIMAGE_FILE")
for f in "${INSTALLERS[@]}"; do
  [[ -f "$UPLOAD/$f" ]] || { bad "staged $f not found in $UPLOAD"; continue; }
  want_size="$(size_of "$UPLOAD/$f")"; want_sha="$(sha256_of "$UPLOAD/$f")"
  head_out="$("${CURL[@]}" -I "$BASE$f?$CB" 2>"$TMP/err" || true)"
  head_code="$(grep -E '^HTTP/' <<<"$head_out" | tail -1 | awk '{print $2}')"
  head_len="$(grep -i '^content-length:' <<<"$head_out" | tail -1 | tr -d '\r' | awk '{print $2}')"
  if [[ "$head_code" != 200 ]]; then bad "$f HEAD: HTTP ${head_code:-none} $(cat "$TMP/err")"
  elif [[ "$head_len" != "$want_size" ]]; then bad "$f Content-Length $head_len, staged $want_size"
  else ok "$f HEAD: 200, Content-Length $head_len"; fi
  code="$("${CURL[@]}" -o "$TMP/dl.bin" -w '%{http_code}' "$BASE$f?$CB" 2>"$TMP/err" || true)"
  if [[ "$code" != 200 ]]; then bad "$f download: HTTP $code $(cat "$TMP/err")"
  elif [[ "$(sha256_of "$TMP/dl.bin")" == "$want_sha" ]]; then ok "$f download: SHA-256 matches the staged file"
  else bad "$f download: $(size_of "$TMP/dl.bin") bytes, SHA-256 differs from the staged file (a stale edge copy of a reused name?)"; fi
  rm -f "$TMP/dl.bin"
done

# ---- update feeds: what every installed copy reads ----
SU_KEY="$(release_public_key 2>/dev/null || true)"
for rid in "${RIDS[@]}"; do
  feed_name="$(feed_filename "$rid")"; f="$(dmg_filename "$VERSION" "$rid")"
  [[ -f "$UPLOAD/$feed_name" ]] || { bad "staged $feed_name not found in $UPLOAD (stage-release.sh writes it)"; continue; }
  code="$("${CURL[@]}" -o "$TMP/feed.xml" -w '%{http_code}' "$BASE$feed_name?$CB" 2>"$TMP/err" || true)"
  if [[ "$code" == 404 ]]; then
    bad "$feed_name: HTTP 404, no update feed is published at $BASE$feed_name (a site from before the updater, or the feeds were left out); installed copies find no updates"
    continue
  elif [[ "$code" != 200 ]]; then
    bad "$feed_name: HTTP $code $(cat "$TMP/err")"; continue
  fi
  if [[ "$(sha256_of "$TMP/feed.xml")" == "$(sha256_of "$UPLOAD/$feed_name")" ]]; then ok "$feed_name: 200, identical to the staged feed"
  else bad "$feed_name: 200 but differs from the staged feed (stale edge cache? purge it: Sparkle reads this file)"; fi
  if [[ -z "$SU_KEY" ]]; then bad "$feed_name: no update key to check the signature with (no pinned key, no STEM_SPARKLE_TEST_KEY)"; continue; fi
  [[ -f "$UPLOAD/$f" ]] || continue   # reported above
  if out="$(python3 -I "$APPCAST_PY" check --feed "$TMP/feed.xml" --dmg "$UPLOAD/$f" --url "$PUBLIC_BASE_URL$f" \
              --public-key "$SU_KEY" --version "$VERSION" --min-macos "$MIN_MACOS" 2>&1)"; then
    ok "$feed_name: newest item is $f, length and EdDSA signature match the staged DMG"
  else
    bad "$feed_name newest item: $(tr '\n' ' ' <<<"$out")"
  fi
done

# ---- the Windows update feed: what every installed Windows copy reads ----
# The build number is the staged feed's (the props may have moved on since this version was staged).
staged_win_build() { python3 -I -c 'import json,sys; print(json.load(open(sys.argv[1], encoding="utf-8"))["build"])' "$UPLOAD/$WIN_FEED"; }
if [[ ! -f "$UPLOAD/$WIN_FEED" ]]; then
  bad "staged $WIN_FEED not found in $UPLOAD (stage-release.sh writes it)"
else
  code="$("${CURL[@]}" -o "$TMP/win.json" -w '%{http_code}' "$BASE$WIN_FEED?$CB" 2>"$TMP/err" || true)"
  if [[ "$code" == 404 ]]; then
    bad "$WIN_FEED: HTTP 404, no Windows update feed is published at $BASE$WIN_FEED; installed Windows copies find no updates"
  elif [[ "$code" != 200 ]]; then
    bad "$WIN_FEED: HTTP $code $(cat "$TMP/err")"
  else
    if [[ "$(sha256_of "$TMP/win.json")" == "$(sha256_of "$UPLOAD/$WIN_FEED")" ]]; then ok "$WIN_FEED: 200, identical to the staged feed"
    else bad "$WIN_FEED: 200 but differs from the staged feed (stale edge cache? purge it: the Windows app reads this file)"; fi
    if [[ -f "$UPLOAD/$MSI_FILE" ]]; then
      if out="$(python3 -I "$STAGING_PY" check-win-feed "$TMP/win.json" --msi "$UPLOAD/$MSI_FILE" --base-url "$PUBLIC_BASE_URL" \
                  --version "$VERSION" --build "$(staged_win_build)" 2>&1)"; then
        ok "$WIN_FEED: names $MSI_FILE at its public URL, with the staged MSI's size and SHA-256"
      else
        bad "$WIN_FEED: $(tr '\n' ' ' <<<"$out")"
      fi
    fi
  fi
fi

# ---- the Linux update feed: what every installed AppImage reads ----
staged_linux_build() { python3 -I -c 'import json,sys; print(json.load(open(sys.argv[1], encoding="utf-8"))["build"])' "$UPLOAD/$LINUX_FEED"; }
if [[ ! -f "$UPLOAD/$LINUX_FEED" ]]; then
  bad "staged $LINUX_FEED not found in $UPLOAD (stage-release.sh copies it from make-feed.sh's output)"
else
  code="$("${CURL[@]}" -o "$TMP/linux.json" -w '%{http_code}' "$BASE$LINUX_FEED?$CB" 2>"$TMP/err" || true)"
  if [[ "$code" == 404 ]]; then
    bad "$LINUX_FEED: HTTP 404, no Linux update feed is published at $BASE$LINUX_FEED; installed AppImages find no updates"
  elif [[ "$code" != 200 ]]; then
    bad "$LINUX_FEED: HTTP $code $(cat "$TMP/err")"
  else
    if [[ "$(sha256_of "$TMP/linux.json")" == "$(sha256_of "$UPLOAD/$LINUX_FEED")" ]]; then ok "$LINUX_FEED: 200, identical to the staged feed"
    else bad "$LINUX_FEED: 200 but differs from the staged feed (stale edge cache? purge it: the Linux app reads this file)"; fi
    if [[ -z "$SU_KEY" ]]; then
      bad "$LINUX_FEED: no update key to check the signature with (no pinned key, no STEM_SPARKLE_TEST_KEY)"
    elif [[ -f "$UPLOAD/$APPIMAGE_FILE" ]]; then
      if out="$(python3 -I "$STAGING_PY" check-linux-feed "$TMP/linux.json" --appimage "$UPLOAD/$APPIMAGE_FILE" --base-url "$PUBLIC_BASE_URL" \
                  --version "$VERSION" --build "$(staged_linux_build)" --public-key "$SU_KEY" 2>&1)"; then
        ok "$LINUX_FEED: names $APPIMAGE_FILE at its public URL, with the staged AppImage's size and SHA-256; signature verifies"
      else
        bad "$LINUX_FEED: $(tr '\n' ' ' <<<"$out")"
      fi
    fi
  fi
fi

[[ "$DO_APEX" == 1 ]] && check_page apex "$APEX"

if [[ "$FAILS" != 0 ]]; then
  echo "" >&2
  echo "  $FAILS check(s) failed. $PRODUCT $VERSION is NOT correctly published." >&2
  exit 1
fi
echo ""
echo "  All checks passed."
