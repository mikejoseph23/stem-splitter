#!/usr/bin/env bash
# Windows release settings (W5), on top of release-common.sh. Source it; it does nothing on its own.

source "$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/release-common.sh"

WIN_DIR="$BUILD_DIR/windows"
WIN_RID="win-x64"
WIN_ARCH="x64"
WIN_RELEASE_DIR="$RELEASE_DIR/windows"          # gitignored: MSIs and their build records
MSI_SUPPORT="$WIN_DIR/msi_support.py"

# The name the Authenticode certificate carries (Azure Artifact Signing, account interapp-signing). The app refuses an
# update signed by anyone else; changing it means every installed copy refuses updates until reinstalled by hand.
WIN_PUBLISHER="${STEM_WIN_PUBLISHER:-Interapp Development, Inc.}"

# The update feed, one per Windows architecture, next to the MSIs on the download host. Fixed once published.
win_feed_filename() { echo "latest-$WIN_RID.json"; }
win_feed_url()      { echo "${PUBLIC_BASE_URL}$(win_feed_filename)"; }
msi_filename()      { echo "$FILE_STEM-$1-$WIN_ARCH.msi"; }                # <version>
msi_not_shippable() { echo "$FILE_STEM-$1-$WIN_ARCH-NOT-SHIPPABLE.msi"; }  # <version>

# The Windows build machine: BEAST (MSVC for stemaudio.dll, the WiX SDK in its NuGet cache, the signing client).
WIN_HOST="${STEM_WIN_HOST:-michaeljoseph@192.168.50.39}"
WIN_TASK="StemSplitterRemoteMsiBuild"
WIN_TASK_SCRIPT='C:\tools\remote-build\run-stem-splitter-msi-build.ps1'
WIN_JOB_DIR='C:\temp\stem-splitter-build'

WIN_SSH_OPTS=(-o BatchMode=yes -o ConnectTimeout=15 -o LogLevel=ERROR)

# A PowerShell script on the Windows host (SSH lands in cmd.exe, so the script travels UTF-16LE base64). Keep each one
# short: the command line has a length ceiling.
win_ps() {
  local host="$1" script="$2" enc
  enc="$(printf '%s' "\$ProgressPreference = 'SilentlyContinue'; $script" | iconv -f UTF-8 -t UTF-16LE | base64 | tr -d '\n')"
  ssh "${WIN_SSH_OPTS[@]}" "$host" "powershell -NoProfile -NonInteractive -EncodedCommand $enc" | tr -d '\r'
}

# The one-time owner step for signed builds, printed when the task is missing.
win_task_owner_step() {
  cat >&2 <<EOF

  OWNER STEP (once, at an RDP console on BEAST, as michaeljoseph): signed MSIs are built by a scheduled task that
  runs with a stored password, because Azure Artifact Signing needs a password logon (DPAPI), which an SSH session
  does not have. This script never sees or stores the password.
    1. PowerShell (one line; /rp * asks for the password):
       schtasks /create /tn "$WIN_TASK" /ru michaeljoseph /rp * /rl LIMITED /f /sc ONCE /st 00:00 /sd 01/01/2020 /tr "powershell.exe -NoProfile -ExecutionPolicy Bypass -File $WIN_TASK_SCRIPT"
    2. Copy LymeScribe's signing metadata (same account and profile) for Stem Splitter:
       Copy-Item C:\\git\\lymescribe\\deploy\\sign-metadata.json C:\\tools\\remote-build\\stem-splitter-sign-metadata.json
  Then run build-msi.sh again. For a test build without signing: --unsigned (the MSI is named NOT-SHIPPABLE).
EOF
}
