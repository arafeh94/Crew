# Adds Crew's "team-watch" route to Relay (free models first, then the laptop's Ollama),
# restarts Relay, and creates the client key Crew uses.
$ErrorActionPreference = 'Stop'
$relayDir = Join-Path $env:LOCALAPPDATA 'Relay'
$routes = Join-Path $relayDir 'routes.toml'
$relay = Join-Path $relayDir 'bin\relay.exe'
if (-not (Test-Path $relay)) { throw "Relay not found at $relay" }

$existing = if (Test-Path $routes) { Get-Content $routes -Raw } else { '' }
if ($existing -match '(?m)^\s*\[route\.team-watch\]') {
    Write-Host 'Route team-watch already present; leaving routes.toml unchanged.'
} else {
    $block = @'

[route.team-watch]
chain = ["opencode:opencode/*-free", "ori:*:free", "claude-ollama-laptop"]
'@
    $sep = if ($existing -and -not $existing.EndsWith("`n")) { "`r`n" } else { '' }
    [System.IO.File]::AppendAllText($routes, $sep + $block.Replace("`r`n", "`n").Replace("`n", "`r`n"))
    Write-Host "Added [route.team-watch] to $routes"
}

& $relay restart --wait
if ($LASTEXITCODE -ne 0) { throw 'relay restart failed' }

Write-Host ''
Write-Host 'Creating the Crew client key. Paste it into Crew -> Settings -> AI analysis -> Relay key.'
Write-Host 'It is shown only once:'
& $relay key add crew
