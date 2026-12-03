#!/usr/bin/env bash
# Shared settings and helpers for the release scripts (make-app.sh in release mode, package.sh, stage-release.sh,
# pack-for-lymedeploy.sh, verify-published.sh). Source it; it does nothing on its own. Modelled on MikeDirStat's scripts/release-common.sh.

# ---- The public location: ONE value here. Keep deploy/deploy.yaml in step. ----
PUBLIC_BASE_URL="https://www.iadev.net/stem-splitter/"
APEX_BASE_URL="https://iadev.net/stem-splitter/"

PRODUCT="Stem Splitter"          # the bundle name: "Stem Splitter.app", and the DMG's volume name
FILE_STEM="StemSplitter"         # release file names: StemSplitter-<version>-<arch>.dmg
BUNDLE_ID="net.iadev.stem-splitter"
EXE="StemSplitter.App"
PACKAGE_ID="StemSplitter.Downloads"
LYMEDEPLOY_PROJECT="stem-splitter-downloads"
DASHBOARD_URL="https://deploy.lymestack.com"

BUILD_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
NATIVE_DIR="$(cd "$BUILD_DIR/.." && pwd)"
REPO_ROOT="$(cd "$NATIVE_DIR/.." && pwd)"
PROPS="$NATIVE_DIR/Directory.Build.props"
RELEASE_DIR="$NATIVE_DIR/artifacts/release"   # gitignored: apps, DMGs, the staged folder, the .nupkg
UPLOAD_DIR="$RELEASE_DIR/upload"
DEPLOY_DIR="$REPO_ROOT/deploy"

# Two builds, not universal (see make-app.sh). Every release ships both.
RIDS=(osx-arm64 osx-x64)
arch_label() { case "$1" in osx-arm64) echo arm64 ;; osx-x64) echo x64 ;; *) return 1 ;; esac; }
lipo_arch()  { case "$1" in osx-arm64) echo arm64 ;; osx-x64) echo x86_64 ;; *) return 1 ;; esac; }

# ---- Version: Directory.Build.props is the only source ----
props_get()   { sed -n "s:.*<$1>\(.*\)</$1>.*:\1:p" "$PROPS" | head -n 1; }
app_version() { props_get Version; }
app_build()   { props_get StemBuildNumber; }
MIN_MACOS="14.2"
# The Windows feed's minimumOsVersion: Windows 10 2004 (process-loopback capture needs it). The page says so too.
MIN_WINDOWS="10.0.19041"

# Release file name. Versioned and never reused: the download host caches installer files for 30 days.
dmg_filename() { echo "$FILE_STEM-$1-$(arch_label "$2").dmg"; }   # <version> <rid>
app_dir()      { echo "$RELEASE_DIR/$1"; }                         # <rid>: make-app.sh's STEM_APP_DIR

# ---- Signing identity: STEM_CODESIGN_IDENTITY, else the first Developer ID Application ----
find_sign_identity() {
  if [[ -n "${STEM_CODESIGN_IDENTITY:-}" ]]; then echo "$STEM_CODESIGN_IDENTITY"; return; fi
  security find-identity -v -p codesigning 2>/dev/null \
    | grep "Developer ID Application" | head -1 | sed 's/.*"\(.*\)"/\1/' || true
}

# ---- Notarization profile: NOTARIZE_PROFILE, else probe the account's existing profiles ----
# A profile belongs to the Apple account, not the app, so Stem Splitter shares MikeDown's.
find_notary_profile() {
  if [[ -n "${NOTARIZE_PROFILE:-}" ]]; then echo "$NOTARIZE_PROFILE"; return; fi
  local p
  for p in mikedown-notary lymescribe-notary; do
    if xcrun notarytool history --keychain-profile "$p" >/dev/null 2>&1; then echo "$p"; return; fi
  done
}

# ---- Updates (Sparkle): one feed per architecture, fixed once published (distribution-plan.md, Update Feed) ----
# The feed files sit next to the DMGs; make-app.sh writes the RID's feed URL into Info.plist as SUFeedURL.
feed_filename() { echo "appcast-$1.xml"; }                         # <rid>
feed_url()      { echo "${PUBLIC_BASE_URL}$(feed_filename "$1")"; } # <rid>
SPARKLE_ACCOUNT="stem-splitter"   # the EdDSA key's keychain account; never the default one (it holds LymeScribe's key)
# The public half of that key, pinned in the repo so a build can never quietly switch keys (installed copies would then
# refuse every update). make-app.sh writes it into Info.plist as SUPublicEDKey. Created by the owner step below.
SPARKLE_PUBLIC_KEY_FILE="$BUILD_DIR/sparkle-public-ed-key.txt"
APPCAST_PY="$BUILD_DIR/appcast.py"
STAGING_PY="$BUILD_DIR/release_staging.py"   # the staged folder's checks, the Windows feed, the page stamp

sparkle_dir() { "$BUILD_DIR/fetch-sparkle.sh"; }
pinned_public_key() { if [[ -s "$SPARKLE_PUBLIC_KEY_FILE" ]]; then tr -d ' \n\r' < "$SPARKLE_PUBLIC_KEY_FILE"; fi; }

# STEM_SPARKLE_TEST_KEY names a THROWAWAY private key file (base64 of a 32-byte Ed25519 seed, e.g. from
# `openssl genpkey -algorithm ed25519`), for dry runs and update tests before or beside the real key. A build or feed
# made with it can never be published: pack-for-lymedeploy.sh refuses it outside --dry-run.
using_test_key() { [[ -n "${STEM_SPARKLE_TEST_KEY:-}" ]]; }

# The public key a build carries and a feed is checked against: the test key's, else the pinned one (empty if neither).
release_public_key() {
  if using_test_key; then
    [[ -f "$STEM_SPARKLE_TEST_KEY" ]] || { echo "STEM_SPARKLE_TEST_KEY ($STEM_SPARKLE_TEST_KEY) is not a file." >&2; return 1; }
    python3 -I "$APPCAST_PY" public-key --key-file "$STEM_SPARKLE_TEST_KEY"
  else
    pinned_public_key
  fi
}

# The one-time owner step, printed wherever the real key is needed and missing.
key_owner_step() {
  local bin; bin="$(sparkle_dir 2>/dev/null)/bin"
  cat >&2 <<EOF

  OWNER STEP (once, on the Mac that publishes): create the update signing key and pin its public half.
    1. "$bin/generate_keys" --account $SPARKLE_ACCOUNT
         creates the EdDSA key in your login keychain (never the default account: that one is LymeScribe's)
    2. "$bin/generate_keys" --account $SPARKLE_ACCOUNT -x ~/Desktop/stem-splitter-eddsa.key
         back it up: put the file's contents in the password manager, then delete the file. Losing this key means
         every installed copy refuses all future updates.
    3. "$bin/generate_keys" --account $SPARKLE_ACCOUNT -p > ${SPARKLE_PUBLIC_KEY_FILE#"$REPO_ROOT/"}
         pin the public key (prints the public half only), then commit that file.
  Then build again (package.sh). For a dry run without the real key: STEM_SPARKLE_TEST_KEY=<throwaway key file>.
EOF
}

# The keychain key's public half, or empty when there is none. Prints only the PUBLIC key (generate_keys -p); never
# call generate_keys without -p here: that would create a key.
# (With no key it exits non-zero and prints an error on stdout, so only a clean base64 key counts.)
keychain_public_key() {
  local out
  out="$("$(sparkle_dir)/bin/generate_keys" --account "$SPARKLE_ACCOUNT" -p 2>/dev/null)" || return 0
  out="$(tr -d ' \n\r' <<<"$out")"
  [[ "$out" =~ ^[A-Za-z0-9+/]{43}=$ ]] && echo "$out"
  return 0
}

# Gate for the real key: pinned, and the keychain holds its private half. Dies with the owner step otherwise.
require_real_key() {
  local pinned held why
  pinned="$(pinned_public_key)"
  held="$(keychain_public_key)"
  if [[ -z "$pinned" || -z "$held" ]]; then
    why="no pinned public key in ${SPARKLE_PUBLIC_KEY_FILE#"$REPO_ROOT/"}"
    [[ -z "$held" ]] && why="no key in the keychain under account $SPARKLE_ACCOUNT"
    echo "ERROR: the update signing key is not set up ($why)." >&2
    key_owner_step
    exit 1
  fi
  [[ "$pinned" == "$held" ]] || die "the keychain's $SPARKLE_ACCOUNT key ($held) is not the pinned one ($pinned). Installed copies trust the pinned key: restore it from the password manager (generate_keys --account $SPARKLE_ACCOUNT -f <file>), never re-pin."
}

sha256_of() { shasum -a 256 "$1" | awk '{print $1}'; }
size_of()   { stat -f%z "$1"; }

hr()   { printf -- '-%.0s' {1..64}; echo; }
say()  { echo "  $*"; }
step() { echo ""; hr; echo "  $*"; hr; }
die()  { echo "ERROR: $*" >&2; exit 1; }
usage() { awk 'NR == 1 && /^#!/ { next } /^#/ { sub(/^# ?/, ""); print; next } { exit }' "$1"; }
