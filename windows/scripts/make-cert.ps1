#
#  make-cert.ps1
#  Burnline (Windows port)
#
#  Copyright (C) 2026 Challapalli Harshavardhan Reddy
#  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
#
#  Creates (or reuses) the development signing certificate, exports it as a
#  PFX plus a .cer, and imports the .cer into the user's TrustedPeople store.
#  NOTE: installing a self-signed MSIX needs the certificate in the
#  LOCAL MACHINE Root and TrustedPeople stores as well (elevated); the
#  per-user imports alone leave Add-AppxPackage failing with 0x800B0109.
#
#  Usage: powershell -File make-cert.ps1 [-OutDir <dir>]
#

param(
    [string]$OutDir = "$env:TEMP\opencode\burnline-certs"
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

# Reuse the dev cert if a previous run made one.
$existing = Get-ChildItem Cert:\CurrentUser\My |
    Where-Object { $_.Subject -eq 'CN=Burnline Dev' -and $_.FriendlyName -eq 'Burnline dev signing' } |
    Sort-Object NotAfter -Descending | Select-Object -First 1

if ($existing) {
    $cert = $existing
    Write-Output "reusing existing cert $($cert.Thumbprint)"
} else {
    $cert = New-SelfSignedCertificate -Type Custom `
        -Subject 'CN=Burnline Dev' `
        -KeyUsage DigitalSignature `
        -FriendlyName 'Burnline dev signing' `
        -CertStoreLocation 'Cert:\CurrentUser\My' `
        -NotAfter (Get-Date).AddYears(3) `
        -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
    Write-Output "created cert $($cert.Thumbprint)"
}

$password = ConvertTo-SecureString -String 'burnline-dev' -Force -AsPlainText
$pfx = Join-Path $OutDir 'burnline-dev.pfx'
Export-PfxCertificate -Cert $cert -FilePath $pfx -Password $password | Out-Null
Export-Certificate -Cert $cert -FilePath (Join-Path $OutDir 'burnline-dev.cer') | Out-Null

# The machine must trust the publisher for Add-AppxPackage to accept the
# package. Try the per-user store first; it needs no elevation.
$trusted = Get-ChildItem Cert:\CurrentUser\TrustedPeople |
    Where-Object { $_.Thumbprint -eq $cert.Thumbprint }
if (-not $trusted) {
    Import-Certificate -FilePath (Join-Path $OutDir 'burnline-dev.cer') `
        -CertStoreLocation 'Cert:\CurrentUser\TrustedPeople' | Out-Null
    Write-Output 'imported to CurrentUser\TrustedPeople'
} else {
    Write-Output 'already trusted'
}

Write-Output "thumbprint: $($cert.Thumbprint)"
Write-Output "pfx: $pfx"
