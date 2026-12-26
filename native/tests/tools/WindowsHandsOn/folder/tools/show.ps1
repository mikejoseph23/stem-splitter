$root = Split-Path -Parent $PSScriptRoot
function Show([string]$what, [string]$folder) {
    $titles = @(Get-ChildItem -LiteralPath $folder -Directory -ErrorAction SilentlyContinue |
        Where-Object { Test-Path -LiteralPath "$($_.FullName)\meta.json" } |
        ForEach-Object { ([IO.File]::ReadAllText("$($_.FullName)\meta.json") | ConvertFrom-Json).title } | Sort-Object)
    Write-Host "$what $($titles.Count) songs"
    Write-Host "  $folder"
    $titles | ForEach-Object { Write-Host "    $_" }
    Write-Host ''
}
$shared = "$root\local\Shared Song Library"
if (Test-Path -LiteralPath "$shared\sharing-on") { Write-Host 'Sharing is ON.' } else { Write-Host 'Sharing is OFF.' }
Write-Host ''
Show 'Old folder:   ' "$root\local\stem-splitter\cache"
Show 'Shared folder:' "$shared\songs"
