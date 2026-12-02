#!/usr/bin/env bash
# Builds "Stem Splitter.app" for this Mac into native/artifacts/ and signs it.
#
#   native/build/make-app.sh
#   STEM_APP_RID=osx-x64 native/build/make-app.sh      # the Intel app, into native/artifacts/app-osx-x64/
#   BenchmarkReportEmail=you@example.com native/build/make-app.sh   # address the benchmark window's email to you
#   open "native/artifacts/Stem Splitter.app"       # always launch with `open`, never the binary inside it
#   STEM_APP_DIR=native/artifacts/fixcheck native/build/make-app.sh   # a second bundle, leaving the main one alone
#
# Publishes StemSplitter.App self-contained for osx-arm64 or osx-x64 (no .NET install needed to run it), wraps the output in a
# bundle (bundle id net.iadev.stem-splitter, the version from Directory.Build.props, the microphone and system-audio
# usage strings macOS shows in its permission prompts), checks the shim libraries (libstemaudio, libstemmodel, libstemcapture) came
# along, and signs the bundle.
#
# Signing: the first "Apple Development" identity in the keychain, so macOS keeps the permission grants across rebuilds
# (STEM_CODESIGN_IDENTITY overrides it with a name or a hash). With no identity, or when signing fails (a keychain
# password prompt nobody answers, say), the bundle is signed ad hoc and macOS will ask for permissions again after every
# rebuild. This script never creates or changes a keychain item or a certificate.
#
# The app finds the Python engine's .venv by walking up from where it sits to the folder holding pyproject.toml, so
# keep the checkout where it is (or set STEM_PYTHON). Nothing here needs sudo.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
native="$(cd "$here/.." && pwd)"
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
bundle_id="net.iadev.stem-splitter"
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
  -p:DebugType=none -p:GenerateDocumentationFile=false \
  -o "$publish" --nologo -v q

[[ -x "$publish/$exe" ]] || { echo "The publish did not produce $publish/$exe." >&2; exit 1; }
for lib in libstemaudio.dylib libstemmodel.dylib libstemcapture.dylib; do
  [[ -f "$publish/$lib" ]] || { echo "$lib is missing from the publish. Build the shims first (native/shim/*/build.sh), then run this again." >&2; exit 1; }
done

# --- assemble the bundle ---
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp -R "$publish/." "$app/Contents/MacOS/"
chmod +x "$app/Contents/MacOS/$exe"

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
  <key>CFBundleVersion</key><string>$version</string>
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
</dict>
</plist>
PLIST
plutil -lint "$app/Contents/Info.plist" >/dev/null

# --- sign ---
identity="${STEM_CODESIGN_IDENTITY:-}"
if [[ -z "$identity" ]]; then
  identity="$(security find-identity -v -p codesigning 2>/dev/null | awk '/"Apple Development/ { print $2; exit }')"
fi

# Runs codesign with a time limit: a keychain prompt that nobody answers must not hang the build.
sign() {
  local id="$1" target="$2"
  codesign --force --sign "$id" --timestamp=none "$target" >/dev/null 2>"$sign_err" &
  local pid=$! waited=0
  while kill -0 "$pid" 2>/dev/null; do
    if (( waited >= 60 )); then kill "$pid" 2>/dev/null || true; return 1; fi
    sleep 1; waited=$((waited + 1))
  done
  wait "$pid"
}

# Inside out: every loose library and program first, then the bundle.
sign_bundle() {
  local id="$1" file
  while IFS= read -r -d '' file; do
    if file "$file" | grep -q "Mach-O"; then sign "$id" "$file" || return 1; fi
  done < <(find "$app/Contents/MacOS" -type f -print0)
  sign "$id" "$app"
}

signed_with="ad hoc"
if [[ -n "$identity" ]]; then
  if sign_bundle "$identity"; then
    signed_with="$(codesign -dvv "$app" 2>&1 | sed -n 's/^Authority=\(.*\)/\1/p' | head -n 1)"
    [[ -n "$signed_with" ]] || signed_with="$identity"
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
echo "Version  $version, bundle id $bundle_id, $rid"
echo "Signed   $signed_with"
echo "Start it with: open \"$app\""
