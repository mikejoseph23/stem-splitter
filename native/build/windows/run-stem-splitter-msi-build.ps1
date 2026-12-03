# native/build/windows/run-stem-splitter-msi-build.ps1
# ASCII ONLY (Windows PowerShell 5.1 in a scheduled task reads BOM-less files as cp1252).
#
# Deployed to BEAST at C:\tools\remote-build\run-stem-splitter-msi-build.ps1 by build-msi.sh and run ONLY by the
# scheduled task "StemSplitterRemoteMsiBuild", which the owner registers once at an RDP console with a stored password:
#
#   schtasks /create /tn "StemSplitterRemoteMsiBuild" /ru michaeljoseph /rp * /rl LIMITED /f /sc ONCE /st 00:00 /sd 01/01/2020 /tr "powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\tools\remote-build\run-stem-splitter-msi-build.ps1"
#
# Why a task: Azure Artifact Signing needs DPAPI, which needs a password logon; an SSH key logon has none (estate fact
# beast-signing-ssh-token-blocks-cng). The task never fires on its own (a start date in the past); build-msi.sh starts
# it with schtasks /run after writing the job file.
#
# It takes no arguments and does almost nothing itself: the job file names the stage folder build-msi.sh sent, and
# that folder's build-msi.ps1 (from the same commit as the app) builds and signs. The stage's result.json is the
# sentinel build-msi.sh polls for; if this wrapper cannot even start the build, it writes that file itself.
#
#   C:\temp\stem-splitter-build\job.json = { "stage": "C:\\Users\\<user>\\stem-msi\\stage" }

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$JobPath = 'C:\temp\stem-splitter-build\job.json'
$stage = $null
try {
    $job = Get-Content -Raw $JobPath | ConvertFrom-Json
    $stage = [string]$job.stage
    if (-not $stage -or -not (Test-Path (Join-Path $stage 'build-msi.ps1'))) { throw "the job names no stage with build-msi.ps1: $stage" }
    $log = Join-Path $stage 'build.log'
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $stage 'build-msi.ps1') -Stage $stage -Sign *> $log
    exit $LASTEXITCODE
}
catch {
    if ($stage -and (Test-Path $stage)) {
        $r = @{ ok = $false; error = ("run-stem-splitter-msi-build: " + $_.ToString()) } | ConvertTo-Json
        [System.IO.File]::WriteAllText((Join-Path $stage 'result.json'), $r, (New-Object System.Text.UTF8Encoding($false)))
    }
    exit 1
}
