# Updates Crew from GitHub. Crew's Update button (its notification, or Settings -> General) starts it as a one-time
# scheduled task, so it keeps running when installing the new version closes Crew.
# Pulls main (fast-forward only), runs build\package.ps1 -Install, writes how it went for Crew to show, and starts
# Crew again. A clone on another branch, with local changes or unpushed commits is left alone.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$Host.UI.RawUI.WindowTitle = 'Updating Crew'
$pfn = (Get-AppxPackage Crew).PackageFamilyName
$result = Join-Path $env:LOCALAPPDATA "Packages\$pfn\LocalState\update-result.txt"
$ok = $false
try {
    Write-Host '== Updating Crew'
    $branch = (git -C $root rev-parse --abbrev-ref HEAD).Trim()
    if ($branch -ne 'main') { throw "Crew's folder is on $branch, not main." }
    if (git -C $root status --porcelain --untracked-files=no) { throw "Crew's folder has local changes." }
    git -C $root pull --ff-only origin main
    if ($LASTEXITCODE -ne 0) { throw "git pull failed (see above)." }
    & (Join-Path $PSScriptRoot 'package.ps1') -Install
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
