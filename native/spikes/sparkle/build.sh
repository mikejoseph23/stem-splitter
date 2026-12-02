#!/usr/bin/env bash
# Builds the Sparkle spike into a temp folder: two copies of a throwaway Avalonia app (version N and N+1) with
# Sparkle.framework embedded, signed with the hardened runtime, plus a DMG of N+1, an EdDSA key pair and an appcast.
#
#   SPIKE_OUT=/tmp/x SPARKLE_DIR=/tmp/x/sparkle-2.10.1 native/spikes/sparkle/build.sh
#
#   SPIKE_OUT            where everything goes (required; keep it outside the repo: it holds the private key)
#   SPARKLE_DIR          an unpacked Sparkle-2.x.tar.xz from github.com/sparkle-project/Sparkle/releases (required)
#   SPIKE_RID            osx-arm64 (default) or osx-x64
#   SPIKE_BUNDLE_ID      default net.iadev.stem-splitter.sparkle-spike
#   SPIKE_PORT           the local feed's port, default 8399
#   SPIKE_STRIP_XPC=1    delete Sparkle's XPCServices folder (not needed outside the sandbox)
#   SPIKE_ARCHIVE        dmg (default) or zip: what the appcast enclosure is
#   STEM_CODESIGN_IDENTITY   default: the first "Apple Development" identity, as in native/build/make-app.sh
#   SPIKE_NEXT_IDENTITY      sign N+1 with another identity (Apple Development N to Developer ID N+1, say)
#   SPIKE_HW_REQ             adds <sparkle:hardwareRequirements> with this value to the appcast item (arm64)
#
# The private key is generated with openssl straight into $SPIKE_OUT/keys and never touches
# the keychain (Sparkle's generate_keys always writes the login keychain, which already holds LymeScribe's key).
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
native="$(cd "$here/../.." && pwd)"
out="${SPIKE_OUT:?set SPIKE_OUT to a temp folder}"
sparkle="${SPARKLE_DIR:?set SPARKLE_DIR to an unpacked Sparkle 2 release}"
rid="${SPIKE_RID:-osx-arm64}"
bundle_id="${SPIKE_BUNDLE_ID:-net.iadev.stem-splitter.sparkle-spike}"
port="${SPIKE_PORT:-8399}"
archive="${SPIKE_ARCHIVE:-dmg}"
case "$rid" in osx-arm64) arch=arm64 ;; osx-x64) arch=x86_64 ;; *) echo "SPIKE_RID: osx-arm64 or osx-x64" >&2; exit 2 ;; esac
mkdir -p "$out"/{lib,keys,feed}

identity="${STEM_CODESIGN_IDENTITY:-$(security find-identity -v -p codesigning | awk '/"Apple Development/ { print $2; exit }')}"
[[ -n "$identity" ]] || { echo "No Apple Development identity in the keychain." >&2; exit 1; }

# --- EdDSA keys (Sparkle's format: base64 of the 32-byte seed, base64 of the 32-byte public key) ---
if [[ ! -f "$out/keys/ed25519.priv" ]]; then
  ( umask 077
    openssl genpkey -algorithm ed25519 -out "$out/keys/ed25519.pem"
    # The last 32 bytes of the DER forms are the raw seed and the raw public key.
    openssl pkey -in "$out/keys/ed25519.pem" -outform DER | tail -c 32 | base64 > "$out/keys/ed25519.priv"
    openssl pkey -in "$out/keys/ed25519.pem" -pubout -outform DER | tail -c 32 | base64 > "$out/keys/ed25519.pub" )
fi
pubkey="$(cat "$out/keys/ed25519.pub")"

# --- shim ---
swiftc -O -emit-library -module-name StemUpdater -target "$arch-apple-macos14.0" \
  -F "$sparkle" -framework Sparkle \
  -Xlinker -rpath -Xlinker @executable_path/../Frameworks \
  -Xlinker -install_name -Xlinker @rpath/libstemupdater.dylib \
  -o "$out/lib/libstemupdater.dylib" "$here/shim/StemUpdater.swift"

# --- .NET app ---
rm -rf "$out/publish"
"$native/dotnet.sh" publish "$here/SpikeApp/SpikeApp.csproj" -c Release -r "$rid" --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=false -p:DebugType=none \
  -o "$out/publish" --nologo -v q

cat > "$out/entitlements.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>com.apple.security.cs.allow-jit</key><true/>
  <key>com.apple.security.device.audio-input</key><true/>
</dict>
</plist>
PLIST

sign() { codesign --force --options runtime --timestamp=none --sign "$sign_id" "$@" 2>/dev/null; }

# make_bundle <version> <build>
make_bundle() {
  local version="$1" build="$2"
  local app="$out/v$version/Sparkle Spike.app"
  rm -rf "$out/v$version"; mkdir -p "$app/Contents/MacOS" "$app/Contents/Frameworks"
  cp -R "$out/publish/." "$app/Contents/MacOS/"
  cp "$out/lib/libstemupdater.dylib" "$app/Contents/MacOS/"
  ditto "$sparkle/Sparkle.framework" "$app/Contents/Frameworks/Sparkle.framework"
  local fw="$app/Contents/Frameworks/Sparkle.framework"
  [[ "${SPIKE_STRIP_XPC:-0}" == 1 ]] && rm -rf "$fw/Versions/B/XPCServices" "$fw/XPCServices"
  cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key><string>$bundle_id</string>
  <key>CFBundleName</key><string>Sparkle Spike</string>
  <key>CFBundleExecutable</key><string>SparkleSpike</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$version</string>
  <key>CFBundleVersion</key><string>$build</string>
  <key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
  <key>LSMinimumSystemVersion</key><string>14.2</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSMicrophoneUsageDescription</key><string>Spike: never asks.</string>
  <key>SUFeedURL</key><string>http://127.0.0.1:$port/appcast.xml</string>
  <key>SUPublicEDKey</key><string>$pubkey</string>
  <key>SUEnableAutomaticChecks</key><false/>
  <key>SpikeLog</key><string>$out/spike.log</string>
</dict>
</plist>
PLIST
  # Inside out: Sparkle's helpers, the framework, every loose Mach-O, then the app with its entitlements.
  local n
  for n in "$fw/Versions/B/XPCServices/Downloader.xpc" "$fw/Versions/B/XPCServices/Installer.xpc" \
           "$fw/Versions/B/Autoupdate" "$fw/Versions/B/Updater.app"; do
    [[ -e "$n" ]] && sign --preserve-metadata=entitlements "$n"
  done
  sign "$fw"
  # Libraries before the program: codesign refuses a main executable whose unsigned dylib sits beside it, so the
  # result depends on find's order unless the libraries go first.
  while IFS= read -r -d '' n; do sign "$n"; done < <(find "$app/Contents/MacOS" -type f -name "*.dylib" -print0)
  while IFS= read -r -d '' n; do
    if file "$n" | grep -q "Mach-O" && [[ "$n" != *.dylib ]]; then sign "$n"; fi
  done < <(find "$app/Contents/MacOS" -type f -print0)
  sign --entitlements "$out/entitlements.plist" "$app"
  codesign --verify --deep --strict "$app"
}

sign_id="$identity"; make_bundle 0.3.0 1
sign_id="${SPIKE_NEXT_IDENTITY:-$identity}"; make_bundle 0.3.1 2

# --- the update archive and the appcast ---
rm -f "$out/feed/"SparkleSpike-*
if [[ "$archive" == zip ]]; then
  file_name="SparkleSpike-0.3.1.zip"
  ditto -c -k --sequesterRsrc --keepParent "$out/v0.3.1/Sparkle Spike.app" "$out/feed/$file_name"
else
  file_name="SparkleSpike-0.3.1.dmg"
  hdiutil create -quiet -volname "Sparkle Spike" -srcfolder "$out/v0.3.1/Sparkle Spike.app" -ov -format UDZO \
    "$out/feed/$file_name"
  codesign --force --timestamp=none --sign "$sign_id" "$out/feed/$file_name"
fi
sig_attrs="$("$sparkle/bin/sign_update" --ed-key-file "$out/keys/ed25519.priv" "$out/feed/$file_name")"

cat > "$out/feed/appcast.xml" <<XML
<?xml version="1.0" encoding="utf-8"?>
<rss version="2.0" xmlns:sparkle="http://www.andymatuschak.org/xml-namespaces/sparkle">
  <channel>
    <title>Sparkle Spike</title>
    <item>
      <title>Sparkle Spike 0.3.1</title>
      <description><![CDATA[<p>The spike's N+1.</p>]]></description>
      <pubDate>$(LC_ALL=C date -u "+%a, %d %b %Y %H:%M:%S +0000")</pubDate>
      <sparkle:version>2</sparkle:version>
      <sparkle:shortVersionString>0.3.1</sparkle:shortVersionString>
      <sparkle:minimumSystemVersion>14.2</sparkle:minimumSystemVersion>
      ${SPIKE_HW_REQ:+<sparkle:hardwareRequirements>$SPIKE_HW_REQ</sparkle:hardwareRequirements>}
      <enclosure url="http://127.0.0.1:$port/$file_name" $sig_attrs type="application/octet-stream" />
    </item>
  </channel>
</rss>
XML
echo "built  $out/v0.3.0/Sparkle Spike.app and v0.3.1, feed $out/feed ($file_name), signed by $identity"
