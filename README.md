# Crew

Windows 11 tray app and Widgets board card that watches the team on Jira: who has what In Progress, a toast for every change, and an AI team brief through Relay.

- Design: [docs/superpowers/specs/2026-11-30-crew-design.md](docs/superpowers/specs/2026-11-30-crew-design.md)
- Plan: [docs/superpowers/plans/2026-11-30-crew.md](docs/superpowers/plans/2026-11-30-crew.md)

## Prerequisites

- Windows 11, .NET SDK 8, Visual Studio with the WinUI / Windows App SDK workload, Windows SDK 10.0.26100.
- A Jira Cloud account and API token.
- Relay running locally (`http://127.0.0.1:4791/mcp`) for the team brief. Crew works without it; only the brief is unavailable.

## Develop

```powershell
dotnet test            # Crew.Core unit tests
```
