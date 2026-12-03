# Agent widgets: design

Date: 2026-12-02. Status: design approved in conversation, plan not yet written.

## Intent

Let a Crew user build their own small apps ("widgets") inside Crew by describing them in a sentence. A Relay agent
writes the widget; Crew shows it as a pinned tab, feeds it live context (clock, Jira, focus, notifications) and events,
and lets it act through the user's own Jira token. Users rarely get what they want in one go, so building is a
conversation: describe, look, refine, save, and edit again later.

## Goals

- A **+** button at the end of the tab strip opens a builder tab: the animated Crew logo, "Agent Building", an input
  box, and the hint "Build any app widget with your agents".
- A Relay agent builds the widget from the request; the user refines it in rounds until they press **Save**.
- Saved widgets are pinned tabs that survive restarts, can be edited by asking, and can be uninstalled with a trash
  button.
- Widgets get a runtime context and live events from Crew, and can call Jira and Relay as the user.
- Widgets are always awake: they run from Crew's start, also while their tab is hidden or the window is minimized.
- No white flash while any web content loads: the same goes for the existing Discord tab.

## Non-goals

- Sharing widgets between users or PCs, a widget gallery or store.
- A permission system. A widget can do whatever the user's Jira token allows, the same as Crew itself.
- Native (XAML/C#) widgets, or widgets on the Windows Widgets board.
- Widgets in Crew's compact widget mode window.

## Anti-goals (a failure even if it works)

- A broken or slow widget that freezes or crashes Crew.
- A white browser flash when a widget or Discord opens.
- The user losing a saved widget because an edit round went wrong.

## Approaches considered

1. **HTML widgets in WebView2 with a `crew` bridge (chosen).** The agent writes HTML/JS/CSS in the widget's own
   folder; the tab shows it in a WebView2; Crew injects a `crew` object for context, events and actions. Agents are
   strongest at HTML, a bad widget only breaks its own tab, and WebView2 already ships with Crew (the Discord tab).
   Trade-off: widgets look close to Crew rather than identical (no `PeoplePicker` etc.); passing the theme as CSS
   variables closes most of the gap.
2. **HTML widgets calling Crew's local API (127.0.0.1:4792) directly.** Thinner bridge, but the API has no clock,
   focus or event push, and the Jira token would be reachable over HTTP by any local program. Dropped.
3. **C# plugins compiled at runtime and loaded into Crew.** Fully native, but slow and fragile for an agent to build,
   a bad plugin can take Crew down, and clean uninstall is hard. Dropped.

## User experience

### Tab strip

- TabView's own add button (`IsAddTabButtonVisible`, off today in `MainWindow`) is turned on: **+** at the end of the
  tabs. Clicking it opens a new builder tab each time.
- Saved widgets sit right after Home, in the order they were saved, before issue and other tabs. Like Home they have
  no close button. Their tab shows the widget's name and icon (chosen by the agent, see `widget.json`). *(My call: the
  order and placement.)*

### Builder tab (new widget)

Centered on the page colour:

```
        ╭────────╮
        │   ┌──  │   ← Crew logo, corners light up in turn, looping
        │  ┌──   │
        │ ┌──    │
        ╰────────╯
      Agent Building          ← melts in (LiquidMorphText)
  ┌──────────────────────────────────┐
  │                                  │   ← input box
  └──────────────────────────────────┘
  Build any app widget with your agents   ← hint
```

- **The animation ("marching corners").** Drawn from the Crew logo (`Assets/Square44x44Logo.targetsize-256.png`: a
  rounded tile with an orange→blue gradient and three white corner marks stacked diagonally, faint to solid). The
  three corners light up one after another, faint to solid, towards the top right, on a loop; the gradient slowly
  turns behind them. "Agent Building" appears with the existing `LiquidMorphText` melt. With Windows animations off,
  it shows still.
- Enter sends the request. The input and hint go; the animation stays while the agent works.
- When the first round finishes, the widget appears and the tab switches to **edit mode** (below).
- If the round fails, the error shows under the input box and the input comes back with the request in it.

### Edit mode (first build and every later edit)

The widget fills the whole tab page, edge to edge. The controls float over it:

```
┌ Crew │ PROJ-12 │ ▣ Standup timer │ + ─────────────────────────┐
│ ┌──────────────────────────────────────┐ Undo Cancel   [💾][🗑] │
│ │ make the clock bigger…               │                       │
│ └──────────────────────────────────────┘                       │
│                                                                │
│                     (the widget, live, full page)              │
└────────────────────────────────────────────────────────────────┘
```

- Each request is one agent round. While it runs, the builder animation (without input or hint) plays over the widget;
  when it ends, the widget reloads with the new files.
- **Undo** steps back one round (files go back to the copy before it).
- **Cancel** drops every round since the last Save. For a never-saved widget, Cancel closes the tab and deletes it.
- **Save** is the save icon in the top-right corner, in the spot where the edit icon sits when the editor is closed
  (decided). It keeps the current files, hides the editor, pins the tab, and turns back into the edit icon.
- The trash icon stays next to it while editing. *(My call.)*
- Never-saved widgets are not pinned: closing their tab or quitting Crew deletes them. Quitting mid-edit on a saved
  widget keeps the last saved version. *(My call.)*

### Saved widget

- Full page, with two icon buttons floating at its top right, side by side: edit (pencil), then trash (decided).
  Edit opens the AI editor over the widget, and the edit icon becomes the save icon.

```
┌────────────────────────────────────────────────── [✎][🗑] ┐
│                (the widget, live, full page)              │
└───────────────────────────────────────────────────────────┘
```

- Trash asks "Uninstall <name>?" and on yes stops the widget, closes the tab and deletes its folder and storage.
  *(My call: the confirm.)*
- Icon buttons through `WindowHelpers.IconButton` (Segoe Fluent glyphs from `Glyphs`); Undo and Cancel through
  `CrewButton`. No hover hints, colours from `Theme`, per `AGENTS.md`.

### Loading (widgets and Discord)

- No skeleton here: the tab shows the builder animation (logo and words, no input or hint) on `CrewPageBackground`
  until the content has drawn. **This is a deliberate exception** to `AGENTS.md`'s "skeletons, not spinners" rule;
  record it there so it isn't "fixed" back.
- The WebView2's `DefaultBackgroundColor` is set to the page colour before it initializes, never white.
- Widgets: the animation hides when the widget calls `crew.ready()`, or 5 s after navigation completes, whichever is
  first. *(My call: the 5 s.)*
- Discord (`DiscordPage`): the animation replaces the skeleton, its overlay gets the page background, and it hides on
  the first `NavigationCompleted` plus a short delay for Discord to draw. *(Builder may pick a better "drawn" signal.)*

## How it works

### Storage

One folder per widget under `LocalState\Widgets\<id>\` (`<id>`: short random, lowercase):

```
Widgets\<id>\
  widget.json        name, icon (Segoe Fluent glyph), created, saved version, relay task/session id
  WIDGET.md          the bridge reference, written by Crew before each round (overwritten, not the agent's)
  current\           the files the tab shows: index.html + whatever it needs
  versions\0001\…    a copy of current\ after each round
```

- Save records the version number in `widget.json`. Cancel copies that version back into `current\`; Undo copies the
  previous round's.
- Old round copies beyond the saved version are deleted on Save. *(My call.)*
- On start, Crew loads every widget whose `widget.json` has a saved version; folders with none are leftovers from a
  crash and are deleted.

### Building with Relay

- Crew calls Relay's MCP `run_task` (it only uses `ask` today) with:
  - `cwd`: the widget's `current\` folder; `mode`: `allow`; `notify`: false.
  - `prompt`: the user's request plus a fixed preamble: build a single-page widget, entry `index.html`, read
    `../WIDGET.md` for the `crew` API, use `crew` (not direct HTTP) for Jira and Relay, no build step, write
    `widget.json`'s name and icon.
  - provider or route: a new setting (below).
- Edits use `continue_task` on the same task so the agent keeps the conversation. If Relay no longer has that session
  (restart, expiry), Crew starts a new `run_task` with the request and "edit the widget in this folder".
- While a round runs, Crew polls `task_status`; the result or the error ends the round. *(Optional for the builder:
  show the last `task_log` line under the animation.)*
- **New setting:** Settings → AI analysis gains **Widget builder**, a `SearchPicker` of Relay routes and providers that
  can run tasks. Default: Relay's default route. *(My call: where it lives.)*

### Hosting

- One shared `CoreWebView2Environment` for all widgets, in its own profile folder (`LocalState\WidgetsWebView`),
  separate from Discord's.
- Each widget's `current\` is mapped with `SetVirtualHostNameToFolderMapping` to `https://<id>.widget.crew/`, so each
  widget is its own origin: its own `localStorage`/IndexedDB, unreadable by other widgets. Uninstall clears that
  origin's data.
- Widgets may reach the internet directly (`fetch`, scripts, images from any site), with no allow-list (decided).
  Jira and Relay still go through `crew`, so the token and Relay key never reach the page.
- Navigation of the page itself outside the widget's origin opens in the user's browser (the widget can't wander
  off). Everything else is allowed so widgets can build anything (decided): popups (`window.open`, in a Crew-owned
  window), downloads (to the user's Downloads folder), mic, camera, notifications, clipboard.
- **Iframes to any site (decided: approach A).** Many sites send `X-Frame-Options` or CSP `frame-ancestors`, which
  makes browsers show a blank frame. For frames inside a widget, Crew fetches the document itself and returns it
  without those two (the rest of the CSP stays). The browser's cookies for that site go with the request and
  `Set-Cookie` answers go back into the widget profile, so sites signed in there stay signed in. Sites with strict
  sign-in checks may still refuse; accepted. Rejected alternative: a second native browser laid over the widget
  (`crew.embed`): every site works, but nothing (the edit bar included) can draw over it, and it must track the
  widget's scroll and resize.
- Always awake: every saved widget's WebView2 is created at Crew start, after the main window is shown, and never
  suspended. Tabs keep their pages alive the way `MainWindow.SyncPages` already does.
- Cost to expect: about 60–100 MB for the first widget, 20–40 MB per extra one.
- A widget whose renderer crashes (`ProcessFailed`) shows "This widget stopped" with **Reload** in its page; Crew
  carries on.

### The `crew` bridge

Injected with `AddScriptToExecuteOnDocumentCreatedAsync` before the widget's code; calls go over
`postMessage`/`WebMessageReceived` as JSON `{id, method, args}` → `{id, result | error}`. Crew documents all of this in
the `WIDGET.md` it writes into each widget folder.

**Context**: `crew.context()` returns a snapshot; the same shapes come with the events.

| Key | What |
|---|---|
| `user` | Jira account id and display name (`MyAccountId`, `MyDisplayName`), Jira site URL |
| `clock` | Teams time clock: `in` / `out` / `break`, since when, today's worked time (`TeamsClock`) |
| `workHours` | This month's worked hours (`WorkHours`) |
| `board` | The issues on Home as currently filtered, and the filter itself (member, status, type, mine, unassigned) |
| `focusedIssue` | The issue open in Home's side panel (`MainWindow._panel`), or null |
| `team` | Watched people (`Settings.Team`) and what each has in progress |
| `actions` | Current AI action cards (`/api/actions`) |
| `notifications` | Open notifications (`AppHost.Notifications()`) |
| `repos` | Configured project folders (`ProjectPaths`) |
| `theme` | Theme name and colours; also set as CSS variables (`--crew-page`, `--crew-text`, `--crew-accent`, …) on `:root` |
| `window` | Widget size, and window state: `normal` / `maximized` / `minimized` / `compact` |

**Events**: `crew.on(name, handler)`.

| Event | When |
|---|---|
| `clockIn`, `clockOut`, `break` | Teams clock state changes (`TeamsClock.Changed`) |
| `issueAssigned` | A new issue is assigned to the user (poll result) |
| `issueChanged` | A watched issue changed: status, assignee, fields (`AppHost.IssueChanged`, `Polled`) |
| `comment` | A comment on a watched issue; `mentionsMe` true when it replies to or @mentions the user |
| `notification` | A notification arrives (`NotificationsChanged`) |
| `focusChanged` | The side-panel issue changes or closes (null) |
| `boardChanged` | Board filter or its issues change |
| `actionsChanged` | New AI action cards (`BriefChanged`) |
| `issueCreated` | An issue was created from Crew |
| `polled` | A Jira poll finished |
| `themeChanged` | Theme changes (CSS variables update too) |
| `shown`, `hidden` | The widget's tab is selected or left ("widget entered / lost focus") |
| `window` | The widget is resized, or the window is minimized, maximized, restored, or enters/leaves compact mode |

The page also gets the browser's normal `resize`.

**Actions**

| Call | What |
|---|---|
| `crew.jira(method, path, body?)` | Any Jira Cloud REST call, as the user, through `JiraClient`'s auth. Returns status and JSON. |
| `crew.ask(prompt, options?)` | A one-shot Relay `ask` with Crew's key and AI chain. |
| `crew.openIssue(key)` | Opens the issue in a Crew tab (`App.OpenIssue`). |
| `crew.focusIssue(key)` | Shows the issue in Home's side panel. |
| `crew.clock("in" \| "out" \| "break")` | Teams clock (`TeamsClock`). |
| `crew.notify(title, text)` | A Crew toast, so always-awake widgets can alert. *(My call.)* |
| `crew.ready()` | The widget has drawn: hide the loading animation. |

No permission layer (decided): a widget can do anything the user's Jira token allows, and can reach the internet. The
token itself never reaches the page.

## Constraints

- WinUI 3 / .NET 8, Windows App SDK 1.8; Relay at `http://127.0.0.1:4791/mcp` with Crew's key.
- `AGENTS.md` UI rules: `Theme` colours only, `CrewButton`, shared pickers, UTF-8 files (never PowerShell
  `Get-Content`/`Set-Content`).
- `Crew.Core` changes come with tests (`tests/Crew.Core.Tests`). Good candidates: widget folder/version logic,
  `widget.json` parsing, bridge message routing, context snapshot shaping.
- Testing against real Jira: use a test issue; `crew.jira` posts for real.

## Addition: folders, storage and the widget gallery (decided 2026-12-02)

### Folders the widget asks for

The widget asks, not Crew's settings: a widget's own button calls `crew.pickFolder()`, which opens the Windows
folder picker. The folder belongs to that widget only.

| Call | What |
|---|---|
| `crew.pickFolder()` | Windows folder picker. Remembered for this widget (in `widget.json`), served at `https://<id>-f<n>.widget.crew/`. Returns `{id, name, path}`, or null if cancelled. |
| `crew.folders()` | The folders this widget was given: `[{id, name, path}]`. Survive restarts; never asked again. |
| `crew.listFiles(folderId, {extensions?})` | Every file under it: `[{path: "Lo-fi/01 Rain.mp3", folder: "Lo-fi", name, size, url}]` (`folder` "" for files at the top). |
| `crew.forgetFolder(folderId)` | Removes access. |

Only picked folders are reachable, only from the widget that picked them.

### Storage

`crew.storage.get(key)`, `.set(key, value)`, `.remove(key)`, `.keys()`: any JSON value, saved in
`Widgets\<id>\data.json`, outside `current\`, so agent rounds, Undo and Cancel never touch it. Uninstall deletes it.
`localStorage`/IndexedDB stay available too.

### Widget gallery

- Ready-made widgets live in the repo at `src/Crew.App/WidgetGallery/<slug>/` (`index.html`, `meta.json` with
  `name`, `icon`, `description`), packaged with the app.
- Settings gets a **Widget gallery** section: one card per gallery widget (icon, name, description, **Install**).
  Install copies it in as a saved, pinned widget (round 1, no agent session). Installing twice gives two copies.
- An installed gallery widget is an ordinary widget: edit by asking (a fresh agent session on its files, since it has
  none), uninstall with the trash. A newer Crew never changes widgets already installed.
- First set: **Music**, then **Jira Chat** (decided). Clock, Focus, Team pulse, Inbox stream and Web frame come later.

### Music (gallery widget)

- **+ Folder** (the widget's own button) adds a music folder; several allowed. Each subfolder is a group; files
  directly in a picked folder form the group "Loose". Formats: mp3, m4a, aac, flac, wav, ogg, opus.
- Group cards with **Play**; clicking a card lists its tracks; clicking a track plays it.
- Player bar: previous, play/pause, next, seek, shuffle, repeat (off / group / one), volume. Remembers last track,
  position and volume (`crew.storage`).
- Auto-pause on clock out (on by default) and on break (off by default), both switchable in the widget.
- Media session, so Windows media keys and the volume overlay work.

### Jira Chat (gallery widget)

A chat view of one Jira task's comments.

- **Picker** with three tabs, in order: **Assignee** (Me, the watched team, Unassigned), **Status** (with counts),
  **Tasks** (newest first). A search box above them searches every task by key or summary. Picking a task collapses
  the picker into the header: `PROJ-24 · summary · status · assignee [⇄]`; ⇄ reopens it. Tabs stay clickable.
- **Thread:** comments as chat bubbles, mine on the right; images inline, other files as chips; issue keys are links
  (`crew.openIssue`). Updates on the `comment` event and every 30 s while the tab is shown.
- **Input:** text; `@` suggests the team first, then Jira user search; `#` suggests tasks; any file by the paperclip,
  drag-drop or paste. Enter sends, Shift+Enter is a new line. Posts to the real Jira, as the user.
- Remembers the last task and picker tab (`crew.storage`).
- Needs two bridge methods, documented for agents too:
  - `crew.comment(key, text, { files: [{ name, type, data }], mentions: [{ accountId, displayName }] })`: posts
    through Crew's own comment path (Discord and branch expansion, @mentions, images inline, other files as links).
    `data` is base64. `mentions` adds people outside the team so their `@handle` becomes a real mention.
  - `crew.attachment(id)`: the attachment's bytes as a `data:` URL (Jira's file links need the user's login).

## Separate item: Discord without the white flash

Not part of widgets, but the same loading fix. Can ship on its own, before or after: see "Loading" above.

## Left to the builder

- The exact animation timing and easing, and how the gradient turns.
- The CSS variable names and the full colour list passed in `theme`.
- Event payload field names (keep them consistent with `/api` where it already has shapes).
- How the side-panel focus and board filter changes are surfaced from `MainWindow` (small events on it are fine).
- The preamble wording for the agent, as long as it covers the points above.
