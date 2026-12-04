# Crew Pull Requests Page Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add a Pull Requests page to Crew: one table of every open GitHub PR across the configured projects, with filters and saved views, per-reviewer status, a target-branch column and quick merge. Clicking a PR opens the existing Diff tab in a new PR mode.

**Architecture:**
- `Crew.Core` (tested):
  - extends `PullRequests` (gh CLI) with a richer list, filters, per-reviewer state and merge options
  - adds a multi-repo board loader, branch classification and saved views/settings
  - adds a PR diff range (merge-base) to `GitDiffService`
- `Crew.App` (WinUI, not unit-tested):
  - adds theme text tokens
  - adds a shared `MergeDialog` and a `PullRequestsPage`
  - adds a PR mode to `DiffPage`, and the tab plumbing in `MainWindow`/`App`

**Tech Stack:** .NET 8, WinUI 3 (code-built views, no XAML pages), xUnit 2.5, GitHub CLI `gh`, git.

**Spec:** `docs/superpowers/specs/2026-12-03-crew-pull-requests-design.md` and the mockup `docs/superpowers/specs/2026-12-03-crew-pull-requests-mockup.html`. Read both before Task 1.

## Global Constraints

**Process and repo rules**
- Before any UI change, follow `.claude/skills/crew-ui/SKILL.md`, which loads `ui-ux-pro-max`.
- **One palette.** Every colour comes from `Theme.Current.*`, `Theme.B(...)` and `Theme.Soft(...)`. No hard-coded hex in views, and no WinUI text-colour resources (`TextFillColor*Brush`) in new code. The diff code colours in `Syntax.cs` are the only exception.
- **Messages are toasts only:** `WindowHelpers.Toast(element, text, error: true)` for failures. No status line is left on the page.
- **Buttons:**
  - Labels are short, via `CrewButton(glyph, label, primary, text)`: "Merge", "Squash and merge", "Cancel", "Resolve all", "Add repo".
  - No hover hint text (no `ToolTipService`) on buttons. Icon-only buttons get `AutomationProperties.Name`.
- **Loading** shows skeletons (`SkeletonLines`, `Bone`), never spinners or "Loading…".
- **Shared pickers, at `WindowHelpers.PickerHeight` (30):**
  - author, assignee, reviewer: `PeoplePicker`
  - state, review: `GridPicker` + `Glyphs`
  - repo, label: `SearchPicker`
- **Git:** Crew only ever runs `fetch`, plus merges the user starts with a click. Nothing else changes a repo.
- **Pills:** `Theme.Soft(hex)` background, corner 4, padding `7,1,7,2`, 11 px SemiBold, `CharacterSpacing = 40`. Text uses the new `*Text` tokens (Task 1), never the raw status colour.
- **Avatars:** `WindowHelpers.Avatar(name, 24)`.
- **Target-branch pill:**
  - `main`/`master` → Critical with " ⚠"
  - `staging`/`uat` → Warning
  - anything else → neutral (`Card2` background, `Text2` text)
- **Reviewer status:**
  - Pending → Warning
  - Changes requested → Critical
  - Approved → Success
  - Commented → neutral
- **Merge requires** `reviewDecision == "APPROVED"`, not draft, and `mergeable == "MERGEABLE"`.
- **Merge dialog defaults:** commit message `"<title> (#<n>)"`; "Delete branch after merge" on.
- **Table:** no horizontal scroll. Below 1180 px wide, hide the Diff column and labels. Below 960 px, collapse the sidebar.
- **Diff base** in PR mode is `git merge-base <base> <head>`. PR heads are fetched to `refs/crew/pr/<n>` only.
- **Workflow:** ship as a pull request on a new branch (`AGENTS.md`, "Contributing"). The working tree currently has unrelated uncommitted changes: don't commit them; stage only this plan's files.
- **Build/test:** `dotnet test tests\Crew.Core.Tests` and `dotnet build src\Crew.App -c Debug -p:Platform=x64`. Agents never drive the mouse or keyboard to test the UI; the user checks the running app (Task 9).

## Review Focus

1. **A repo whose `gh` call fails** (not logged in, not a GitHub remote, offline). The other repos still list, and one error toast names the failing repo. → Task 3 test `One_failing_repo_does_not_hide_the_others`.
2. **A PR whose head branch was deleted, or comes from a fork.** The diff still opens, because it uses `pull/<n>/head`, never the branch name. → Task 4 test `Pr_range_uses_the_pull_ref_not_the_branch_name`.
3. **Approved, but has conflicts or isn't mergeable yet** (`mergeable` = `CONFLICTING` or `UNKNOWN`). The merge icon must stay off. → Task 2 test `Cannot_merge_when_conflicting_or_unknown`.
4. **A repo that allows only some merge methods.** The dialog shows only those, and the remembered method falls back to the first allowed. → Task 2 test `Dialog_methods_respect_the_repo`.
5. **The same person requested again after reviewing, or reviewing twice.** They appear once, with their latest state. A re-request turns them back to Pending. → Task 2 test `Reviewer_states_latest_wins_and_rerequest_is_pending`.

---

### Task 1: Theme text-on-tint tokens

**Files:**
- Modify: `src/Crew.App/Services/Theme.cs` (record `Palette`, the six palettes in `Theme.All`, `ProjectDark`/`ProjectLight`)
- Modify: every `Pill(...)`-style helper that draws status text on `Theme.Soft` (`ActionsPanel.Pill`, `ActionControls.TakenPill`, `IssuePage.HealthPill`, `Theme.StatusPill`), to use the text token

**Interfaces:**
- Produces:
  - `Palette.SuccessText`, `WarningText`, `CriticalText`, `InfoText`, `ReviewText` (string hex, `required`)
  - `Theme.TextOn(string statusHex) -> string`: maps a palette status colour or project colour to its `*Text` value; any other colour is returned unchanged
  - `Theme.ProjectText(string projectHex) -> string`

- [ ] **Step 1:** Add the five properties to `Palette`. Fill each palette with the exact values from the spec's "Theme text-on-tint tokens" table.
- [ ] **Step 2:** Add `ProjectDarkText` / `ProjectLightText` arrays (index-matched, values from the spec) and `ProjectText`. Add `TextOn`, which checks the current palette's five statuses, then the project lists.
- [ ] **Step 3:** In the pill helpers listed above, set text `Foreground = Theme.B(Theme.TextOn(hex))`. Keep the `Theme.Soft(hex)` background.
- [ ] **Step 4:** `dotnet build src\Crew.App -c Debug -p:Platform=x64`. Expected: build succeeded, 0 errors.
- [ ] **Step 5:** Commit: `git add src/Crew.App/Services/Theme.cs src/Crew.App/Views/ActionsPanel.cs src/Crew.App/Views/ActionControls.cs src/Crew.App/Views/IssuePage.cs` → `git commit -m "Theme: text-on-tint tokens so status pills reach 4.5:1"`

### Task 2: Richer pull request model, filters, reviewer states, merge options

**Files:**
- Modify: `src/Crew.Core/Git/PullRequests.cs`
- Test: `tests/Crew.Core.Tests/PullRequestsTests.cs`

**Interfaces:**
- Produces:
  - `record PrReviewer(string Login, PrReviewState State)`
  - `enum PrReviewState { Pending, Commented, ChangesRequested, Approved }`
  - `record PrDetails(PullRequest Pr, string Repo, IReadOnlyList<string> Labels, IReadOnlyList<string> Assignees, IReadOnlyList<PrReviewer> Reviewers, string ReviewDecision, string Mergeable, int Comments, int Additions, int Deletions, DateTimeOffset UpdatedAt, string State)`, with `bool CanMerge => ReviewDecision == "APPROVED" && !Pr.Draft && Mergeable == "MERGEABLE"`. `Repo` is the repo folder path.
  - `record PrFilter(string State = "open", string? Author = null, string? Label = null, string? Assignee = null, string? Review = null, string? Search = null)`. `Review` is one of `"required" | "approved" | "changes_requested" | "requested-me" | "reviewed-me"`.
  - `static IReadOnlyList<string> PullRequests.ListArgs(PrFilter f)`
  - `static IReadOnlyList<PrDetails> PullRequests.ParseDetails(string repo, string json)`
  - `Task<IReadOnlyList<PrDetails>> PullRequests.ListAsync(string repo, PrFilter f, CancellationToken ct)`
  - `static IReadOnlyList<string> PullRequests.MergeArgs(int number, string method, bool deleteBranch, string? subject)`
  - `Task PullRequests.MergeAsync(string repo, int number, string method, bool deleteBranch, string? subject, CancellationToken ct)`. The existing 4-argument `MergeAsync` keeps working by calling this with `deleteBranch: false, subject: null`.
  - `static IReadOnlyList<string> PullRequests.DialogMethods(IReadOnlySet<string> allowed)`: subset of `["merge","squash"]` in that order. `"rebase"` is listed only if neither of the others is allowed.
  - `static string PullRequests.DefaultMethod(string remembered, IReadOnlyList<string> offered)`

- [ ] **Step 1: Write failing tests**

```csharp
[Fact] public void List_args_carry_the_filter()
{
    var a = PullRequests.ListArgs(new PrFilter("open", Author: "ann", Label: "bug", Assignee: "bob", Review: "requested-me", Search: "login"));
    Assert.Equal(["pr","list","--state","open","--limit","100"], a.Take(6));
    Assert.Contains("--json", a);
    Assert.Equal("ann", a[a.ToList().IndexOf("--author") + 1]);
    Assert.Equal("bug", a[a.ToList().IndexOf("--label") + 1]);
    Assert.Equal("bob", a[a.ToList().IndexOf("--assignee") + 1]);
    Assert.Equal("login review-requested:@me", a[a.ToList().IndexOf("--search") + 1]);
}
[Fact] public void Json_fields_include_review_and_merge_state()
{
    var json = PullRequests.ListArgs(new PrFilter())[PullRequests.ListArgs(new PrFilter()).ToList().IndexOf("--json") + 1];
    foreach (var f in new[] { "labels","assignees","reviewRequests","latestReviews","reviewDecision","mergeable","comments","additions","deletions","updatedAt","state" })
        Assert.Contains(f, json.Split(','));
}
[Fact] public void Reviewer_states_latest_wins_and_rerequest_is_pending()
{
    var d = PullRequests.ParseDetails("C:/r", """[{"number":1,"title":"t","headRefName":"h","baseRefName":"dev","url":"u","author":{"login":"ann"},"isDraft":false,
      "labels":[{"name":"bug"}],"assignees":[{"login":"bob"}],"comments":[{},{}],"additions":5,"deletions":2,"updatedAt":"2026-12-03T10:00:00Z","state":"OPEN",
      "reviewDecision":"REVIEW_REQUIRED","mergeable":"MERGEABLE",
      "latestReviews":[{"author":{"login":"sam"},"state":"APPROVED"},{"author":{"login":"moe"},"state":"CHANGES_REQUESTED"}],
      "reviewRequests":[{"login":"moe"},{"login":"zed"}]}]""")[0];
    Assert.Equal([("sam", PrReviewState.Approved), ("moe", PrReviewState.Pending), ("zed", PrReviewState.Pending)],
                 d.Reviewers.Select(r => (r.Login, r.State)));
    Assert.Equal(["bug"], d.Labels); Assert.Equal(2, d.Comments); Assert.Equal(5, d.Additions);
}
[Fact] public void Cannot_merge_when_conflicting_or_unknown()
{
    PrDetails D(string dec, string m, bool draft = false) => PullRequests.ParseDetails("r", $$"""[{"number":1,"title":"t","headRefName":"h","baseRefName":"dev","url":"u","author":{"login":"a"},"isDraft":{{(draft ? "true" : "false")}},"reviewDecision":"{{dec}}","mergeable":"{{m}}"}]""")[0];
    Assert.True(D("APPROVED", "MERGEABLE").CanMerge);
    Assert.False(D("APPROVED", "CONFLICTING").CanMerge);
    Assert.False(D("APPROVED", "UNKNOWN").CanMerge);
    Assert.False(D("REVIEW_REQUIRED", "MERGEABLE").CanMerge);
    Assert.False(D("APPROVED", "MERGEABLE", draft: true).CanMerge);
}
[Fact] public void Merge_args_add_delete_branch_and_subject()
{
    Assert.Equal(["pr","merge","843","--squash","--delete-branch","--subject","T (#843)"], PullRequests.MergeArgs(843, "squash", true, "T (#843)"));
    Assert.Equal(["pr","merge","7","--merge"], PullRequests.MergeArgs(7, "merge", false, null));
    Assert.Equal(["pr","merge","7","--merge"], PullRequests.MergeArgs(7, "bogus", false, null));
}
[Fact] public void Dialog_methods_respect_the_repo()
{
    Assert.Equal(["merge","squash"], PullRequests.DialogMethods(new HashSet<string> { "merge","squash","rebase" }));
    Assert.Equal(["squash"], PullRequests.DialogMethods(new HashSet<string> { "squash" }));
    Assert.Equal(["rebase"], PullRequests.DialogMethods(new HashSet<string> { "rebase" }));
    Assert.Equal("squash", PullRequests.DefaultMethod("merge", ["squash"]));
    Assert.Equal("merge", PullRequests.DefaultMethod("merge", ["merge","squash"]));
}
```

- [ ] **Step 2:** `dotnet test tests\Crew.Core.Tests --filter PullRequestsTests`. Expected: FAIL (the types don't exist).
- [ ] **Step 3: Implement the interfaces above in `PullRequests.cs`.**
  - `ListArgs`: the `--search` value joins the filter's free text and the review qualifier with a space. Review qualifiers:
    - `required` → `review:required`
    - `approved` → `review:approved`
    - `changes_requested` → `review:changes_requested`
    - `requested-me` → `review-requested:@me`
    - `reviewed-me` → `reviewed-by:@me`
  - `ParseDetails`: tolerate missing fields (empty lists, 0, `""`). Order reviewers: everyone in `latestReviews` (in order), then requested users not already listed. A user found in `reviewRequests` is `Pending` even if they have a review (a re-request). `COMMENTED` → `Commented`.
- [ ] **Step 4:** Run the same filter. Expected: all `PullRequestsTests` PASS, including the existing ones.
- [ ] **Step 5:** Commit: `git add src/Crew.Core/Git/PullRequests.cs tests/Crew.Core.Tests/PullRequestsTests.cs` → `git commit -m "PullRequests: list with filters, reviewer states, merge options"`

### Task 3: Multi-repo board, branch kinds, unread, saved views

**Files:**
- Create: `src/Crew.Core/Git/PullRequestBoard.cs`
- Modify: `src/Crew.Core/Settings/CrewSettings.cs` (new properties)
- Test: `tests/Crew.Core.Tests/PullRequestBoardTests.cs`

**Interfaces:**
- Consumes: `PullRequests.ListAsync`, `PrDetails`, `PrFilter` (Task 2)
- Produces:
  - `record BoardResult(IReadOnlyList<PrDetails> Prs, IReadOnlyList<(string Repo, string Error)> Failed)`
  - `sealed class PullRequestBoard(PullRequests prs)` with `Task<BoardResult> LoadAsync(IReadOnlyList<string> repos, PrFilter f, CancellationToken ct)`. Repos run in parallel; results are sorted by `UpdatedAt` descending.
  - `enum BranchKind { Neutral, Warning, Critical }`; `static BranchKind PullRequestBoard.Kind(string baseBranch, IReadOnlyCollection<string>? critical = null, IReadOnlyCollection<string>? warning = null)`. Defaults: critical `main, master`; warning `staging, uat`; case-insensitive.
  - `static bool PullRequestBoard.IsUnread(PrDetails p, IReadOnlyDictionary<string, DateTimeOffset> seen)`, keyed `"<repo>#<n>"`. Unread = never seen, or `UpdatedAt > seen`.
  - `record SavedView(string Name, PrFilter Filter)`; `static IReadOnlyList<SavedView> PullRequestBoard.BuiltInViews` = Needs my review (`Review: "requested-me"`), My PRs (`Author: "@me"`), All open, Drafts (`Search: "draft:true"`), Recently merged (`State: "merged"`).
  - `CrewSettings`:
    - `List<SavedView> PrSavedFilters` (default empty)
    - `Dictionary<string, DateTimeOffset> PrSeen` (default empty, case-insensitive)
    - `List<string> PrRepoScope` (default empty = all `GitRepos()`)
    - `List<string>? CriticalBranches`, `List<string>? WarningBranches` (null = the defaults above)

- [ ] **Step 1: Write failing tests.** Use a `FakeGh : IGitRunner` like `PrCommentsTests.FakeGh`, answering per repo path.

```csharp
[Fact] public async Task Merges_repos_newest_first() { /* two repos: A has updatedAt 10:00, B 12:00 → order B, A; Failed empty */ }
[Fact] public async Task One_failing_repo_does_not_hide_the_others()
{   // fake throws for "C:/bad", answers for "C:/ok"
    var r = await board.LoadAsync(["C:/bad","C:/ok"], new PrFilter(), default);
    Assert.Single(r.Prs); Assert.Equal("C:/bad", Assert.Single(r.Failed).Repo);
}
[Fact] public void Branch_kinds() { Assert.Equal(BranchKind.Critical, PullRequestBoard.Kind("Main")); Assert.Equal(BranchKind.Warning, PullRequestBoard.Kind("uat"));
    Assert.Equal(BranchKind.Neutral, PullRequestBoard.Kind("dev")); Assert.Equal(BranchKind.Critical, PullRequestBoard.Kind("prod", critical: ["prod"])); }
[Fact] public void Unread_until_seen_after_update() { /* never seen → true; seen 11:00, updated 10:00 → false; seen 09:00 → true */ }
[Fact] public void Built_in_views_are_the_five_from_the_spec()
{   Assert.Equal(["Needs my review","My PRs","All open","Drafts","Recently merged"], PullRequestBoard.BuiltInViews.Select(v => v.Name)); }
[Fact] public void Settings_round_trip_saved_filters() { /* serialize CrewSettings with one SavedView + PrSeen entry via the same JSON options CrewSettings uses; deserialize; equal */ }
```

- [ ] **Step 2:** `dotnet test tests\Crew.Core.Tests --filter PullRequestBoardTests`. Expected: FAIL.
- [ ] **Step 3:** Implement the interfaces above. `LoadAsync` catches each repo's exception (except `OperationCanceledException`) into `Failed` with `ex.Message`.
- [ ] **Step 4:** Run the same filter. Expected: PASS. Then run the full `dotnet test tests\Crew.Core.Tests`: all PASS.
- [ ] **Step 5:** Commit `PullRequestBoard.cs`, `CrewSettings.cs` and the test file: `"PR board: multi-repo load, branch kinds, unread, saved views"`

### Task 4: PR diff range from the merge-base

**Files:**
- Modify: `src/Crew.Core/Git/GitDiff.cs` (`GitDiffService`)
- Test: `tests/Crew.Core.Tests/GitDiffTests.cs`

**Interfaces:**
- Produces: `Task<DiffRange> GitDiffService.PrRangeAsync(string repoPath, int number, string baseBranch, CancellationToken ct)`. It returns `new DiffRange(repoName, repoPath, Branch: $"#{number}", Ref: $"refs/crew/pr/{number}", BaseName: baseBranch, Base: <merge-base sha>)`. `FilesAsync`/`RowsAsync` work on it unchanged.

- [ ] **Step 1: Write failing tests** with a recording fake git runner.

```csharp
[Fact] public async Task Pr_range_uses_the_pull_ref_not_the_branch_name()
{
    // answers: fetch → "", fetch base → "", merge-base → "3f9c2e1aaaa\n"
    var r = await svc.PrRangeAsync("C:/x/schools_backend", 843, "dev", default);
    Assert.Equal(["fetch","origin","+pull/843/head:refs/crew/pr/843"], git.Calls[0]);
    Assert.Equal(["fetch","origin","dev"], git.Calls[1]);
    Assert.Equal(["merge-base","refs/remotes/origin/dev","refs/crew/pr/843"], git.Calls[2]);
    Assert.Equal(("schools_backend","refs/crew/pr/843","dev","3f9c2e1aaaa"), (r.Repo, r.Ref, r.BaseName, r.Base));
}
[Fact] public async Task Pr_range_never_checks_out_or_resets()
{   // after PrRangeAsync, no call's first arg is checkout/reset/merge/pull/branch
}
```

- [ ] **Step 2:** `dotnet test tests\Crew.Core.Tests --filter GitDiffTests`. Expected: the new tests FAIL.
- [ ] **Step 3:** Implement `PrRangeAsync` as the three calls in that order. Trim the sha.
- [ ] **Step 4:** Run the same filter. Expected: PASS.
- [ ] **Step 5:** Commit `GitDiff.cs` and `GitDiffTests.cs`: `"Diff: PR range from pull/<n>/head and the merge-base"`

### Task 5: Shared merge dialog

**Files:**
- Create: `src/Crew.App/Views/MergeDialog.cs`

**Interfaces:**
- Consumes: `PrDetails`, `PullRequests.AllowedAsync`, `DialogMethods`, `DefaultMethod`, `MergeAsync(repo, n, method, deleteBranch, subject, ct)` (Task 2); `PullRequestBoard.Kind` (Task 3); `AppHost.Settings.MergeMethod`
- Produces: `static class MergeDialog` with `static void Show(FrameworkElement anchor, PrDetails pr, Action<PrDetails> merged)`. It opens a `Flyout` anchored under `anchor` and calls `merged(pr)` after a successful merge.

- [ ] **Step 1:** Build the flyout content in this order, per the mockup:
  - "Merge #n?" (SemiBold)
  - repo chip (project colour, `Theme.ProjectText`), `⎇ <head>` (monospace, trimmed), the target-branch pill
  - "Commit message" label + TextBox, default `"<title> (#<n>)"`
  - CheckBox "Delete branch after merge", checked
  - Button row: `CrewButton("", "Cancel")` on the left; on the right, one `CrewButton` per `DialogMethods(allowed)`, labels from `PullRequests.Methods`. The `DefaultMethod(Settings.MergeMethod, offered)` button is `primary: true`.
- [ ] **Step 2:** Behaviour:
  - Focus the primary button on open. Esc and Cancel close; the Flyout returns focus to the anchor.
  - Clicking a method:
    - disables the buttons
    - calls `MergeAsync` on a background task
    - saves the method to `Settings.MergeMethod`
    - closes and toasts `"#{n} merged into {base}"` (method "merge") or `"#{n} squashed and merged into {base}"` (squash)
    - calls `merged(pr)`
  - On failure: toast gh's message with `error: true` and re-enable the buttons.
- [ ] **Step 3:** `dotnet build src\Crew.App -c Debug -p:Platform=x64`. Expected: 0 errors.
- [ ] **Step 4:** Commit `MergeDialog.cs`: `"Merge dialog shared by the PR list and the diff"`

### Task 6: Pull Requests page

**Files:**
- Create: `src/Crew.App/Views/PullRequestsPage.cs` (layout, load, sidebar)
- Create: `src/Crew.App/Views/PullRequestsPage.Rows.cs` (one row's cells)
- Modify: `src/Crew.App/Views/MainWindow.cs` (`OpenPullRequestsTab`, toolbar button next to Reports), `src/Crew.App/App.xaml.cs` (`App.OpenPullRequests()`)

**Interfaces:**
- Consumes: `PullRequestBoard`, `BoardResult`, `SavedView`, `BranchKind`, `IsUnread` (Task 3); `MergeDialog.Show` (Task 5); `App.OpenPrDiff` (Task 7, wired there; until then the title link is inert)
- Produces:
  - `sealed class PullRequestsPage` with `UIElement Root` and `void Reopened()`
  - `MainWindow.OpenPullRequestsTab(bool select = true)`: one page for the window's life, like `OpenInboxTab`. Header "Pull Requests"; the glyph is the merge glyph used by `CrewButton` merges (`\uE73E` family; pick a git/branch glyph from `Glyphs`)
  - `App.OpenPullRequests()`

- [ ] **Step 1: Layout.** A two-column grid: sidebar 210 px, content `*`.
  - **Sidebar:**
    - "VIEWS" section header: `BuiltInViews`, then `Settings.PrSavedFilters`, each a nav row with its count; the active row uses the Soft accent background and `AccentText`
    - "REPOS": a CheckBox per `Settings.GitRepos()`, stored in `PrRepoScope`
    - `CrewButton("", "Add repo")` → `App.OpenSettings`, Projects section
    - "SAVED FILTERS": each with a "⋯" `IconButton` (AutomationName "Options for <name>") → MenuFlyout Rename / Delete
  - **Content:**
    - title `"Pull Requests · <view>"` (`TitleTextBlockStyle`)
    - subtitle `"{n} open · {repo names} · fetched {relative}"` (Text2)
    - refresh `IconButton` (AutomationName "Refresh") on the right
    - filter row: search TextBox, then pickers Repo, State, Author, Label, Assignee, Review (per Global Constraints). An active filter shows as an accent-outlined picker with ✕ (AutomationName "Remove filter <name>").
- [ ] **Step 2: Table.**
  - An `ItemsRepeater` of rows over a header row whose sort headers are buttons (Title · Updated ↓, Into, Reviewer).
  - Columns, from `PullRequestsPage.Rows.cs`:
    1. Unread dot: Info colour, AutomationName "Updated since you last viewed"
    2. Title cell. Line 1: repo chip, title (HyperlinkButton style, ellipsis), label pills. Line 2 (Text2, 12.5): `#n · by <author> · ⎇ <head> · <updated> · <comment glyph> <comments>`, head ellipsized
    3. Into: the branch pill by `Kind`
    4. Reviewer: a vertical stack, max 3 + "+N". Each entry is `Avatar(login, 24)` beside two lines: name (13, Medium), then the state pill. No reviewers → Text2 "No reviewer", or "Draft · no reviewers" for drafts
    5. Diff: `+adds` SuccessText, `−dels` CriticalText, monospace
    6. Merge: a 30 px icon button (Success-coloured glyph, AutomationName "Merge #n into <base>") when `CanMerge`. Otherwise a non-focusable greyed glyph (Text3), AutomationName "Can't merge: needs approval" / "draft" / "conflicts".
  - Responsive: hide columns 5 and the labels below 1180 px of page width; collapse the sidebar below 960 px (`SizeChanged`).
  - Sorting is client-side. Updated ↓ is the default; Into sorts by `Kind` (Critical first) then name; Reviewer sorts by the worst state (Changes requested, Pending, Commented, Approved). Clicking the active header flips the direction, and `AutomationProperties` reflect the sort.
- [ ] **Step 3: Data.**
  - On first show and on Refresh:
    - show 6 skeleton rows
    - call `LoadAsync(scope, filter)`
    - toast each `Failed` repo as `"{repo name}: {error}"` with `error: true`
  - Mark rows seen (`PrSeen[repo#n] = UpdatedAt`) when their diff opens.
  - Filters and the current view persist in settings.
- [ ] **Step 4:** Merge icon → `MergeDialog.Show(icon, pr, merged: p => remove the row and refresh counts)`.
- [ ] **Step 5:** Add the toolbar button and tab next to Reports in `MainWindow`, and `App.OpenPullRequests()`.
- [ ] **Step 6:** `dotnet build src\Crew.App -c Debug -p:Platform=x64`. Expected: 0 errors.
- [ ] **Step 7:** Commit the three files plus `App.xaml.cs`: `"Pull Requests page: all repos, filters, saved views, reviewers, quick merge"`

### Task 7: Diff tab in PR mode

**Files:**
- Modify: `src/Crew.App/Views/DiffPage.cs` (new constructor, header, single range)
- Modify: `src/Crew.App/Views/DiffPage.Review.cs` (fixed PR instead of `ForIssue`, footer merge → `MergeDialog`, no Jira note in PR mode)
- Modify: `src/Crew.App/Views/MainWindow.cs` (`OpenPrDiffTab`), `src/Crew.App/App.xaml.cs` (`App.OpenPrDiff`)

**Interfaces:**
- Consumes: `GitDiffService.PrRangeAsync` (Task 4), `PrDetails` (Task 2), `MergeDialog.Show` (Task 5), `PullRequestBoard.Kind` (Task 3)
- Produces:
  - `DiffPage(PrDetails pr)`: PR mode. `_key` is `"#<n>"`; the issue-mode constructor is unchanged.
  - `MainWindow.OpenPrDiffTab(PrDetails pr, bool select = true)`: tag `"prdiff:<repo>#<n>"`, header `"#<n> · Diff"`
  - `App.OpenPrDiff(PrDetails pr)`; `PullRequestsPage` title clicks call it

- [ ] **Step 1:** PR-mode load: `_ranges = [await PrRangeAsync(pr.Repo, pr.Pr.Number, pr.Pr.Base)]`, then the existing file/row pipeline.
- [ ] **Step 2: Header** (replaces `"{key} · Diff"` + summary in PR mode):
  - "‹ Pull Requests" text button → `App.OpenPullRequests()`
  - Title `"#n · <title>"`, with `#n` in Text2
  - Meta line: repo chip · `⎇ head` (mono) · → · target pill · `by author` · `N files` · +/− · `updated …`
  - Reviewer line: "REVIEWERS" label, then each reviewer's avatar, name and state pill · "No conflicts" (SuccessText, check glyph) or "Conflicts with <base>" (CriticalText) · comment glyph + count of unresolved threads
  - Right: refresh `IconButton` plus "Open on GitHub" `IconButton` (AutomationName) → `pr.Pr.Url`
- [ ] **Step 3: Side headers** read `"<base> · merge-base <short sha>"` on the left and `"<head> · <short sha of refs/crew/pr/n>"` on the right (`git rev-parse --short`).
- [ ] **Step 4: Review.** In PR mode, `LoadReviewAsync` uses `pr.Pr` directly (no `OpenAsync`/`ForIssue`). Threads, Reply, Resolve, Resolve all and Review with Claude are unchanged. Skip the Jira `PostCommentAsync` note after merge in PR mode.
- [ ] **Step 5: Footer.** The merge button becomes `CrewButton(<merge glyph>, "Merge", primary: true)`, enabled only when `pr.CanMerge`, opening `MergeDialog.Show`. On merge: remove the button, set the target pill text to "merged into <base>", and refresh the PR list if it's open.
- [ ] **Step 6:** `dotnet build src\Crew.App -c Debug -p:Platform=x64`. Expected: 0 errors. Run `dotnet test tests\Crew.Core.Tests`: all PASS.
- [ ] **Step 7:** Commit the four files: `"Diff tab: PR mode (merge-base, PR header, reviewers, merge dialog)"`

### Task 8: Docs

**Files:**
- Modify: `README.md` (a short "Pull Requests" paragraph under the feature list: where the button is, that it needs `gh auth login`)
- Modify: `AGENTS.md` "Shared components" (add: merges → `MergeDialog`)

- [ ] **Step 1:** Write both edits (2–4 lines each).
- [ ] **Step 2:** Commit: `"Docs: Pull Requests page and MergeDialog"`

### Task 9: Hand over for a look in the running app

- [ ] **Step 1:** `build\package.ps1 -Install`, start Crew, and check that `Invoke-RestMethod http://127.0.0.1:4792/api/health` answers.
- [ ] **Step 2:** Say plainly that the UI hasn't been seen in the running app. Give the user this checklist:
  - the page lists PRs from both repos
  - each filter works
  - the merge icon is off on unapproved PRs
  - the dialog shows only the repo's methods
  - a PR opens in the Diff tab with the merge-base header
  - no sideways scroll at 1024 px
  - Light theme pills are readable
- [ ] **Step 3:** Push the branch and open the PR (`gh pr create`), body ending with the attribution lines.
