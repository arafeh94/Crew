# Agent Widgets Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Users build HTML widgets with a Relay agent from a sentence, refine them in rounds, and keep them as always-awake pinned tabs that get Crew context and events through a `crew` bridge.

**Architecture:** Testable logic lives in `Crew.Core/Widgets` (folder + version store, prompts, bridge messages, round runner over Relay tasks). `Crew.App` hosts each widget in a WebView2 (one shared environment, one virtual host per widget), injects the bridge script, and fans Crew's events out to every live widget. The tab strip gets TabView's own **+** button and pinned widget tabs after Home.

**Tech Stack:** .NET 8, WinUI 3 (Windows App SDK 1.8), WebView2 (ships with the App SDK), Relay MCP (`run_task`, `continue_task`, `task_result`), xUnit.

**Spec:** `docs/superpowers/specs/2026-12-02-agent-widgets-design.md`

## Global Constraints

- All colours from `Theme.Current.*` / `Theme.B(...)`; no hard-coded hex, no WinUI text-colour resources (`AGENTS.md`).
- Buttons: `CrewButton` (one or two words) and `WindowHelpers.IconButton`; no hover hint text.
- Loading of widgets and Discord uses the builder animation, not skeletons: a deliberate, documented exception.
- Source files are UTF-8; never rewrite them with Windows PowerShell `Get-Content`/`Set-Content`.
- `dotnet test tests\Crew.Core.Tests` passes before every commit; every `Crew.Core` change comes with a test.
- Widget folders: `Paths.LocalState\Widgets\<id>\`; WebView profile: `Paths.LocalState\WidgetsWebView`; host name `<id>.widget.crew`.
- Relay calls: `mode` `allow`, `notify` false, route/provider from `CrewSettings.WidgetBuilder` (null = Relay's default route).
- Loading animation hides on `crew.ready()` or 5 s after `NavigationCompleted`, whichever first.
- The Jira token and Relay key never reach a widget page. Widgets may reach the internet directly, frame any site (Crew strips `X-Frame-Options` and CSP `frame-ancestors` for widget frames), open popups, download, and use mic/camera/notifications/clipboard. Only main-frame navigation off the widget's origin is sent to the user's browser.

## Review Focus

- Relay not running or the agent fails mid-round: the round reports the error, `current\` is restored to the copy before the round, the input comes back with the request in it.
- Relay lost the session for an edit (`continue_task` errors): the round falls back to a fresh `run_task` in the same folder (test in Task 3).
- The agent never writes `index.html`: the round counts as failed and is rolled back (test in Task 3).
- Crash or quit between rounds: on start, folders without a saved version are deleted and saved widgets show their saved version, not an unsaved round (test in Task 1).
- A widget sending junk over the bridge (bad JSON, unknown method, missing args): it gets an error reply and Crew carries on (test in Task 4).

---

### Task 1: Widget store (folders, rounds, undo, cancel, save)

**Files:**
- Create: `src/Crew.Core/Widgets/WidgetStore.cs`
- Test: `tests/Crew.Core.Tests/WidgetStoreTests.cs`

**Interfaces:**
- Produces:
  - `record WidgetInfo(string Id, string Name, string Icon, DateTimeOffset Created, int? SavedVersion, int Round, string? TaskId)`: serialized camelCase to `widget.json`. `Round` = latest round copy number; `SavedVersion` null = never saved.
  - `sealed class WidgetStore(string root)`:
    - `WidgetInfo Create()`: new id (8 lowercase chars from `[a-z0-9]`), folder with empty `current\`, `widget.json` with Name "New widget", Icon `""`, Round 0.
    - `string CurrentDir(string id)`, `string Dir(string id)`
    - `WidgetInfo Get(string id)`, `void Put(WidgetInfo info)`
    - `void Snapshot(string id)`: copies `current\` to `versions\NNNN\` (NNNN = Round+1, 4 digits), bumps Round.
    - `bool Undo(string id)`: restores `versions\(Round-1)` into `current\` and drops the latest copy; false when Round ≤ max(1, SavedVersion ?? 1).
    - `void Cancel(string id)`: restores `versions\SavedVersion` into `current\`, deletes copies above it, Round = SavedVersion. If never saved, deletes the widget.
    - `void Save(string id)`: SavedVersion = Round; deletes copies below Round (keep only the saved one).
    - `void Rollback(string id)`: restores `versions\Round` into `current\` (used when a round fails; the snapshot was taken before the round).
    - `void Delete(string id)`
    - `IReadOnlyList<WidgetInfo> LoadSaved()`: deletes folders with no `widget.json` or `SavedVersion` null; for saved ones, restores `versions\SavedVersion` into `current\` and deletes copies above it; returns them ordered by `Created`.

Round semantics: `Snapshot` runs *after* a successful round (copy = result of that round). `Rollback` restores the last good copy. Undo walks back through copies.

- [ ] **Step 1: Write the failing tests** (temp dir per test, deleted in `Dispose`)

```csharp
[Fact] public void Create_makes_an_unsaved_widget_with_an_empty_current_folder()
// info.SavedVersion null, info.Round 0, Directory.Exists(CurrentDir), Get(id) == info, id matches ^[a-z0-9]{8}$

[Fact] public void Snapshot_then_undo_restores_the_previous_round()
// write index.html "v1", Snapshot → Round 1; write "v2", Snapshot → Round 2; Undo → true, index.html == "v1", Round 1; Undo → false

[Fact] public void Save_then_cancel_returns_to_the_saved_round()
// "v1" Snapshot, Save (SavedVersion 1, only versions\0001 left); "v2" Snapshot; Cancel → index.html "v1", Round 1, no versions\0002

[Fact] public void Cancel_on_a_never_saved_widget_deletes_it()
// Snapshot, Cancel → !Directory.Exists(Dir(id))

[Fact] public void Rollback_restores_the_last_good_round()
// "v1" Snapshot; write "broken" + extra.js; Rollback → index.html "v1", extra.js gone

[Fact] public void LoadSaved_drops_unsaved_widgets_and_unsaved_rounds()
// widget A never saved; widget B saved at round 1 then "v2" Snapshot (round 2) — LoadSaved returns [B] only,
// B's index.html == "v1", B.Round == 1, A's folder gone; a folder with no widget.json is also deleted
```

- [ ] **Step 2: Run, expect FAIL** — `dotnet test tests\Crew.Core.Tests --filter WidgetStoreTests` → compile error, `WidgetStore` missing.
- [ ] **Step 3: Implement `WidgetStore`** with `System.Text.Json` (`JsonSerializerDefaults.Web`). Restoring = delete `current\` contents, copy the version folder recursively.
- [ ] **Step 4: Run, expect PASS.**
- [ ] **Step 5: Commit** — `git add src/Crew.Core/Widgets/WidgetStore.cs tests/Crew.Core.Tests/WidgetStoreTests.cs && git commit -m "Widgets: folder store with rounds, undo, cancel, save"`

---

### Task 2: Relay tasks in the client

**Files:**
- Modify: `src/Crew.Core/Ai/IRelay.cs`, `src/Crew.Core/Ai/RelayClient.cs`
- Modify: `tests/Crew.Core.Tests/Fakes/FakeRelay.cs`
- Test: `tests/Crew.Core.Tests/RelayTaskTests.cs`

**Interfaces:**
- Produces (in `IRelay.cs`):
  - `record RelayTaskRequest(string Prompt, string Cwd, string? Route, string? Provider, string? Model)`
  - `record RelayTaskResult(string TaskId, string State, string? Answer, string? Error, IReadOnlyList<string> Added, IReadOnlyList<string> Modified)`
  - `interface IRelayTasks { Task<string> RunTaskAsync(RelayTaskRequest r, CancellationToken ct); Task ContinueTaskAsync(string taskId, string prompt, CancellationToken ct); Task<RelayTaskResult> TaskResultAsync(string taskId, int waitSeconds, CancellationToken ct); }`
  - `RelayClient` implements `IRelayTasks`; `public static RelayTaskResult ParseTaskResult(string json)`.
  - Tool errors (`isError`) throw `RelayTaskException(string message)` (new, in `IRelay.cs`); transport failures map to the existing `NotRunning`/`Interrupted` messages in that exception.

`RunTaskAsync` sends `prompt`, `cwd`, `mode: "allow"`, `notify: false`, plus `route`/`provider`/`model` when set; returns `task_id`. `TaskResultAsync` sends `task_id`, `wait_s`. The MCP call timeout (`CallTimeout`, 5 min) must exceed `waitSeconds`; callers use 60.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void ParseTaskResult_reads_state_answer_error_and_changes()
// {"task_id":"t1","state":"done","answer":"ok","error":null,"changes":{"added":["index.html"],"modified":["app.js"],"deleted":[]}}
// → TaskId "t1", State "done", Answer "ok", Error null, Added ["index.html"], Modified ["app.js"]

[Fact] public void ParseTaskResult_running_task_has_no_changes()
// {"task_id":"t1","state":"running","changes":null} → Added empty, Modified empty, State "running"
```

- [ ] **Step 2: Run, expect FAIL** (`--filter RelayTaskTests`).
- [ ] **Step 3: Implement**; `FakeRelay` gains `IRelayTasks` with scripted results: `Queue<RelayTaskResult> Results`, recorded `List<RelayTaskRequest> Runs`, `List<(string TaskId, string Prompt)> Continues`, `Func<string, Task>? OnRun` (lets a test write files into `Cwd`), and `bool ContinueFails` (throws `RelayTaskException("unknown task")`).
- [ ] **Step 4: Run, expect PASS** (full suite: nothing else broke).
- [ ] **Step 5: Commit** — `"Relay client: run_task, continue_task, task_result"`

---

### Task 3: Widget prompts and the round runner

**Files:**
- Create: `src/Crew.Core/Widgets/WidgetPrompt.cs`, `src/Crew.Core/Widgets/WidgetBuilder.cs`
- Modify: `src/Crew.Core/Settings/CrewSettings.cs` (add `public string? WidgetBuilder { get; set; }` — a Relay route name, or `provider` / `provider/model`; null = Relay's default route)
- Test: `tests/Crew.Core.Tests/WidgetBuilderTests.cs`

**Interfaces:**
- Consumes: `WidgetStore` (Task 1), `IRelayTasks`, `RelayTaskRequest`, `RelayTaskResult`, `RelayTaskException` (Task 2).
- Produces:
  - `static class WidgetPrompt { string Reference(); string First(string request); string Edit(string request); string Fresh(string request); }`
    - `Reference()` = the full `WIDGET.md` text: the `crew` API (every context key, event and action from the spec's tables, with payload shapes), the CSS variables, `crew.ready()`, "internet allowed; use `crew.jira`/`crew.ask` for Jira and Relay".
    - `First` = preamble + request. Preamble must contain: `index.html` as entry; read `../WIDGET.md`; plain HTML/CSS/JS, no build step, no npm; fill the page, follow `window` resize; use the `--crew-*` CSS variables; set `"name"` (≤ 24 chars) and `"icon"` (one Segoe Fluent glyph) in `../widget.json`; call `crew.ready()` after first draw; anything goes: internet, CDNs, iframes of any site (framing blocks are lifted), popups, mic/camera.
    - `Edit` = "Change the widget in this folder: " + request. `Fresh` = "The widget in this folder was built earlier. " + preamble + "Change it: " + request.
  - `record RoundResult(bool Ok, string? Error)`
  - `sealed class WidgetBuilder(WidgetStore store, IRelayTasks relay, Func<string?> builderSetting)`:
    - `Task<RoundResult> RunRoundAsync(string id, string request, CancellationToken ct)`:
      1. write `Reference()` to `Dir(id)\WIDGET.md`;
      2. TaskId null → `RunTaskAsync(First)`; else `ContinueTaskAsync(Edit)`, on `RelayTaskException` → `RunTaskAsync(Fresh)`; save the new TaskId in `widget.json`;
      3. poll `TaskResultAsync(id, 60)` until State is `done`/`failed`/`cancelled`;
      4. success = `done` and `current\index.html` exists → re-read name/icon the agent wrote, `Snapshot`, `Ok`; otherwise `Rollback` (or, at Round 0, empty `current\`) and return the error (`"the agent didn't write index.html"` when that's why).
    - Setting parse: contains `/` → provider/model; equals a known route? Not knowable offline: treat a value with no `/` as `Route`. *(Plan call: `provider/model` for a provider, bare name for a route.)*

- [ ] **Step 1: Write the failing tests** (FakeRelay from Task 2, temp WidgetStore)

```csharp
[Fact] public void First_prompt_has_the_preamble_and_the_request()
// Contains "index.html", "../WIDGET.md", "crew.ready()", "--crew-", "widget.json", and the request text; no "Change the widget"

[Fact] public void Reference_documents_every_context_key_event_and_action()
// foreach of: user clock workHours board focusedIssue team actions notifications repos theme window
//   clockIn clockOut break issueAssigned issueChanged comment notification focusChanged boardChanged actionsChanged
//   issueCreated polled themeChanged shown hidden crew.jira crew.ask crew.openIssue crew.focusIssue crew.clock crew.notify crew.ready
// → Assert.Contains

[Fact] public async Task First_round_runs_a_task_snapshots_and_keeps_the_task_id()
// OnRun writes index.html; result done → Ok, Round 1, TaskId saved, Runs[0].Cwd == CurrentDir, WIDGET.md exists

[Fact] public async Task Edit_round_continues_the_same_task()
// TaskId "t1" set → Continues == [("t1", Edit(...))], Runs empty

[Fact] public async Task Edit_falls_back_to_a_fresh_task_when_relay_lost_the_session()
// ContinueFails → Runs[0].Prompt starts with "The widget in this folder was built earlier."

[Fact] public async Task Failed_round_rolls_back_to_the_last_good_round()
// round 1 ok ("v1"); round 2 OnRun writes "broken", result failed "quota" → !Ok, Error "quota", index.html "v1", Round 1

[Fact] public async Task Round_without_index_html_fails()
// done but no index.html → !Ok, Error "the agent didn't write index.html", Round 0

[Fact] public async Task Builder_setting_picks_provider_model_or_route()
// "claude/claude-sonnet-5-5" → Provider "claude", Model "claude-sonnet-5-5"; "team-watch" → Route; null → all null
```

- [ ] **Step 2: Run, expect FAIL.**
- [ ] **Step 3: Implement** `WidgetPrompt` and `WidgetBuilder`. Poll with no delay between calls (`wait_s` already blocks on Relay's side).
- [ ] **Step 4: Run, expect PASS.**
- [ ] **Step 5: Commit** — `"Widgets: prompts, WIDGET.md and the round runner"`

---

### Task 4: Bridge messages and the context snapshot

**Files:**
- Create: `src/Crew.Core/Widgets/Bridge.cs`, `src/Crew.Core/Widgets/WidgetContext.cs`, `src/Crew.Core/Widgets/FrameHeaders.cs`
- Modify: `src/Crew.Core/Jira/JiraModels.cs` (`IJiraClient`), `src/Crew.Core/Jira/JiraClient.cs`, `tests/Crew.Core.Tests/Fakes/FakeJira.cs`
- Test: `tests/Crew.Core.Tests/BridgeTests.cs`, add one test to `JiraClientTests.cs`

**Interfaces:**
- Produces:
  - `static class FrameHeaders { IReadOnlyList<(string Name, string Value)> Strip(IEnumerable<(string Name, string Value)> headers); }` — drops `X-Frame-Options` (any case); in `Content-Security-Policy` removes only the `frame-ancestors` directive and drops the header if nothing is left; everything else unchanged and in order.
  - `IJiraClient.RawAsync(string method, string path, string? jsonBody, CancellationToken ct) : Task<(int Status, string Body)>` — any REST call on the site with the user's auth; never throws on non-2xx (returns the status and body); `path` must start with `/rest/` else `ArgumentException`.
  - `record BridgeCall(string Id, string Method, JsonElement Args)`
  - `static class Bridge`:
    - `BridgeCall? Parse(string json, out string? error)` — null + error for bad JSON / missing `id` or `method`.
    - `string Reply(string id, object? result)` → `{"type":"reply","id":…,"result":…}`
    - `string Error(string id, string message)` → `{"type":"reply","id":…,"error":…}`
    - `string Event(string name, object? payload)` → `{"type":"event","name":…,"payload":…}`
    - `string Script` — the JS injected into every widget: defines `window.crew` with `context()`, `on(name, fn)`, `off(name, fn)`, `jira(method, path, body)`, `ask(prompt, options)`, `openIssue(key)`, `focusIssue(key)`, `clock(state)`, `notify(title, text)`, `ready()`; every call posts `{id, method, args}` via `chrome.webview.postMessage` and resolves on the matching reply; events dispatch to `on` handlers. Unknown method replies reject the promise with the error text.
    - `static readonly IReadOnlySet<string> Methods` = context, jira, ask, openIssue, focusIssue, clock, notify, ready.
  - `WidgetContext` records (camelCase JSON, `JsonSerializerDefaults.Web`): `WidgetContext(ContextUser User, ContextClock? Clock, ContextHours? WorkHours, ContextBoard Board, ContextIssue? FocusedIssue, IReadOnlyList<ContextMember> Team, JsonElement? Actions, IReadOnlyList<ContextNotification> Notifications, IReadOnlyList<string> Repos, ContextTheme Theme, ContextWindow Window)`; `ContextClock(string State /*in|out|break*/, DateTimeOffset? Since, double TodayHours)`; `ContextWindow(double Width, double Height, string State /*normal|maximized|minimized|compact*/)`; `ContextTheme(string Name, bool Dark, IReadOnlyDictionary<string,string> Colors)`; `ContextIssue(string Key, string Summary, string Status, string? Assignee, string? Priority, string? Type, string Url)`; others: the fields the spec table names. `static string CssVariables(ContextTheme t)` → `:root{--crew-page:#…;…}` one variable per palette entry, names lower-kebab of the palette property (`Text1` → `--crew-text1`, `AccentHover` → `--crew-accent-hover`).

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Parse_reads_a_call()                 // {"id":"1","method":"jira","args":["GET","/rest/api/3/myself"]}
[Fact] public void Parse_rejects_junk()                // "nope", "{}", {"id":"1"} → null, error not null
[Fact] public void Reply_error_and_event_are_json()    // round-trip through JsonDocument: type/id/result, type/id/error, type/name/payload
[Fact] public void Script_defines_every_method()       // foreach Bridge.Methods → Contains("crew." ... ) or the method name in the script; Contains("chrome.webview.postMessage")
[Fact] public void Context_serializes_camel_case()     // FocusedIssue → "focusedIssue":{"key":…}; Clock.State "break"
[Fact] public void CssVariables_names_follow_the_palette() // Colors {"Page":"#111111","AccentHover":"#222222"} → contains "--crew-page:#111111" and "--crew-accent-hover:#222222"
[Fact] public void FrameHeaders_drop_x_frame_options_and_frame_ancestors_only()
// [("x-frame-options","DENY"),("Content-Security-Policy","default-src 'self'; frame-ancestors 'none'; img-src *"),("Set-Cookie","a=1")]
// → [("Content-Security-Policy","default-src 'self'; img-src *"),("Set-Cookie","a=1")]
// ("Content-Security-Policy","frame-ancestors 'self'") alone → header gone
// JiraClientTests:
[Fact] public async Task RawAsync_returns_status_and_body_without_throwing() // FakeHttpHandler 404 "{\"x\":1}" → (404, "{\"x\":1}"); auth header sent; "/wiki/x" → ArgumentException
```

- [ ] **Step 2: Run, expect FAIL.**
- [ ] **Step 3: Implement.** `FakeJira.RawAsync` records calls and returns a settable `(200, "{}")`.
- [ ] **Step 4: Run, expect PASS.**
- [ ] **Step 5: Commit** — `"Widgets: bridge messages, context snapshot, raw Jira calls"`

---

### Task 5: Builder animation

**Files:**
- Create: `src/Crew.App/Views/BuildingAnimation.cs`

**Interfaces:**
- Produces: `sealed class BuildingAnimation : Grid` — `BuildingAnimation(string words = "Agent Building")`; `void Start()`, `void Stop()`; centered logo (≈96 px) with `LiquidMorphText` below.

The logo is drawn, not the PNG: a rounded tile (corner radius ≈ 22% of size) with a `LinearGradientBrush` (orange `#FF5A5F`→`#FF9A2E`→`#4A8CFF`; *these are the logo's own colours — the one allowed exception to Theme colours, like `Syntax.cs`; note it in a one-line comment*) and three white L-shaped corners (two-segment `Path`, rounded caps) stacked diagonally. Loop (1.4 s): corner i's opacity animates 0.25→1→0.25 offset by i×0.2 s toward the top right; the gradient's `StartPoint`/`EndPoint` rotate one turn every 6 s. Words melt in on `Start()` via `LiquidMorphText.Text`. With animations off (`UISettings.AnimationsEnabled` false), corners at full opacity, no motion.

- [ ] **Step 1: Implement.**
- [ ] **Step 2: Build** — `dotnet build src\Crew.App -c Debug -p:Platform=x64` → 0 errors.
- [ ] **Step 3: Commit** — `"Builder animation: marching Crew logo corners"`

---

### Task 6: Discord without the white flash

**Files:**
- Modify: `src/Crew.App/Views/DiscordPage.cs`
- Modify: `AGENTS.md` (UI rules: one line — "Web content loading (widgets, Discord) shows `BuildingAnimation` on the page colour, not a skeleton: the browser paints white otherwise.")

**Interfaces:**
- Consumes: `BuildingAnimation` (Task 5).

- [ ] **Step 1:** Replace the skeleton `Border` with a `Grid { Background = Theme.B(Theme.Current.Page) }` holding a `BuildingAnimation("Discord")`. Before `EnsureCoreWebView2Async`, set `_web.DefaultBackgroundColor` to `Theme.Parse(Theme.Current.Page)`. Hide the overlay (and `Stop()`) 400 ms after the first `NavigationCompleted`.
- [ ] **Step 2: Build** → 0 errors.
- [ ] **Step 3: Manual check (ask the user):** install with `build\package.ps1 -Install`, open Discord: no white at any point.
- [ ] **Step 4: Commit** — `"Discord: page-colour loading animation instead of a white flash"`

---

### Task 7: Widget host (WebView2, bridge dispatch, events)

**Files:**
- Create: `src/Crew.App/Services/WidgetHost.cs`
- Create: `src/Crew.App/Views/WidgetView.cs`
- Modify: `src/Crew.App/Services/AppHost.cs` (`IssueCreated` event)

**Interfaces:**
- Consumes: `WidgetStore`, `Bridge`, `WidgetContext` (Tasks 1, 4); `AppHost.Instance` (`Jira.RawAsync`, `Relay`, `Notifications()`, events `Polled`, `IssueChanged`, `NotificationsChanged`, `BriefChanged`, `SettingsReloaded`); `TeamsClock.Instance` (`Card`, `Changed`, `ClockInAsync`/`ClockOutAsync`/`BreakAsync`); `Toasts.ShowText`; `App.OpenIssue`.
- Produces:
  - `sealed class WidgetHost` (singleton `Instance`): `WidgetStore Store`; `Task<CoreWebView2Environment> EnvironmentAsync()` (one, `Paths.LocalState\WidgetsWebView`); `void Register(WidgetView v)`, `void Unregister(WidgetView v)`; `void Raise(string name, object? payload)` (to every registered view); `Func<WidgetContext> Snapshot` (set by `MainWindow`, Task 8); `Action<string>? FocusIssue` (set by `MainWindow`).
  - `sealed class WidgetView : Grid` — `WidgetView(string id)`; `Task LoadAsync()` (map `current\` to `https://<id>.widget.crew/`, inject `Bridge.Script` + a `<style>` with `WidgetContext.CssVariables` at document start, navigate to `index.html`); `void Reload()`; `event Action? Ready` (on `crew.ready()` or 5 s after `NavigationCompleted`); `string Id`; `void Post(string json)`; `Task ClearDataAsync()` (clears the origin's storage, for uninstall).
  - The view's WebView2 has `DefaultBackgroundColor` = page colour before init. Main-frame `NavigationStarting` outside the origin → cancel + `Launcher.LaunchUriAsync` (iframes navigate freely). `NewWindowRequested` → open in a Crew-owned `Window` holding a WebView2 on the same environment (`e.NewWindow = that CoreWebView2`). `PermissionRequested` → allow (mic, camera, notifications, clipboard, geolocation), `SavesInProfile = true`. Downloads → default behaviour (user's Downloads folder). `ProcessFailed` → show "This widget stopped" + `CrewButton("", "Reload")` over it.
  - **Frames to any site:** `AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Document, CoreWebView2WebResourceRequestSourceKinds.Document)`; in `WebResourceRequested`, for `http(s)` URIs not on `*.widget.crew` (main-frame navigation off-origin is already cancelled, so these are frames): take a deferral, send the request with a shared `HttpClient` (no auto-redirect, no auto-cookies; same method, headers and body; `Cookie` from `CookieManager.GetCookiesAsync(uri)`), write each `Set-Cookie` back with `CookieManager.AddOrUpdateCookie`, return `CreateWebResourceResponse(body, status, reason, headers after FrameHeaders.Strip)`. Redirects pass through as-is (the frame follows them and comes back through the filter). On a fetch error, don't set `Response` (the browser loads it normally).

Host wiring (in `WidgetHost` constructor, events marshalled to the UI thread with `App.RunOnUi`):
`TeamsClock.Changed` → compare with last state → `clockIn` / `clockOut` / `break`;
`AppHost.Polled` → for each `NewEvents`: `Assigned` to me (`Member.AccountId == Settings.MyAccountId`) → `issueAssigned`; `StatusChanged`/`Started`/`Unassigned`/`Assigned` → `issueChanged`; `Commented`/`Replied` → `comment` with `mentionsMe = Kind == Replied`; then `polled`;
`AppHost.IssueChanged` → `issueChanged`; `AppHost.CreateIssueAsync` (add an `event Action<CreatedIssue>? IssueCreated` raised after create) → `issueCreated`; `NotificationsChanged` → `notification` (the newest); `BriefChanged` → `actionsChanged`; theme change (`App.ApplyTheme`) → `themeChanged` + re-inject CSS variables.
Dispatch: `context` → `Snapshot()`; `jira` → `RawAsync` → `{status, body: parsed JSON or string}`; `ask` → `Relay.AskAsync` with `Route = BriefService.Route` unless options give `provider`/`model` → `{answer, json, error}`; `openIssue` → `App.OpenIssue`; `focusIssue` → `FocusIssue`; `clock` → TeamsClock; `notify` → `Toasts.ShowText`; `ready` → `Ready`. Unknown method or a thrown exception → `Bridge.Error`.

- [ ] **Step 1: Implement `WidgetHost` and `WidgetView`.**
- [ ] **Step 2: Build** → 0 errors.
- [ ] **Step 3: Commit** — `"Widget host: WebView2 per widget, crew bridge, event fan-out"`

---

### Task 8: Widget tabs in the main window

**Files:**
- Create: `src/Crew.App/Views/WidgetPage.cs`
- Modify: `src/Crew.App/Views/MainWindow.cs`

**Interfaces:**
- Consumes: `WidgetHost`, `WidgetView` (Task 7), `WidgetBuilder` (Task 3), `BuildingAnimation` (Task 5), `WindowHelpers.IconButton`, `CrewButton`.
- Produces: `sealed class WidgetPage` — `WidgetPage(string id, bool isNew, Action<WidgetPage> pinned, Action<WidgetPage> removed)`; `UIElement Root`; `string Id`; `string Name`, `string Icon` (for the tab header); `event Action? HeaderChanged`.

`WidgetPage` states (one `Grid`, children toggled; widget always full page underneath):
- **Builder** (new, no rounds): page-colour background, `BuildingAnimation`, `TextBox` (Enter sends), hint "Build any app widget with your agents" (Text3).
- **Working** (a round runs): `BuildingAnimation` overlay on the page colour, no input. Error → back to the previous state with the error under the input (Critical colour) and the request kept.
- **Editing**: widget visible; top bar floats over it: input `TextBox`, `CrewButton("","Undo")` (hidden when `Undo` impossible), `CrewButton("","Cancel")`, then `IconButton("","Save")` and `IconButton("","Uninstall")` at the top right.
- **Saved**: only `IconButton("","Edit")` and `IconButton("","Uninstall")` at the top right.
- **Loading** (saved widget starting): `BuildingAnimation` until `WidgetView.Ready`.
- Save → `Store.Save`, state Saved, `pinned(this)`. Cancel → `Store.Cancel`; if the widget was never saved, `removed(this)`; else `Reload`. Uninstall → `ContentDialog` "Uninstall {Name}?" (Uninstall / Keep) → `ClearDataAsync`, `Store.Delete`, `removed(this)`.

`MainWindow` changes:
- `IsAddTabButtonVisible = true`; `_tabs.AddTabButtonClick` → new widget (`Store.Create()`), a closable `TabViewItem` with a `WidgetPage(isNew: true)`, selected.
- Closing an unsaved widget tab → `Store.Delete`.
- On start (after the board is built), `Store.LoadSaved()` → one `TabViewItem` per widget, `IsClosable = false`, inserted right after Home in `Created` order, `Tag = "widget:" + id` (the `:` keeps `SyncPages` from treating it as an issue tab); `WidgetPage` loads immediately (always awake).
- `pinned` → set `IsClosable = false` and move the tab to the end of the pinned group. `HeaderChanged` → `TabTitle(Name)` + `FontIconSource { Glyph = Icon }`.
- `SelectionChanged` → `WidgetHost.Raise("shown"/"hidden")` to the affected widget only (`WidgetView.Post(Bridge.Event(...))`).
- `WidgetHost.Snapshot` = builds `WidgetContext` from: `AppHost.Settings` (user, team, repos `ProjectPaths`), the board's current filtered issues (keep the last `issues` list from `Render` in a field `_shownIssues`), `_panel` key + `CachedIssue` for `focusedIssue`, `TeamsClock.Card`, `workHours` from `TeamsClock.MonthWorkAsync` for the user (cached in `WidgetHost`, refreshed on each `polled`; null until first loaded), `AppHost.Notifications()`, `Briefs` latest actions, `Theme.Current`, window size/state.
- `WidgetHost.FocusIssue` = `ShowTaskPanel(key)` and select Home.
- Raise `focusChanged` in `ShowTaskPanel`/`CloseTaskPanel`; `boardChanged` at the end of `Render`; `window` on `AppWindow.Changed` (size or presenter), on `App.EnterWidgetMode`/`ExitWidgetMode` (`compact`) and on minimize/restore.

- [ ] **Step 1: Implement `WidgetPage`.**
- [ ] **Step 2: Wire `MainWindow`.**
- [ ] **Step 3: Build** → 0 errors; `dotnet test tests\Crew.Core.Tests` → all pass.
- [ ] **Step 4: Commit** — `"Widget tabs: + button, builder, edit, save, uninstall, pinned and always awake"`

---

### Task 9: Widget builder setting

**Files:**
- Modify: `src/Crew.App/Views/SettingsPage.cs`

**Interfaces:**
- Consumes: `CrewSettings.WidgetBuilder` (Task 3), the models list Settings already loads from Relay.

- [ ] **Step 1:** In the "AI analysis" section add a `SearchPicker` labelled **Widget builder** (`""`, "Search agents: provider or route"): first choice "Relay default" (id empty → null), then each Relay provider's models as `provider/model`, reusing the choices `_model` already loads. Saved with the rest of Settings.
- [ ] **Step 2: Build** → 0 errors.
- [ ] **Step 3: Commit** — `"Settings: pick the agent that builds widgets"`

---

### Task 10: End-to-end check

- [ ] **Step 1:** `dotnet test tests\Crew.Core.Tests` → all pass.
- [ ] **Step 2:** `powershell -ExecutionPolicy Bypass -File build\package.ps1 -Install` → ends with `Installed.`
- [ ] **Step 3 (with the user; agents don't drive the UI):** also build "show github.com in a frame" → GitHub renders inside the widget, not a blank box. + → "a clock showing my clock-in time and today's hours" → animation, then widget with the editor; "make it bigger" → changes; Undo; Save → pinned, edit/trash icons; restart Crew → widget loads with the animation, no white; clock in/out → widget updates while on another tab; trash → confirm → gone.
- [ ] **Step 4:** Read `crew.log` for errors. Commit any fixes with their tests.

---

## Addition (2026-12-02): folders, storage, gallery

Spec section: "Addition: folders, storage and the widget gallery". Task 10 (end-to-end with the user) runs after these.

### Task 11: Folders, storage and gallery install in Core

**Files:**
- Modify: `src/Crew.Core/Widgets/WidgetStore.cs`, `src/Crew.Core/Widgets/WidgetBuilder.cs`, `src/Crew.Core/Widgets/Bridge.cs`, `src/Crew.Core/Widgets/WidgetPrompt.cs`
- Create: `src/Crew.Core/Widgets/WidgetFiles.cs`, `src/Crew.Core/Widgets/Gallery.cs`
- Test: `tests/Crew.Core.Tests/WidgetStoreTests.cs`, `WidgetBuilderTests.cs`, `BridgeTests.cs`, new `GalleryTests.cs`

**Interfaces:**
- Produces:
  - `record WidgetFolder(string Id, string Name, string Path)`; `WidgetInfo` gains `IReadOnlyList<WidgetFolder>? Folders = null` (last parameter).
  - `WidgetStore`: `WidgetFolder AddFolder(string id, string path)` (ids `f1`, `f2`, … never reused; same path twice returns the existing one), `bool ForgetFolder(string id, string folderId)`; `JsonElement? DataGet(string id, string key)`, `void DataSet(string id, string key, JsonElement value)`, `bool DataRemove(string id, string key)`, `IReadOnlyList<string> DataKeys(string id)` — all on `Dir(id)\data.json`; `WidgetInfo Install(string galleryDir)` — new widget, copies the folder into `current\`, name/icon from its `meta.json`, Snapshot + Save.
  - `static class WidgetFiles { IReadOnlyList<WidgetFile> List(string root, IReadOnlyCollection<string>? extensions); }`, `record WidgetFile(string Path, string Folder, string Name, long Size)` — `Path` relative with `/`, `Folder` = first segment ("" at the top), extensions without dot, case-insensitive, sorted by Path.
  - `static class Gallery { IReadOnlyList<GalleryItem> List(string root); }`, `record GalleryItem(string Slug, string Name, string Icon, string Description, string Dir)` — folders with `index.html`; sorted by Name.
  - `WidgetBuilder`: TaskId null and Round > 0 → `RunTaskAsync(Fresh(request))`.
  - `Bridge.Methods` adds `pickFolder, folders, listFiles, forgetFolder, storageGet, storageSet, storageRemove, storageKeys`; script exposes `crew.pickFolder()`, `crew.folders()`, `crew.listFiles(id, options)`, `crew.forgetFolder(id)`, `crew.storage.{get,set,remove,keys}`.
  - `WidgetPrompt.Reference()` documents them.

Tests (write first, watch fail): AddFolder ids/dedupe/persist across Get; ForgetFolder; Data round-trip survives Snapshot/Undo/Cancel and is gone after Delete; Install copies files and meta and is saved at round 1; WidgetFiles lists nested files with folder/extension filter; Gallery lists only folders with index.html and reads meta; Builder edit of an installed widget runs a fresh task; Script/Reference mention every new call.

### Task 12: Folders, storage and gallery in the app

**Files:** Modify `src/Crew.App/Services/WidgetHost.cs`, `src/Crew.App/Views/WidgetView.cs`, `src/Crew.App/Views/MainWindow.Widgets.cs`, `src/Crew.App/Views/SettingsPage.cs`, `src/Crew.App/Crew.App.csproj`.

- Dispatch: `pickFolder` → `Windows.Storage.Pickers.FolderPicker` (initialized with the main window's HWND) → `Store.AddFolder` → `WidgetView.MapFolders()` → `{id, name, path}` or null; `folders`; `listFiles` → `WidgetFiles.List` + `url = https://<id>-<folderId>.widget.crew/<escaped path>`; `forgetFolder` → unmap + `ForgetFolder`; storage calls → `Store.Data*`.
- `WidgetView.MapFolders()`: `SetVirtualHostNameToFolderMapping("<id>-<fid>.widget.crew", path, Allow)` for each folder, at load and after a pick; `NavigationStarting` and the frame filter treat every `*.widget.crew` host as the widget's own.
- Settings → **Widget gallery** section: a card per `Gallery.List(<app folder>\WidgetGallery)` with icon, name, description, `CrewButton("", "Install")` → `Store.Install` → `App` main window `AddInstalledWidget(info)` (pinned, selected).
- csproj: `WidgetGallery\**` as Content, copied to output.

### Task 13: The gallery widgets

**Files:** Create `src/Crew.App/WidgetGallery/music/index.html` + `meta.json`. (Scope cut by the user 2026-12-02: Music only for now; Clock, Focus, Team pulse, Inbox and Web frame later.)

Each: plain HTML/CSS/JS, `--crew-*` variables, fills the page, `crew.ready()` after first draw, works with no Teams/Jira data (shows a short "not set up" line). Clock: state, since, today, month hours, In/Break/Out. Focus: focused issue (or "Click an issue on Home"), description via `crew.jira`, comment box, open-for timer. Team pulse: team in-progress with time in status, stale highlighted, click → `crew.focusIssue`. Inbox: live list of issueAssigned/comment/issueChanged/notification events, newest first, kept in `crew.storage` (last 200). Web frame: URL bar + iframe, last URL stored. Music: per spec.

Check: open each in a browser with a stub `crew` (no automated test); build; Task 10 covers them live.

### Task 14: Jira Chat

**Files:**
- Create: `src/Crew.Core/Widgets/WidgetComment.cs`, `src/Crew.App/WidgetGallery/jira-chat/index.html`, `meta.json`
- Modify: `src/Crew.Core/Widgets/Bridge.cs`, `WidgetPrompt.cs`, `src/Crew.App/Services/WidgetHost.cs`, `AppHost.cs`
- Test: `tests/Crew.Core.Tests/BridgeTests.cs`

**Interfaces:**
- Produces: `WidgetComment.Read(JsonElement options) → (IReadOnlyList<UploadFile> Files, IReadOnlyList<TeamMember> Mentions)`
  (throws `ArgumentException` on a file that isn't base64 or has no name; type defaults to `application/octet-stream`),
  `WidgetComment.DataUrl(byte[] data, string? mime) → string`, bridge methods `comment`, `attachment`.
- Consumes: `AppHost.PostCommentAsync(key, text, ct, files, extraTeam)`, `IJiraClient.DownloadAttachmentAsync`.

- [ ] Step 1: tests `Comment_and_attachment_are_bridge_methods_and_documented`, `WidgetComment_reads_files_and_mentions`,
  `WidgetComment_rejects_a_file_that_is_not_base64`, `WidgetComment_DataUrl`. Run: FAIL (types missing).
- [ ] Step 2: implement; run `dotnet test tests/Crew.Core.Tests`. Expected: PASS.
- [ ] Step 3: dispatch in `WidgetHost`; the widget; app build. Screenshots with a stub `crew` in headless Edge.
- [ ] Step 4: commit.
