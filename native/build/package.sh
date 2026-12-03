#!/usr/bin/env bash
# Builds the release DMGs: "Stem Splitter.app" for Apple Silicon and for Intel, each signed with Developer ID and the
# hardened runtime, notarized and stapled, in a signed, notarized, stapled disk image. Local only: nothing is uploaded.
# Adapted from MikeDirStat's scripts/make-dmg.sh and LymeScribe's deploy/build-mac-dmg.sh.
#
# For each architecture (osx-arm64, then osx-x64):
#   1. Gates: a Developer ID Application identity (never ad hoc), a notarytool profile (unless --skip-notarize), the
#      version and build number from native/Directory.Build.props, an unused DMG file name, and the update key: the
#      public key pinned in native/build/sparkle-public-ed-key.txt with its private half in the login keychain
#      (account stem-splitter). Without them it stops and prints the one-time owner step (generate_keys --account
#      stem-splitter, a -x backup into the password manager, then pin the public key).
#   2. make-app.sh in release mode (STEM_RELEASE=1) into native/artifacts/release/<rid>/: hardened runtime, secure
#      timestamp, StemSplitter.entitlements, every Mach-O signed inside out.
#   3. Checks on the app: version, build, bundle id, both usage strings; every Mach-O is the one expected
#      architecture, Developer ID, hardened runtime, timestamped; the entitlements; Sparkle.framework with no
#      XPCServices, its Autoupdate and Updater.app hardened and Developer ID, libstemupdater beside the program, Sparkle's
#      LICENSE, SUFeedURL equal to this RID's feed, SUPublicEDKey equal to the update key; a designated requirement with no
#      cdhash (so the microphone and system-audio grants survive an update); no model or weights files anywhere in the
#      bundle, only the four weightless model templates whose hashes DefaultManifest.cs pins.
#   4. Notarize and staple the APP, so the ticket travels with it when it is dragged out of the DMG.
#   5. The DMG (make-dmg.sh: the app, an /Applications link, the background and window layout from dmg/), signed,
#      notarized, stapled. Needs a logged-in GUI session: Finder lays out the window.
#   6. Verify the shipped bytes: stapler validate and spctl on the app and the DMG, then the app inside the mounted
#      DMG is checked again.
#
# Output: native/artifacts/release/StemSplitter-<version>-arm64.dmg and StemSplitter-<version>-x64.dmg
# An existing DMG for this version is refused (file names are never reused; the host caches them for 30 days):
# bump <Version> in Directory.Build.props, or pass --force for a rebuild that will not be published.
#
# Usage: native/build/package.sh [options]
#   --rid RID         Build one architecture only (osx-arm64 or osx-x64). Default: both.
#   --build N         Stamp <StemBuildNumber> in Directory.Build.props first (a whole number, one up per build shipped).
#   --skip-notarize   Sign only (a local dry run). Writes StemSplitter-<v>-<arch>-NOT-SHIPPABLE.dmg, which
#                     stage-release.sh refuses.
#   --force           Overwrite an existing DMG for this version.
#   -h, --help
# Environment:
#   STEM_CODESIGN_IDENTITY  Signing identity (default: the first Developer ID Application in the keychain).
#   NOTARIZE_PROFILE        notarytool keychain profile (default: probe mikedown-notary, then lymescribe-notary).
#   BenchmarkReportEmail    Where Help > Run Benchmark addresses its email (see Directory.Build.props).
#   STEM_SPARKLE_TEST_KEY   A THROWAWAY private key file (base64 Ed25519 seed) instead of the real key, for a dry run
#                           of the whole pipeline. The DMGs carry its public key; pack-for-lymedeploy.sh refuses to
#                           publish them.
#
# One-time notary setup if no profile exists (this script never creates one):
#   xcrun notarytool store-credentials mikedown-notary \
#       --apple-id <apple-id> --team-id UU626VCLYW --password <app-specific-password>
#
# Next: native/build/stage-release.sh, then native/build/pack-for-lymedeploy.sh --dry-run.
set -euo pipefail

source "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/release-common.sh"

ONLY_RID=""; SET_BUILD=""; SKIP_NOTARIZE=0; FORCE=0
while [[ $# -gt 0 ]]; do
  case "$1" in
    --rid) ONLY_RID="$2"; shift 2 ;;
    --build) SET_BUILD="$2"; shift 2 ;;
    --skip-notarize) SKIP_NOTARIZE=1; shift ;;
    --force) FORCE=1; shift ;;
    -h|--help) usage "$0"; exit 0 ;;
    *) echo "Unknown arg: $1 (see --help)" >&2; exit 2 ;;
  esac
done

[[ "$(uname -s)" == Darwin ]] || die "package.sh runs on macOS only."
rids=("${RIDS[@]}")
if [[ -n "$ONLY_RID" ]]; then
  arch_label "$ONLY_RID" >/dev/null || die "--rid must be osx-arm64 or osx-x64, not '$ONLY_RID'."
  rids=("$ONLY_RID")
fi

# ---- 0. Stamp the build number (single source: Directory.Build.props) ----
if [[ -n "$SET_BUILD" ]]; then
  [[ "$SET_BUILD" =~ ^[0-9]+$ ]] || die "--build must be a whole number (got $SET_BUILD)."
  sed -i '' "s:<StemBuildNumber>[^<]*</StemBuildNumber>:<StemBuildNumber>$SET_BUILD</StemBuildNumber>:" "$PROPS"
fi
VERSION="$(app_version)"
BUILD="$(app_build)"
[[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || die "Directory.Build.props <Version> '$VERSION' is not x.y.z."
[[ "$BUILD" =~ ^[0-9]+$ ]] || die "Directory.Build.props <StemBuildNumber> '$BUILD' is not a whole number."

# ---- 1. Gates ----
IDENTITY="$(find_sign_identity)"
[[ -n "$IDENTITY" ]] || die "no Developer ID Application identity in the keychain (set STEM_CODESIGN_IDENTITY). A release never falls back to ad hoc."
[[ "$IDENTITY" == *"Developer ID Application"* || "$IDENTITY" =~ ^[0-9A-F]{40}$ ]] || die "'$IDENTITY' is not a Developer ID Application identity."
[[ -z "${STEM_SU_FEED_URL:-}" ]] || die "STEM_SU_FEED_URL is set ($STEM_SU_FEED_URL): a release always carries its public feed. Unset it."
# The update key (distribution-plan.md, Update Feed): the pinned public key, whose private half is in the keychain
# (stage-release.sh signs with it), or a throwaway STEM_SPARKLE_TEST_KEY for a dry run that can never be published.
if using_test_key; then
  SU_KEY="$(release_public_key)" || die "could not read STEM_SPARKLE_TEST_KEY."
else
  require_real_key
  SU_KEY="$(pinned_public_key)"
fi
[[ -n "$SU_KEY" ]] || die "no update key."
PROFILE=""
if [[ "$SKIP_NOTARIZE" == 0 ]]; then
  PROFILE="$(find_notary_profile)"
  [[ -n "$PROFILE" ]] || die "no notarytool keychain profile found (set NOTARIZE_PROFILE; see --help for the one-time setup), or pass --skip-notarize."
fi
mkdir -p "$RELEASE_DIR"
for rid in "${rids[@]}"; do
  dmg="$RELEASE_DIR/$(dmg_filename "$VERSION" "$rid")"
  if [[ "$SKIP_NOTARIZE" == 1 ]]; then dmg="${dmg%.dmg}-NOT-SHIPPABLE.dmg"; fi
  if [[ -e "$dmg" && "$FORCE" == 0 ]]; then die "$dmg already exists. File names are never reused: bump <Version> in Directory.Build.props (or pass --force for a build you will not publish)."; fi
done

step "$PRODUCT $VERSION (build $BUILD): release build for ${rids[*]}"
say "identity   $IDENTITY"
say "notarize   $([[ "$SKIP_NOTARIZE" == 1 ]] && echo "SKIPPED: output is NOT SHIPPABLE" || echo "profile '$PROFILE'")"
say "update key $SU_KEY $(using_test_key && echo "(THROWAWAY TEST KEY: these DMGs can never be published)" || echo "(pinned, account $SPARKLE_ACCOUNT)")"

# Submits a file and waits; on anything but Accepted, prints Apple's log for the submission and stops.
notarize() { # <file> <label>
  local out id
  out="$(xcrun notarytool submit "$1" --keychain-profile "$PROFILE" --wait 2>&1)" || true
  echo "$out" | tail -4 | sed 's/^/  /'
  if ! grep -q 'status: Accepted' <<<"$out"; then
    id="$(sed -n 's/^ *id: //p' <<<"$out" | head -n 1)"
    [[ -n "$id" ]] && xcrun notarytool log "$id" --keychain-profile "$PROFILE" >&2 || true
    die "$2 notarization was not Accepted (see above)."
  fi
}

package_one() { # <rid>
  local rid="$1" arch want_arch out app bin dmg dmg_name f a info team ents dr mnt stage
  arch="$(arch_label "$rid")"; want_arch="$(lipo_arch "$rid")"
  out="$(app_dir "$rid")"; app="$out/$PRODUCT.app"; bin="$app/Contents/MacOS/$EXE"
  dmg_name="$(dmg_filename "$VERSION" "$rid")"
  [[ "$SKIP_NOTARIZE" == 1 ]] && dmg_name="${dmg_name%.dmg}-NOT-SHIPPABLE.dmg"
  dmg="$RELEASE_DIR/$dmg_name"

  # ---- 2. Build ----
  step "[$arch] Build and sign the app (make-app.sh, release mode)"
  rm -rf "$out"
  STEM_RELEASE=1 STEM_APP_RID="$rid" STEM_APP_DIR="$out" STEM_CODESIGN_IDENTITY="$IDENTITY" "$BUILD_DIR/make-app.sh" | sed 's/^/  /'
  [[ -x "$bin" ]] || die "make-app.sh did not produce $bin."

  # ---- 3. Checks on the app ----
  step "[$arch] Checks: plist, architectures, signatures, entitlements, no model"
  local pl="$app/Contents/Info.plist"
  pg() { /usr/libexec/PlistBuddy -c "Print :$1" "$pl" 2>/dev/null; }
  [[ "$(pg CFBundleShortVersionString)" == "$VERSION" ]] || die "bundle version is $(pg CFBundleShortVersionString), Directory.Build.props says $VERSION."
  [[ "$(pg CFBundleVersion)" == "$BUILD" ]] || die "bundle build is $(pg CFBundleVersion), Directory.Build.props says $BUILD."
  [[ "$(pg CFBundleIdentifier)" == "$BUNDLE_ID" ]] || die "bundle id is not $BUNDLE_ID."
  [[ "$(pg LSMinimumSystemVersion)" == "$MIN_MACOS" ]] || die "LSMinimumSystemVersion is not $MIN_MACOS."
  [[ -n "$(pg NSMicrophoneUsageDescription)" ]] || die "NSMicrophoneUsageDescription is missing."
  [[ -n "$(pg NSAudioCaptureUsageDescription)" ]] || die "NSAudioCaptureUsageDescription is missing."
  local icon; icon="$(pg CFBundleIconFile)"
  [[ -n "$icon" && -f "$app/Contents/Resources/${icon%.icns}.icns" ]] || die "the app has no icon (CFBundleIconFile, or the .icns it names, is missing)."
  say "plist       $VERSION (build $BUILD), $BUNDLE_ID, macOS $MIN_MACOS+, both usage strings, icon"

  team="$(codesign -dvv "$app" 2>&1 | sed -n 's/^TeamIdentifier=//p')"
  [[ -n "$team" ]] || die "the app has no team identifier."
  local n=0
  while IFS= read -r -d '' f; do
    file "$f" | grep -q "Mach-O" || continue
    a="$(lipo -archs "$f")"
    [[ "$a" == "$want_arch" ]] || die "${f#"$app/"} is '$a', expected $want_arch only."
    info="$(codesign -dvv "$f" 2>&1)"
    grep -q 'flags=.*runtime' <<<"$info" || die "${f#"$app/"} is not signed with the hardened runtime."
    grep -q '^Timestamp=' <<<"$info" || die "${f#"$app/"} has no secure timestamp."
    grep -q '^Authority=Developer ID Application' <<<"$info" || die "${f#"$app/"} is not signed with Developer ID."
    [[ "$(sed -n 's/^TeamIdentifier=//p' <<<"$info")" == "$team" ]] || die "${f#"$app/"} is not signed by team $team."
    n=$((n + 1))
  done < <(find "$app/Contents" -type f -print0)
  say "Mach-O      $n files, all $want_arch, Developer ID ($team), hardened runtime, timestamped"

  ents="$(codesign -d --entitlements - --xml "$bin" 2>/dev/null)"
  for e in com.apple.security.cs.allow-jit com.apple.security.device.audio-input; do
    grep -q "$e" <<<"$ents" || die "the program lacks the entitlement $e."
  done
  say "entitle    allow-jit, audio-input"

  # Updates: Sparkle embedded as the Signing contract says, this RID's feed, the update key.
  local fw="$app/Contents/Frameworks/Sparkle.framework" shim="$app/Contents/MacOS/libstemupdater.dylib" part
  [[ -d "$fw" ]] || die "the bundle has no Contents/Frameworks/Sparkle.framework."
  [[ -f "$shim" ]] || die "the bundle has no Contents/MacOS/libstemupdater.dylib (the updater library)."
  f="$(find "$app" -name XPCServices -print -quit)"
  [[ -z "$f" ]] || die "the bundle holds Sparkle's XPC services (${f#"$app/"}); make-app.sh removes them before signing."
  for part in "$fw/Versions/B/Autoupdate" "$fw/Versions/B/Updater.app" "$fw"; do
    info="$(codesign -dvv "$part" 2>&1)"
    grep -q 'flags=.*runtime' <<<"$info" || die "${part#"$app/"} is not signed with the hardened runtime."
    grep -q '^Timestamp=' <<<"$info" || die "${part#"$app/"} has no secure timestamp."
    grep -q '^Authority=Developer ID Application' <<<"$info" || die "${part#"$app/"} is not signed with Developer ID."
    codesign --verify --strict "$part" || die "${part#"$app/"} does not verify."
  done
  otool -L "$shim" | grep -q '@rpath/Sparkle.framework/' || die "libstemupdater does not link @rpath/Sparkle.framework."
  otool -l "$shim" | grep -q 'path @executable_path/../Frameworks ' || die "libstemupdater has no rpath @executable_path/../Frameworks."
  [[ -f "$app/Contents/Resources/Sparkle-LICENSE.txt" ]] || die "Sparkle's LICENSE is not in Contents/Resources (the framework carries none)."
  [[ "$(pg SUFeedURL)" == "$(feed_url "$rid")" ]] || die "SUFeedURL is '$(pg SUFeedURL)', expected the $arch feed $(feed_url "$rid")."
  [[ "$(pg SUPublicEDKey)" == "$SU_KEY" ]] || die "SUPublicEDKey is '$(pg SUPublicEDKey)', expected $SU_KEY."
  [[ "$(pg SUEnableAutomaticChecks)" == true ]] || die "SUEnableAutomaticChecks is not true."
  say "updates    Sparkle (no XPC, helpers hardened and Developer ID), libstemupdater, feed $(feed_filename "$rid"), key $SU_KEY"

  codesign --verify --deep --strict "$app" || die "codesign --verify --deep --strict failed."
  dr="$(codesign -d -r- "$app" 2>&1 | sed -n 's/^designated => //p')"
  [[ -n "$dr" && "$dr" != *cdhash* && "$dr" == *"identifier \"$BUNDLE_ID\""* ]] || die "unexpected designated requirement: $dr"
  say "requirement $dr"

  f="$(find "$app" \( -iname '*.mlpackage' -o -iname '*.mlmodelc' -o -iname '*.mlmodel' -o -iname '*.safetensors' \
        -o -iname '*.onnx' -o -iname '*.onnx.data' -o -iname '*.th' -o -iname '*.pt' -o -iname '*.ckpt' -o -iname '*.bin' \) -print -quit)"
  [[ -z "$f" ]] || die "the bundle holds a model or weights file (${f#"$app/"}); the model is never shipped."
  # The weightless model templates (D7) are the only model-shaped files that ship, and only the ones the app pins:
  # their weight regions are zero (scripts/make_template.py), so a pinned hash means no weights. No other archive ships.
  local tdir="$app/Contents/Resources/templates" pins="$NATIVE_DIR/src/StemSplitter.Core/Models/DefaultManifest.cs" t=0 h
  f="$(find "$app" -iname '*.zip' -not -path "$tdir/*" -print -quit)"
  [[ -z "$f" ]] || die "the bundle holds an archive outside the model templates (${f#"$app/"})."
  [[ -d "$tdir" ]] || die "the bundle has no model templates (Contents/Resources/templates); build them with scripts/make_template.py (see make-app.sh)."
  while IFS= read -r -d '' f; do
    h="$(shasum -a 256 "$f" | cut -d' ' -f1)"
    grep -q "\"$h\"" "$pins" || die "${f#"$app/"} is not a model template the app pins (its SHA-256 $h is not in DefaultManifest.cs)."
    t=$((t + 1))
  done < <(find "$tdir" -type f -print0)
  [[ "$t" == 4 ]] || die "the bundle has $t model template files, expected 4 (a template and a mapping for macOS 15 and for 14)."
  say "model      no weights in the bundle; $t template files, each pinned in DefaultManifest.cs"

  # ---- 4. Notarize and staple the app ----
  if [[ "$SKIP_NOTARIZE" == 0 ]]; then
    step "[$arch] Notarize and staple the app"
    local zip="$RELEASE_DIR/.notarize-$arch.zip"
    rm -f "$zip"
    ditto -c -k --sequesterRsrc --keepParent "$app" "$zip"
    notarize "$zip" "the $arch app"
    rm -f "$zip"
    xcrun stapler staple -q "$app"
    xcrun stapler validate -q "$app" || die "the $arch app's staple does not validate."
    say "app notarized and stapled"
  fi

  # ---- 5. DMG ----
  step "[$arch] DMG"
  "$BUILD_DIR/make-dmg.sh" --app "$app" --output "$dmg" --volname "$PRODUCT" | sed 's/^/  /'
  [[ -f "$dmg" ]] || die "make-dmg.sh did not produce $dmg_name."
  codesign --force --sign "$IDENTITY" --timestamp "$dmg"
  codesign --verify --strict "$dmg"
  say "built and signed $dmg_name"
  if [[ "$SKIP_NOTARIZE" == 0 ]]; then
    notarize "$dmg" "the $arch DMG"
    xcrun stapler staple -q "$dmg"
  fi

  # ---- 6. Verify the shipped bytes ----
  step "[$arch] Verify"
  if [[ "$SKIP_NOTARIZE" == 0 ]]; then
    xcrun stapler validate -q "$app" && say "stapler    app ok"
    xcrun stapler validate -q "$dmg" && say "stapler    DMG ok"
    spctl --assess --type execute --verbose=2 "$app" 2>&1 | sed 's/^/  /'
    spctl --assess --type open --context context:primary-signature --verbose=2 "$dmg" 2>&1 | sed 's/^/  /'
  fi
  mnt="$(mktemp -d)"
  hdiutil attach "$dmg" -readonly -nobrowse -noautoopen -mountpoint "$mnt" >/dev/null
  verify_mounted() {
    codesign --verify --deep --strict "$mnt/$PRODUCT.app" || return 1
    [[ -L "$mnt/Applications" ]] || { echo "the DMG has no /Applications link." >&2; return 1; }
    [[ -f "$mnt/.background/background.tiff" && -f "$mnt/.DS_Store" ]] || { echo "the DMG has no window layout." >&2; return 1; }
    [[ "$(lipo -archs "$mnt/$PRODUCT.app/Contents/MacOS/$EXE")" == "$want_arch" ]] || return 1
    if [[ "$SKIP_NOTARIZE" == 0 ]]; then
      xcrun stapler validate -q "$mnt/$PRODUCT.app" || return 1
      spctl --assess --type execute "$mnt/$PRODUCT.app" || return 1
    fi
  }
  if ! verify_mounted; then hdiutil detach "$mnt" -force -quiet; rmdir "$mnt" 2>/dev/null || true; die "the app inside $dmg_name failed verification."; fi
  hdiutil detach "$mnt" -quiet
  rmdir "$mnt" 2>/dev/null || true
  say "app inside the mounted DMG verified"
  say "$dmg ($(du -h "$dmg" | cut -f1)), sha256 $(sha256_of "$dmg")"
}

for rid in "${rids[@]}"; do package_one "$rid"; done

step "Done"
for rid in "${rids[@]}"; do
  f="$(dmg_filename "$VERSION" "$rid")"; [[ "$SKIP_NOTARIZE" == 1 ]] && f="${f%.dmg}-NOT-SHIPPABLE.dmg"
  say "$RELEASE_DIR/$f"
done
if [[ "$SKIP_NOTARIZE" == 1 ]]; then
  say "NOT NOTARIZED, NOT SHIPPABLE. stage-release.sh will refuse these files."
else
  say "Next: native/build/stage-release.sh"
fi
