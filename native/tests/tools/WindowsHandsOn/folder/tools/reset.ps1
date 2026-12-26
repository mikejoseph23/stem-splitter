$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path -Parent $PSScriptRoot
. "$PSScriptRoot\stop.ps1"
try {
    Stop-Test $root
    if (Test-Path -LiteralPath "$root\local") { Remove-Item -LiteralPath "$root\local" -Recurse -Force }
    Copy-Item -LiteralPath "$root\start" -Destination "$root\local" -Recurse
} catch { Write-Host "The reset did not work: $_"; exit 1 }
