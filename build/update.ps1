# Updates Crew from GitHub. Crew's Update button (its notification, or Settings -> General) starts it as a one-time
# scheduled task, so it keeps running when installing the new version closes Crew.
# Takes GitHub's main whatever this clone holds (build\take-main.ps1 keeps its own work aside), runs
# build\package.ps1 -Install, writes how it went for Crew to show, and starts Crew again.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$Host.UI.RawUI.WindowTitle = 'Updating Crew'
$pfn = (Get-AppxPackage Crew).PackageFamilyName
$result = Join-Path $env:LOCALAPPDATA "Packages\$pfn\LocalState\update-result.txt"
$ok = $false
try {
    Write-Host '== Updating Crew'
    & (Join-Path $PSScriptRoot 'take-main.ps1') -Root $root
    # No tests here: GitHub runs them on every push, and one that fails on a slow PC would stop the update.
    & (Join-Path $PSScriptRoot 'package.ps1') -Install -NoTests
    $ok = $true
    [System.IO.File]::WriteAllText($result, "ok`n")
} catch {
    Write-Host $_ -ForegroundColor Red
    [System.IO.File]::WriteAllText($result, "failed`n$($_.Exception.Message)")
} finally {
    schtasks /delete /tn 'Crew update' /f *> $null
}
Start-Process "shell:AppsFolder\$pfn!App"
if (-not $ok) { Read-Host 'Crew was not updated. Press Enter to close' }
