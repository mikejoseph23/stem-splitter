# Builds stemaudio.dll (win-x64) with MSVC into native\src\StemSplitter.Platform\runtimes\win-x64\native\ (gitignored).
#
#   powershell -NoProfile -File build.ps1            # up to date check, then build
#   powershell -NoProfile -File build.ps1 -Force     # rebuild even when the DLL is newer than its sources
#   powershell -NoProfile -File build.ps1 -OutDir C:\somewhere   # put the DLL (and its PDB) there instead
#
# Needs Visual Studio (any edition, or the Build Tools) with the "Desktop development with C++" workload: cl.exe and
# the Windows SDK. No admin rights, no install step. From a Mac, build-win.sh copies the sources to a Windows machine,
# runs this script there and copies the DLL back.
#
# /MT links the C runtime statically, so the DLL needs nothing but the system (no Visual C++ redistributable on the
# machine that runs it). WASAPI, ole32 and user32 are loaded by miniaudio at run time. The file decoder (sa_decode_*) links
# ole32 and uuid (COM) and looks Media Foundation up with LoadLibrary, so the DLL still loads on a Windows N edition.
# /experimental:c11atomics: stemaudio.c uses C11 <stdatomic.h>, which MSVC supports from Visual Studio 2022 17.5.
# stretch.cpp (C++17, /EHsc) wraps the vendored Signalsmith Stretch headers in signalsmith\; /MT links its C++ runtime in too.
[CmdletBinding()]
param(
    [switch]$Force,
    [string]$OutDir
)
$ErrorActionPreference = 'Stop'

$here = $PSScriptRoot
if (-not $OutDir) {
    $OutDir = Join-Path $here '..\..\src\StemSplitter.Platform\runtimes\win-x64\native'
}
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
$dll = Join-Path $OutDir 'stemaudio.dll'

$sources = 'stemaudio.c', 'miniaudio.h', 'stretch.cpp', 'build.ps1', 'signalsmith\signalsmith-stretch.h',
           'signalsmith\signalsmith-linear\stft.h', 'signalsmith\signalsmith-linear\fft.h' | ForEach-Object { Get-Item (Join-Path $here $_) }
if (-not $Force -and (Test-Path $dll)) {
    $built = (Get-Item $dll).LastWriteTimeUtc
    if (-not ($sources | Where-Object { $_.LastWriteTimeUtc -gt $built })) {
        Write-Output "stemaudio.dll (win-x64) is up to date"
        exit 0
    }
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path $vswhere)) { throw "vswhere.exe not found; install Visual Studio or the Build Tools with the C++ workload." }
$vsPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vsPath) { throw "No Visual Studio with the C++ x64 tools found." }
$vcvars = Join-Path $vsPath 'VC\Auxiliary\Build\vcvars64.bat'

$tmp = Join-Path $env:TEMP ("stemaudio-build-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
    # cl writes its objects to the current directory, so build in a scratch folder and move the DLL when it is whole.
    $cmd = "`"$vcvars`" >nul && " +
           "cl /nologo /c /std:c11 /experimental:c11atomics /O2 /MT /utf-8 /D_CRT_SECURE_NO_WARNINGS /W3 /wd4244 /wd4267 /wd4090 `"$here\stemaudio.c`" && " +
           "cl /nologo /c /std:c++17 /EHsc /O2 /MT /utf-8 /W3 /wd4244 /wd4267 /wd4305 /I`"$here\signalsmith`" `"$here\stretch.cpp`" && " +
           "cl /nologo /LD /MT /Fe:stemaudio.dll stemaudio.obj stretch.obj /link /INCREMENTAL:NO ole32.lib uuid.lib"
    Push-Location $tmp
    try { cmd.exe /c $cmd; $rc = $LASTEXITCODE } finally { Pop-Location }
    if ($rc -ne 0 -or -not (Test-Path (Join-Path $tmp 'stemaudio.dll'))) { throw "cl failed with exit code $rc" }
    Move-Item -Force (Join-Path $tmp 'stemaudio.dll') $dll
    Write-Output "built $dll"
} finally {
    Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
}
