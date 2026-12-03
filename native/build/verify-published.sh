#!/usr/bin/env bash
# Post-publish check of what the internet sees for one release. Read-only: it only fetches. Run it after every publish
# (pack-for-lymedeploy.sh runs it after a deploy).
#
#   native/build/verify-published.sh <version> [--upload DIR] [--base-url URL] [--no-apex]
#
# Through the www form (redirects followed, cache-busted) it checks:
#   - the page answers 200 and is byte-identical to the staged index.html;
#   - the page's images (screenshot.png, icon.png) answer 200 with the staged bytes;
#   - each DMG (arm64, x64) answers 200 with a Content-Length equal to the staged size, and the downloaded bytes have
#     the staged SHA-256.
# Then the apex form (iadev.net 301s to www) must serve the same page. Exits non-zero on any failure.
#
# --upload DIR   staged folder to compare with (default: native/artifacts/release/upload)
# --base-url URL public folder URL (default: from release-common.sh); for a test against a local server. The apex check
#                is skipped then.
set -euo pipefail

source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/release-common.sh"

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
WANT_PAGE_SHA="$(sha256_of "$STAGED_PAGE")"

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT
FAILS=0
bad() { echo "  FAIL  $*" >&2; FAILS=$((FAILS + 1)); }
ok()  { echo "  ok    $*"; }
CB="cb=$(date +%s)"
CURL=(curl -sS -L --max-time 300 -A "StemSplitter-verify/1")

step "Verifying $PRODUCT $VERSION at $BASE"

check_page() { # <label> <url>
  local code
  code="$("${CURL[@]}" -o "$TMP/page.html" -w '%{http_code}' "$2?$CB" 2>"$TMP/err" || true)"
  if [[ "$code" != 200 ]]; then bad "$1 page: HTTP $code $(cat "$TMP/err")"; return; fi
  if [[ "$(sha256_of "$TMP/page.html")" == "$WANT_PAGE_SHA" ]]; then ok "$1 page: 200, identical to the staged index.html"
  else bad "$1 page: 200 but differs from the staged index.html (stale edge cache or an old release?)"; fi
}
check_page www "$BASE"

for img in screenshot.png icon.png; do
  if [[ ! -f "$UPLOAD/$img" ]]; then bad "staged $img not found in $UPLOAD"; continue; fi
  code="$("${CURL[@]}" -o "$TMP/img.bin" -w '%{http_code}' "$BASE$img?$CB" 2>"$TMP/err" || true)"
  if [[ "$code" != 200 ]]; then bad "$img: HTTP $code $(cat "$TMP/err")"
  elif [[ "$(sha256_of "$TMP/img.bin")" == "$(sha256_of "$UPLOAD/$img")" ]]; then ok "$img: 200, identical to the staged file"
  else bad "$img: 200 but differs from the staged file (stale edge cache?)"; fi
done

for rid in "${RIDS[@]}"; do
  f="$(dmg_filename "$VERSION" "$rid")"
  [[ -f "$UPLOAD/$f" ]] || { bad "staged $f not found in $UPLOAD"; continue; }
  want_size="$(size_of "$UPLOAD/$f")"; want_sha="$(sha256_of "$UPLOAD/$f")"
  head_out="$("${CURL[@]}" -I "$BASE$f?$CB" 2>"$TMP/err" || true)"
  head_code="$(grep -E '^HTTP/' <<<"$head_out" | tail -1 | awk '{print $2}')"
  head_len="$(grep -i '^content-length:' <<<"$head_out" | tail -1 | tr -d '\r' | awk '{print $2}')"
  if [[ "$head_code" != 200 ]]; then bad "$f HEAD: HTTP ${head_code:-none} $(cat "$TMP/err")"
  elif [[ "$head_len" != "$want_size" ]]; then bad "$f Content-Length $head_len, staged $want_size"
  else ok "$f HEAD: 200, Content-Length $head_len"; fi
  code="$("${CURL[@]}" -o "$TMP/dl.dmg" -w '%{http_code}' "$BASE$f?$CB" 2>"$TMP/err" || true)"
  if [[ "$code" != 200 ]]; then bad "$f download: HTTP $code $(cat "$TMP/err")"
  elif [[ "$(sha256_of "$TMP/dl.dmg")" == "$want_sha" ]]; then ok "$f download: SHA-256 matches the staged DMG"
  else bad "$f download: $(size_of "$TMP/dl.dmg") bytes, SHA-256 differs from the staged DMG"; fi
done

# Appcast (auto-update): add the feed checks here when stage-release.sh writes one.

[[ "$DO_APEX" == 1 ]] && check_page apex "$APEX"

if [[ "$FAILS" != 0 ]]; then
  echo "" >&2
  echo "  $FAILS check(s) failed. $PRODUCT $VERSION is NOT correctly published." >&2
  exit 1
fi
echo ""
echo "  All checks passed."
