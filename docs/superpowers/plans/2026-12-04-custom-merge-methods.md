# Custom merge methods Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Project commands ticked "Use as merge method" show on Crew's merge button, and every merge button in Crew is
one shared split button that offers GitHub's methods and those commands.

**Architecture:** Crew.Core gets `MergeMethods` (which commands are merge methods, the button's options, the
pull-request placeholders). Crew.App gets one `MergeButton` used everywhere a pull request can be merged, a shared
command-inputs prompt (used by Run a command and by merge commands), and `MergeWatch`, which waits for GitHub to show a
command-merged pull request as merged, then runs the same follow-up as Crew's own merges.

**Tech Stack:** .NET 8, WinUI 3 (code-built UI, no XAML), xUnit (`tests/Crew.Core.Tests`), `gh` CLI.

**Spec:** `docs/superpowers/specs/2026-12-04-custom-merge-methods-design.md`

## Global Constraints

- Every merge button in Crew is the same `MergeButton`: same look, same options, same behaviour (AGENTS.md "Shared
  components", crew-ui skill rule 2). No other merge control may remain.
- Colours only from `Theme.Current` / `Theme.B` / `Theme.Soft`; messages are toasts (`WindowHelpers.Toast`).
- Source files are UTF-8; glyphs written as `\uXXXX` escapes. Never rewrite files with Windows PowerShell
  Get-Content/Set-Content.
- Tests: write the new Core tests; run `dotnet test tests\Crew.Core.Tests` once at the end, not after every step
  (owner's rule: no repeated test runs). Build the app once per task that changes it.
- Commits end with the Co-Authored-By / Claude-Session lines.

## Review Focus

1. A pull request title containing `{…}` must not turn into an input to type: inputs come from the command text only.
2. Placeholders are case-insensitive for the pull-request ones (`{PR}` = `{pr}`); a URL that isn't GitHub's gives
   `{repo}` = "".
3. A remembered method that's no longer offered (command unticked/deleted, other project) falls back to the first
   offered GitHub method, never to a hidden one.
4. A command's project path matches the pull request's repo path with different case or a trailing `\`.
5. A pull request closed without merging after a custom method stops the watch with no Jira change.

---

### Task 1: Core: merge methods and pull-request placeholders

**Files:**
- Modify: `src/Crew.Core/Settings/CrewSettings.cs` (`ProjectCommand`: add `public bool Merge { get; set; }`)
- Create: `src/Crew.Core/Git/MergeMethods.cs`
- Test: `tests/Crew.Core.Tests/MergeMethodsTests.cs`

**Interfaces:**
- Produces (static class `Crew.Core.Git.MergeMethods`):
  - `string Id(ProjectCommand c)` → `"cmd:" + c.Project + "|" + c.Title`
  - `IReadOnlyList<ProjectCommand> For(CrewSettings s, string repo)`: commands with `Merge` and a non-empty `Command`
    whose `Project` is the same folder as `repo` (case-insensitive, trailing `\`/`/` ignored), in Settings order.
  - `record Option(string Id, string Label, ProjectCommand? Command)` (Command null for GitHub's methods)
  - `IReadOnlyList<Option> Options(IReadOnlySet<string> allowed, IReadOnlyList<ProjectCommand> commands)`: GitHub's
    methods in `PullRequests.Methods` order that `allowed` contains, then one per command (Label = Title, or Command
    when the title is empty).
  - `string Chosen(string remembered, IReadOnlyList<Option> options)`: `remembered` if offered, else the first option's
    Id, else `"merge"`.
  - `IReadOnlyList<CommandInputs.Input> Inputs(string command)`: `CommandInputs.Parse(command)` without the
    pull-request placeholders.
  - `string Fill(string command, PullRequest pr, IReadOnlyDictionary<string, string> typed)`: one pass; `{pr}` number,
    `{title}`, `{head}`, `{base}`, `{url}`, `{repo}` (owner/name from `pr.Url`, "" if not a github.com pull URL),
    `{issue}` (`PullRequests.IssueKeyOf(pr) ?? ""`), case-insensitive; other tokens from `typed` by exact token;
    anything else left as written.

- [ ] **Step 1: Write the failing tests** in `MergeMethodsTests.cs`:
  - `For_matches_the_project_folder_ignoring_case_and_trailing_slash`: commands `{Project=@"C:\Repo\", Merge=true}`,
    `{Project=@"c:\repo", Merge=false}`, `{Project=@"C:\Other", Merge=true}` → `For(s, @"C:\REPO")` returns only the first.
  - `Options_list_allowed_github_methods_then_commands`: allowed {squash, merge}, one command titled "Skill" →
    Ids `["merge","squash","cmd:C:\Repo|Skill"]`, Labels `["Merge","Squash and merge","Skill"]`.
  - `Chosen_falls_back_to_the_first_option`: remembered `"cmd:gone|x"` → `"merge"`; remembered `"squash"` offered → `"squash"`.
  - `Fill_puts_in_the_pull_request`: command `"/merge {pr} {BASE} {head} {repo} {issue}"`, pr #861 head
    `"INSTRUCT-12-fix"`, base `"dev"`, url `"https://github.com/acme/api/pull/861"` →
    `"/merge 861 dev INSTRUCT-12-fix acme/api INSTRUCT-12"`.
  - `Fill_does_not_reread_a_title_with_braces`: title `"Fix {x}"`, command `"{title} {ticket}"`, typed
    `{"{ticket}": "T-1"}` → `"Fix {x} T-1"`.
  - `Inputs_skip_pull_request_placeholders`: `"/merge {pr} {branch:Target} {note}"` → tokens `["{branch:Target}", "{note}"]`.
  - `Repo_is_empty_for_a_non_github_url`: url `"https://example.com/x"`, command `"{repo}"` → `""`.

- [ ] **Step 2: Implement `ProjectCommand.Merge` and `MergeMethods`** as in Interfaces. `Fill` uses one
  `Regex.Replace` over `\{([^{}\r\n]+)\}` so inserted values are never scanned again.

- [ ] **Step 3: Commit** `Core: merge methods (project commands as merge methods) and pull-request placeholders`.

### Task 2: Settings: "Merge" checkbox on each command

**Files:**
- Modify: `src/Crew.App/Views/SettingsPage.cs` (`AddCommandRow`, `CommandGrid` columns, save at `_s.ProjectCommands = ...`,
  the `_commands` tuple)

**Interfaces:**
- Consumes: `ProjectCommand.Merge` (Task 1).

- [ ] **Step 1:** Add a column after Command, header "Merge", cell a `CheckBox` (no text, accessible name
  "Use as merge method"), checked from `c?.Merge`; width `GridLength.Auto` before the remove column. Save `Merge` with
  the other fields. Add one line under the Commands title: "Tick Merge to offer a command on the merge button. Merge
  commands can use {pr}, {title}, {head}, {base}, {repo}, {url} and {issue}."
- [ ] **Step 2: Build** `dotnet build src\Crew.App -p:Platform=x64`: succeeds.
- [ ] **Step 3: Commit** `Settings: a command can be a merge method`.

### Task 3: One command-inputs prompt for every command

**Files:**
- Create: `src/Crew.App/Views/CommandPrompt.cs`
- Modify: `src/Crew.App/Views/MainWindow.cs` (`OpenRunCommand`: its local `AskInputs` moves out)

**Interfaces:**
- Produces: `static void CommandPrompt.Show(Flyout flyout, string title, string subtitle,
  IReadOnlyList<CommandInputs.Input> inputs, CrewSettings s, Func<IReadOnlyDictionary<string, string>, string?> run,
  Action? back)`: fills `flyout.Content` with today's AskInputs UI (branch picker for Branch inputs, text boxes
  otherwise, Enter runs, "Fill in X." when empty); calls `run(values by token)`; a null result hides the flyout, a
  string shows as the error; Back shows only when `back` is given.

- [ ] **Step 1:** Move `AskInputs` into `CommandPrompt.Show` unchanged in look and behaviour; `OpenRunCommand` calls it
  with `back: () => flyout.Content = main` and `run: v => CommandRunner.Run(c with filled command, s)`.
- [ ] **Step 2: Build**: succeeds.
- [ ] **Step 3: Commit** `Run a command: the inputs prompt is a shared component`.

### Task 4: The shared merge button, the merge dialog, and the watch

**Files:**
- Create: `src/Crew.App/Views/MergeButton.cs`
- Create: `src/Crew.App/Services/MergeWatch.cs`
- Modify: `src/Crew.App/Views/MergeDialog.cs`

**Interfaces:**
- Consumes: Task 1 (`MergeMethods.*`), Task 3 (`CommandPrompt.Show`).
- Produces:
  - `sealed class MergeButton(Func<Task<IReadOnlyList<PrDetails>>> prs, Action<IReadOnlyList<PrDetails>> merged)` with
    `FrameworkElement Root`, `string? Blocker { set; }` (non-null: greyed, a click toasts "Can't merge: …"),
    `bool IsEnabled { set; }`. Look: the issue page's split button today (primary `CrewButton` with
    `MergeDialog.Glyph` + the chosen option's label, ▾ half), the same size everywhere.
    - Arrow: a `MenuFlyout` of `MergeMethods.Options(allowed of the PRs' repos, MergeMethods.For(s, repo) for each
      repo)` as radio items; a pick sets the label and is remembered (`MergeDialog.Remember(s => s.MergeMethod = id)`).
    - Main click: a GitHub option → `MergeDialog.Show(Root, prs, id, merged)`; a command option → asks
      `MergeMethods.Inputs(command)` with `CommandPrompt.Show` (skipped when none), then for each PR in the command's
      project: `CommandRunner.Run(command with MergeMethods.Fill(...))`, toast `"<label> started for #<n>"`,
      `MergeWatch.Start(pr, label)`.
  - `MergeDialog.Show(FrameworkElement anchor, IReadOnlyList<PrDetails> prs, string method, Action<IReadOnlyList<PrDetails>> merged)`:
    today's dialog for one or more PRs. Title `"<method label> #n?"` (one) or `"<method label> #a, #b?"`. Commit message
    box only for one PR; "Delete branch after merge" and the QA move as today (the issue key from the first PR that
    has one). Footer: Cancel + one confirm `CrewButton(Glyph, <method label>, primary)`. The per-method buttons go.
  - `static class MergeWatch { void Start(PrDetails pr, string label) }`: every 60 s for up to 6 h,
    `PullRequests.DetailsAsync(pr.Repo, n)`; `State == "MERGED"` → the same follow-up as GitHub merges (QA move when
    Jira allows it, Windows notification `"#n merged into <base>"` with `"<repo> · <title>\nby <label>"`, fetch);
    `"CLOSED"` → stop, nothing changed. One watch per PR (key repo#n).
  - `MergeDialog.AfterMergeAsync(PrDetails pr, string text, (string Key, Transition Move)? toQa)`: the follow-up part
    of `MergeInBackgroundAsync` (QA move, notification, fetch), used by it and by `MergeWatch`.

- [ ] **Step 1:** Extract `AfterMergeAsync` from `MergeInBackgroundAsync`.
- [ ] **Step 2:** Rework `MergeDialog.Show` to the list signature and confirm-only footer.
- [ ] **Step 3:** Write `MergeWatch` and `MergeButton`.
- [ ] **Step 4: Build**: succeeds.
- [ ] **Step 5: Commit** `Merge: one shared merge button with custom merge methods; the dialog confirms one method`.

### Task 5: Every merge button is the MergeButton

**Files:**
- Modify: `src/Crew.App/Views/IssuePage.cs` (~694-830: the Merge | ▾ split, its menu and click)
- Modify: `src/Crew.App/Views/DiffPage.Review.cs` (`ReviewFooter`, `UpdateFooter`; remove `ConfirmMerge`, `MergeAsync`)
- Modify: `src/Crew.App/Views/DiffPage.Pr.cs` (`MergeFromDialog`, `PrCanMerge` → `Blocker`)
- Modify: `src/Crew.App/Views/PullRequestsPage.Rows.cs` (`MergeCell`)

**Interfaces:**
- Consumes: `MergeButton` (Task 4).

- [ ] **Step 1: Issue page:** the selected PR (as `PrDetails` via `DetailsAsync`) feeds a `MergeButton`; after a
  merge, the page's current follow-up (Jira note, refresh) runs from `merged`.
- [ ] **Step 2: Diff tab:** one `MergeButton` for both cases: the tab's PR, or the issue's open PRs (`OpenPrs()` →
  details). After a merge: today's Jira note per PR, fetch, `LoadAsync`.
- [ ] **Step 3: Pull Requests rows:** `MergeCell` returns a `MergeButton` (`Blocker = pr.MergeBlocker`).
- [ ] **Step 4:** `grep -rn "Prs.MergeAsync\|PullRequests.Methods\|DialogMethods" src/Crew.App` shows only
  MergeDialog/MergeButton. Remove `PullRequests.DialogMethods`/`DefaultMethod` if unused (and their tests).
- [ ] **Step 5: Build**, then run `dotnet test tests\Crew.Core.Tests` once: all pass.
- [ ] **Step 6: Commit** `Every merge button is the shared MergeButton`.
- [ ] **Step 7:** Push to main, reload Crew (`build\package.ps1 -Install -NoTests`, then point `source.json` back at
  `C:\Users\Arafeh\Crew`).
