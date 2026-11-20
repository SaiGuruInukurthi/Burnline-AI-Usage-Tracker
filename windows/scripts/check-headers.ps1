# Burnline (Windows port): every .cs file carries the AGPL header.
# The Mac repository checks its Swift headers in CI; on this side the
# check runs locally, the same way, until Windows CI is called for.

$root = Split-Path $PSScriptRoot -Parent
$files = Get-ChildItem -Path $root -Recurse -Filter *.cs |
    Where-Object { $_.FullName -notmatch '\\(bin|obj|\.vs)\\' }

$missing = @()
foreach ($file in $files) {
    $text = Get-Content -LiteralPath $file.FullName -Raw
    if ($text -notmatch 'Copyright \(C\) 2026 Challapalli Harshavardhan Reddy' -or
        $text -notmatch 'Licensed under the GNU Affero General Public License v3\. See LICENSE and NOTICE\.') {
        $missing += $file.FullName
    }
}

if ($missing.Count -gt 0) {
    Write-Output "These files are missing the AGPL header:"
    $missing
    exit 1
}

Write-Output "All $($files.Count) .cs files carry the AGPL header."
exit 0
