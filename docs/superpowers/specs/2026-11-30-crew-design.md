# Crew — design

Date: 2026-11-30. Status: written for approval.

## Intent

The user leads a team on Jira (site `https://example.atlassian.net`,
project `PROJ`). They want to know, without opening Jira, what each team
member is working on right now and to be told the moment something changes:
"Sara started PROJ-123", "Sara moved PROJ-123: In Progress →
In Review". Crew is a Windows 11 desktop app that does exactly that, plus an
AI "team brief" that reads the same Jira data.

## Goals

- Show each team member with the task(s) they have **In Progress**, and
  only those.
- A Windows toast for every change to a team member's work: status moves and
  assignment changes.
- A Windows 11 Widgets board card (Win+W) for the glance view; clicking it
  opens the full Crew window.
- A tray app that runs in the background, starts with Windows, and owns the
  polling and the toasts.
- AI analysis through **Relay** (the user's local MCP server), using free
  models first and falling back to Claude Code on the laptop's Ollama. The
  model is selectable in settings.

## Non-goals

- No editing Jira from Crew (read-only; clicking opens the issue in the
  browser).
- No webhooks, no server, no cloud component. Polling only.
- No mobile, browser, or IDE versions.
- No paid AI model is ever called.

## Anti-goals (failure even if it works)

- Missing a change, or alerting the same change twice.
- A flood of toasts after the PC was off (catch-up must batch).
- Alerting the user about their own Jira actions by default.
- Jira token or Relay key stored in plain text or in the repo.
- Alerts or the board stopping because the AI is unavailable.

## Constraints

- Windows 11, packaged as MSIX (required for the Widgets board provider).
- Available on this PC: .NET SDK 8.0.428, VS 2026 Community, Windows SDK
  10.0.26100 (makeappx, signtool), git.
- Jira Cloud REST API v3, basic auth (email + API token). The user has a
  normal account, no admin rights assumed.
- Relay runs at `http://127.0.0.1:4791/mcp` (streamable HTTP MCP), bearer key
  from `relay key add crew`. Tools used: `models`, `ask`.
- Built in a single pass: no MVP phase, no deferred features. Everything in
  this document ships in the first build.

## Approaches considered

1. **C# / .NET 8 + WinUI 3 (Windows App SDK), one packaged app** — tray,
   windows, toasts and the Widgets board provider in one MSIX. *Chosen*: the
   Widgets board only accepts packaged COM widget providers, which the Windows
   App SDK supports first-class in C#; one language and one process for
   everything.
2. Electron/Node tray app + separate C# widget provider — two runtimes, two
   installers, IPC between them, for no gain.
3. Python tray app (pystray + win11toast) — fast to write, but cannot host a
   Widgets board provider, which the user asked for.

Data source: **polling** (user's decision). Webhooks need admin rights and a
public endpoint.

AI: **Relay** (user's decision), replacing an earlier idea of going through
Lumen's `/ai/run`.

## Decisions

### Decided by the user

- Name: **Crew**.
- Polling, not webhooks.
- Lives on the Windows desktop: tray app + toasts + full window + Windows 11
  Widgets board card that opens the window on click.
- AI through Relay. Free models first, fallback Claude on Ollama (the existing
  Relay provider `claude-ollama-laptop`, default model
  `qwen3.5-9b-128k:latest`, laptop via SSH tunnel on `:11435`).
- Settings let the user pick which model analyses the Jira output.

### Decided by Claude (user to confirm while reading)

- **What the AI analyses** (left open in the conversation): a **Team brief**
  — on demand from the main window, and once a day at a configurable time
  (default 09:00, toggle, default on) as a toast. The brief covers: one line
  per member on what they are doing, what moved in the last 24 h, and risks.
  Alerts themselves are plain Jira data, no AI, so they are instant and free.
- **Stale flag** without AI: a task In Progress longer than N days (default 3)
  with no update gets a "stale" badge on the board and the widget.
- **Own changes**: changes made by the user are logged in the feed but do not
  toast (setting "Alert me about my own changes", default off).
- **Relay route** named `team-watch`, added to the user's
  `%LOCALAPPDATA%\Relay\routes.toml`:
  `chain = ["opencode:opencode/*-free", "ori:*:free", "claude-ollama-laptop"]`.
  Ori free is in the middle as one more free fallback.
- Stack and file layout below.

## Behaviour

### Team and scope

- Settings hold: Jira base URL (default `https://example.atlassian.net`),
  Jira email, API token, project keys (default `["PROJ"]`), team members
  (accountId + display name), "in progress" status names (default
  `["In Progress"]`), poll interval (default 60 s, min 30 s).
- "Load team from Jira" fills a checklist from
  `GET /rest/api/3/user/assignable/search?project=<key>`; the user ticks members.
- The user's own accountId comes from `GET /rest/api/3/myself`.

### Polling and change detection

Each tick:

1. **Changes.** JQL
   `project in (<keys>) AND updated >= -<N>m ORDER BY updated ASC`, where
   `N = minutes since last successful poll + 2` (overlap). Relative minutes
   avoid Jira's user-timezone date parsing. Endpoint
   `GET /rest/api/3/search/jql` (fields `summary,status,assignee`),
   paginated with `nextPageToken`.
2. For each returned issue, read `GET /rest/api/3/issue/{key}/changelog`
   (paginated `startAt`/`maxResults`), keep histories not yet seen (history
   id stored in SQLite) — this makes the overlap safe and alerts exactly-once.
3. From each new history, keep items whose `field` is `status` or `assignee`.
   An item is relevant when the issue's subject member is on the team: for
   status changes the subject is the issue's current assignee; for assignee
   changes it is the `to` (assigned) or `from` (unassigned) account.
4. **Board.** JQL
   `project in (<keys>) AND assignee in (<ids>) AND status in (<in-progress names>)`,
   fields `summary,status,assignee,priority,updated,statuscategorychangedate,subtasks`.
   Replaces the stored snapshot.

- **First run** (no cursor): mark every history of currently-updated issues as
  seen, store the board, no toasts.
- **Catch-up** (PC was off): N is capped at 7 days (10080 min). If the gap is
  longer, baseline as on first run and add one feed entry "Crew was off for
  more than 7 days; changes before <date> were not checked".
- A failed tick (network, 401, 429) does not advance the cursor; the tray icon
  shows a warning state and tooltip with the error; next tick retries. 401
  shows one toast "Jira rejected the token — open Settings".

### Event text (exact copy)

| Case | Toast title | Body |
|---|---|---|
| Status → an in-progress status, actor is the member | `{member} started {KEY}` | `{summary}` |
| Other status change, actor is the member | `{member} moved {KEY}: {from} → {to}` | `{summary}` |
| Status change by someone else | `{actor} moved {member}'s {KEY}: {from} → {to}` | `{summary}` |
| Assigned to a member | `{KEY} assigned to {member}` | `{summary} · by {actor}` |
| Unassigned from a member | `{member} unassigned from {KEY}` | `{summary} · by {actor}` |
| More than 5 events in one tick | `{n} team updates` | `Open Crew to see them all` |

Clicking a single-event toast opens `{baseUrl}/browse/{KEY}`; the batch toast
opens the main window. Every event, toasted or not, goes to the activity feed
(last 500 kept).

### Main window

- Left: one card per team member (members with no In Progress task still
  show, as "Nothing in progress"). Each task row: key, summary, status, time
  in status (from `statuscategorychangedate`), subtasks done/total when there
  are subtasks, priority icon, stale badge. Click → open in browser.
- Right: activity feed (newest first, member filter) and the Team brief panel
  ("Generate brief" button, last brief with time and model used).
- Header: last poll time, "Refresh now", Settings.

### Widgets board card

- One widget, "Crew", sizes medium and large.
- Medium: up to 4 members, each with their first In Progress key + summary
  (truncated) and a stale dot. Large: up to 8 members plus the last 3 events.
- Tapping anywhere runs the `open` verb → Crew's main window comes to front.
- Updated after every poll and on widget activation.

### AI: Team brief through Relay

- Connect to `http://127.0.0.1:4791/mcp` with `Authorization: Bearer <key>`.
- Model list: Relay tool `models` → `[{provider, default, models:[{model, free, source}], error}]`.
- Picker: first entry **Auto (free → laptop Ollama)** = route `team-watch`.
  Then grouped by provider. Selectable = `free == true` or the provider is in
  the "local providers" list (default `["claude-ollama-laptop"]`). Others are
  shown greyed and cannot be picked. A provider with `error` set shows
  "offline".
- Setting "If the chosen model fails, fall back to Auto" (default on).
- "Test" sends `Reply with the word ok.` and shows `ok · {provider}/{model} · {s}s`
  or the error.
- Brief call: Relay `ask` with `mode: "readonly"` (always), either
  `route: "team-watch"` or `provider` + `model`, and `schema` (below). The
  prompt contains the board snapshot and the last 24 h of events as compact
  text, member display names, and today's date.
- Brief schema:
  `{headline: string, members: [{name: string, now: string, moved: string, risk: string|null}], risks: [string]}`.
- If Relay is down or every target fails: the brief panel shows
  "Brief unavailable: {reason}"; nothing else is affected.

### Settings storage and secrets

- `settings.json` in the package's LocalState folder.
- Jira API token and Relay key in Windows Credential Locker
  (`Windows.Security.Credentials.PasswordVault`), resource names
  `Crew/Jira` and `Crew/Relay`.
- State in `crew.db` (SQLite) in LocalState.

### Startup and lifetime

- Single instance. Starting Crew again brings the main window forward.
- MSIX `StartupTask` (id `CrewStartup`), requested enabled on first run,
  toggle in settings ("Start with Windows", default on). Starts to tray, no
  window.
- Closing the main window hides it; "Quit" is in the tray menu.

## Architecture

```
Crew.sln
├─ src/Crew.Core      net8.0 class library, no Windows APIs, fully unit-tested
│   Settings/   Jira/   State/   Changes/   Polling/   Ai/
├─ src/Crew.App       WinUI 3 packaged app (net8.0-windows10.0.22621.0)
│   tray, toasts, MainWindow, SettingsWindow, Widget provider (COM), secrets
└─ tests/Crew.Core.Tests   xUnit
```

Libraries: Microsoft.WindowsAppSDK (≥ 1.6, for widgets + AppNotifications),
H.NotifyIcon.WinUI (tray), Microsoft.Data.Sqlite, ModelContextProtocol (MCP
C# client), xUnit.

## Left to the builder

- Visual styling of windows and the adaptive card (follow Windows 11
  defaults, Mica backdrop, light/dark).
- Exact Relay prompt wording for the brief (must include the data above and
  ask for the schema).
- Tray icon art.
