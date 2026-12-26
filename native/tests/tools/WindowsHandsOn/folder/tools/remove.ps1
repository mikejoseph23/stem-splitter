$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path -Parent $PSScriptRoot
. "$PSScriptRoot\stop.ps1"
if (-not (Test-Path -LiteralPath "$root\app\PlayMusicOnline.exe") -or -not (Test-Path -LiteralPath "$root\start")) { Write-Host "$root is not the test folder. Nothing was deleted."; exit 1 }
try {
    Stop-Test $root
    Remove-Item -LiteralPath $root -Recurse -Force
} catch { Write-Host "Not everything could be deleted: $_"; Write-Host "Close windows that show $root and delete it by hand."; exit 1 }
