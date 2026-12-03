# Builds stemcapturewin.dll (win-x64) with MSVC into native\src\StemSplitter.Platform\runtimes\win-x64\native\ (gitignored),
# and the capctl.exe probe into native\artifacts\stemcapture-win\ (gitignored; never into runtimes\, which every build copies).
#
#   powershell -NoProfile -File build.ps1            # up to date check, then build
#   powershell -NoProfile -File build.ps1 -Force     # rebuild even when the DLL is newer than its sources
#   powershell -NoProfile -File build.ps1 -OutDir C:\somewhere   # put the DLL and capctl.exe there instead
#
# Needs Visual Studio (any edition, or the Build Tools) with the "Desktop development with C++" workload: cl.exe and the
# Windows SDK. No admin rights, no install step. From a Mac, build-win.sh copies the sources to a Windows machine, runs this
# script there and copies the DLL back.
#
# /MT links the C runtime statically, so the DLL needs only system DLLs (ole32 for COM, mmdevapi for
# ActivateAudioInterfaceAsync). /experimental:c11atomics: C11 <stdatomic.h> needs Visual Studio 2022 17.5.
[CmdletBinding()]
param(
    [switch]$Force,
    [string]$OutDir
)
$ErrorActionPreference = 'Stop'

$here = $PSScriptRoot
$toolDir = $null
if (-not $OutDir) {
    $OutDir = Join-Path $here '..\..\src\StemSplitter.Platform\runtimes\win-x64\native'
    $toolDir = Join-Path $here '..\..\artifacts\stemcapture-win'
}
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
if (-not $toolDir) { $toolDir = $OutDir }
New-Item -ItemType Directory -Force -Path $toolDir | Out-Null
$toolDir = (Resolve-Path $toolDir).Path
$dll = Join-Path $OutDir 'stemcapturewin.dll'

$sources = 'stemcapturewin.c', 'capctl.c', 'build.ps1' | ForEach-Object { Get-Item (Join-Path $here $_) }
if (-not $Force -and (Test-Path $dll)) {
    $built = (Get-Item $dll).LastWriteTimeUtc
    if (-not ($sources | Where-Object { $_.LastWriteTimeUtc -gt $built })) {
        Write-Output "stemcapturewin.dll (win-x64) is up to date"
        exit 0
    }
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path $vswhere)) { throw "vswhere.exe not found; install Visual Studio or the Build Tools with the C++ workload." }
$vsPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vsPath) { throw "No Visual Studio with the C++ x64 tools found." }
$vcvars = Join-Path $vsPath 'VC\Auxiliary\Build\vcvars64.bat'

$tmp = Join-Path $env:TEMP ("stemcapturewin-build-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
    # cl writes its objects to the current directory, so build in a scratch folder and move the outputs when they are whole.
    $flags = '/nologo /std:c11 /experimental:c11atomics /O2 /MT /utf-8 /D_CRT_SECURE_NO_WARNINGS /W3 /wd4244 /wd4267 /wd4090'
    $cmd = "`"$vcvars`" >nul && cl $flags /LD /Fe:stemcapturewin.dll `"$here\stemcapturewin.c`" ole32.lib mmdevapi.lib /link /INCREMENTAL:NO" +
           " && cl $flags /Fe:capctl.exe `"$here\capctl.c`" stemcapturewin.lib /link /INCREMENTAL:NO"
    Push-Location $tmp
    try { cmd.exe /c $cmd; $rc = $LASTEXITCODE } finally { Pop-Location }
    if ($rc -ne 0 -or -not (Test-Path (Join-Path $tmp 'stemcapturewin.dll'))) { throw "cl failed with exit code $rc" }
    Move-Item -Force (Join-Path $tmp 'stemcapturewin.dll') $dll
    Move-Item -Force (Join-Path $tmp 'capctl.exe') (Join-Path $toolDir 'capctl.exe')
    Write-Output "built $dll"
} finally {
    Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
}
