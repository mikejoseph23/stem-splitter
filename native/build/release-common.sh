#!/usr/bin/env bash
# Shared settings and helpers for the release scripts (package.sh, stage-release.sh, pack-for-lymedeploy.sh,
# verify-published.sh). Source it; it does nothing on its own. Modelled on MikeDirStat's scripts/release-common.sh.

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

sha256_of() { shasum -a 256 "$1" | awk '{print $1}'; }
size_of()   { stat -f%z "$1"; }

hr()   { printf -- '-%.0s' {1..64}; echo; }
say()  { echo "  $*"; }
step() { echo ""; hr; echo "  $*"; hr; }
die()  { echo "ERROR: $*" >&2; exit 1; }
usage() { awk 'NR == 1 && /^#!/ { next } /^#/ { sub(/^# ?/, ""); print; next } { exit }' "$1"; }
