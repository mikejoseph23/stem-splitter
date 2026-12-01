#!/usr/bin/env bash
# STUB. Filled in by M11 (CLI and host) and M14 (file player sign-off).
#
# Will: publish StemSplitter.App for osx-arm64, wrap the output in "Stem Splitter.app" (bundle id
# net.iadev.stem-splitter, version from Directory.Build.props, NSAudioCaptureUsageDescription and the microphone
# usage string in Info.plist), copy the shim dylibs into Contents/Frameworks, and sign it with the Apple Development
# identity already in the login keychain (a stable identity, so macOS keeps permission grants across rebuilds).
# Output: native/artifacts/app/Stem Splitter.app. Launch it with `open`, never by running the binary inside it.
set -euo pipefail
echo "make-app.sh is a stub: it will build and sign 'Stem Splitter.app' into native/artifacts/app/ (see M14)."
