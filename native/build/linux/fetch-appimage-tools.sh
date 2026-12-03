#!/usr/bin/env bash
# Fetches what build-appimage.sh packs with, each pinned by version and SHA-256, into native/artifacts/appimage-tools/
# (gitignored). Only the first run needs the network; a file already there with the pinned hash is kept, and a file
# with any other hash is thrown away and fetched again. A mismatch after a download fails and keeps nothing.
#
#   appimagetool-x86_64.AppImage  appimagetool 1.9.1 (MIT), which runs mksquashfs (bundled inside it) and writes the image
#   runtime-x86_64                the type 2 AppImage runtime, release 20251108 (MIT): static, needs no libfuse2 on the
#                                 user's machine (fusermount3 or fusermount, or --appimage-extract-and-run without FUSE)
#   libice6_*.deb, libsm6_*.deb   Ubuntu 20.04's libICE.so.6 and libSM.so.6 (X11 licence, MIT style). Avalonia's X11
#                                 backend loads both at start, and WSLg and minimal desktops lack them, so the AppImage
#                                 carries them beside the program (where .NET's DllImport looks first).
#
#   native/build/linux/fetch-appimage-tools.sh          # fetch if needed; prints the folder on stdout
#
# STEM_APPIMAGE_TOOLS_CACHE names an extra folder to look in first and to keep copies in (several checkouts share one
# download); the hash is checked whichever copy is used. None of these files is ever committed.
set -euo pipefail

# ---- The pins: change a version and its hash together (GitHub's asset digest; Launchpad for the .debs). ----
APPIMAGETOOL_VERSION="1.9.1"
PINS=(
  "appimagetool-x86_64.AppImage|https://github.com/AppImage/appimagetool/releases/download/$APPIMAGETOOL_VERSION/appimagetool-x86_64.AppImage|ed4ce84f0d9caff66f50bcca6ff6f35aae54ce8135408b3fa33abfc3cb384eb0"
  "runtime-x86_64|https://github.com/AppImage/type2-runtime/releases/download/20251108/runtime-x86_64|2fca8b443c92510f1483a883f60061ad09b46b978b2631c807cd873a47ec260d"
  "libice6_1.0.10-0ubuntu1_amd64.deb|https://launchpad.net/ubuntu/+archive/primary/+files/libice6_1.0.10-0ubuntu1_amd64.deb|fb58c7715d4b208f65837f36d1ac4b505a98269772d9a899e155ac123eca2c43"
  "libsm6_1.2.3-1_amd64.deb|https://launchpad.net/ubuntu/+archive/primary/+files/libsm6_1.2.3-1_amd64.deb|2623a68d8c55ceec8bad20483197d39db3cd7a67d730fa464fbc171e72705662"
)

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
dir="$(cd "$here/../.." && pwd)/artifacts/appimage-tools"
cache="${STEM_APPIMAGE_TOOLS_CACHE:-}"
mkdir -p "$dir"

sha_of() { if command -v sha256sum >/dev/null; then sha256sum "$1" | awk '{print $1}'; else shasum -a 256 "$1" | awk '{print $1}'; fi; }

for pin in "${PINS[@]}"; do
  IFS='|' read -r name url sha <<<"$pin"
  file="$dir/$name"
  if [[ -f "$file" && "$(sha_of "$file")" != "$sha" ]]; then
    echo "fetch-appimage-tools: discarding $name (hash does not match the pin)" >&2
    rm -f "$file"
  fi
  if [[ ! -f "$file" && -n "$cache" && -f "$cache/$name" && "$(sha_of "$cache/$name")" == "$sha" ]]; then
    cp "$cache/$name" "$file"
  fi
  if [[ ! -f "$file" ]]; then
    echo "fetch-appimage-tools: downloading $name" >&2
    part="$file.part.$$"
    if ! curl -fsSL --retry 2 --proto '=https' --proto-redir '=https' -o "$part" "$url"; then
      rm -f "$part"
      echo "fetch-appimage-tools: could not download $url (the first build needs the network)" >&2
      exit 1
    fi
    got="$(sha_of "$part")"
    if [[ "$got" != "$sha" ]]; then
      rm -f "$part"
      echo "fetch-appimage-tools: SHA-256 mismatch for $name: expected $sha, got $got. Nothing was kept." >&2
      exit 1
    fi
    mv -f "$part" "$file"
  fi
  if [[ -n "$cache" && ! -f "$cache/$name" ]]; then mkdir -p "$cache" && cp "$file" "$cache/$name" || true; fi
done
chmod 0755 "$dir/appimagetool-x86_64.AppImage" "$dir/runtime-x86_64"
echo "$dir"
