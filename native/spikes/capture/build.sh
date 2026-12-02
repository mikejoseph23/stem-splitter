#!/usr/bin/env bash
# Builds the M15 capture probe into native/artifacts/capture-probe/ (gitignored):
#
#   "Stem Splitter Probe.app"  bundle id net.iadev.stem-splitter (the real app's), signed with the same Apple Development
#                              identity as native/build/make-app.sh, so a permission granted to the probe holds for the
#                              product. Contents: the .NET probe (self-contained, single file), libstemcaptureprobe
#                              (process taps), libstemaudio (input device).
#   "Tone Source.app"          bundle id net.iadev.stem-splitter.tone-source, ad hoc: a test source with a bundle id.
#
#   native/spikes/capture/build.sh
#   open -n -W --stdout out.txt --stderr err.txt "native/artifacts/capture-probe/Stem Splitter Probe.app" --args list
#
# Always launch the probe with `open`: macOS attributes the permission prompt to whatever launched the binary.
# No admin rights needed.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
native="$(cd "$here/../.." && pwd)"
out="$native/artifacts/capture-probe"
app="$out/Stem Splitter Probe.app"
tone="$out/Tone Source.app"
mkdir -p "$out/lib"

# --- native libraries ---
clang -fobjc-arc -O2 -shared -arch arm64 -mmacosx-version-min=14.2 -fvisibility=hidden -Wall -Wextra -Wno-unused-parameter \
  -install_name @rpath/libstemcaptureprobe.dylib -o "$out/lib/libstemcaptureprobe.dylib" "$here/probe/StemCaptureProbe.m" \
  -framework Foundation -framework CoreAudio -framework AudioToolbox
clang -fobjc-arc -O2 -arch arm64 -mmacosx-version-min=14.2 -Wall -o "$out/tapctl" "$here/probe/tapctl.m" \
  -framework Foundation -framework CoreAudio
"$native/shim/stemaudio/build.sh" >/dev/null
stemaudio="$native/src/StemSplitter.Platform/runtimes/osx-arm64/native/libstemaudio.dylib"

# --- .NET probe ---
rm -rf "$out/publish"
"$native/dotnet.sh" publish "$here/ProbeApp/ProbeApp.csproj" -c Release -r osx-arm64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=false -p:DebugType=none \
  -o "$out/publish" --nologo -v q

# --- probe bundle ---
rm -rf "$app"
mkdir -p "$app/Contents/MacOS"
cp -R "$out/publish/." "$app/Contents/MacOS/"
cp "$out/lib/libstemcaptureprobe.dylib" "$stemaudio" "$app/Contents/MacOS/"
cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key><string>net.iadev.stem-splitter</string>
  <key>CFBundleName</key><string>Stem Splitter</string>
  <key>CFBundleDisplayName</key><string>Stem Splitter</string>
  <key>CFBundleExecutable</key><string>StemCaptureProbe</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>0.3.0</string>
  <key>CFBundleVersion</key><string>0.3.0.${PROBE_BUILD:-1}</string>
  <key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
  <key>LSMinimumSystemVersion</key><string>14.2</string>
  <key>LSUIElement</key><true/>
  <key>NSMicrophoneUsageDescription</key>
  <string>Stem Splitter listens to a microphone or instrument you choose so you can hear yourself over the stems, and records what you play.</string>
  <key>NSAudioCaptureUsageDescription</key>
  <string>Stem Splitter listens to the audio an app or this Mac is playing so it can separate it into stems live. Nothing is sent anywhere.</string>
</dict>
</plist>
PLIST
plutil -lint "$app/Contents/Info.plist" >/dev/null

# --- tone source bundle ---
rm -rf "$tone"
mkdir -p "$tone/Contents/MacOS"
clang -O2 -arch arm64 -mmacosx-version-min=14.2 -Wall -o "$tone/Contents/MacOS/ToneSource" "$here/tone-source/ToneSource.c" \
  -framework AudioToolbox -framework CoreAudio
cat > "$tone/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key><string>net.iadev.stem-splitter.tone-source</string>
  <key>CFBundleName</key><string>Tone Source</string>
  <key>CFBundleExecutable</key><string>ToneSource</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>1.0</string>
  <key>LSUIElement</key><true/>
</dict>
</plist>
PLIST
codesign --force --sign - "$tone" >/dev/null 2>&1

# --- sign the probe: same identity as make-app.sh, inside out ---
identity="${STEM_CODESIGN_IDENTITY:-$(security find-identity -v -p codesigning 2>/dev/null | awk '/"Apple Development/ { print $2; exit }')}"
[[ -n "$identity" ]] || { echo "no Apple Development identity; the grant would not survive a rebuild" >&2; exit 1; }
while IFS= read -r -d '' f; do
  if file "$f" | grep -q "Mach-O"; then codesign --force --sign "$identity" --timestamp=none "$f" >/dev/null; fi
done < <(find "$app/Contents/MacOS" -type f -print0)
codesign --force --sign "$identity" --timestamp=none "$app" >/dev/null
codesign --verify --strict "$app"
echo "built $app"
echo "built $tone"
