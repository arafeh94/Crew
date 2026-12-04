# Creates the certificate GitHub Actions signs Crew's releases with (.github/workflows/release.yml), once:
# - its private key and password go straight into the repo's GitHub secrets CREW_PFX_BASE64 and CREW_PFX_PASSWORD
#   (gh must be signed in as an owner of the repo); nothing secret is printed or left on disk,
# - its public part is written to build\crew-release.cer: commit it. Release installs trust it once (README).
# Subject CN=Crew, like build\make-cert.ps1's: a release installs over a Crew built on the PC, and the other way round.
# Running it again makes a new certificate: everyone with a release install then has to trust the new .cer.
$ErrorActionPreference = 'Stop'
$repo = 'arafeh94/Crew'
$cer = Join-Path $PSScriptRoot 'crew-release.cer'
gh auth status *> $null
if ($LASTEXITCODE -ne 0) { throw 'gh is not signed in: run gh auth login first.' }

$cert = New-SelfSignedCertificate -Type Custom -Subject 'CN=Crew' -KeyUsage DigitalSignature `
    -FriendlyName 'Crew release signing (GitHub Actions)' -CertStoreLocation Cert:\CurrentUser\My `
    -NotAfter (Get-Date).AddYears(10) -KeyExportPolicy Exportable `
    -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
$tmp = Join-Path $env:TEMP ('crew-release-' + [guid]::NewGuid())
try {
    New-Item -ItemType Directory $tmp | Out-Null
    $bytes = New-Object byte[] 32
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $plain = [Convert]::ToBase64String($bytes)
    $pfx = Join-Path $tmp 'release.pfx'
    Export-PfxCertificate -Cert $cert -FilePath $pfx -Password (ConvertTo-SecureString $plain -AsPlainText -Force) | Out-Null
    [Convert]::ToBase64String([IO.File]::ReadAllBytes($pfx)) | gh secret set CREW_PFX_BASE64 -R $repo
    if ($LASTEXITCODE -ne 0) { throw 'gh secret set CREW_PFX_BASE64 failed.' }
    $plain | gh secret set CREW_PFX_PASSWORD -R $repo
    if ($LASTEXITCODE -ne 0) { throw 'gh secret set CREW_PFX_PASSWORD failed.' }
    Export-Certificate -Cert $cert -FilePath $cer | Out-Null
    Write-Host "Done. Certificate $($cert.Thumbprint), valid until $($cert.NotAfter.ToString('yyyy-MM-dd'))."
    Write-Host "Commit $cer; the next push to main publishes a signed release."
} finally {
    $plain = $null
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
    # Not kept on this PC: GitHub has it, and build\make-cert.ps1 would otherwise pick it for local builds.
    Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)" -DeleteKey
}
