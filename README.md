# Crew

Windows 11 tray app and Widgets board card that watches the team on Jira: who has what In Progress, a toast for every change, and an AI team brief through Relay.

- Design: [docs/superpowers/specs/2026-11-30-crew-design.md](docs/superpowers/specs/2026-11-30-crew-design.md)
- Plan: [docs/superpowers/plans/2026-11-30-crew.md](docs/superpowers/plans/2026-11-30-crew.md)

## Prerequisites

- Windows 11 with the Windows App Runtime 1.8 and the .NET 8 Desktop Runtime.
- .NET SDK 8 to build. Visual Studio is optional (the MSIX tooling comes from NuGet).
- A Jira Cloud account and API token (id.atlassian.com → Security → API tokens).
- Relay running locally (`http://127.0.0.1:4791/mcp`) for the team brief. Crew works without it; only the brief is unavailable.

## Install

1. Create the signing certificate, then trust it once from an **admin** PowerShell (the script prints the exact command):
   ```powershell
   build\make-cert.ps1
   Import-Certificate -FilePath build\crew.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
   ```
2. Add the `team-watch` Relay route and create Crew's Relay key (printed once):
   ```powershell
   build\relay-route.ps1
   ```
3. Test, package and install:
   ```powershell
   build\package.ps1 -Install
   ```
4. Start **Crew** from the Start menu. Settings opens on first run: Jira email + API token, **Test connection**, **Load team from Jira**, tick your people, paste the Relay key, pick a model, **Save**.
5. Add the card: Win+W → **+** → Crew (medium or large).

Crew then lives in the tray (left-click opens the window; right-click for Refresh now, Settings, Quit) and starts with Windows.

Secrets (Jira token, Relay key) are kept in Windows Credential Locker as `Crew/Jira` and `Crew/Relay`; `settings.json` and `crew.db` live in the package's LocalState folder.

## Develop

```powershell
dotnet test tests\Crew.Core.Tests                       # all logic: Jira, polling, events, state, AI brief
dotnet build src\Crew.App -p:Platform=x64               # the WinUI app
$env:RELAY_KEY = '<key>'; dotnet test tests\Crew.Core.Tests --filter live=1   # live Relay check
```

`build\make-assets.ps1` redraws the icons and logos.

### Layout

- `src/Crew.Core` — plain .NET 8, no Windows APIs: settings, Jira client, SQLite state, change detection and toast text, poller, Relay client, brief, board and widget data.
- `src/Crew.App` — packaged WinUI 3 shell: tray, poll loop, toasts, main and settings windows (built in C#), the Widgets board provider (COM), Credential Locker.
- `tests/Crew.Core.Tests` — xUnit.
