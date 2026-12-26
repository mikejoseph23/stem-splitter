#!/usr/bin/env bash
# Builds "Stem Splitter.app" for this Mac into native/artifacts/ and signs it.
#
#   native/build/make-app.sh
#   STEM_APP_RID=osx-x64 native/build/make-app.sh      # the Intel app, into native/artifacts/app-osx-x64/
#   BenchmarkReportEmail=you@example.com native/build/make-app.sh   # address the benchmark window's email to you
#   open "native/artifacts/Stem Splitter.app"       # always launch with `open`, never the binary inside it
#   STEM_APP_DIR=native/artifacts/fixcheck native/build/make-app.sh   # a second bundle, leaving the main one alone
#   STEM_RELEASE=1 STEM_APP_DIR=... native/build/make-app.sh   # a release bundle (package.sh does this; see below)
#
# Publishes StemSplitter.App self-contained for osx-arm64 or osx-x64 (no .NET install needed to run it), wraps the output in a
# bundle (bundle id net.iadev.stem-splitter for a release, net.iadev.stem-splitter.dev otherwise, the version from Directory.Build.props, the microphone and system-audio
# usage strings macOS shows in its permission prompts), checks the shim libraries (libstemaudio, libstemmodel, libstemcapture, libstemcaller) came
# along, adds the weightless model templates (Contents/Resources/templates, see below), and signs the bundle.
#
# Signing: the first "Apple Development" identity in the keychain, so macOS keeps the permission grants across rebuilds
# (STEM_CODESIGN_IDENTITY overrides it with a name or a hash). With no identity, or when signing fails (a keychain
# password prompt nobody answers, say), the bundle is signed ad hoc and macOS will ask for permissions again after every
# rebuild. This script never creates or changes a keychain item or a certificate.
#
# Release (STEM_RELEASE=1, used by package.sh): signs with a "Developer ID Application" identity (STEM_CODESIGN_IDENTITY
# or the first one in the keychain), the hardened runtime, a secure timestamp and StemSplitter.entitlements on the
# program and the bundle (allow-jit for the .NET JIT, audio-input for the microphone; system-audio capture needs no
# entitlement, only NSAudioCaptureUsageDescription). A release build never falls back to ad hoc: it stops instead.
#
# Dev builds use their own bundle id (net.iadev.stem-splitter.dev), so they never take the microphone and system-audio
# grants from an installed tester build, and carry no SUFeedURL, so the app's updater reports "This build has no update
# feed." and "Check for Updates…" stays disabled. Both kinds carry Sparkle's defaults (automatic checks on, once a day);
# the feed, the public EdDSA key and Sparkle itself are added only to a release.
#
# Sharing songs with Play Music Online: only a release lets the person turn it on, and then moves the songs of older
# versions into the shared library (StemReleaseBuild, see Directory.Build.props). A dev build needs STEM_MOVE_LIBRARY=1
# in its environment for both.
#
# Updates in a release: libstemupdater (native/shim/stemupdater-mac) beside the program, where DllImport finds it;
# Sparkle.framework (native/build/fetch-sparkle.sh) in Contents/Frameworks with its XPC services removed (they are for
# sandboxed apps; this one is not) and Sparkle's LICENSE in Contents/Resources; SUFeedURL, the RID's own feed
# (release-common.sh, feed_url; STEM_SU_FEED_URL overrides it for a local test feed); SUPublicEDKey, the pinned public
# key in native/build/sparkle-public-ed-key.txt (or a throwaway key's, from STEM_SPARKLE_TEST_KEY, for dry runs and
# update tests). With no key at all the release bundle still builds but carries no SUPublicEDKey (the updater then
# says why) and package.sh refuses it. Signing goes inside out in a fixed order: Sparkle's Autoupdate and Updater.app,
# the framework, every library beside the program, the program, the bundle (never --deep, never file-system order).
#
# The app finds the Python engine's .venv by walking up from where it sits to the folder holding pyproject.toml, so
# keep the checkout where it is (or set STEM_PYTHON). Nothing here needs sudo.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
native="$(cd "$here/.." && pwd)"
# The feed URLs and the update key helpers (release-common.sh only defines settings and functions).
source "$here/release-common.sh"
artifacts="$native/artifacts"
publish="$artifacts/app-publish"
app="$artifacts/Stem Splitter.app"
# STEM_APP_DIR builds a second copy somewhere else under artifacts/ (a fix being checked while the main bundle is in
# use by tests), with its own publish folder so the two builds never share files.
if [[ -n "${STEM_APP_DIR:-}" ]]; then
  mkdir -p "$STEM_APP_DIR"
  out="$(cd "$STEM_APP_DIR" && pwd)"
  publish="$out/app-publish"
  app="$out/Stem Splitter.app"
fi
sign_err="$(dirname "$app")/codesign.err"
exe="StemSplitter.App"

if [[ "$(uname -s)" != "Darwin" ]]; then
  echo "make-app.sh builds for macOS only; this machine is $(uname -s) $(uname -m)." >&2
  exit 1
fi
# Apple Silicon and Intel get two builds, not one universal app: .NET publishes a self-contained program per RID, and a
# universal bundle would mean hand-merging two runtimes and doubling every download.
case "$(uname -m)" in arm64) host_rid=osx-arm64 ;; *) host_rid=osx-x64 ;; esac
rid="${STEM_APP_RID:-$host_rid}"
case "$rid" in
  osx-arm64|osx-x64) ;;
  *) echo "make-app.sh: STEM_APP_RID must be osx-arm64 or osx-x64, not '$rid'." >&2; exit 2 ;;
esac
if [[ "$rid" != "$host_rid" && -z "${STEM_APP_DIR:-}" ]]; then
  mkdir -p "$artifacts/app-$rid"
  publish="$artifacts/app-$rid/app-publish"
  app="$artifacts/app-$rid/Stem Splitter.app"
  sign_err="$(dirname "$app")/codesign.err"
fi

version="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$native/Directory.Build.props" | head -n 1)"
version="${version:-0.3.0}"
build="$(sed -n 's:.*<StemBuildNumber>\(.*\)</StemBuildNumber>.*:\1:p' "$native/Directory.Build.props" | head -n 1)"
build="${build:-1}"
release="${STEM_RELEASE:-0}"
entitlements="$here/StemSplitter.entitlements"
bundle_id="net.iadev.stem-splitter"
[[ "$release" == 1 ]] || bundle_id="net.iadev.stem-splitter.dev"
# The link type Play Music Online opens (docs/local-api.md, "Links"). Only a release takes the real one: macOS picks one app
# per link type, and a dev build must not take it from the installed app. STEM_LINK_SCHEME gives a test build its own
# (it must start with "stem-splitter-", or the app ignores its links).
link_scheme="stem-splitter"
if [[ "$release" != 1 ]]; then
  link_scheme="${STEM_LINK_SCHEME:-stem-splitter-dev}"
  [[ "$link_scheme" =~ ^stem-splitter-[a-z0-9-]+$ ]] || { echo "make-app.sh: STEM_LINK_SCHEME must be stem-splitter-<something>, not '$link_scheme'." >&2; exit 2; }
fi

# --- the shims: the publish copies them next to the program from where their build scripts leave them ---
for shim in "$native"/shim/*/; do
  [[ -f "$shim/build.sh" ]] || continue
  "$shim/build.sh" "$rid" >/dev/null
done

# --- publish ---
rm -rf "$publish" "$app"
"$native/dotnet.sh" publish "$native/src/StemSplitter.App" \
  -c Release -r "$rid" --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=false \
  -p:DebugType=none -p:GenerateDocumentationFile=false -p:StemReleaseBuild="$([[ "$release" == 1 ]] && echo true)" \
  -o "$publish" --nologo -v q

[[ -x "$publish/$exe" ]] || { echo "The publish did not produce $publish/$exe." >&2; exit 1; }
for lib in libstemaudio.dylib libstemmodel.dylib libstemcapture.dylib libstemcaller.dylib; do
  [[ -f "$publish/$lib" ]] || { echo "$lib is missing from the publish. Build the shims first (native/shim/*/build.sh), then run this again." >&2; exit 1; }
done

# --- assemble the bundle ---
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp -R "$publish/." "$app/Contents/MacOS/"
chmod +x "$app/Contents/MacOS/$exe"

# --- updates (release only): the updater library, Sparkle without its XPC services, Sparkle's licence ---
su_feed=""; su_key=""; updates_note="none (dev build: no feed)"
if [[ "$release" == 1 ]]; then
  updater_lib="$native/shim/stemupdater-mac/build/$rid/libstemupdater.dylib"
  [[ -f "$updater_lib" ]] || { echo "make-app.sh: $updater_lib is missing; build it with native/shim/stemupdater-mac/build.sh $rid." >&2; exit 1; }
  sparkle="$(sparkle_dir)"
  framework="$app/Contents/Frameworks/Sparkle.framework"
  cp "$updater_lib" "$app/Contents/MacOS/libstemupdater.dylib"
  mkdir -p "$app/Contents/Frameworks"
  ditto "$sparkle/Sparkle.framework" "$framework"
  rm -rf "$framework/XPCServices" "$framework/Versions/B/XPCServices"
  cp "$sparkle/LICENSE" "$app/Contents/Resources/Sparkle-LICENSE.txt"
  su_feed="${STEM_SU_FEED_URL:-$(feed_url "$rid")}"
  su_key="$(release_public_key)"
  if [[ -n "$su_key" ]]; then
    updates_note="feed $su_feed, key $su_key$(if using_test_key; then echo " (THROWAWAY TEST KEY: never publish this build)"; fi)"
  else
    updates_note="feed $su_feed, NO KEY (the updater will say so; package.sh refuses this build)"
    echo "Warning: no update signing key is pinned (${SPARKLE_PUBLIC_KEY_FILE#"$REPO_ROOT/"}) and STEM_SPARKLE_TEST_KEY is not set, so the bundle has no SUPublicEDKey." >&2
  fi
fi

# A release thins the universal libraries some packages ship (HarfBuzzSharp, SkiaSharp) and Sparkle's universal
# framework to this build's architecture: the other half is dead weight in a per-architecture download.
if [[ "$release" == 1 ]]; then
  case "$rid" in osx-arm64) want_arch=arm64 ;; *) want_arch=x86_64 ;; esac
  while IFS= read -r -d '' file; do
    file "$file" | grep -q "Mach-O universal" || continue
    # Written back over the original (not moved) so the file keeps its mode: Sparkle's Autoupdate must stay executable.
    lipo "$file" -thin "$want_arch" -output "$file.thin" && cat "$file.thin" > "$file" && rm -f "$file.thin"
  done < <(find "$app/Contents/MacOS" "$app/Contents/Frameworks" -type f -print0 2>/dev/null)
fi

# --- the model templates (D7): weightless Core ML templates and their mappings, never weights ---
# The app builds the model on the user's Mac from Meta's checkpoint (downloaded after the user agrees) and these
# templates, whose weight regions are all zero. They are generated, not committed: scripts/make_template.py writes them
# reproducibly (same toolchain, same bytes) into native/artifacts/model-templates/, and DefaultManifest.cs pins each
# file's SHA-256. Both RIDs bundle the same four files. STEM_MODEL_TEMPLATES points at another folder. A release stops
# when a file is missing or not the pinned one; a dev build warns and leaves them out (model setup then says the
# template is missing).
templates_src="${STEM_MODEL_TEMPLATES:-$artifacts/model-templates}"
pins="$native/src/StemSplitter.Core/Models/DefaultManifest.cs"
template_files=(htdemucs.net.mlpackage.zip htdemucs.net.mlpackage.mapping.json
                htdemucs.macos14.net.mlpackage.zip htdemucs.macos14.net.mlpackage.mapping.json)
templates_note="none (model setup will say the template is missing)"
template_problem=""
for f in "${template_files[@]}"; do
  if [[ ! -f "$templates_src/$f" ]]; then template_problem="$templates_src/$f is missing"; break; fi
  h="$(shasum -a 256 "$templates_src/$f" | cut -d' ' -f1)"
  if ! grep -q "\"$h\"" "$pins"; then template_problem="$f (SHA-256 $h) is not the template DefaultManifest.cs pins"; break; fi
done
if [[ -z "$template_problem" ]]; then
  mkdir -p "$app/Contents/Resources/templates"
  for f in "${template_files[@]}"; do cp "$templates_src/$f" "$app/Contents/Resources/templates/$f"; done
  templates_note="${#template_files[@]} files from $templates_src, each pinned"
else
  fix="native/spikes/engine/.venv-export/bin/python scripts/make_template.py --out native/artifacts/model-templates"
  if [[ "$release" == 1 ]]; then
    echo "make-app.sh: a release bundles the model templates, but $template_problem. Build them with: $fix" >&2
    exit 1
  fi
  echo "Warning: no model templates bundled: $template_problem. Build them with: $fix" >&2
fi

icon_key=""
if [[ -f "$here/StemSplitter.icns" ]]; then
  cp "$here/StemSplitter.icns" "$app/Contents/Resources/StemSplitter.icns"
  icon_key="  <key>CFBundleIconFile</key><string>StemSplitter</string>"
fi

cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key><string>$bundle_id</string>
  <key>CFBundleName</key><string>Stem Splitter</string>
  <key>CFBundleDisplayName</key><string>Stem Splitter</string>
  <key>CFBundleExecutable</key><string>$exe</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$version</string>
  <key>CFBundleVersion</key><string>$build</string>
  <key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
$icon_key
  <key>LSMinimumSystemVersion</key><string>14.2</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.music</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSSupportsAutomaticGraphicsSwitching</key><true/>
  <key>NSMicrophoneUsageDescription</key>
  <string>Stem Splitter listens to a microphone or instrument you choose so you can hear yourself over the stems, and records what you play.</string>
  <key>NSAudioCaptureUsageDescription</key>
  <string>Stem Splitter listens to the audio an app or this Mac is playing so it can separate it into stems live. Nothing is sent anywhere.</string>
  <key>CFBundleURLTypes</key>
  <array>
    <dict>
      <key>CFBundleURLName</key><string>$bundle_id</string>
      <key>CFBundleURLSchemes</key><array><string>$link_scheme</string></array>
      <key>CFBundleTypeRole</key><string>Viewer</string>
    </dict>
  </array>
  <key>SUEnableAutomaticChecks</key><true/>
  <key>SUScheduledCheckInterval</key><integer>86400</integer>
$([[ -n "$su_feed" ]] && echo "  <key>SUFeedURL</key><string>$su_feed</string>")
$([[ -n "$su_key" ]] && echo "  <key>SUPublicEDKey</key><string>$su_key</string>")
</dict>
</plist>
PLIST
plutil -lint "$app/Contents/Info.plist" >/dev/null

# --- sign ---
identity="${STEM_CODESIGN_IDENTITY:-}"
wanted_kind="Apple Development"
[[ "$release" == 1 ]] && wanted_kind="Developer ID Application"
if [[ -z "$identity" ]]; then
  identity="$(security find-identity -v -p codesigning 2>/dev/null | awk -v k="\"$wanted_kind" 'index($0, k) { print $2; exit }')"
fi
if [[ "$release" == 1 && -z "$identity" ]]; then
  echo "make-app.sh: a release build needs a \"Developer ID Application\" identity in the keychain (or STEM_CODESIGN_IDENTITY); none was found." >&2
  exit 1
fi

# Runs codesign with a time limit: a keychain prompt that nobody answers must not hang the build. A release signature
# adds the hardened runtime and a secure timestamp (which asks Apple's server, hence the longer limit), and the
# entitlements on the program and the bundle (the third argument).
sign() {
  local id="$1" target="$2" ents="${3:-}" limit=60
  local args=(--force --sign "$id" --timestamp=none)
  if [[ "$release" == 1 ]]; then
    args=(--force --sign "$id" --timestamp --options runtime)
    [[ -n "$ents" ]] && args+=(--entitlements "$ents")
    limit=180
  fi
  codesign "${args[@]}" "$target" >/dev/null 2>"$sign_err" &
  local pid=$! waited=0
  while kill -0 "$pid" 2>/dev/null; do
    if (( waited >= limit )); then kill "$pid" 2>/dev/null || true; return 1; fi
    sleep 1; waited=$((waited + 1))
  done
  wait "$pid"
}

# Inside out, in a fixed order (distribution-plan.md, Signing and Bundle Identity): Sparkle's helpers and then its
# framework, every library beside the program (sorted, never file-system order: codesign refuses a program whose
# library beside it is still unsigned), the program, the bundle. Never --deep.
sign_bundle() {
  local id="$1" file fw="$app/Contents/Frameworks/Sparkle.framework"
  if [[ -d "$fw" ]]; then
    sign "$id" "$fw/Versions/B/Autoupdate" || return 1
    sign "$id" "$fw/Versions/B/Updater.app" || return 1
    sign "$id" "$fw" || return 1
  fi
  while IFS= read -r -d '' file; do
    if file "$file" | grep -q "Mach-O"; then sign "$id" "$file" || return 1; fi
  done < <(find "$app/Contents/MacOS" -type f ! -path "$app/Contents/MacOS/$exe" -print0 | LC_ALL=C sort -z)
  sign "$id" "$app/Contents/MacOS/$exe" "$entitlements" || return 1
  sign "$id" "$app" "$entitlements"
}

signed_with="ad hoc"
if [[ -n "$identity" ]]; then
  if sign_bundle "$identity"; then
    signed_with="$(codesign -dvv "$app" 2>&1 | sed -n 's/^Authority=\(.*\)/\1/p' | head -n 1)"
    [[ -n "$signed_with" ]] || signed_with="$identity"
  elif [[ "$release" == 1 ]]; then
    echo "make-app.sh: release signing with $identity failed: $(tr '\n' ' ' < "$sign_err")" >&2
    exit 1
  else
    echo "Warning: signing with the identity $identity failed ($(tr '\n' ' ' < "$sign_err")). Falling back to an ad hoc signature." >&2
    identity=""
  fi
fi
if [[ -z "$identity" ]]; then
  sign_bundle "-" || { echo "Ad hoc signing failed: $(tr '\n' ' ' < "$sign_err")" >&2; exit 1; }
  echo "Warning: no Apple Development identity was used, so the app is signed ad hoc. macOS will ask for the microphone and system-audio permissions again after every rebuild." >&2
fi
rm -f "$sign_err"

codesign --verify --deep --strict "$app"
echo "Built    $app"
echo "Version  $version (build $build), bundle id $bundle_id, $rid"
echo "Signed   $signed_with$([[ "$release" == 1 ]] && echo ", hardened runtime, timestamp, release entitlements")"
echo "Links    $link_scheme://"
echo "Songs    of older versions: $([[ "$release" == 1 ]] && echo "MOVED into the shared library at the first start" || echo "left alone (dev build)")"
echo "Models   templates: $templates_note"
echo "Updates  $updates_note"
echo "Start it with: open \"$app\""
