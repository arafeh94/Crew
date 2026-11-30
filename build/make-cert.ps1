# Creates (or reuses) the self-signed code-signing certificate Crew's MSIX is signed with.
# Subject must equal the Identity Publisher in src\Crew.App\Package.appxmanifest.
$ErrorActionPreference = 'Stop'
$subject = 'CN=Crew'
$cer = Join-Path $PSScriptRoot 'crew.cer'
$thumbFile = Join-Path $PSScriptRoot 'crew.thumbprint'

$cert = Get-ChildItem Cert:\CurrentUser\My |
    Where-Object { $_.Subject -eq $subject -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date).AddDays(30) } |
    Sort-Object NotAfter -Descending | Select-Object -First 1

if (-not $cert) {
    $cert = New-SelfSignedCertificate -Type Custom -Subject $subject -KeyUsage DigitalSignature `
        -FriendlyName 'Crew package signing' -CertStoreLocation Cert:\CurrentUser\My `
        -NotAfter (Get-Date).AddYears(5) `
        -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
    Write-Host "Created certificate $($cert.Thumbprint)"
} else {
    Write-Host "Reusing certificate $($cert.Thumbprint)"
}

Export-Certificate -Cert $cert -FilePath $cer | Out-Null
Set-Content -Path $thumbFile -Value $cert.Thumbprint -Encoding ascii

$trusted = Get-ChildItem Cert:\LocalMachine\TrustedPeople | Where-Object Thumbprint -eq $cert.Thumbprint
if ($trusted) {
    Write-Host 'Certificate is already trusted on this PC.'
} else {
    Write-Host ''
    Write-Host 'Trust it once, from an ADMIN PowerShell:'
    Write-Host "  Import-Certificate -FilePath `"$((Resolve-Path $cer).Path)`" -CertStoreLocation Cert:\LocalMachine\TrustedPeople"
}
