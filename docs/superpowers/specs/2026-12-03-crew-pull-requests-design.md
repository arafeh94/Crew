# Crew: Pull Requests page (design)

Date: 2026-12-03 · Status: approved 2026-12-03
Mockup: `2026-12-03-crew-pull-requests-mockup.html` next to this file (tab "Pull Requests" = the list, tab "#843 · Diff" = the diff view).

## Intent
One place in Crew to see **all open GitHub PRs across every project repo** (schools_backend, schools_web, more later). You can filter them like the IDE's PR panel, but in a cleaner layout. Each PR opens in Crew's existing diff view, scoped to that one PR, and you can merge it from the list.

Purely git/GitHub. It isn't tied to a Jira issue (that link can come later).

## Goals
- A new Crew page, **Pull Requests**, opened in a tab like the other pages. It holds one table of PRs from every repo in Settings → Projects (`CrewSettings.GitRepos()`).
- Filters: search, repo, state (Open / Closed / Merged / All), author, label, assignee, review.
- Saved views in a sidebar: Needs my review, My PRs, All open, Drafts, Recently merged, plus user-saved filters.
- The target branch is obvious on every row.
- Each reviewer is shown with their own status.
- Quick merge from the row.
- Clicking a PR opens the existing `DiffPage` for that PR only.

## Non-goals (v1)
- Jira issue mapping (the existing Jira-based diff stays exactly as is).
- Writing review comments or approving from this page (comment counts are shown only).
- Creating PRs.

## Anti-goals
- A list that is slower or less trustworthy than the IDE panel.
- A second copy of the diff view. `DiffPage` gets a PR mode; it isn't forked.
- Anything that changes a repo without the user's click (AGENTS.md).

## Approaches
| | Option | Trade-off |
|---|---|---|
| A | GitHub REST/search API for the list, local git for the diff | Needs its own token handling. Crew doesn't do this today. |
| B | Everything from the GitHub API | Large diffs truncate, and the diff view needs a new data source. |
| **C ✅** | **GitHub CLI (`gh`) for the list and merge, local git for the diff** | Crew already does this: `Crew.Core.Git.PullRequests` lists and merges through `gh`, and `DiffPage` diffs with local git. |

**Change from the earlier pick:** you chose A ("list from GitHub, diff from local git"). Reading Crew's code showed it already gets PRs and merges through `gh` (`PullRequests.cs`). AGENTS.md says to build on what exists, so the list uses `gh`, which calls the same GitHub API. The diff is still local git, as in A. The earlier worry that `gh` is fragile doesn't apply, because Crew already depends on it.

## Design

### 1. Data (`Crew.Core.Git.PullRequests`, extended)
- `ListAsync(repo, filter, ct)`: `gh pr list --state <open|closed|merged|all> --limit 100 --json number,title,headRefName,baseRefName,url,author,isDraft,labels,assignees,reviewRequests,latestReviews,reviewDecision,comments,additions,deletions,updatedAt,mergeable` with `--author/--label/--assignee/--search` from the filter. `--search` also carries the review filters (`review:required`, `review-requested:@me`, `reviewed-by:@me`, …).
- `PullRequest` record grows to hold those fields. `Parse` stays tolerant of missing fields.
- **Per-reviewer status:** each `latestReviews` entry gives that user's latest state (APPROVED → Approved, CHANGES_REQUESTED → Changes requested, COMMENTED → Commented). Each `reviewRequests` user with no review yet → Pending.
- **Combining repos:** run every repo in parallel (as `IssuePage` already does), merge the results, then sort by `updatedAt` desc. A repo that fails shows a toast naming it, and the other repos still show.
- Filter option lists (labels, assignees) come from `gh label list` / `gh api repos/{o}/{r}/assignees`, cached per repo for about 10 minutes.
- **Refresh:** on open, on the refresh icon, and on the normal poll. A cached list shows instantly while the new fetch runs.

### 2. Merge
- `MergeAsync(repo, number, method, deleteBranch, subject)`: today's `gh pr merge` plus `--delete-branch` when ticked and `--subject` for the commit message.
- The dialog only offers the methods the repo allows (`AllowedAsync`). The primary button is the remembered `Settings.MergeMethod`, the same as `IssuePage`'s split button, and the method picked here is remembered too.
- **Mergeable** means approved (`reviewDecision == APPROVED`), not a draft, and `mergeable == MERGEABLE`.
- **Feedback:** success shows a toast ("#843 squashed and merged into dev") and the row leaves the open views. A failure shows a toast with gh's message (`error: true`). Nothing is left written on the page.

### 3. Diff (`DiffPage`, PR mode): what opens when you click a PR
Mockup: the "#843 · Diff" tab (clicking a PR title in the list opens it).

- **Opening:** clicking a PR title opens a Crew tab (same tab mechanics as issues), titled `#843 · Diff`. A small "‹ Pull Requests" link at the top goes back to the list.
- **Data:** a new constructor/overload takes repo path + PR number.
  - It runs `git fetch origin pull/<n>/head:refs/crew/pr/<n>` and fetches the base branch.
  - It diffs **merge-base(base, PR head) → PR head**, the same as GitHub. These refs never touch the user's branches.
  - The Jira-issue mode is unchanged. Issue mode may compare against the tip of `dev`, so the two can differ for the same branch. That is expected.
- **Header** (replaces the issue key/branches header):
  - Title: `#843 · <PR title>` (the number in Text2).
  - Line 2: repo chip · `⎇ <source branch>` → target pill (same colours as the list's Into column) · by <author> · N files · +adds −dels · updated <time>.
  - Line 3: **REVIEWERS**, then each reviewer's avatar + name + their status pill · conflicts state ("No conflicts" in Success, or "Conflicts with dev" in Critical) · open conversation count.
  - Right: refresh icon, and an "Open on GitHub" icon (aria-label; no hover text).
- **Left panel** (same as today, scoped to one repo):
  - REVIEW WITH CLAUDE (primary, top).
  - A single repo group: repo name in its project colour, file count, `source → target`.
  - The folder tree with M/A/D letters and +/−. The selected file has the accent bar.
  - Bottom: RESOLVE ALL (outlined) and **MERGE** (primary, full width, merge glyph).
- **MERGE** opens the **same merge dialog** as the list's row icon: allowed methods only, remembered method primary, commit message, delete branch. It's enabled only when the PR is mergeable. When it isn't, the button is disabled, and the header's reviewer/conflict line already says why.
- **Diff pane:** unchanged from today.
  - Top bar: Modified/Added/Deleted pill, path, +/−, WHOLE FILE, "n of N differences" ↑ ↓, ← n/N files →.
  - Side-by-side with line numbers and folds ("734 unchanged lines").
  - New in PR mode: the side headers name the **base as `dev · merge-base <sha>`** and the head as `<branch> · <sha>`, so it's clear what is being compared.
- **Comments:** threads (Claude's and reviewers' from GitHub) show under their line, as Review mode does today, with REPLY / RESOLVE. In PR mode they're read from and posted to this PR directly. No Jira note is needed, since the page isn't tied to an issue.
- After a successful merge: a toast, the MERGE button and row icon disappear, and the header target pill reads "merged into dev".

### 4. UI (`PullRequestsPage`, WinUI, following AGENTS.md and the crew-ui skill)
```
 VIEWS              Pull Requests · Needs my review                               ⟳
 ▸ Needs my review 2  5 open · schools_backend, schools_web · fetched 1 min ago
   My PRs          0  [search…] [Repo ▾] [State: Open ✕] [Author ▾] [Label ▾] [Assignee ▾] [Review ▾]
   All open        5 ┌──────────────────────────────────────────────────────────────────────┐
   Drafts          1 │ TITLE · UPDATED ↓                 INTO ▾     REVIEWER ▾       DIFF      │
   Recently merged   │ ● [backend] Fix/instruct 1120 [bug] → main ⚠  (M) mohamad     +38 −12  ⑂ │
 REPOS               │   #852 · by saidasfour · ⎇ fix/… · 2h · 💬0      PENDING              │
 ☑ schools_backend   │   [backend] INSTRUCT-1085: Allow…   → dev     (M) mohamad    +176 −22  ⑂ │
 ☑ schools_web       │   #843 · by aya-shahal · ⎇ …     · 1d · 💬1      APPROVED             │
 + ADD REPO          └──────────────────────────────────────────────────────────────────────┘
 SAVED FILTERS
```
**Theme and components**
- All colours come from `Theme.Current` (Glance by default): `Page`/`Card`/`Card2`/`Border` surfaces; `Text1/2/3`; `Accent` for the primary button, the active view and focus; `Success`/`Warning`/`Critical` for status. No hard-coded hex.
- Pills use the `Pill` style (`Theme.Soft` tint, corner 4, 11 px semibold).
- Avatars use `WindowHelpers.Avatar`.
- Repo chips use the project's colour from Settings → Projects (`ProjectChoices`).

**Controls**
- Buttons use `CrewButton` (icon + short uppercase label): CANCEL, MERGE, SQUASH AND MERGE, ADD REPO.
- Filters use the shared pickers at `PickerHeight` (30):
  - author, assignee and reviewer: `PeoplePicker`
  - state and review: `GridPicker` with `Glyphs`
  - repo and label: `SearchPicker`
- Search is a plain TextBox.
- Loading shows skeleton rows (`Bone`/`SkeletonLines`). Messages are toasts only. No hover hint text on buttons.

**Table: 6 columns, no horizontal scroll**
1. Unread dot (Info colour; "updated since you last viewed").
2. **Title cell.** Line 1: repo chip, title, labels. Line 2 (Text2): `#n · by <author> · ⎇ <source branch> · <updated> · 💬 <comments>`. Long titles and branches end in "…".
3. **Into:** the target branch as a pill. `main`/`master` is Critical with ⚠, `staging`/`uat` is Warning, everything else is neutral (Card2 / Text2). The mapping is configurable per project.
4. **Reviewer:** one stacked entry per reviewer. Avatar on the left, **name on top, that reviewer's status pill under it**: Pending = Warning, Changes requested = Critical, Approved = Success, Commented = neutral. Show at most 3, then "+N". With none it shows "No reviewer" or "Draft · no reviewers".
5. **Diff:** `+adds` (Success) and `−dels` (Critical).
6. **Merge icon:** a 30 px icon button (git-merge glyph, Success colour), active only when mergeable. Otherwise it's greyed out and not focusable. Its accessible name gives the reason ("Can't merge: needs approval"), since Crew uses no hover hints.

- **Sorting:** Title/Updated, Into and Reviewer headers are buttons that sort.
- **Responsive:** below about 1180 px the Diff column and labels are hidden. Below about 960 px the sidebar collapses to its icon rail.

**Sidebar**
- Saved views (counts per view).
- Repo checkboxes that scope everything.
- "+ ADD REPO" (opens Settings → Projects).
- Saved filters, each with a ⋯ menu (rename/delete). They're stored in settings.

**Merge dialog**
- Opens anchored under the row (Flyout).
- Contents: "Merge #n?", repo chip, `⎇ source → target pill`, commit message (default `<title> (#n)`), "Delete branch after merge" (on by default), then CANCEL · MERGE · SQUASH AND MERGE (allowed methods only; the remembered one is primary).
- Focus goes to the primary button, Esc closes, and focus returns to the icon.

## Design-standards review (mockup, Glance theme)
**Passed**
- Layout fits 1280 and 1024 with no horizontal scroll.
- Headings are in order. Every input has a label. Saved views are real links with `aria-current`.
- Sortable headers are buttons with `aria-sort`. Filter pickers announce a popup.
- The dialog is modal, moves focus in, traps Tab, closes on Esc and restores focus.
- Status is never colour-only, because each pill carries words.

**Fails, in the Glance theme itself** (not this page): coloured text on its own `Theme.Soft` tint is below 4.5:1 at 11 px.
- `Critical` (#F05252) pills (→ main, Changes requested): 3.7:1
- Project-blue chip: 4.05:1
- `Critical` diff "−22" on a hovered row: 4.07:1

Fix (approved): theme-wide text-on-tint tokens. The values are in "Theme text-on-tint tokens" below.

## Calls I made (check these)
- `gh` instead of the raw API, to match `PullRequests.cs` (see Approaches).
- PR diffs fetched into `refs/crew/pr/*` so they never touch working branches.
- Comments and approvals are view-only in v1.
- Target-branch colours: main/master red, staging/uat amber, rest neutral.
- Merge requires approval and mergeable. Branch deletion is on by default (today's `MergeAsync` keeps branches, so this adds `--delete-branch`).

## Decided
- Layout E, with the merge icon and dialog (Cancel / Merge / Squash and merge), the Into column, and the per-reviewer column.
- Host: GitHub (confirmed by Crew's existing `gh` integration).

## Theme text-on-tint tokens (approved 2026-12-03)
New `Palette` fields `SuccessText`, `WarningText`, `CriticalText`, `InfoText`, `ReviewText`: the colour for text drawn on that status's `Theme.Soft` tint, or on a card or a hovered card. Each value is the status colour lightened (dark themes) or darkened (light themes) just enough to reach ≥ 4.5:1 on all four backgrounds (Soft over Card, Card, hovered Card, Soft over hovered Card).

| Palette | SuccessText | WarningText | CriticalText | InfoText | ReviewText |
|---|---|---|---|---|---|
| Glance | #4CC986 | #E8B931 | #F58989 | #7BB3FF | #B9A2FB |
| Slate | #50CA89 | #E8B931 | #F58989 | #7EB5FF | #BAA5FB |
| Midnight | #3DD68C | #F5C451 | #FF7A7A | #74ABFF | #C4B5FD |
| Graphite | #4ADE80 | #E9B949 | #F58D8D | #73B0FB | #B59EFB |
| Light | #197143 | #8A5406 | #B23030 | #2157CF | #7537DF |
| Paper | #296E42 | #845600 | #B13029 | #2D5DA8 | #6D4BB8 |

Project colours get text variants the same way (index-matched to `ProjectDark` / `ProjectLight`):
- ProjectDarkText: #7EB5FF, #BAA5FB, #2DD4BF, #F68EC5, #FBBF24, #A3E635, #FB9B4C, #44C1F8
- ProjectLightText: #2157CF, #7235DA, #0E6D65, #B31757, #8A5406, #426B0D, #AB390B, #03659B

## Left to the builder
Class and file names beyond `PullRequestsPage`, cache mechanics, pagination (load-more past 100), avatar images vs initials (initials, as `WindowHelpers.Avatar` does today, unless gh avatars are cheap).
