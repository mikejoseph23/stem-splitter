# Ends the programs that were started from this folder, and no others.
function Stop-Test([string]$root) {
    $quiet = 0
    for ($i = 0; $i -lt 100 -and $quiet -lt 3; $i++) {
        $mine = @(Get-Process | Where-Object { $_.Path -and $_.Path.StartsWith("$root\", [StringComparison]::OrdinalIgnoreCase) })
        if ($mine.Count -eq 0) { $quiet++ } else { $quiet = 0; $mine | Stop-Process -Force -ErrorAction SilentlyContinue }
        Start-Sleep -Milliseconds 200
    }
    if ($quiet -lt 3) { throw 'A program of this test does not end.' }
}
