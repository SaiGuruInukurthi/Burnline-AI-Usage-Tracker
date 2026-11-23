#
#  make-msix.ps1
#  Burnline (Windows port)
#
#  Copyright (C) 2026 Challapalli Harshavardhan Reddy
#  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
#
#  Packs the published app into a signed MSIX with makeappx and signtool
#  (both ship with the Microsoft.Windows.SDK.BuildTools package). The SDK's
#  own GenerateAppxPackageOnBuild target is not used: it crashes in its own
#  VS-telemetry code with this toolchain (see .agent/DECISIONS.md).
#
#  Prerequisites:
#    dotnet publish windows\BurnlineApp -c Release -r win-x64 -p:Platform=x64
#    (or -c Debug for a scratch-store build), and the dev certificate
#    trusted: scripts\make-cert.ps1, plus the .cer imported (elevated) into
#    LocalMachine\Root and LocalMachine\TrustedPeople.
#
#  Usage: powershell -File make-msix.ps1 [-Config Release] [-Version 0.4.0.0] [-Thumbprint <sha1>]
#

param(
    [string]$Config = 'Release',
    [string]$Version = '0.4.0.0',
    [string]$Thumbprint = 'FDD17730DACFFC5A5FB0A6F98A402B54E591EDF1'
)

$ErrorActionPreference = 'Stop'

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$tfm = 'net10.0-windows10.0.26100.0'
$pub = Join-Path $repoRoot "windows\BurnlineApp\bin\x64\$Config\$tfm\win-x64\publish"
$pkgDir = Join-Path $repoRoot '..\.pkg'
$buildTools = Get-ChildItem "$env:USERPROFILE\.nuget\packages\microsoft.windows.sdk.buildtools" -Directory |
    Sort-Object Name -Descending | Select-Object -First 1
$toolsBin = Join-Path $buildTools.FullName 'bin'
$makeappx = Get-ChildItem $toolsBin -Recurse -Filter 'makeappx.exe' | Select-Object -First 1 -ExpandProperty FullName
$signtool = Get-ChildItem $toolsBin -Recurse -Filter 'signtool.exe' | Select-Object -First 1 -ExpandProperty FullName
$msix = Join-Path $pkgDir "burnline-$Version-x64.msix"

New-Item -ItemType Directory -Force -Path $pkgDir | Out-Null

# The layout: the publish output, plus the final manifest under the name
# the packaging tools expect.
Copy-Item (Join-Path $repoRoot 'windows\BurnlineApp\Package.appxmanifest') (Join-Path $pub 'AppxManifest.xml') -Force

# Square brackets are wildcards in PowerShell: -LiteralPath is required.
@'
<?xml version="1.0" encoding="utf-8"?>
<Types xmlns="http://schemas.microsoft.com/package/2012/content-types">
  <Default Extension="xml" ContentType="application/vnd.ms-appx.manifest+xml" />
  <Default Extension="exe" ContentType="application/vnd.ms-appx.executable" />
  <Default Extension="dll" ContentType="application/vnd.ms-appx.extension" />
  <Default Extension="png" ContentType="image/png" />
  <Default Extension="json" ContentType="application/json" />
  <Default Extension="ico" ContentType="image/x-icon" />
  <Default Extension="pri" ContentType="application/vnd.ms-appx.pri" />
  <Default Extension="xml.tmp" ContentType="application/xml" />
</Types>
'@ | Set-Content -LiteralPath (Join-Path $pub '[Content_Types].xml')

& $makeappx pack /l /o /d $pub /p $msix 2>&1 | Select-Object -Last 3
& $signtool sign /fd SHA256 /sha1 $Thumbprint $msix 2>&1 | Select-Object -Last 3
& $signtool verify /pa $msix 2>&1 | Select-Object -Last 2
Write-Output "package: $(Test-Path $msix)"
