#!/usr/bin/env bash
# Linux release settings (L2), on top of release-common.sh. Source it; it does nothing on its own.

source "$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/release-common.sh"

LINUX_DIR="$BUILD_DIR/linux"
LINUX_RID="linux-x64"
LINUX_ARCH="x86_64"                              # the AppImage convention for the file name and appimagetool's ARCH
LINUX_RELEASE_DIR="$RELEASE_DIR/linux"           # gitignored: AppImages and their build records
APPIMAGE_SUPPORT="$LINUX_DIR/appimage_support.py"
APP_ID="$BUNDLE_ID"                              # net.iadev.stem-splitter: the desktop entry's and the icon's name

# The update feed, next to the AppImage on the download host. Fixed once published.
linux_feed_filename()  { echo "latest-$LINUX_RID.json"; }
linux_feed_url()       { echo "${PUBLIC_BASE_URL}$(linux_feed_filename)"; }
appimage_filename()    { echo "$FILE_STEM-$1-$LINUX_ARCH.AppImage"; }                 # <version>
appimage_not_shippable() { echo "$FILE_STEM-$1-$LINUX_ARCH-NOT-SHIPPABLE.AppImage"; } # <version>

# The Linux machine that runs appimagetool: BEAST's WSL (Ubuntu 24.04; mksquashfs and FUSE are not needed, the pinned
# appimagetool brings its own and runs extracted). A Linux host runs it locally instead (STEM_LINUX_HOST=local, or
# automatically when this script itself runs on Linux).
LINUX_HOST="${STEM_LINUX_HOST:-michaeljoseph@192.168.50.39}"
LINUX_WSL_DISTRO="${STEM_LINUX_WSL_DISTRO:-Ubuntu}"
LINUX_SSH_OPTS=(-o BatchMode=yes -o ConnectTimeout=15 -o LogLevel=ERROR)

linux_is_local() { [[ "$(uname -s)" == "Linux" || "$LINUX_HOST" == "local" ]]; }

# release-common.sh's helpers use the Mac's stat and shasum; these work on either system.
if [[ "$(uname -s)" == "Linux" ]]; then
  sha256_of() { sha256sum "$1" | awk '{print $1}'; }
  size_of()   { stat -c%s "$1"; }
fi

# A bash script on the Linux builder. On BEAST, SSH lands in cmd.exe, so the script travels base64-encoded into WSL.
linux_sh() {
  local script="$1" b64
  if linux_is_local; then bash -c "$script"; return; fi
  b64="$(printf '%s' "$script" | base64 | tr -d '\n')"
  ssh "${LINUX_SSH_OPTS[@]}" "$LINUX_HOST" "wsl -d $LINUX_WSL_DISTRO -e bash -c \"echo $b64 | base64 -d | bash\"" | tr -d '\r'
}

# The Windows-side path of a WSL user's file is not needed: files travel through the Windows profile folder, which WSL
# sees under /mnt/c/Users/<user>/. scp lands there; linux_sh reads it.
linux_windows_profile_in_wsl() { echo "/mnt/c/Users/${LINUX_HOST%@*}"; }
