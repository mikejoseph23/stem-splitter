# native/build/windows/build-msi.ps1
# ASCII ONLY: a scheduled task runs this under Windows PowerShell 5.1, which reads a BOM-less file as cp1252.
#
# The Windows half of build-msi.sh (W5): builds the MSI from a stage folder the Mac prepared from one exact commit, and
# signs it when asked. Never run by hand on a dirty tree: the Mac sends everything this needs.
#
# Stage folder (made by build-msi.sh):
#   payload\     the app, published self-contained for win-x64 on the Mac, with templates\ and update.json
#   installer\   Package.wxs, Files.wxs (generated), StemSplitter.Installer.wixproj, StemSplitter.ico
#   job.json     { "version": "1.1.0", "build": 3, "commit": "<sha>", "outputName": "StemSplitter-1.1.0-x64",
#                  "publisher": "Interapp Development, Inc." }
#   build-msi.ps1, sign-artifact.ps1 (this script and the signing helper, from the same commit)
#
# -Sign signs StemSplitter.App.exe before packaging and the MSI after, through sign-artifact.ps1 (Azure Artifact
# Signing). It needs a password logon (DPAPI), so a signed build runs inside the scheduled task, never over SSH; see
# run-stem-splitter-msi-build.ps1. Without -Sign the MSI is unsigned, and build-msi.sh names it NOT-SHIPPABLE.
#
# Always writes <stage>\result.json LAST (success or failure), so a caller polling for it never reads half a result:
#   { "ok": bool, "error": string|null, "msi": "<name>.msi", "sha256": ..., "size": ..., "signature": "<Status>",
#     "signer": "<subject CN>"|null, "productVersion": ..., "wordCount": n, "allUsers": "<ALLUSERS or empty>" }
# Write-Output only, never Write-Host (over SSH the host stream comes back as CLIXML).

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$Stage,
    [switch]$Sign
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

$ResultPath = Join-Path $Stage 'result.json'
Remove-Item -Force -ErrorAction SilentlyContinue $ResultPath

function Write-Result([hashtable]$r) {
    $json = $r | ConvertTo-Json -Depth 4
    [System.IO.File]::WriteAllText($ResultPath, $json, (New-Object System.Text.UTF8Encoding($false)))
}

function Read-MsiProperty([string]$msi, [string]$name) {
    # The COM arguments must be cast: a bare cmdlet result gives DISP_E_TYPEMISMATCH.
    $inst = New-Object -ComObject WindowsInstaller.Installer
    $db = $inst.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $inst, @([string]$msi, [int]0))
    $q = [string]("SELECT Value FROM Property WHERE Property='" + $name + "'")
    $view = $db.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $db, @($q))
    $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null) | Out-Null
    $rec = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
    $value = ''
    if ($rec) { $value = [string]$rec.GetType().InvokeMember('StringData', 'GetProperty', $null, $rec, [int]1) }
    $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null) | Out-Null
    [System.Runtime.InteropServices.Marshal]::ReleaseComObject($view) | Out-Null
    [System.Runtime.InteropServices.Marshal]::ReleaseComObject($db) | Out-Null
    return $value
}

function Read-WordCount([string]$msi) {
    # Summary information property 15 (Word Count): bit 8 means "no elevation needed" (a per-user package).
    $inst = New-Object -ComObject WindowsInstaller.Installer
    $si = $inst.GetType().InvokeMember('SummaryInformation', 'GetProperty', $null, $inst, @([string]$msi, [int]0))
    $wc = $si.GetType().InvokeMember('Property', 'GetProperty', $null, $si, @([int]15))
    [System.Runtime.InteropServices.Marshal]::ReleaseComObject($si) | Out-Null
    return [int]$wc
}

try {
    $job = Get-Content -Raw (Join-Path $Stage 'job.json') | ConvertFrom-Json
    $version = [string]$job.version
    $build = [int]$job.build
    $commit = [string]$job.commit
    $outputName = [string]$job.outputName
    $publisher = [string]$job.publisher
    if (-not $version -or $build -le 0 -or -not $commit -or -not $outputName) { throw "job.json is missing version, build, commit or outputName" }

    $payload = Join-Path $Stage 'payload'
    $installer = Join-Path $Stage 'installer'
    $exe = Join-Path $payload 'StemSplitter.App.exe'
    if (-not (Test-Path $exe)) { throw "the payload has no StemSplitter.App.exe" }
    Write-Output "=== Stem Splitter MSI: $version build $build at $commit (sign: $([bool]$Sign)) ==="

    $signScript = Join-Path $Stage 'sign-artifact.ps1'
    if ($Sign) {
        Write-Output '--- signing StemSplitter.App.exe ---'
        & $signScript -Path $exe -Publisher $publisher
        if ($LASTEXITCODE -ne 0) { throw "signing StemSplitter.App.exe failed" }
    }

    Write-Output '--- building the MSI (WiX 5.0.2) ---'
    $out = Join-Path $Stage 'out'
    if (Test-Path $out) { Remove-Item -Recurse -Force $out }
    $obj = Join-Path $Stage 'obj'
    $publishDir = (Resolve-Path $payload).Path
    if (-not $publishDir.EndsWith('\')) { $publishDir += '\' }
    & dotnet build (Join-Path $installer 'StemSplitter.Installer.wixproj') -c Release -nologo -v:minimal `
        "-p:PublishDir=$publishDir" "-p:ProductVersion=$version.$build" "-p:DisplayVersion=$version" `
        "-p:BuildNumber=$build" "-p:Commit=$commit" "-p:OutputName=$outputName" `
        "-p:OutputPath=$out\" "-p:BaseIntermediateOutputPath=$obj\"
    if ($LASTEXITCODE -ne 0) { throw "the WiX build failed (exit $LASTEXITCODE)" }
    $msi = Join-Path $out "$outputName.msi"
    if (-not (Test-Path $msi)) { throw "the WiX build made no $outputName.msi" }

    if ($Sign) {
        Write-Output '--- signing the MSI ---'
        & $signScript -Path $msi -Publisher $publisher
        if ($LASTEXITCODE -ne 0) { throw "signing the MSI failed" }
    }

    $sig = Get-AuthenticodeSignature $msi
    $signer = $null
    if ($sig.SignerCertificate) { $signer = $sig.SignerCertificate.GetNameInfo([System.Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false) }
    $status = $sig.Status.ToString()
    if ($Sign -and $status -ne 'Valid') { throw "the MSI is not validly signed (status: $status)" }
    if ($Sign -and $signer -ne $publisher) { throw "the MSI is signed by '$signer', not '$publisher'" }

    $item = Get-Item $msi
    Write-Result @{
        ok = $true; error = $null; msi = $item.Name; size = $item.Length
        sha256 = (Get-FileHash -Algorithm SHA256 $msi).Hash.ToLower()
        signature = $status; signer = $signer
        productVersion = (Read-MsiProperty $msi 'ProductVersion')
        allUsers = (Read-MsiProperty $msi 'ALLUSERS')
        wordCount = (Read-WordCount $msi)
    }
    Write-Output "MSI: $msi ($($item.Length) bytes, signature $status)"
    exit 0
}
catch {
    $message = $_.ToString()
    Write-Output "BUILD-MSI-ERROR: $message"
    Write-Result @{ ok = $false; error = $message }
    exit 1
}
