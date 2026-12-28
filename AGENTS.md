# Crew: instructions for coding agents

This file covers two different jobs. Do only the one you were given.

- **Working on the code** (a feature, a fix, a review, a task from Jira, Relay or the Jira watcher): read
  [Working on Crew](#working-on-crew-instructions-for-collaborators-and-their-agents) and skip the install section.
  **Don't install, package or start Crew:** no `package.ps1`, no certificate, no Relay route, no `Add-AppxPackage`.
  `dotnet build` and the tests are enough to check your work. Installing is the user's call: they ask for it ("reload",
  "ship").
- **Installing Crew on this PC:** only when the user asks for exactly that, in their own words. Follow
  [Installing Crew](#installing-crew-only-when-the-user-asks).

**Never install Crew inside a sandbox**, container, cloud session, CI job or another tool's task (a Relay task, the Jira
watcher, a widget build). Crew is a Windows desktop app installed for the user on their own PC: its certificate needs
their admin terminal, its Relay key and Jira token are theirs to type. If you are in a sandbox and the task seems to need
an install, stop and say so instead.

# Installing Crew (only when the user asks)

**Goal:** get Crew built, installed and running on this Windows PC, connected to Relay, then hand the user the first-run settings. Do the steps in order and check each one before moving on. Stop and report if a check fails.

## Rules

- **Secrets stay with the user.** Never print, log, or write to files the Jira API token or the Relay key. The user types them into Crew's Settings.
- **Ask before admin or large installs.** Trusting the certificate needs an admin PowerShell: give the user the command, don't elevate yourself. Ask before installing the MSVC build tools (large).
- **Don't edit code to make an install pass.** Report the error instead.

## Steps

1. **Relay (required, first).**
   Check: `& "$env:LOCALAPPDATA\Relay\bin\relay.cmd" --version` prints a version and its runtime (rust or node).
   If missing: `irm https://raw.githubusercontent.com/arafeh94/relay/main/install.ps1 | iex` (it picks the runtime:
   Node.js when Windows Smart App Control is on, Rust otherwise; if Windows still blocks it, stop and tell the user),
   then follow the Relay README section **"Installing with a coding agent"** until `relay.cmd key list` works and at
   least one provider passes `relay.cmd test <name>`. Don't clone or build Relay unless the user asks.

2. **Prerequisites.** All must pass:
   - `dotnet --list-sdks` shows `8.x`
   - `dotnet --list-runtimes` shows `Microsoft.WindowsDesktop.App 8.x`
   - `Get-AppxPackage Microsoft.WindowsAppRuntime.1.8` returns a package
   - `claude --version` prints a version (Claude Code CLI: Crew's coding agent, required)

   Install what's missing: `winget install Microsoft.DotNet.SDK.8`, `winget install Microsoft.DotNet.DesktopRuntime.8`, `winget install Microsoft.WindowsAppRuntime.1.8`, and Claude Code with `irm https://claude.ai/install.ps1 | iex` (then open a new PowerShell: it installs to `%USERPROFILE%\.local\bin`).
   If `claude auth status` says it isn't signed in, ask the user to run `claude auth login` in **their own** terminal (their Anthropic account, in the browser) and wait for them to confirm.

3. **Clone and test.**
   ```powershell
   git clone https://github.com/arafeh94/Crew.git
   cd Crew
   dotnet test tests\Crew.Core.Tests
   ```
   Check: all tests pass.

4. **Signing certificate.**
   ```powershell
   powershell -ExecutionPolicy Bypass -File build\make-cert.ps1
   ```
   It prints an `Import-Certificate …` command. Ask the user to run it in an **admin** PowerShell and wait for them to confirm.

5. **Relay route (optional).** Crew's own setup makes its Relay key and picks the models. Only for a fallback route after them, ask the user to run this in **their own** terminal (it prints a key once):
   ```powershell
   powershell -ExecutionPolicy Bypass -File build\relay-route.ps1
   ```

6. **Build and install.**
   ```powershell
   powershell -ExecutionPolicy Bypass -File build\package.ps1 -Install
   ```
   Check: it ends with `Installed.`

7. **Start and verify.**
   ```powershell
   Start-Process "shell:AppsFolder\$((Get-AppxPackage Crew).PackageFamilyName)!App"
   Invoke-RestMethod http://127.0.0.1:4792/api/health
   ```
   Check: the health call answers. Status `not-configured` is expected at this point.

8. **Hand over to the user.** Crew opens its setup. Tell them to:
   - **Relay:** press **Setup**, and wait for the AI it found.
   - **Jira:** enter their Atlassian email and API token (id.atlassian.com → Security → **Create API token**, not "with scopes") → **Test**.
   - **Team:** **Load team** → tick people → check the "in progress" status names.
   - **Finish.** `/api/health` then reports `ok` after the next poll.

## If something fails

- Build or test errors: report the first error line.
- Crew won't start or misbehaves: read `crew.log` in `%LOCALAPPDATA%\Packages\Crew_<id>\LocalState` and report it.
- Update later: Crew's **Update** button (its notification, or Settings → General) runs `build\update.ps1`. By hand: `git pull`, then step 6 again.

# Working on Crew: instructions for collaborators and their agents

Crew is a WinUI 3 / .NET 8 app: `src/Crew.App` is the UI, `src/Crew.Core` the logic (Jira, git, AI, reports), tested in
`tests/Crew.Core.Tests`.

## Dev loop

- **Build:** `dotnet build src\Crew.App\Crew.App.csproj -c Debug -p:Platform=x64`. That checks a change; it installs
  nothing.
- **Install and run, only when the user asks** ("reload", "ship"), on their PC, never in a sandbox:
  `powershell -ExecutionPolicy Bypass -File build\package.ps1 -Install`, then start Crew (step 7 above) and check
  `/api/health`.
- **Open an issue without clicking:** `POST http://127.0.0.1:4792/api/open` with `{"key":"PROJ-123"}`.
- **Log:** `crew.log` in `%LOCALAPPDATA%\Packages\Crew_<id>\LocalState`.
- **Tests:** `dotnet test tests\Crew.Core.Tests` passes before every commit. A change to Crew.Core logic comes with a test.
  Gallery widgets keep their logic in plain .js files tested with `node --test tests/widgets/*.test.js`.
  The Teams chat relay server (`server/ChatRelay`, its own deployable, sharing `ChatRelayWire.cs` with Crew) has
  `dotnet test server\ChatRelay.Tests`: run it too after changing either. The relay server deploys from a pinned,
  reviewed commit or tag (published on a trusted machine and copied over), never from a working branch.
- **Widget versions:** a change to a gallery widget's files bumps the `version` in its `meta.json` (1.0 → 1.1; 2.0
  for a big change). Each widget shows it beside its name, and the gallery card shows it. When Crew starts, an
  installed widget nobody changed takes the new gallery files by itself; one with edits shows **Update** on its card.
- **Widget icons:** every widget has its own `icon.svg` (24 × 24, line art, one colour) beside `meta.json`, drawn for it;
  the rules are "The icon" in `WidgetPrompt.Reference()`, which the widget builder follows too. `WidgetDrawing` reads it,
  `WidgetIcon` draws it everywhere in the app. `meta.json`'s glyph is only the fallback.
- **Games' assets are not in git.** The pictures, models and fonts of Greenhollow, Lanternfall, Tidekeep and Maskbreaker
  (`src/Crew.App/WidgetGallery/<game>/assets/`) are one zip per game on the owner's server, ocivm0; the game's
  `meta.json` names it (`assets`: address, sha256, size), and Crew downloads it when the game is installed. They are
  git-ignored and never packaged with Crew. On a fresh clone, run `python build/widget-assets.py pull` to get them (the
  tests that need them are skipped until then). After changing a game's assets: bump its `version`, run `python
  build/widget-assets.py pack <game>`, then `push <game>` (needs ssh access to the server, so the owner does it), and
  commit `meta.json`. Push before the commit reaches `main`, or installing the game fails. A pack on the server never
  changes and is never deleted while an installed Crew may still ask for it: other assets make a new name. The address
  is public, so nothing private goes into `assets/`. Licence and credit texts stay in git too, beside the game's code.
  Another widget's files belong in git as before; one with large assets can use the same way (an `assets/` folder, then
  `pack`).
- **File handlers:** the Git tab's Files opens files with viewers (Markdown, PDF, Word, images …) and colours code
  with language packs, both from the Marketplace. Each is a folder in `src/Crew.App/HandlerGallery/<slug>/`: `meta.json`
  (name, version, `type` viewer or language, the extensions and file names it takes) with `index.html` for a viewer
  (it talks to the page through `_shared/crew-handler.js`) or `language.json` (a Monarch grammar) for a language.
  A text viewer's `meta.json` can name an `"editor"`: a page of its own folder (`"editor.html"`, or `"index.html"`
  when one page does both) that edits the format. Files then offers **Preview · Code · Editor**; the page learns its
  view from `CrewHandler.view` and sends the file's whole new text with `CrewHandler.edit(text)`, which goes into the
  same document Code edits (unsaved until saved, Code's Undo takes it back; nothing when `CrewHandler.readOnly`). The
  `.env` table is the first. A language pack's `language.json` always has `configuration.comments` (Ctrl+/).
  A viewer writes back only through `_shared/crew-handler.js` and only when `CrewHandler.canWrite`:
  `saveBytes(bytes)` replaces its own file (atomically; FigCraft's comments), `writeSidecar(suffix, text)` writes
  `<file><suffix>` beside it (a .fig's `.comments.json`), `saveAs(name, bytes)` saves where the user picks, `ask(text)`
  fills the Git tab's Ask AI box (never sends) and `timing(text)` logs a `timing:` line.
  A viewer with `"component": true` (React component, `.tsx` / `.jsx`) draws the file through the project's own Vite:
  `component/server.mjs`, one process per project (`PreviewServers`), stopped by closing its stdin. Claude writes each
  component's example once (`PreviewPrompt`), kept in LocalState\previews and never in the repository.
  Their logic is tested with `node --test tests/handlers`; a change bumps the `version`, as for widgets.
- **Diff view:** the Diff tab's lines are a web page, Monaco's diff editor in a WebView2 (`src/Crew.App/DiffView`,
  driven by `MonacoDiffView`). After changing `DiffView/src/main.js`, run `npm ci` then `npm run build` in
  `DiffView/src` and commit `DiffView/dist` (Crew ships the bundle, not `node_modules`).
  Ctrl+click in Rust is worked out in Crew.Core (`CodeLookup.Rust.cs`, `RustCode.cs`, `RustScope.cs`), without
  rust-analyzer; the other languages' in the page and `CodeLookup.cs`.

## UI rules

- **Load a design skill before changing the UI**, however small the change: `ui-ux-pro-max`
  (`npx skills add nextlevelbuilder/ui-ux-pro-max-skill@ui-ux-pro-max`), through the project skill
  [`.claude/skills/crew-ui/SKILL.md`](.claude/skills/crew-ui/SKILL.md). Crew's look and these rules win wherever they
  differ.
- **Messages are toasts** (`WindowHelpers.Toast`, `error: true` for failures), never a status line left on the page.
- **One palette.** Every colour comes from the theme chosen in Settings: `Theme.Current.*`, `Theme.B(...)`,
  `Theme.Soft(...)`. No hard-coded hex, and no WinUI text-colour resources such as `TextFillColorPrimaryBrush` (in a
  tab they came out grey, as if disabled). The exceptions: the diff view's code colours (`Syntax.cs`, dark and
  `Syntax.Light`), the languages' own marks on file icons (`FileIcons.Mark`: Python's snakes, the TS square, React's
  atom…) and the logo's colours (`BuildingAnimation.Logo`). A colour that isn't the UI's (a picture's own pixels) ends
  its line with `// not a theme colour: <why>`. `ThemeColoursTests` checks this.
- **Short buttons** through `CrewButton` (one or two words). No status text left behind after a click.
- **Hints on a long hover, never on the page.** An icon-only button shows its name when the pointer rests on it
  (`IconButton` does it, following the name when it changes); a block or button whose label doesn't say enough gets a
  few words through `WindowHelpers.Hint`. One look (the card colour, a border); no hint that repeats a visible label.
- **One issue, every view linked: `AppHost.Issues` (`IssueHub`).** The board's row, the issue's tab and Home's side
  panel show the same issue. An edit Jira accepted publishes an `IssuePatch` with the fields it changed (no Jira read
  after it); a read from Jira publishes `IssuePatch.Of(copy)`. Each view changes only those elements in place
  (`MainWindow.UpdateRow`, `IssuePage.ShowInPlace`). Jira is asked only what changed: the board's check
  (`BoardRefresh`: keys updated since the last look, then only those) while Home is in front, the issue on screen every
  5 s ("changed?", then a read only if so), the poll keeping the in-progress board from the issues it read anyway.
  Don't add a per-view refresh, a read after an edit, or a redraw of a card for one field.
- **Never redraw a whole list for a small change.** Build one element per item, keyed by its id, the first time it
  shows, and keep it. A filter or tab switch re-arranges the kept elements; a state change (read, status, count)
  changes that one element in place; a new item builds only its own element. No `Render()` that clears a panel and
  builds every card again: creating WinUI elements is the slow part, and it made the Inbox's tabs lag. Log a
  `timing:` line for heavy draws so slowness shows in `crew.log`. See `InboxPage` (`_rows`, `SetNew`).
- **Skeletons** (`Bone`, `SkeletonLines`) while something loads, not spinners or "Loading…". One exception: web
  content (widgets, Discord) shows `BuildingAnimation` on the page colour while it loads, because the browser paints
  white until the page draws and a skeleton doesn't hide that.
- **Issues open in Crew**, in a tab (`App.OpenIssue`), never in the browser.

## Shared components

**Two controls that do the same job are one shared component: same look, same options, same behaviour, everywhere.**
Before building or changing a control, find every other place that does the same thing. If they are separate code,
making them one shared component is part of the change. Never add a second version of something Crew already has,
and never change one copy without the others: a duplicate is a bug. Changing the shared one changes all of them:

- people: `PeoplePicker` (`Multiple` for several people and groups)
- a status inside a grey line of text: `ShowStatusLine` (the status in its own colour)
- a view's other filters (priority, due date, epic, last update): `ViewFilterChips`
- statuses, issue types and phases: `GridPicker` with icons from `Glyphs`
- long lists (AI models, anything with many choices): `SearchPicker`, a dropdown with a search box. Never an
  AutoSuggestBox.
- clickable cards: `Pressable`; panels: `Card`; a row of tabs: `SectionTabs` (jump to the sections of a scrolling
  column; built on `Segments`, the shared row of tabs)
- merging a pull request: `MergeDialog` (with its `RepoChip`, `BranchPill` and `ReviewPill`)
- pasted text in a box that posts to Jira: `PasteText` (a paste over 200 characters can become a file)
- asking for a name where no row exists yet (New branch, New file, New folder, Pull Requests' Save view): `NameBox`
- renaming something shown in a list or tree (the Git tab's Files, Pull Requests' saved filters): `InlineRename`, the
  name turned into a box in its row (`FileTreeView.Rename` in trees)
- files as folders that fold (a commit's files, Ask AI's changes, the Git tab's Files): `FileTreeView` with
  `ChangedFileRow`
- folding long text with Show more / Show less (Ask AI's questions, an issue's description, Home's deadlines):
  `ShowMore`
- confirming an action started in a popup, flyout or row (Drop, Rollback, Delete): `InlineConfirm` (`InPlaceAsync` in
  the row itself, `AtAsync` a light flyout at the row when it came from a menu); never a dialog. A page's own button
  may keep `ConfirmAsync`. A menu item that loses work is `Danger(...)`; a button, `CrewButton(..., danger: true)`.
- a Microsoft feature's first use, or why it can't work (Connect / Settings / Retry): `ConnectCard`
- Join for a Teams meeting (chats and calendar): `ChatSession.JoinButton` / `PaintJoin` (green while live, accent
  when soon)
- a meeting's details (the calendar's dropdown row and tab): `MeetingDetails`
- a title-bar button's mark: `TitleBarPanelButton.SetBadge` (a count) / `SetMark` (a dot with words)
- a picked row in a list: `WindowHelpers.PickedMark` (tint and bar, a layer under the row's content)
- a small square icon button in a strip or a form's row (Browse, list tools): `WindowHelpers.ToolButton`
- a menu's item: `WindowHelpers.MenuItem` (keys or a note on its right; `Danger(...)` for one that loses work)
- a short fixed choice (2–5 options: engine, SSL, environment): `SettingsKit.Segmented`, with `hint` for an option
  whose label doesn't say enough
- choices still being looked for in a `SearchPicker`: `Loading(true, group)` shows a skeleton row where they'll appear
- Windows notifications: one path, `Toasts`. Add a `Show…` method there and an argument handled in `Toasts.Handle`;
  passing ones (not kept in the Inbox) go through `ShowPassing`, which drops them while you're away. "Crew in front" is
  `WindowHelpers.CrewInFront`. Never call `AppNotificationManager` anywhere else.
- what runs code (a run configuration's Python or node runner, Project settings' defaults): `InterpreterPicker`
- a project's colour (Settings → Projects, Project settings): `ProjectColorPicker`
- a page of Crew's browser: `BrowserPage`, registered in `BrowserPages` and shown by an `IBrowserHost` (the Browser
  tabs, or the Git tab's file tabs for a project's run); agents reach every page by its id (t1…) through the `browser`
  tool.

Before adding a control, look for the shared one. When changing a picker, find the other places that choose the same
thing and change them too.

## WinUI traps we hit

- A repeating `LinearGradientBrush` (stripes) dims the whole page while it's on screen. Use solid brushes.
- `Text("")` leaves an empty Run, which still takes a line: clear `Inlines` before adding your own.
- A `Run` with `Foreground = null` draws nothing: leave Foreground unset for the default colour.
- `ScrollViewer.MinZoomFactor` below 0.1 crashes.
- A `TabViewItem` keeps showing the content it had when it was selected: setting its `Content` later doesn't show.
  Give the tab a fixed holder (`Grid`) and change the holder's children.
- A popup that shouldn't take focus (so typing carries on): show it with `FlyoutShowMode.Transient`.
- A text box inside a list whose parent has a `PreviewKeyDown` (the Files tree's keys, the Git page's Ctrl+N) gets
  every key there first: skip keys whose `OriginalSource` is a `TextBox`.
- A flyout closes when the element it's shown at leaves the tree. A redraw of the card it's anchored to (a reload after a change, the 10 s Jira check) closes it after every pick: hold the redraw while it's open and run it when it closes (`IssuePage` `_redrawWhenClosed`).
- `PointerEntered` / `PointerExited` bubble up from the controls inside an element: moving between a row's buttons
  "leaves" the row, so anything it shows or tints on hover flashes. Use `WindowHelpers.Hover` (or `Pressable`).
- Hover flashing pale grey: that's WinUI's background fade (a `BrushTransition`). It runs from `Transparent`, which is
  white at alpha 0, so a fade from a transparent button to its hover colour passes through a light grey. Crew drops
  the fade in `WindowHelpers.Paint` (`NoHoverFade`, at Loaded and at first layout, since a button loaded while hidden
  has no template at Loaded). So style every button through `Paint` / `Style` / `CrewButton`, never by setting
  `Button*` resources or `Background` by hand, and if a new control fades on hover, drop its transition the same way.
- To see a flicker you can't reproduce, record the window (`CopyFromScreen` in a loop, ~5 frames a second), diff
  consecutive frames to find the area that changes, and read its pixel colours: guessing at the cause from the code
  missed this one twice.

## File encoding

Source files are UTF-8 and hold icon glyphs (Segoe Fluent private-use characters) and "·", "→", "…". Edit them with an
editor or a script that reads and writes UTF-8. **Never rewrite them with Windows PowerShell `Get-Content` /
`Set-Content`:** it reads them as ANSI and every icon turns into boxes, while the build still passes.

## Real systems

- Crew works on the real Jira: a click while testing posts a real comment, moves a real issue or assigns a real
  person. Use a test issue.
- Git: Crew reads the configured repos and only ever runs `fetch` (plus merges the user starts in the UI). Don't add
  anything that changes someone's repo without their click. One exception, by decision: the Git tab's Ask AI makes
  commits from a click in a thread, never a push. In Auto, Ask AI works in the checkout: it edits files and runs
  commands (install, build, tests) and leaves its changes uncommitted; it commits only when asked, and never pushes,
  resets or cleans. A click in the thread can also commit a revert of
  dropped hunks (Review), the merge commit Resolve made in its own worktree (Finish), or one revert of the later
  changes (Go back). Read only, and models without an auto mode, change nothing. Rollback (the changes' menu,
  Ctrl+Alt+Z) restores files to HEAD only after its confirm; it keeps them first in `LocalState\rollback` (two weeks)
  and the toast's Undo brings them back.
- The design viewers (FigCraft, Figma) change a file only when someone comments: FigCraft's `document.json` comments,
  or a .fig's `<name>.fig.comments.json` beside it. The design itself is never changed there (Ask AI does that).
- The FigCraft viewer's **Play** runs a design's prototype: `_shared/design/design-play.js` has the rules (links,
  variables, component states, smart animate; tested in node), `design-player.js` shows them. It draws a changed copy
  of the model and never writes the file. Not played: video actions, controller buttons, scrolling inside a frame.
- Agents don't drive the mouse or keyboard on someone's PC to test the UI: clicks land in whatever window is in front.
  Ask the person to look, or use `/api/open` and the log.

## Task descriptions: Crew blocks

Task descriptions: write normal text. For structure, use Crew blocks:

```
:::crew <type> key="value"
...lines...
:::
```

Types: parts, steps, checklist, callout(tone=info|warn|decision|risk), scope, files(repo:path — note),
api(METHOD /path — note), repro(env=...), compare(left=,right=), links(KEY — relation). Close every block with `:::`
on its own line. Never nest. Use a block only when it fits. The parser is `Crew.Core.Issues.DescriptionBlocks`; the AI
prompts take their syntax from `DescriptionBlocks.PromptGuide`, which a test parses, so change both together.

## Local API: open on purpose

Crew's local API (`http://127.0.0.1:4792`, `src/Crew.Core/Api`) has no login, key, Origin or Content-Type check, and
no limits. That is a decision, not a bug: Crew is a per-user app on the user's own PC, and the API listens only on
127.0.0.1/localhost, for that user's own tools (the browser extension, scripts, agents). **Don't add authentication,
origin or content-type checks, or rate and size limits to it, and don't report their absence as a bug.**

## Contributing: ship pull requests only

- **Collaborators ship pull requests only, against `main`.** They never push to `main` and never merge their own pull
  request: the owner (arafeh94) reviews and merges. Asked to "ship", a collaborator's agent opens a pull request and
  stops there.
- Only the owner ships straight to `main`.
- The steps are in the project skill [`.claude/skills/ship-pr/SKILL.md`](.claude/skills/ship-pr/SKILL.md): branch from
  the latest `main`, tests and build pass, commit, push the branch, `gh pr create`, give the link.
- One topic per pull request. Say what changed, why, and how you checked it.
- Agents end commit messages with their `Co-Authored-By:` line.

More detail: [README.md](README.md).
