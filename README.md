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

## Local API

While Crew is running it serves its data as JSON at **`http://127.0.0.1:4792`**, so other programs on the same PC can use it.

- **No key, no login.** It listens on `127.0.0.1` / `localhost` only, so other machines can't reach it. Anything running on this PC can.
- **Read-only over Jira.** It returns what Crew already knows (the board, the activity feed, the brief). It never returns the Jira token or the Relay key, and it can't change Jira.
- **Data freshness.** Data is as of Crew's last poll (default every 60 s). Check `lastPoll` in `/api/health`, or `POST /api/refresh` to poll now.
- **Settings.** On by default. Turn it off or change the port in **Settings → General**; the current state is shown there.
- **Cross-origin.** Responses carry no CORS headers, so a web page in a browser can't read them; call the API from server-side code or scripts.

### Endpoints

| Method | Path | Returns |
|---|---|---|
| GET | `/api/health` | Crew's status and last poll |
| GET | `/api/team` | The people Crew watches |
| GET | `/api/board` | One entry per team member with their In Progress tasks (members with none included) |
| GET | `/api/in-progress` | The same tasks as a flat list, one row per task |
| GET | `/api/events` | Activity feed, newest first (status moves, assignments) |
| GET | `/api/brief` | The last AI team brief |
| POST | `/api/brief` | Generate a new team brief now (takes a few seconds to a minute) |
| POST | `/api/refresh` | Poll Jira now (toasts fire as usual) |

`GET /` lists the endpoints. POST requests need a `Content-Length` header; an empty body is fine. PowerShell, Python, Node and C# send it automatically; with curl add `-d ""`.

**Query parameters**

- `member`: on `/api/board`, `/api/in-progress`, `/api/events`. An accountId or a display name as set in Crew, case-insensitive. Example: `?member=Mona`.
- `limit`: on `/api/events`. 1–500, default 50.
- `since`: on `/api/events`. ISO-8601 time; only events at or after it. Example: `?since=2026-11-30T09:00:00Z`.

**Status codes**

| Code | Meaning |
|---|---|
| 200 | OK |
| 400 | Bad `limit` or `since` |
| 404 | Unknown path, or `GET /api/brief` before any brief exists |
| 405 | Wrong method for the path |
| 409 | `POST /api/refresh` before Crew is connected to Jira |
| 502 | `POST /api/refresh` ran but Jira failed; see `error` |
| 503 | `POST /api/brief` could not get a brief from any model; see `error` |

Errors are always `{"error": "…"}`.

### Responses

`GET /api/health`
```json
{
  "status": "ok",                       // ok | error | starting | not-configured
  "version": "1",
  "lastPoll": "2026-11-30T22:37:38.98+00:00",
  "lastPollOk": true,
  "error": null,                        // e.g. "Jira rejected the email or API token (401)"
  "authError": false,
  "teamSize": 8,
  "projects": ["PROJ"]
}
```

`GET /api/team`
```json
[{ "accountId": "acc-0000:37d8…", "name": "amy.shaw" }]
```

`GET /api/board`
```json
[
  {
    "accountId": "acc-0000:37d8…",
    "name": "amy.shaw",
    "tasks": [
      {
        "key": "PROJ-380",
        "summary": "Allow admins to set per-team logos and banners",
        "status": "In Progress",
        "priority": "Medium",
        "inStatus": "3d",                 // human form: 45m, 5h, 3d
        "inStatusSeconds": 302270,
        "subtasksDone": 0,
        "subtasksTotal": 0,
        "stale": true,                    // no update for more than the stale-days setting
        "url": "https://example.atlassian.net/browse/PROJ-380"
      }
    ]
  },
  { "accountId": "acc-0000:08d0…", "name": "Fred Adams", "tasks": [] }
]
```

`GET /api/in-progress`
```json
[{ "accountId": "acc-0000:37d8…", "name": "amy.shaw", "task": { "key": "PROJ-380", "...": "same fields as above" } }]
```

`GET /api/events`
```json
[
  {
    "id": "123456",                     // Jira changelog id; "notice:…" for Crew notices
    "kind": "statusChanged",            // started | statusChanged | assigned | unassigned | notice
    "issueKey": "PROJ-123",
    "summary": "Fix login redirect",
    "member": { "accountId": "acc-0000:…", "name": "Mona" },   // whose work changed (null for notices)
    "actor": { "accountId": "acc-0000:…", "name": "Fred Adams" },  // who made the change
    "from": "In Progress",
    "to": "In Review",
    "at": "2026-11-30T14:05:00+00:00",
    "byMe": false,                      // the change was made by the Jira user Crew logs in as
    "title": "Fred Adams moved Mona's PROJ-123: In Progress → In Review",
    "body": "Fix login redirect",
    "url": "https://example.atlassian.net/browse/PROJ-123"
  }
]
```
`title` and `body` are exactly the toast text.

`GET /api/brief` and `POST /api/brief`
```json
{
  "headline": "Team has many stale in-progress issues and no recorded changes in the last 24 hours.",
  "members": [
    { "name": "Mona", "now": "PROJ-983 Release notes page", "moved": "No changes", "risk": "PROJ-983 stale for 11.3d" }
  ],
  "risks": ["…"],
  "provider": "opencode",
  "model": "opencode/beam-free",
  "at": "2026-11-30T18:28:00+00:00"
}
```

`POST /api/refresh`
```json
{ "ok": true, "error": null, "authError": false, "at": "2026-11-30T22:40:01+00:00", "newEvents": 2, "inProgress": 14 }
```

### Examples

PowerShell
```powershell
Invoke-RestMethod http://127.0.0.1:4792/api/in-progress | ForEach-Object { "$($_.name): $($_.task.key) $($_.task.summary)" }
Invoke-RestMethod "http://127.0.0.1:4792/api/events?member=Mona&limit=10"
Invoke-RestMethod -Method Post http://127.0.0.1:4792/api/brief
```

curl
```bash
curl http://127.0.0.1:4792/api/board
curl "http://127.0.0.1:4792/api/events?since=2026-11-30T09:00:00Z"
curl -X POST -d "" http://127.0.0.1:4792/api/refresh       # -d "" sends Content-Length: 0; Windows rejects a POST without it (HTTP 411)
```

Python
```python
import requests

board = requests.get("http://127.0.0.1:4792/api/board", timeout=5).json()
for person in board:
    keys = ", ".join(t["key"] for t in person["tasks"]) or "nothing in progress"
    print(f'{person["name"]}: {keys}')
```

Node.js (18+)
```js
const res = await fetch("http://127.0.0.1:4792/api/in-progress?member=Mona");
const rows = await res.json();
rows.forEach(r => console.log(r.task.key, r.task.status, r.task.inStatus));
```

C#
```csharp
using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:4792") };
var health = await http.GetFromJsonAsync<JsonElement>("/api/health");
Console.WriteLine(health.GetProperty("status").GetString());
```

To react to changes without polling Jira yourself, poll `/api/events?since=<time of your last call>` every minute or so.

If the call fails to connect, Crew isn't running or the API is off: start Crew from the Start menu and check **Settings → General**.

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
