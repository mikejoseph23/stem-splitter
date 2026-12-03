#!/usr/bin/env bash
# Fetches Sparkle's release tarball at a pinned version, checks its SHA-256 and unpacks it into
# native/artifacts/sparkle/<version>/ (gitignored). The updater shim (native/shim/stemupdater-mac) links against the
# Sparkle.framework there, make-app.sh embeds it, and package.sh signs appcast items with its bin/sign_update.
#
#   native/build/fetch-sparkle.sh                     # fetch if needed; prints the unpacked folder on stdout
#   native/build/fetch-sparkle.sh --print framework   # .../Sparkle.framework
#   native/build/fetch-sparkle.sh --print sign_update # .../bin/sign_update
#
# Only the first run needs the network: the tarball is kept next to the unpacked copy, and a run that finds the
# unpacked copy (stamped with the pinned hash) does nothing. STEM_SPARKLE_CACHE names an extra folder to look in for
# the tarball first and to keep a copy in (so several checkouts of this repo share one download); the hash is checked
# whichever copy is used. A hash mismatch fails and leaves nothing unpacked.
#
# Sparkle is MIT (THIRD-PARTY-NOTICES.md). The tarball and the framework are never committed.
set -euo pipefail

# ---- The pin: change both together, from the GitHub release page (the asset's sha256 digest). ----
SPARKLE_VERSION="2.10.1"
SPARKLE_SHA256="1a856d2a9edb8e628de88121d7be04cf0e2167f8641650b78fca00b14244cf27"

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
native="$(cd "$here/.." && pwd)"
root="$native/artifacts/sparkle"
tarball_name="Sparkle-$SPARKLE_VERSION.tar.xz"
url="https://github.com/sparkle-project/Sparkle/releases/download/$SPARKLE_VERSION/$tarball_name"
dir="$root/$SPARKLE_VERSION"
stamp="$dir/.sha256"

print=""
case "${1:-}" in
  "") ;;
  --print)
    case "${2:-}" in
      dir|framework|sign_update) print="$2" ;;
      *) echo "usage: fetch-sparkle.sh [--print dir|framework|sign_update]" >&2; exit 2 ;;
    esac ;;
  *) echo "usage: fetch-sparkle.sh [--print dir|framework|sign_update]" >&2; exit 2 ;;
esac

emit() {
  case "${print:-dir}" in
    dir)         echo "$dir" ;;
    framework)   echo "$dir/Sparkle.framework" ;;
    sign_update) echo "$dir/bin/sign_update" ;;
  esac
}

sha_of() { shasum -a 256 "$1" | awk '{print $1}'; }

if [[ -f "$stamp" && "$(cat "$stamp")" == "$SPARKLE_SHA256" && -d "$dir/Sparkle.framework" && -x "$dir/bin/sign_update" ]]; then
  emit
  exit 0
fi

mkdir -p "$root"
tarball="$root/$tarball_name"
cache="${STEM_SPARKLE_CACHE:-}"

# A kept copy whose hash is wrong (truncated, or a different file) is thrown away and fetched again.
if [[ -f "$tarball" && "$(sha_of "$tarball")" != "$SPARKLE_SHA256" ]]; then
  echo "fetch-sparkle: discarding $tarball (hash does not match the pin)" >&2
  rm -f "$tarball"
fi
if [[ ! -f "$tarball" && -n "$cache" && -f "$cache/$tarball_name" && "$(sha_of "$cache/$tarball_name")" == "$SPARKLE_SHA256" ]]; then
  cp "$cache/$tarball_name" "$tarball"
  echo "fetch-sparkle: using $cache/$tarball_name" >&2
fi
if [[ ! -f "$tarball" ]]; then
  echo "fetch-sparkle: downloading Sparkle $SPARKLE_VERSION" >&2
  part="$tarball.part.$$"
  trap 'rm -f "$part"' EXIT
  if ! curl -fsSL --retry 2 --proto '=https' -o "$part" "$url"; then
    echo "fetch-sparkle: could not download $url (the first build needs the network; later ones use the kept copy)" >&2
    exit 1
  fi
  got="$(sha_of "$part")"
  if [[ "$got" != "$SPARKLE_SHA256" ]]; then
    echo "fetch-sparkle: SHA-256 mismatch for $tarball_name: expected $SPARKLE_SHA256, got $got. Nothing was unpacked." >&2
    exit 1
  fi
  mv -f "$part" "$tarball"
  trap - EXIT
fi
if [[ -n "$cache" && ! -f "$cache/$tarball_name" ]]; then
  mkdir -p "$cache" && cp "$tarball" "$cache/$tarball_name" || true
fi

# Unpack into a fresh folder, then move it into place, so a half-unpacked copy is never mistaken for a good one (and two
# builds running at once do not unpack over each other).
tmp="$root/.unpack.$$"
rm -rf "$tmp"
mkdir -p "$tmp"
trap 'rm -rf "$tmp"' EXIT
tar -xJf "$tarball" -C "$tmp"
if [[ ! -d "$tmp/Sparkle.framework" || ! -x "$tmp/bin/sign_update" ]]; then
  echo "fetch-sparkle: $tarball_name does not hold Sparkle.framework and bin/sign_update where expected" >&2
  exit 1
fi
echo "$SPARKLE_SHA256" >"$tmp/.sha256"
rm -rf "$dir"
mv "$tmp" "$dir"
trap - EXIT
echo "fetch-sparkle: Sparkle $SPARKLE_VERSION unpacked in $dir" >&2
emit
