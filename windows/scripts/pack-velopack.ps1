#
#  pack-velopack.ps1
#  Burnline (Windows port)
#
#  Copyright (C) 2026 Challapalli Harshavardhan Reddy
#  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
#
#  Packs the published app into a Velopack release (Setup.exe, portable
#  zip, full and delta nupkgs, the stable feed). --skipVeloAppCheck is
#  required: Velopack's hook check scans Main, but WinUI generates Main
#  and the Velopack hook runs first thing in AppHost.Start.
#
#  Prerequisites:
#    dotnet tool install -g vpk          (once)
#    dotnet publish windows\BurnlineApp -c <Config> -r win-x64 -p:Platform=x64
#
#  Usage: powershell -File pack-velopack.ps1 -Version 0.4.6 [-Config Debug] [-OutDir <dir>]
#

param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Config = 'Debug',
    [string]$OutDir = "$env:TEMP\opencode\burnline-releases"
)

$ErrorActionPreference = 'Stop'

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$tfm = 'net10.0-windows10.0.26100.0'
$pub = Join-Path $repoRoot "windows\BurnlineApp\bin\x64\$Config\$tfm\win-x64\publish"
$vpk = "$env:USERPROFILE\.dotnet\tools\vpk.exe"

$packArgs = @(
    'pack', '--packId', 'Burnline', '--packVersion', $Version,
    '--packDir', $pub, '--mainExe', 'Burnline.exe',
    '--channel', 'stable', '--outputDir', $OutDir,
    '--packAuthors', 'Challapalli Harshavardhan Reddy',
    '--skipVeloAppCheck'
)
& $vpk @packArgs 2>&1 | Select-Object -Last 6
Get-ChildItem $OutDir | ForEach-Object { '{0}  {1} bytes' -f $_.Name, $_.Length }
