# Tests Crew.Core, builds the signed MSIX, and optionally installs it.
#   build\package.ps1            -> prints the .msix path
#   build\package.ps1 -Install   -> also installs (or updates) it for the current user
param([switch]$Install)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$thumbFile = Join-Path $PSScriptRoot 'crew.thumbprint'

if (-not (Test-Path $thumbFile)) { throw 'No signing certificate yet. Run build\make-cert.ps1 first.' }
$thumb = (Get-Content $thumbFile -Raw).Trim()

Write-Host '== Tests'
dotnet test (Join-Path $root 'tests\Crew.Core.Tests') --nologo
if ($LASTEXITCODE -ne 0) { throw 'Tests failed; not packaging.' }

Write-Host '== Package'
# Each build gets a higher version (1.0.<day of 2026+>.<2-second tick of day>) so it installs over the last one.
$now = Get-Date
$version = '1.0.{0}.{1}' -f [int]($now.Date - [datetime]'2026-01-01').TotalDays, [int][Math]::Floor($now.TimeOfDay.TotalSeconds / 2)
$manifest = Join-Path $root 'src\Crew.App\Package.appxmanifest'
$original = [System.IO.File]::ReadAllText($manifest)
[System.IO.File]::WriteAllText($manifest, ($original -replace '(<Identity [^>]*Version=")[^"]+', "`${1}$version"))
Write-Host "Version $version"

$out = Join-Path $root 'AppPackages'
try {
    dotnet build (Join-Path $root 'src\Crew.App\Crew.App.csproj') --nologo -c Release -p:Platform=x64 `
        -p:GenerateAppxPackageOnBuild=true -p:AppxPackageSigningEnabled=true `
        -p:PackageCertificateThumbprint=$thumb -p:AppxPackageDir="$out\" -p:UapAppxPackageBuildMode=SideloadOnly
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
} finally {
    [System.IO.File]::WriteAllText($manifest, $original)
}

$msix = Get-ChildItem $out -Recurse -Filter "Crew.App_${version}_x64*.msix" | Select-Object -First 1
if (-not $msix) { throw "No .msix found under $out" }
Write-Host "MSIX: $($msix.FullName)"

if ($Install) {
    Write-Host '== Install'
    Get-Process Crew.App -ErrorAction SilentlyContinue | Stop-Process -Force
    Add-AppxPackage -Path $msix.FullName -ForceUpdateFromAnyVersion -ForceApplicationShutdown
    Write-Host 'Installed. Start "Crew" from the Start menu.'
}
