# Crew

Windows 11 tray app and Widgets board card that watches the team on Jira: who has what In Progress, a toast for every change, AI action cards (what to follow up on, with a ready comment), and a one-line "new issue" box (`@bug @sam "what's broken"`) that drafts the issue with AI and creates it in Jira.

- Design: [docs/superpowers/specs/2026-11-30-crew-design.md](docs/superpowers/specs/2026-11-30-crew-design.md)
- Plan: [docs/superpowers/plans/2026-11-30-crew.md](docs/superpowers/plans/2026-11-30-crew.md)

## Required repositories

Crew needs **both** of these. **Relay must exist on the PC, be installed and be running before you install Crew**: Crew's install script registers Crew with Relay, and every AI feature goes through it.

| Repository | What it is | Why Crew needs it |
|---|---|---|
| [arafeh94/Crew](https://github.com/arafeh94/Crew) | This app | — |
| [arafeh94/relay](https://github.com/arafeh94/relay) | Local MCP server that runs LLM CLIs and models on this PC, at `http://127.0.0.1:4791/mcp` | Action cards, issue summaries and "More detail", issue drafting, model list and fallback. `build\relay-route.ps1` (install step 2) fails without it. |

Both are public on GitHub.

## Prerequisites

Install these once (all from an ordinary PowerShell unless noted):

| What | Why | How |
|---|---|---|
| Windows 11 (22H2 or later) | Crew is a packaged WinUI 3 app with a Widgets board card | — |
| Git | Clone the repositories | `winget install Git.Git` |
| .NET 8 SDK | Build and test Crew | `winget install Microsoft.DotNet.SDK.8` |
| .NET 8 Desktop Runtime | Run Crew | `winget install Microsoft.DotNet.DesktopRuntime.8` |
| Windows App Runtime 1.8 | WinUI 3 / Windows App SDK runtime Crew is built against | `winget install Microsoft.WindowsAppRuntime.1.8` |
| Claude Code CLI (`claude`) | Crew's coding agent: Open with Claude, `@claude` tasks, widgets, Self heal | `irm https://claude.ai/install.ps1 \| iex`, then `claude auth login` (your own account) |
| Rust toolchain | Only to build Relay from source; the Relay release download needs nothing | `winget install Rustlang.Rustup`, then `rustup default stable` |
| A Jira Cloud account + API token | Crew reads and updates Jira as you | id.atlassian.com → Security → **Create API token** (not "with scopes") |

Visual Studio is optional: the MSIX packaging tools come from NuGet.

Claude Code and the GitHub CLI (`gh`) are required by Crew itself: when either is missing at start, a notification
offers **Install**, which installs them in a Terminal tab, signs you in to each and restarts Crew.

## Install

### 1. Relay (required, Crew sets it up)

The first screen of Crew's setup does this: **Setup** downloads and installs Relay when it is missing, makes Crew's key, and finds the AI on this PC.
With no AI signed in, it offers Claude, Codex or a free model, and installs the one you pick. To install Relay yourself instead, go on here.

Install the latest [Relay release](https://github.com/arafeh94/relay/releases/latest) with its installer (no Rust or
build tools needed). It downloads the release, checks its checksum and installs it:

```powershell
irm https://raw.githubusercontent.com/arafeh94/relay/main/install.ps1 | iex
```

Relay comes in two runtimes and the installer picks one: **Rust** (lightest) normally, **Node.js** when Windows Smart
App Control is on (it blocks the Rust `relay.exe` until releases are signed; Node.js runs). Both work the same for
Crew. To choose yourself: `& ([scriptblock]::Create((irm https://raw.githubusercontent.com/arafeh94/relay/main/install.ps1))) -Runtime node`
(or `rust`). See the [Relay README](https://github.com/arafeh94/relay#install) for details and building from source.

`relay install` puts Relay in `%LOCALAPPDATA%\Relay`, starts it at login and serves it on `http://127.0.0.1:4791/mcp`. Then set up at least one provider (an LLM CLI or model server) as the Relay README describes.

Check it before going on: `& "$env:LOCALAPPDATA\Relay\bin\relay.cmd" --version` prints a version and its runtime,
and `& "$env:LOCALAPPDATA\Relay\bin\relay.cmd" key list` works. (Relay 0.1 has only `relay.exe` there; install the
latest release.)

### 2. Crew from My Apps (easiest)

**Not open yet:** until My Apps shows **Install** for Crew, use 2a, and install Relay yourself first (step 1): the setup screen
that does it is newer than the latest release.

1. Get [My Apps](https://apps.ngrol.de/get) and open it.
2. Find **Crew** and press **Install**. The first time, Windows asks for permission: for .NET 8 when it's missing, and to
   trust Crew's certificate.
3. **Relay** is there too (instead of step 1).

**Updating:** Crew looks for a newer version in My Apps when it starts and every three hours. **Update** in its notification
or in Settings → General asks My Apps to install it, and Crew starts again. My Apps also updates it by itself, but only while
Crew is closed.

Each copy is updated from where it was installed: from My Apps, from GitHub's releases (2a) or from your clone (2b).
My Apps only opens a copy that came from somewhere else. To move to My Apps, remove that copy first, which also removes
Crew's settings on that PC.

### 2a. Crew from a release (no building)

A push to `main` publishes a [release](https://github.com/arafeh94/Crew/releases/latest): a signed MSIX, its
SHA-256, the certificate it is signed with and `relay-route.ps1`.

1. **Runtimes**, once: `winget install Microsoft.DotNet.DesktopRuntime.8` and `winget install Microsoft.WindowsAppRuntime.1.8`.
2. **Download** the latest release and check it:
   ```powershell
   $dir = Join-Path $env:TEMP "crew-install"; New-Item -ItemType Directory -Force $dir | Out-Null
   $rel = Invoke-RestMethod https://api.github.com/repos/arafeh94/Crew/releases/latest
   foreach ($a in $rel.assets) { Invoke-WebRequest $a.browser_download_url -OutFile (Join-Path $dir $a.name) }
   $msix = Get-ChildItem $dir -Filter *-x64.msix | Select-Object -First 1
   $want = ((Get-Content "$($msix.FullName).sha256") -split '\s+')[0]
   if ((Get-FileHash $msix.FullName -Algorithm SHA256).Hash -ne $want) { throw "checksum mismatch: stop" }
   ```
3. **Trust the release certificate**, once, from an **admin** PowerShell:
   ```powershell
   Import-Certificate -FilePath "$env:TEMP\crew-install\crew-release.cer" -CertStoreLocation Cert:\LocalMachine\TrustedPeople
   ```
4. **Install:** `Add-AppxPackage -Path $msix.FullName` (in the PowerShell from step 2).
5. **Relay route and key** (needs Relay from step 1). Adds Crew's `team-watch` route, restarts Relay and prints Crew's
   key once. Run it in your own terminal so the key isn't logged anywhere else:
   ```powershell
   powershell -ExecutionPolicy Bypass -File "$env:TEMP\crew-install\relay-route.ps1"
   ```

**Updating:** Crew looks for a newer release when it starts and every three hours. A Windows notification says when
there is one; its **Update** button, or **Update** in Settings → General, closes Crew, downloads the new MSIX, checks
its SHA-256, installs it and starts Crew again.

### 2b. Crew from source (to work on Crew)

```powershell
git clone https://github.com/arafeh94/Crew.git
cd Crew
```

1. **Signing certificate.** Create it, then trust it once from an **admin** PowerShell (the script prints the exact command):
   ```powershell
   powershell -ExecutionPolicy Bypass -File build\make-cert.ps1
   # admin PowerShell, once:
   Import-Certificate -FilePath build\crew.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
   ```
2. **Relay route and key** (needs Relay from step 1). Adds Crew's `team-watch` route, restarts Relay and prints Crew's key once:
   ```powershell
   powershell -ExecutionPolicy Bypass -File build\relay-route.ps1
   ```
   Run it in your own terminal so the key isn't logged anywhere else.
3. **Test, package and install:**
   ```powershell
   powershell -ExecutionPolicy Bypass -File build\package.ps1 -Install
   ```
   Builds a signed MSIX with a new version number and installs it. It also notes which folder and
   commit Crew was built from, for updates. The first build downloads about 450 MB of NuGet packages.

**Updating:** Crew looks for new commits on GitHub's `main` when it starts and every three hours (`git fetch` only; your folder doesn't change). When there are some, a Windows notification says so. Its **Update** button, or **Update** in Settings → General, closes Crew and runs `build\update.ps1` in its own window: it puts your folder on GitHub's `main`, then runs `build\package.ps1 -Install` (no tests), then Crew starts again and says how it went. It does so whatever the folder holds, and keeps your own work: local changes go to the stash (`git stash list`), commits that aren't on GitHub stay on a branch (`before-update-…` for those on `main`).

### 3. First run

Start **Crew** from the Start menu. Its setup opens (again later: Settings → General → **Run setup**):

1. **Relay:** press **Setup**. It ends with the AI it found; the order to try them in is in Settings → Relay.
2. **Jira:** your Atlassian email and API token → **Test**. You should see "Connected as …".
3. **Team:** **Load team** → tick the people to watch (rename them if you like) → check the "in progress" status names match your board.
4. **Finish.** The board fills on the next poll.

Crew then lives in the tray (left-click opens it; right-click for Refresh now, Settings, Quit) and starts with Windows. The picture-in-picture button next to minimize switches to the glance tile. Optional: Win+W → **+** → Crew adds the Widgets board card.

### Installing with a coding agent

If you are an AI coding agent (Claude Code or similar) asked to install Crew, do it in this order and verify each step.
Only when the user asked for an install, on their own Windows PC: an agent working on the code, or running in a sandbox,
container or another tool's task, never installs Crew (see [AGENTS.md](AGENTS.md)).

1. **Relay first.** Check `& "$env:LOCALAPPDATA\Relay\bin\relay.cmd" --version`. If it is missing, install the latest Relay **release** with the installer line in "1. Relay" above (pass no runtime: it picks Node.js by itself when Smart App Control is on; if Windows still blocks it, stop and tell the user), then follow the [Relay README](https://github.com/arafeh94/relay#installing-with-a-coding-agent) section "Installing with a coding agent" from its "Check it works" step until `relay key list` works and at least one provider passes `relay test`. Don't clone or build Relay, or install Rust or the C++ build tools, unless the user asks for a build from source.
2. **Claude Code CLI (required).** Check `claude --version` prints a version. If it is missing, install it with `irm https://claude.ai/install.ps1 | iex`, open a new PowerShell (it installs to `%USERPROFILE%\.local\bin`) and check `claude --version` again. Then check `claude auth status`; if it isn't signed in, ask the user to run `claude auth login` in their own terminal (it opens the browser for their own Anthropic account) and wait for them to confirm. Don't sign in for them.
3. **Install Crew from the latest release** ("2a. Crew from a release"), not from source, unless the user asks to build it or work on it. Check the runtimes (`dotnet --list-runtimes` shows `Microsoft.WindowsDesktop.App 8.x`; `Get-AppxPackage Microsoft.WindowsAppRuntime.1.8` returns a package) and install what's missing with `winget`. Download and check the release with the commands there; stop if the checksum doesn't match.
4. **Certificate.** Trusting `crew-release.cer` needs an **admin** PowerShell: give the user the exact `Import-Certificate` command from step 3 there and wait for them to confirm. Don't try to elevate yourself.
5. **Install** with `Add-AppxPackage`, then start Crew (`Start-Process "shell:AppsFolder\$((Get-AppxPackage Crew).PackageFamilyName)!App"`) and check `Invoke-RestMethod http://127.0.0.1:4792/api/health` answers (status `not-configured` is expected before Settings).
6. **Relay key.** Nothing to do: **Setup** on the first screen of Crew's setup makes the key and picks the models. Only for a fallback route after those models, `relay-route.ps1` (from the release) restarts Relay and prints a key once: ask the user to run it in their own terminal (the key is a secret: don't capture it in logs or files). The route lists providers some PCs don't have (such as `claude-ollama-laptop`): Relay skips those on its own. **Don't install Ollama or download any model for Crew**; it uses whatever providers already pass `relay test`.
7. **Hand over** the first-run steps to the user: they press **Setup** on the Relay screen, and the Jira API token is theirs to enter. Never put it or a Relay key in files, the repo or chat.
8. If something fails, read `crew.log` in `%LOCALAPPDATA%\Packages\Crew_<id>\LocalState` and report the error. If Windows reports that part of an app was blocked ("can't confirm who published"), that is Smart App Control: stop and tell the user.
9. **From source instead** (only when asked): follow "2b. Crew from source"; it also needs the .NET 8 SDK (`dotnet --list-sdks` shows 8.x). The first `package.ps1` downloads about 450 MB of NuGet packages: tell the user it takes a while; don't cancel and retry.

### Where things are stored

- Settings: `settings.json`, and state (feed, AI cache, model health): `crew.db`, both in `%LOCALAPPDATA%\Packages\Crew_<id>\LocalState`.
- Secrets (Jira token, Relay key): Windows Credential Locker, as `Crew/Jira` and `Crew/Relay`. Never in files or the repo.
- Errors: `crew.log` next to `settings.json`.

### Uninstall

```powershell
Get-AppxPackage Crew | Remove-AppxPackage
```
## Using Crew

**Tabs.** The main window has Explorer-style tabs in the title bar. **Crew** (the board) is always the first tab. Clicking a task opens it in its own tab, or switches to that tab if it's already open. Close tabs with ×, or use ← to go back to the board. Open tabs come back after a reload or an update, in order, with those in the bottom panel back in it (terminals don't: their programs end with Crew).

**Board (left).** Each team member with their In Progress tasks, time in status, subtasks, and a `stale` badge. Click a task to open its issue tab.

**Settings.** One tab at a time: a sidebar on the left lists them in groups (Account: Microsoft, Jira · Agentic: Relay, Models (the image model and the decision model) · Reporting: Daily brief, Performance report · Workspace: Notifications, Widgets, Projects, Terminals, General), each with its note (Connected, how many models, rules or folders) and a green dot when it's set up. **Search settings** (Ctrl+F) finds a setting on any tab, counts the matches per tab and lights the rows; Enter goes to the first, Esc clears. The footer counts unsaved changes (a dot marks each tab that has some): **Reset** puts the open tab back, **Apply** (Ctrl+S) saves and stays, **Save** saves and closes, **Cancel** closes and asks first when something isn't saved. A setting that stops saving (a Jira site that isn't a URL, no project key) says why under its row.

**Search.** The box above the board finds issues in all your projects, whatever the board's filters: every status (done too), type and person. Type a key or its number, words of the title, a status, type, priority or person; every word must match. What Crew already has shows at once, then Jira's answer (up to 100). Clear the box to get the board back. Enter asks the AI instead.

**Pinned and Watching.** Right-click a row → **Pin** or **Watch**. Pinned issues sit in a card at the top, out of their usual cards. **Watching** lists the open issues you watch in Jira, from any project, and they stay in their usual cards too; Watch and Unwatch change it in Jira. Click either header to fold the card; Crew remembers it.

**Views.** The picker left of the board's filters sets them all in one click: **All** (every issue), **In Progress** (the team's work now, by user), then your own. **Settings → Jira → Views** defines them: each has a name and icon, the task types, states and team members it shows (several of each), other filters (priority, due date, epic, last update), and how it groups and sorts; it says how many issues match. All and In Progress can be changed, not deleted; drag yours into order. On the board a view's other filters are chips under the toolbar: click one to change it, × drops it. Change any filter and the picker reads **Custom**; **New view** starts one from what the board shows.

**Status filters.** The board's status picker offers All, your projects' statuses, and your own filters, each showing issues in any of several statuses. Its **+** tile opens **Settings → Jira → Status filters**, where each filter is a chip (its name and the statuses it shows); click one to change its name or pick its statuses from the real ones. **Add filter** opens a box: describe the filter and press the lightning button for the AI to write it, or write it yourself as `Review & QA: In Review, In QA`.

**Sort.** The last picker after the board's filters sorts each person's issues: **Updated** (the default, last update first), **Priority** (most urgent first), **Status** (workflow order), **Time in status** (the longest stuck first) or **Newest** (highest key first). Statuses, priorities and the issues offered as parents are read from Jira once and kept until Home's refresh button or a restart.

**Notification rules.** **Settings → Notifications** sorts the Inbox like email rules, each rule a sentence card: *When a notification contains* [words] → [what it does]: move to an Inbox tab (Focused, Favorites or one you name), mark important or read, arrive silently, don't notify, delete, or stop here. Rules run top to bottom and every match applies until one says Stop here. Each card has a switch, its words edited in place (typing offers phrases from your notifications, with how many have them), action chips with a menu, its live match count, and ⋯ (Duplicate, Move to top or bottom, Delete rule). Click a card's empty part to see what it would catch. Drag cards (or Alt+↑/↓) to reorder. **New rule** (or **N**) starts a draft at the top that saves itself once it has words and an action (Esc drops it); a Delete action asks first. Right-click a notification → **Create rule** starts one with its words. **Write rules** asks the AI from your own description; its rules arrive as drafts to accept. Changes save at once.

**Issue page.** A click on a board row opens the issue in the side panel (its row on the board is marked while it's open); its open button (or opening it from elsewhere in Crew) shows the full page in a tab. Both start with the key (copy, rename), the title and a **Plan this task with Claude** card, then the description, details, Git, history and comments. The card's **Start plan** opens the **Git** tab on the issue's branch (the one Crew made for it, else the newest unmerged one the Git card found; with none yet, the branch dialog makes one first) and asks **Ask AI** there to plan the task, with the prompt **Open with Claude** gives the terminal. It asks read only, whatever the box's mode: the plan is its answer in a new thread and nothing changes; reply there to adjust it. **Do it**, under an answer given read only (the plan, or any answer while the box is on Read only), switches the box to Auto and asks Claude to carry that answer out, sent whole: the change lands as one commit on the branch on screen, as any in Auto. With the Git tab off (Settings → Git), Claude plans in a terminal instead. The full page puts them in two columns, which stack in a narrow window: the description, the AI's **suggested actions** and the comments on the left; the **AI summary**, details, Git and history on the right. The side panel is one column, with tabs that jump to Details, Comments (n), Git (n) and History (n) and follow the scroll. **Details** are tiles: **Type** (your project's own types), **Status** (since when, and from which status), **Priority** (a three-bar meter), **Due date**, **Assignee** (one person), **Reporter** and **Epic** (**Change**, or × to remove it); a click on a tile opens its picker and changes Jira on pick. With no epic, a **Suggested** chip sets the most alike issue in one click. Under them, the **sub-tasks** with how many are done, each with its status and assignee (the avatar or the dashed + assigns it); **Add** creates one from a title (Enter). The description draws **Crew blocks** (below) as cards, with their count beside the title, colours what matters (bold, upper-case notes, words like *must*, *do not* or *missing*, issue keys) and keeps a small reference where each picture or file is, with the cards together under it as **Attachments** (comments do the same); **Jira text** shows it as Jira holds it, and a long one is cut short with **Show all**. The Git card lists each branch with its merge state and last commit, the commits naming the issue (hash last), **Diff** and **Merge**. Suggested actions run only when you click. **Ask AI again** re-analyses the issue; **Open in Jira** is there if you need it.

**Crew blocks.** Structure in a task description that still reads as plain lines in Jira:

```
:::crew checklist title="Done when"
- [ ] Grades export as CSV
- [x] The export button shows for teachers
:::
```

Types: `parts`, `steps`, `checklist`, `callout` (`tone=info|warn|decision|risk`, `title=`), `scope` (`in:` and `out:` lines), `files` (`repo: path - note`), `api` (`GET /path - note`), `repro` (`env=`, numbered steps, `expected:` and `actual:`), `compare` (`left=` and `right=` labels, `left:` and `right:` lines) and `links` (`KEY - relation`, with the issue's live status). Close each with `:::` on its own line; no nesting; a type Crew doesn't know shows as its text. New issue's AI draft and the description's **Improve** use them where they fit.

**New issue (top right).** Two steps: a note, then a draft you edit. Pick **Issue** (Jira's Bug), **Task** or **Epic** (other types are in the draft's type picker and `@type`), describe it in the box that opens, and **Generate** (or Ctrl+Enter) has the AI draft it. **Back** (or Esc) returns to the tiles.

```
classroom data for reports @task @souheir @3pt @fri @INSTRUCT-469
```

- **Typing.** Enter is a new line. `@` suggests, in a list under the box (never over the Actions below it): people (`@me`, or any word of a name: `@so` finds Souheir Jammal), types (`@task`, `@bug`, `@story`, `@epic`: the project's own), difficulty (`@3pt` or `@3`, rounded down to a tier), when it's expected (`@today`, `@tomorrow`, `@mon`…`@sun`, `@dec7`, `@3days`) and the epic (Jira's parent; `@par` lists the epics and stories; `@INSTRUCT-469`, or a word of its title). Tab or Enter puts the highlighted one in as a chip (Tab alone takes the first); a whole token typed with a space after it becomes a chip too, and Backspace at the start removes the last chip. Unknown `@words` stay in the note for the AI.
- **Similar issues** show under the suggestions from the third letter on: the open issues and the board, matched on the note's words (bold in each title), plus Jira's text search once the note has three words. Open ones first, then done; Won't Do is greyed and struck through. ↑↓ moves through the list, Enter on an issue opens it in Crew (the note stays). Esc closes the list, Esc again goes back to the tiles.
- **Draft.** The pills already hold what the tokens set (else Task, Unassigned, 1 pt, two working days from today) while the AI writes the title and description (with Crew blocks where they fit: a scope or repro block and a Done when checklist); both are editable boxes, and a title you start typing is never replaced by the AI's. Tokens always win over the AI's estimate. **Epic** lists the epics (**Show more** lists every open issue, grouped by type: Story, Bug, Task…) and offers the most alike open issue as a dashed **Suggested** chip (one click sets it); a "Looks similar to …" strip warns when an open issue matches closely (Open, or ✕ to dismiss; it never blocks). **Edit note** goes back to the note with its chips. Tab instead of Generate skips the AI: the note becomes the title.
- **Create** (or Ctrl+Enter, or Enter in the title) creates it with its tier and date and opens it in the side panel, to change the rest or comment right away; closing it brings the tiles back for the next one. A Jira error stays above the buttons with the draft kept. Cancel or Esc asks first when you typed in the title or description.
- Screenshots pasted or dropped on the description attach to the issue; `@discord`-style handles add the meeting link; `@main`-style handles name a branch.

**Actions.** **Suggest actions** (and the daily run) asks the AI for follow-ups based on real Jira data: stale work, tasks with no or very short description, people with nothing in progress. Each card shows the issue, the problem and the recommended action. Clicking a card shows the 1–3 buttons the AI chose for that card, from what Crew supports. Issue cards can post a comment (editable, real @mentions), move to a status, reassign or unassign. Person cards (someone with nothing in progress) can hand them an existing unassigned To Do task or start a new task for them. Done actions get a green tag on the card (comment sent, moved, assigned). Issue cards also link to their issue tab. Colours: **HIGH** is a red pill with a wide red bar, medium is amber, low is grey.

**Activity.** Every change, newest first, filterable by person. These are the same events that raise toasts.

**Pull Requests.** The git-branch button on the Crew page (shown once a project folder in Settings → Projects is a git repo) opens every project repo's pull requests in one table: built-in views (Needs my review, My PRs, All open, Drafts, Recently merged) and your saved filters, filters by repo, state, author, label, assignee and review, draft and label tags, each reviewer's state, and the target branch (main/master red, staging/uat amber). The merge icon opens the merge dialog when GitHub would let the PR merge (not a draft, no changes requested, no conflicts; an approval only where the repo requires one), and a greyed one says why when clicked. In the diff's header, a click on the PR's branch opens it in the Git tab's Files: checked out, and pulled from origin when origin has newer commits. A click on a row opens the PR's diff in a side panel (right-click: Open in tab), compared from its merge-base as GitHub shows it; a title that names a Jira issue opens the issue in a popup under it: the same task panel as the Crew page (description, status, assignee, comments and the comment box), whose open button opens the issue in a tab. Each view's last list is cached, so it shows at once while gh fetches the fresh one repo by repo; Clear filters goes back to every open PR. It reads GitHub through the GitHub CLI: when gh isn't installed, Crew's notification offers **Install**, which installs it in a Terminal tab (winget), signs you in (`gh auth login`) and restarts Crew. The merge button keeps one width everywhere (its label scales to fit); right-click it to ask GitHub again which merge methods the repo allows.

**Widget launcher.** The grid button under the sidebar's toggle opens the launcher over the whole window right of the sidebar, as macOS's Launchpad: a search box at the top and every installed widget as a large tile (by name, the one on screen marked, the Marketplace last), as many to a row as the window fits. Typing searches (best match first), the arrow keys move through the tiles, Enter opens the highlighted one (the first match while typing), Esc clears the search and then closes, and a click on the background or the button again closes it. A tile opens its widget in a tab: an unpinned one as a new tab at the end of the strip, whose ✕ only hides it again (it keeps running, and the launcher opens it again); a pinned one is its sidebar button. Widgets pin as any tab does: **Pin tab** / **Unpin tab** in the tab's right-click or ⋯, or the pin on a tile (shown on hover) and its right-click. Pinned widgets are the sidebar's buttons under the launcher. Every widget is pinned until you unpin one, and a newly installed or built widget is pinned; the pins and their order (drag a sidebar button) are kept in Settings. Drag a tile to move it (the others make room); hold it over another tile's middle to make a folder of the two, or drop it into a folder. A folder opens over the grid: click its name to rename it, drag a tile out of its panel to take it out (a folder left with one widget turns back into it). The search looks inside folders. The arrangement is kept in Settings.

**Widgets sleep when unseen.** A widget whose tab hasn't been picked for 10 minutes closes its page (no CPU or memory, like Pause) and wakes by itself when you pick its tab again. One you paused by hand stays paused until Resume.

**Terminals.** Everything Crew runs in a terminal (Open with Claude, Run a command, merge commands, cmd and PowerShell commands) opens as a **Terminal tab** inside Crew, in Crew's colours: Windows' pseudo-console with xterm.js. The **+** in the tab bar opens your default terminal and the **⌄** beside it lists them all; set them up in **Settings → Terminals** (name, command such as `pwsh -NoLogo`, `cmd`, `wsl` or `claude`, folder, default, and **Crew tools**, which starts a Claude Code terminal with Crew's tools for agents). Without any, Crew offers PowerShell (7 when installed) and Command Prompt. New widgets are in the widget launcher. The tab's icon shows running, finished (check) or failed. A terminal never closes on its own: when the program ends the tab says so and offers **Run again**; closing the tab ends a running one, without asking. Ctrl+C copies a selection (otherwise it reaches the program), Ctrl+V and right-click paste, links open in the browser. Closing Crew's window keeps them running (Crew stays in the tray); **Quit** asks first while any is running, and **Update** waits until they have all finished, then starts by itself.

**Bottom panel.** Any tab but Crew, Inbox and Settings can move under the page, as in an IDE: right-click it → **Move to bottom panel**, or drag it onto the bottom of the window (a drop zone shows while you drag). The panel has its own tabs, its own **+** and **⌄** for terminals (they open down there), a handle to size it (kept) and **–** to hide it: the page takes its whole room, and what runs in it keeps running. The button at the foot of the sidebar (in the tab strip while the sidebar is hidden) shows and hides it, and opens the default terminal there when the panel is empty; while the panel is hidden it counts the terminals running in it, with a red dot once one ended with an error. The open file's status line (path, cursor, language, encoding, line endings) is at the very bottom of the window, under the panel. Right-click a tab there → **Move back to tabs**, or drag it back up to the tab bar. A pinned tab is unpinned first. Terminals in the panel stay there when the window is rebuilt (a theme change).

**Agents panel.** The agents button at the sidebar's foot opens a list of every agent at work now, in the bottom panel's place (the terminals there keep running; one panel shows at a time). It has the agents of every Ask AI conversation, in any repository, Claude itself where it works alone, and the other tasks Relay runs (from a terminal, another program or a widget being built); Claude Code sessions typed into a terminal aren't in it. Those that wait for a permission come first, with **Answer**; the rest have **Stop**. Beside the list is the picked one's question (**Allow**, **Always**, **Deny**), or its log and the files it changed; the issue or title under what it does opens its conversation. **Stop all** asks first and says what it ends. The button has a yellow dot while an agent needs an answer. Conversations tell the panel as things happen; Relay's other tasks are read every few seconds while the panel is open, and every 15 seconds only for questions while it isn't.

**Database panel.** The database button between them opens the connections of the repository the Git tab shows, in the same place: the ones its .sql run configurations use, with their environment in its colour, and under **Found in this project** those its files name (.env, docker-compose, appsettings …), with **Add**. **+** adds one, with the same form as a run configuration's; right-click one to edit it, read its tables again or remove it. A click on a connection opens it to its tables, and a click on a table shows its first 500 rows. The query box (tables and columns are suggested once the connection was opened) runs with **Run** or Ctrl+Enter: the selection, else the statement at the cursor. Results are a .sql file's (filter, edit in place, Export), with **Copy**. Everything that guards a .sql run guards it here: a write on Prod asks first, **Read only** can't write, **Stop** stops it, and passwords stay in Windows' credential locker. Nothing connects until you open a connection or run something. **Open as file** makes the query a .sql file of the repository, with a run configuration on that database.

**Crew's tools for agents.** Claude Code started by Crew gets Crew's own MCP server (`/mcp` on the local API, with a key only those agents get): open an issue, a diff or a page in Crew; Jira search, read, create, edit, comment, move, assign and delete as you; your projects (code folders and the Jira projects Crew watches); open any two branches of a repo in the Diff viewer (no pull request needed); the team, board and activity; list and merge pull requests; and **current_tab**, what you have open in the tab area (with a terminal in the bottom panel, the tab above it): an issue with its fields and comments, a diff's changed lines, a terminal's screen, or the page's text (never Settings). Each Crew terminal's agent says which terminal it is, so a diff it opens shows **over that terminal**, in the side panel's look, with **Open in tab** and close (back to the terminal).

**Teams chat.** Crew reads and sends your Microsoft Teams chats, one-to-one and group, as you, through Microsoft Graph (`TeamsChat`): chats, messages with mentions and files, new groups, renaming, adding people, marking read, and starting a Teams meeting in a chat. The title bar's chat button (its badge counts the chats with something unread; **Ctrl+Shift+M**) drops down your chats: who's online now (the Shifts clock's state), the recent chats, and a conversation with its box. In the box, `@` mentions a member and `#` picks one of the projects' open issues; `#PROJ-12` in a message (what the pick writes) shows a live Crew issue card under it that opens the issue in a tab, while a bare key or a Jira link is only a link, so pasted code or logs get no cards (an issue Crew hasn't read fills in once its card comes into view: one Jira search for the cards on screen, once a session; one Jira doesn't return stays a key, "Not found" on a long hover). **New chat** picks people (one: your chat with them; two or more: a new group, named if you like). The camera (**Start meeting**) starts a Teams meeting, posts it in the chat and opens it in Teams; a call going on in a chat shows a green bar and **Join** on its row. **Open in a tab** (or a double-click on the chat button) shows the **Chats** tab: the list, the conversation and its details: the person's clock state, their issues in progress and the issues shared in the chat, or a group's members with **Add** and **Rename**. Open when Crew closes, the Chats tab comes back at the next start in its place, reading nothing until you click it. **Message** sits on a person wherever Crew shows one with actions (an issue's assignee, the clock's team list). A new message while Crew is the window in front shows a toast you can reply from; while it isn't (minimised, hidden or behind another window), a Windows notification, one per chat ("3 new messages"), with a **Reply** box (**Send** replies without showing Crew) and **Open** (Crew at that chat: the Chats tab when it's open, else the dropdown). None shows while you're away from the PC (the next one says how many came). A new message within two minutes of one popping up updates it without popping up again (a pop-up would empty a **Reply** box being typed in), and a reply Teams didn't take is back in the box. A chat read in Crew or in Teams loses its notification, one left from before a restart too. Settings → Microsoft → **Chat notifications** → **Windows notifications** turns them off; turning them off, or disconnecting Microsoft, takes them all off. The first time, **Connect** (in the dropdown or the tab) opens Microsoft's window to allow chat; Crew never asks at start. It needs three delegated permissions on Crew's app registration (Microsoft Entra admin center → **App registrations** → Crew → **API permissions** → **Add a permission** → Microsoft Graph → **Delegated permissions**): `Chat.ReadWrite` (chats, people, names, mark read), `ChatMessage.Send` (sending) and `OnlineMeetings.ReadWrite` (meetings). None needs admin consent: Crew asks for each in Microsoft's window the first time it is used (chat when you allow it, meetings at the first **Start meeting**), never in the sign-in window. Where the organisation doesn't let users consent, an admin clicks **Grant admin consent** on the same page. Finding a Jira person in Teams uses `User.ReadBasic.All`, already there for names; `ChatMember.ReadWrite` isn't needed (it would need an admin). How Crew hears about new messages is **Settings → Microsoft → Teams chat → Delivery**: by default Crew uses its built-in chat relay (the company's), and **Checking** or **Off** there picks the other ways. Messages show and send Markdown (headings, lists, tasks, quotes, tables, code). Pictures travel inside the message. Any other file goes to your OneDrive (Microsoft Teams Chat Files), shared read-only with that chat's people, as Teams does; that needs Files.ReadWrite (delegated), asked for the first time you attach a file. The chats you open are kept on this PC (LocalState\chats, encrypted for your Windows user, 30 days after you last open one), so switching shows them at once and Teams is asked only for changes; disconnecting Microsoft deletes them.

- **Relay**: the organisation's **Crew chat relay** ([`server/ChatRelay`](server/ChatRelay/README.md), a small self-hosted server, free beyond the machine it runs on). Crew subscribes to Graph's change notifications for your chats (`/users/{id}/chats/getAllMessages`, created, updated and deleted, without message text, renewed every two days or so); Graph posts them to the relay, and the relay passes each one only to your own Crews over a WebSocket. A notice is one read of that chat; connecting (and connecting again after a drop) is one read of the chat list and of the chats it shows changed. The address box is empty for the built-in relay (its address shows greyed); paste another relay's address to use that one instead. **Test** checks the relay answers and takes your Microsoft sign-in (asking in Microsoft's window if needed), then toasts the result. It starts with Crew; if the relay stays down, a toast says so once and the setting shows **Down**. Until your organisation has set the relay's scope up on Crew's app registration (or until you allow chat), Crew only asks Microsoft silently, shows **Relay not ready** beside Delivery, and tries again every hour or when Settings are saved; no window, no toast. The subscription's secret (Graph's clientState) is kept in Windows Credential Manager, and the subscription is deleted when you sign out or switch to Checking or Off. IT setup (a scope on Crew's app registration) and how to run the server are in [its README](server/ChatRelay/README.md).
- **Checking**: Crew checks the chat list every minute and the open chat every 15 s (`TeamsChatListSeconds`, `TeamsChatOpenSeconds`) while the chat view runs it. Microsoft's rules for the Teams APIs discourage checking again and again, so it's for when there is no relay.
- **Off**: neither; chats are read when you open them.

With the relay chosen, the checker never runs.

## Local API

While Crew is running it serves its data as JSON at **`http://127.0.0.1:4792`**, so other programs on the same PC can use it.

- **No key, no login.** It listens on `127.0.0.1` / `localhost` only, so other machines can't reach it. Anything running on this PC can.
- **Writes: create issues, comment, move, assign/unassign.** Everything else returns what Crew already knows (the board, the activity feed, the action cards). `POST /api/issues` and `POST /api/issues/{key}/comments` act as the Jira user Crew logs in as. Nothing under `/api` can edit or delete; `/mcp` (Crew's tools for the agents it starts) can, and needs its key. It never returns the Jira token or the Relay key.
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
| GET | `/api/actions` | The last AI action cards |
| POST | `/api/actions` | Generate new action cards now (a few seconds to a minute) |
| GET | `/api/mentions?q=` | `@` suggestions: issue types (`@bug`, `@task`) and team handles (`@sam`) |
| POST | `/api/issues/draft` | Turn a note like `@bug @sam "…"` into a draft issue (AI-written), without creating it |
| POST | `/api/issues` | Create a Jira issue from a note (draft + create in one call) or from your own fields |
| GET | `/api/issues/{key}/insight` | AI summary, health and suggested actions for one issue, plus the statuses it can move to |
| POST | `/api/issues/{key}/transition` | Move the issue: `{"transition": "Done"}` (a transition name or target status) |
| POST | `/api/issues/{key}/assign` | Assign: `{"assignee": "@tom"}` |
| POST | `/api/issues/{key}/unassign` | Remove the assignee |
| GET | `/api/unassigned` | Unassigned To Do issues, highest priority first |
| POST | `/api/actions/done` | Mark a card handled: `{"issueKey": "PROJ-24"}` or `{"person": "Fred"}` |
| POST | `/api/issues/{key}/comments` | Add a comment; `@name` of team members become real mentions (they get notified) |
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
| 201 | `POST /api/issues` created the issue |
| 404 | Unknown path, or `GET /api/actions` before any cards exist |
| 405 | Wrong method for the path |
| 409 | `POST /api/refresh` before Crew is connected to Jira |
| 502 | `POST /api/refresh` ran but Jira failed; see `error` |
| 400 | Also: an issue note Crew can't read (unknown `@person`, no description), or Jira refused the issue (its field errors are in `error`) |
| 503 | `POST /api/actions` could not get cards from any model; see `error` |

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

`GET /api/actions` and `POST /api/actions`
```json
{
  "headline": "Four issues are stale for over a month; PROJ-24 and PROJ-469 most urgent.",
  "cards": [
    {
      "issueKey": "PROJ-24",              // null when the card is about a person, not an issue
      "person": "sam.astor",
      "issue": "In Progress for 69.6 days, last update 69.3 days ago, with no description.",
      "action": "Ask Sam what remains and to add a description and acceptance criteria.",
      "comment": "@Sam this has been in progress about 70 days with no description. What is left?",  // or null
      "priority": "high",                     // high | medium | low, cards sorted by it
      "url": "https://example.atlassian.net/browse/PROJ-24"
    }
  ],
  "provider": "opencode",
  "model": "opencode/beam-free",
  "at": "2026-11-30T18:52:00+00:00"
}
```
Cards are AI-written from real Jira data. Crew drops any card whose issue key isn't on the board.

`GET /api/mentions?q=sa`
```json
[{ "handle": "@sam", "label": "@sam · sam.astor", "kind": "person" }]
```
`q` is the text after `@` (empty = everything). Types come first: `@bug`, `@task`.

`POST /api/issues/draft` with `{"text": "@bug @sam \"quiz timer keeps running after submit\""}`
```json
{
  "project": "PROJ",
  "type": "bug",
  "assignee": { "accountId": "acc-0000:201c…", "name": "sam.astor" },
  "summary": "Quiz timer keeps running after submitting, students see negative time",
  "description": "The quiz timer keeps running after submitting.\nActual: students see negative time.",
  "note": "quiz timer keeps running after submit",
  "draftedBy": "opencode/opencode/beam-free"     // null when the AI was unavailable (your text is used as is)
}
```

`POST /api/issues` takes either:
- `{"text": "@bug @sam \"…\""}`: draft with AI and create in one call, or
- your own fields (for example an edited draft): `{"type": "bug", "assignee": "@sam", "summary": "…", "description": "…", "project": "PROJ", "parent": "PROJ-12"}`. `assignee` is an `@handle` or an accountId and may be left out; `project` defaults to the first project in Settings; `parent` (the issue it belongs to) may be left out, and works with `text` too.

It returns `201`:
```json
{ "key": "PROJ-1234", "url": "https://example.atlassian.net/browse/PROJ-1234", "draft": { "...": "the fields used" } }
```

`POST /api/issues/PROJ-24/comments` with `{"text": "@sam what is left on this one?"}` returns `201`:
```json
{ "issueKey": "PROJ-24", "id": "10500", "url": "https://example.atlassian.net/browse/PROJ-24?focusedCommentId=10500",
  "mentioned": [{ "accountId": "acc-0000:201c…", "name": "sam.astor" }] }
```
`@sam`, `@Sam` and `@sam.astor` all mention the same person. An `@word` that isn't on the team stays plain text.

**Note syntax**: `@bug` or `@task` (default task), one `@person` (optional), and the description in quotes. Without quotes, the words left after the `@`s are the description. `add @bug to @sam "…"` works too.

`POST /api/refresh`
```json
{ "ok": true, "error": null, "authError": false, "at": "2026-11-30T22:40:01+00:00", "newEvents": 2, "inProgress": 14 }
```

### Examples

PowerShell
```powershell
Invoke-RestMethod http://127.0.0.1:4792/api/in-progress | ForEach-Object { "$($_.name): $($_.task.key) $($_.task.summary)" }
Invoke-RestMethod "http://127.0.0.1:4792/api/events?member=Mona&limit=10"
Invoke-RestMethod -Method Post http://127.0.0.1:4792/api/actions
Invoke-RestMethod -Method Post http://127.0.0.1:4792/api/issues -ContentType application/json -Body (@{ text = '@bug @sam "export button does nothing"' } | ConvertTo-Json)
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
dotnet test tests\Crew.Core.Tests                       # all logic: Jira, polling, events, state, AI actions, issues, API
dotnet build src\Crew.App -p:Platform=x64               # the WinUI app
$env:RELAY_KEY = '<key>'; dotnet test tests\Crew.Core.Tests --filter live=1   # live Relay check
```

`build\make-assets.ps1` redraws the icons and logos.

### Layout

- `src/Crew.Core` — plain .NET 8, no Windows APIs: settings, Jira client, SQLite state, change detection and toast text, poller, Relay client, action cards, quick issues, board and widget data, local API.
- `src/Crew.App` — packaged WinUI 3 shell: tray, poll loop, toasts, main and settings windows (built in C#), the Widgets board provider (COM), Credential Locker.
- `tests/Crew.Core.Tests` — xUnit.
