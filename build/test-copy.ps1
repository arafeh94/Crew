# Builds and installs "Crew Test": a second Crew for trying changes without touching the real one. It has its own name,
# settings and data, starts only its window (off the screen, never focused) and is driven over 127.0.0.1:4893
# (src\Crew.App\Services\UiTest.cs). Needs build\crew.thumbprint, as package.ps1.
#   build\test-copy.ps1            -> build and install
#   build\test-copy.ps1 -Remove    -> uninstall it with its data
param([switch]$Remove)
$ErrorActionPreference = 'Stop'
if ($Remove) { Get-AppxPackage CrewTest | Remove-AppxPackage; Write-Host 'Removed Crew Test.'; return }
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$thumb = (Get-Content (Join-Path $PSScriptRoot 'crew.thumbprint') -Raw).Trim()
$now = Get-Date
$version = '1.0.{0}.{1}' -f [int]($now.Date - [datetime]'2026-01-01').TotalDays, [int][Math]::Floor($now.TimeOfDay.TotalSeconds / 2)
$manifest = Join-Path $root 'src\Crew.App\Package.appxmanifest'
$original = [System.IO.File]::ReadAllText($manifest)
# Its own identity, and none of Crew's links, file types, start-up, notifications or widgets.
$test = $original -replace '(?s)<Extensions>.*</Extensions>', '' -replace '<Identity [^>]*/>', "<Identity Name=`"CrewTest`" Publisher=`"CN=Crew`" Version=`"$version`" />" -replace '<DisplayName>Crew</DisplayName>', '<DisplayName>Crew Test</DisplayName>' -replace 'DisplayName="Crew"', 'DisplayName="Crew Test"'
$out = Join-Path $root 'AppPackages\Test'
try {
    [System.IO.File]::WriteAllText($manifest, $test)
    dotnet build (Join-Path $root 'src\Crew.App\Crew.App.csproj') --nologo -v q -c Release -p:Platform=x64 -p:CrewTest=true `
        -p:GenerateAppxPackageOnBuild=true -p:AppxPackageSigningEnabled=true "-p:PackageCertificateThumbprint=$thumb" `
        -p:AppxPackageDir="$out\" -p:UapAppxPackageBuildMode=SideloadOnly
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
} finally { [System.IO.File]::WriteAllText($manifest, $original) }
$msix = Get-ChildItem $out -Recurse -Filter "Crew.App_${version}_x64*.msix" | Select-Object -First 1
if (-not $msix) { throw "No .msix found under $out" }
Add-AppxPackage -Path $msix.FullName -ForceUpdateFromAnyVersion -ForceApplicationShutdown
Write-Host "Installed Crew Test $version"
