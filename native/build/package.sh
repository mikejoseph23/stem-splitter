#!/usr/bin/env bash
# STUB, and it stays a stub in v1. This is the signed-installer seam.
#
# A later release step would: take the app bundle from make-app.sh, sign it with the Developer ID Application
# identity, notarize it, and wrap it in a disk image or installer package. Nothing in v1 needs it: the owner runs
# the build on his own Mac Studio.
set -euo pipefail
echo "package.sh is a stub: signed, notarized installers are out of scope for v1."
