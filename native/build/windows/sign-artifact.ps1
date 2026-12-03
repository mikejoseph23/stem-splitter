# native/build/windows/sign-artifact.ps1
# ASCII ONLY (Windows PowerShell 5.1 in a scheduled task reads BOM-less files as cp1252).
#
# Signs one file with Azure Artifact Signing (the account LymeScribe set up: interapp-signing, profile
# interapp-public-trust), then checks the result: a valid Authenticode signature whose signer is -Publisher.
# Adapted from LymeScribe's deploy/sign-artifact.ps1, with one difference: when signing is asked for and cannot happen,
# this FAILS (exit 1). An unsigned build is chosen explicitly (build-msi.sh --unsigned), never fallen into.
#
# Needs a password logon (DPAPI for the signing client's key container): run it from the scheduled task, not over SSH,
# where signtool answers "Access is denied" (estate fact beast-signing-ssh-token-blocks-cng).
#
# Environment (names only; their values are never printed):
#   AZURE_CLIENT_ID, AZURE_CLIENT_SECRET, AZURE_TENANT_ID   the signing service principal (already set on BEAST)
#   STEM_SIGN_DLIB       default C:\tools\ArtifactSigning\bin\x64\Azure.CodeSigning.Dlib.dll (Microsoft.ArtifactSigning.Client)
#   STEM_SIGN_METADATA   default C:\tools\remote-build\stem-splitter-sign-metadata.json:
#                        { "Endpoint": "https://eus.codesigning.azure.net/", "CodeSigningAccountName": "...",
#                          "CertificateProfileName": "..." }  (an owner step; never committed)

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$Path,
    [Parameter(Mandatory = $true)] [string]$Publisher
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

try {
    if (-not (Test-Path $Path)) { throw "no such file: $Path" }
    $missing = @()
    foreach ($name in 'AZURE_CLIENT_ID', 'AZURE_CLIENT_SECRET', 'AZURE_TENANT_ID') {
        if (-not [Environment]::GetEnvironmentVariable($name)) { $missing += $name }
    }
    if ($missing.Count -gt 0) { throw "signing is not set up for this account: $($missing -join ', ') not set" }

    $dlib = $env:STEM_SIGN_DLIB
    if (-not $dlib) { $dlib = 'C:\tools\ArtifactSigning\bin\x64\Azure.CodeSigning.Dlib.dll' }
    $metadata = $env:STEM_SIGN_METADATA
    if (-not $metadata) { $metadata = 'C:\tools\remote-build\stem-splitter-sign-metadata.json' }
    if (-not (Test-Path $dlib)) { throw "the Artifact Signing client is not at $dlib" }
    if (-not (Test-Path $metadata)) { throw "no signing metadata at $metadata (owner step: copy LymeScribe's deploy\sign-metadata.json there)" }

    $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $signtool = Get-ChildItem $kits -Directory -ErrorAction SilentlyContinue | Sort-Object Name -Descending |
        ForEach-Object { Join-Path $_.FullName 'x64\signtool.exe' } | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $signtool) { throw "signtool.exe not found under $kits (Windows SDK 10.0.22621 or later)" }

    Write-Output "signing $(Split-Path -Leaf $Path) with $signtool"
    & $signtool sign /v /fd SHA256 /tr http://timestamp.acs.microsoft.com /td SHA256 /dlib $dlib /dmdf $metadata $Path
    if ($LASTEXITCODE -ne 0) { throw "signtool sign failed (exit $LASTEXITCODE)" }
    & $signtool verify /pa $Path
    if ($LASTEXITCODE -ne 0) { throw "signtool verify failed (exit $LASTEXITCODE)" }

    $sig = Get-AuthenticodeSignature $Path
    if ($sig.Status.ToString() -ne 'Valid') { throw "the signature is not valid ($($sig.Status))" }
    $signer = $sig.SignerCertificate.GetNameInfo([System.Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false)
    if ($signer -ne $Publisher) { throw "signed by '$signer', not '$Publisher'" }
    Write-Output "signed and verified: $Path ($signer)"
    exit 0
}
catch {
    Write-Output "SIGN-ERROR: $($_.ToString())"
    exit 1
}
