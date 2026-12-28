# Tests Crew.Core, builds the signed MSIX, and optionally installs it.
#   build\package.ps1            -> prints the .msix path
#   build\package.ps1 -Install   -> also installs (or updates) it for the current user, and records the clone and
#                                   commit for Crew's update check (build\update.ps1 runs this after a pull)
# -Install skips the tests: GitHub runs them on every push, and one that fails on a slow PC would stop an update (also
# one started by an older build\update.ps1). To run them: dotnet test tests\Crew.Core.Tests. Without -Install (the
# release) they run, unless -NoTests.
#   build\package.ps1 -MyApps    -> builds the copy for My Apps, AppPackages\myapps\Crew.msix, signed with this PC's
#                                   certificate; the store's publish command sends it
# Releases (.github/workflows/release.yml) sign with a certificate file instead of this PC's certificate:
# CREW_PFX is its path and CREW_PFX_PASSWORD its password; -Version sets the version.
# Each copy knows where it is from ("github", "myapps", or nothing for a clone's) and gets its updates there.
param([switch]$Install, [switch]$NoTests, [switch]$MyApps, [string]$Version)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$thumbFile = Join-Path $PSScriptRoot 'crew.thumbprint'

if ($env:CREW_PFX) {
    if ($MyApps) { throw 'The copy for My Apps is signed with this PC''s certificate: build it here, without CREW_PFX.' }
    $signing = @("-p:CrewFrom=github", "-p:PackageCertificateKeyFile=$env:CREW_PFX", "-p:PackageCertificatePassword=$env:CREW_PFX_PASSWORD")
} else {
    if (-not (Test-Path $thumbFile)) { throw 'No signing certificate yet. Run build\make-cert.ps1 first.' }
    $signing = @("-p:PackageCertificateThumbprint=$((Get-Content $thumbFile -Raw).Trim())")
    if ($MyApps) { $signing += '-p:CrewFrom=myapps' }
}
if ($MyApps -and $Install) { throw 'My Apps installs its own copy: use -MyApps or -Install.' }

if (-not $Install -and -not $MyApps -and -not $NoTests) {
    Write-Host '== Tests'
    dotnet test (Join-Path $root 'tests\Crew.Core.Tests') --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed; not packaging.' }
}

Write-Host '== Package'
# Each build gets a higher version (1.0.<day of 2026+>.<2-second tick of day>) so it installs over the last one.
$now = Get-Date
$version = if ($Version) { $Version } else { '1.0.{0}.{1}' -f [int]($now.Date - [datetime]'2026-01-01').TotalDays, [int][Math]::Floor($now.TimeOfDay.TotalSeconds / 2) }
$manifest = Join-Path $root 'src\Crew.App\Package.appxmanifest'
$original = [System.IO.File]::ReadAllText($manifest)
[System.IO.File]::WriteAllText($manifest, ($original -replace '(<Identity [^>]*Version=")[^"]+', "`${1}$version"))
Write-Host "Version $version"

$out = Join-Path $root 'AppPackages'
# The commit being built, for Crew's update check (Settings -> General compares it with origin/main).
$commit = (git -C $root rev-parse HEAD).Trim()
try {
    dotnet build (Join-Path $root 'src\Crew.App\Crew.App.csproj') --nologo -c Release -p:Platform=x64 `
        -p:GenerateAppxPackageOnBuild=true -p:AppxPackageSigningEnabled=true `
        @signing -p:AppxPackageDir="$out\" -p:UapAppxPackageBuildMode=SideloadOnly
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
} finally {
    [System.IO.File]::WriteAllText($manifest, $original)
}

$msix = Get-ChildItem $out -Recurse -Filter "Crew.App_${version}_x64*.msix" | Select-Object -First 1
if (-not $msix) { throw "No .msix found under $out" }
Write-Host "MSIX: $($msix.FullName)"
if ($MyApps) {
    New-Item -ItemType Directory -Force (Join-Path $out 'myapps') | Out-Null
    Copy-Item $msix.FullName (Join-Path $out 'myapps\Crew.msix')
}

if ($Install) {
    Write-Host '== Install'
    Get-Process Crew.App -ErrorAction SilentlyContinue | Stop-Process -Force
    Add-AppxPackage -Path $msix.FullName -ForceUpdateFromAnyVersion -ForceApplicationShutdown
    # Tells Crew which clone and commit it came from, so it can look for updates and run build\update.ps1.
    $pfn = (Get-AppxPackage Crew).PackageFamilyName
    $state = Join-Path $env:LOCALAPPDATA "Packages\$pfn\LocalState"
    New-Item -ItemType Directory -Force $state | Out-Null
    [System.IO.File]::WriteAllText((Join-Path $state 'source.json'), (@{ repo = "$root"; commit = $commit } | ConvertTo-Json))
    Write-Host 'Installed. Start "Crew" from the Start menu.'
}
