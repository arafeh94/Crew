# Role Permissions Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Crew shows each person only the features their Microsoft job title allows, and setup asks only their role's steps.

**Architecture:** One permission table in Core (`Roles`) decided by job title; the app reads the title once per start (splash while waiting, up to 2 s), fixes `AppHost.Role` for the session, and each feature asks the table once when built. "Own" scopes come from the role-dependent Jira team (just me for Developer/Intern/Support, auto-mapped for the CEO).

**Tech Stack:** C# / .NET 8, WinUI 3, xUnit, Microsoft Graph (MSAL/WAM), Jira Cloud REST.

**Spec:** `docs/superpowers/specs/2026-12-04-role-permissions-design.md`

## Global Constraints

- Titles: `CEO`, `COO`, `Team Lead`, `Developer`, `Intern`; whole-title match, case ignored; anything else → Support.
- COO: every feature `All`/yes except `OwnClock` (and `WidgetClock`).
- Role read once per start; never on a timer; fixed for the session.
- Wait for the fresh title at most 2 s; splash only when the window is shown.
- No new Microsoft permission: `jobTitle` comes from `/me` with `User.Read`.
- Crew rules (`AGENTS.md`, repo conventions): theme colours only, `CrewButton`/`IconButton`, never PowerShell `Get-Content`/`Set-Content` on source (UTF-8), Core changes need tests, real Jira is live (reads only while testing).
- Build: `dotnet build src/Crew.App/Crew.App.csproj --nologo -c Debug -p:Platform=x64`. Tests: `dotnet test tests/Crew.Core.Tests`.

## Review Focus

1. A blank or unknown title, or Microsoft not connected: must land on Support, never on a wider role.
2. Offline start with a saved title: splash ends at 2 s and the saved role applies; no title ever saved → Support.
3. An existing install updated to this version (no saved title yet, Teams connected): one splash, correct role; required steps don't force setup again.
4. CEO with two Microsoft members of the same first name and Jira emails hidden: the email lookup or a unique name match only; never a guess.
5. A pinned Reports / Pull Requests tab restored at start for a role without access: it must not come back.

---

### Task 1: Roles and the permission table (Core)

**Files:**
- Create: `src/Crew.Core/Settings/Roles.cs`
- Test: `tests/Crew.Core.Tests/RolesTests.cs`

**Interfaces:**
- Produces: `enum Role { Ceo, Coo, TeamLead, Developer, Intern, Support }`; `enum Feature { OwnClock, TeamClock, Reports, Board, Assign, QuickIssue, ActionCards, TeamAlerts, DailyBrief, Inbox, Discord, PullRequests, Git, RunCommand, Widgets, WidgetClock }`; `enum Access { None, Own, All }`; `static Role Roles.FromTitle(string? title)`; `static Access Roles.For(Role, Feature)`; `static bool Roles.Can(Role, Feature)` (= `For != None`).

- [ ] **Step 1: Write the failing tests**
  - `FromTitle_matches_whole_titles_ignoring_case`: `"CEO"→Ceo`, `"coo"→Coo`, `" Team Lead "→TeamLead`, `"developer"→Developer`, `"Intern"→Intern`.
  - `FromTitle_sends_everything_else_to_Support`: `null`, `""`, `"Customer Support"`, `"Quality Assurance"`, `"Team Leader"`, `"Lead Developer"` → Support.
  - `Matrix_matches_the_spec`: a `[Theory]` row per cell of the spec's Permissions table (16 features × 6 roles), e.g. `(Ceo, Board, None)`, `(Developer, Board, Own)`, `(TeamLead, Reports, None)`, `(Support, Git, None)`, `(Intern, Git, All)`.
  - `Coo_has_everything_but_the_own_clock`: for every `Feature` value except `OwnClock`, `WidgetClock`: `Can(Coo, f)`; and `!Can(Coo, OwnClock)`.
- [ ] **Step 2: Run** `dotnet test tests/Crew.Core.Tests --filter RolesTests`. Expected: FAIL (types missing).
- [ ] **Step 3: Implement** `Roles` with the matrix as one switch/dictionary; COO handled by one rule so new `Feature` values default to `All` for COO.
- [ ] **Step 4: Run** the same filter. Expected: PASS.
- [ ] **Step 5: Commit** `feat(core): roles and permission table by job title`.

### Task 2: Setup steps by role (Core)

**Files:**
- Modify: `src/Crew.Core/Settings/Onboarding.cs`, `src/Crew.Core/Settings/Roles.cs`
- Test: `tests/Crew.Core.Tests/OnboardingTests.cs`, `tests/Crew.Core.Tests/RolesTests.cs`

**Interfaces:**
- Consumes: Task 1 `Role`.
- Produces: `Onboarding.Order = [Teams, Jira, Team, Projects, Branches, Ai, Widgets]`; `static IReadOnlyList<string> Roles.SetupSteps(Role)`; `Onboarding.Missing(CrewSettings, bool hasJiraToken, bool hasRelayKey, Role role)`; `Onboarding.AtStart(..., Role role)`; `Onboarding.Required(Role) : IReadOnlySet<string>` (Teams, Jira, Ai, plus Team for Coo/TeamLead).

- [ ] **Step 1: Failing tests**
  - `SetupSteps_follow_the_spec`: Ceo → [Teams, Jira, Ai, Widgets]; Coo/TeamLead → all seven; Developer/Intern → [Teams, Jira, Projects, Branches, Ai, Widgets]; Support → [Teams, Jira, Ai, Widgets].
  - `Microsoft_is_step_one`: `Onboarding.Order[0] == Teams`.
  - `Missing_skips_steps_the_role_does_not_have`: a Developer with an empty team is not asked `Team`.
  - `AtStart_forces_only_the_roles_required_steps`: Support missing Team → nothing forced; TeamLead missing Team → [Team].
  - Update existing `OnboardingTests` to pass a role (use `Role.Coo` where they mean "everything").
- [ ] **Step 2: Run** `--filter "OnboardingTests|RolesTests"`. Expected: FAIL.
- [ ] **Step 3: Implement**; `Required` replaces the fixed set; `Missing` filters `Order` by `SetupSteps(role)`.
- [ ] **Step 4: Run**. Expected: PASS. Full suite green.
- [ ] **Step 5: Commit** `feat(core): setup steps by role, Microsoft first`.

### Task 3: Read the job title (Core + app service)

**Files:**
- Modify: `src/Crew.Core/Teams/ShiftsClient.cs`, `src/Crew.Core/Settings/CrewSettings.cs`, `src/Crew.App/Services/TeamsClock.cs`, `src/Crew.App/Services/AppHost.cs`
- Test: `tests/Crew.Core.Tests/ShiftsClientTests.cs`

**Interfaces:**
- Produces: `record Me(string Id, string? JobTitle)`; `Task<Me> ShiftsClient.MeAsync(ct)` (selects `id,jobTitle`); `CrewSettings.JobTitle : string?` (null = never read); `Task<string?> TeamsClock.ReadTitleAsync(TimeSpan wait)` (fresh title, saved to settings; returns the saved one on timeout/failure); `AppHost.Role : Role` (set once by `AppHost.FixRole(string? title)`; later calls ignored).
- Callers of `MeAsync` in `TeamsClock` (`FindOpenAsync`, `LoadTeamAsync`, `LoadDayAsync`, `BreakAsync`) use `.Id`.

- [ ] **Step 1: Failing tests** `MeAsync_reads_id_and_job_title` (fake handler returns `{"id":"u1","jobTitle":"Team Lead"}`, asserts the request has `$select=id,jobTitle`), `MeAsync_without_a_title_gives_null`.
- [ ] **Step 2: Run** `--filter ShiftsClientTests`. Expected: FAIL.
- [ ] **Step 3: Implement**; `ReadTitleAsync` races the Graph read against `wait`, saves a fresh title with `SettingsStore` (load, set, save, as `SaveConnection` does), and never shows UI (silent token only). Not connected → returns `Settings.JobTitle`.
- [ ] **Step 4: Run** tests, then the app build. Expected: PASS, build succeeds.
- [ ] **Step 5: Commit** `feat: read the Microsoft job title once per start`.

### Task 4: Startup with splash

**Files:**
- Create: `src/Crew.App/Views/SplashWindow.cs`
- Modify: `src/Crew.App/App.xaml.cs`

**Interfaces:**
- Consumes: Task 3 `ReadTitleAsync`, `AppHost.FixRole`; existing `BuildingAnimation`.
- Produces: role fixed before `MainWindow` is constructed on every start path.

- [ ] **Step 1:** In launch, before `MainWindow` is built: if the window will show (default/protocol activation, not `StartupTask` or the Widgets COM start), open `SplashWindow` (small centred window, page colour, `BuildingAnimation("Crew")`), `await ReadTitleAsync(2 s)`, `FixRole`, close splash, then continue as today. Tray/COM paths: same await without splash.
- [ ] **Step 2:** First run (onboarding shown): no wait; the wizard's Teams step calls `ReadTitleAsync` and `FixRole` after it connects (Task 7).
- [ ] **Step 3:** Build; run Crew from the build output (not installed) and watch: splash shows briefly, then the window. Offline (Wi-Fi off): splash ends at ~2 s.
- [ ] **Step 4: Commit** `feat: splash while Crew reads your role at start`.

### Task 5: The Jira team per role (Core + app)

**Files:**
- Create: `src/Crew.Core/Teams/TeamMapping.cs`
- Modify: `src/Crew.Core/Teams/ShiftsClient.cs` (`Member` gains `Email`), `src/Crew.Core/Jira/JiraClient.cs` (+ interface, `FakeJira`), `src/Crew.App/Services/AppHost.cs`
- Test: `tests/Crew.Core.Tests/TeamMappingTests.cs`, `ShiftsClientTests.cs`

**Interfaces:**
- Produces: `record Member(string UserId, string Name, string? Email = null)`; `Task<JiraUser?> IJiraClient.UserByEmailAsync(string email, ct)` (`GET /rest/api/3/user/search?query=<email>`, exactly one active `atlassian` user or null); `static Task<IReadOnlyList<TeamMember>> TeamMapping.MapAsync(IReadOnlyList<Member> members, Func<string, Task<JiraUser?>> byEmail, IReadOnlyList<JiraUser> jiraPeople)` (email first, then `WorkHours.Match`-style unique name match, unmatched dropped); `AppHost.EffectiveTeam()` applied at start: Developer/Intern/Support → `[Settings.Me()]`; Ceo → mapped list saved to `Settings.Team`; Coo/TeamLead → unchanged.

- [ ] **Step 1: Failing tests** `Maps_by_email_first`, `Falls_back_to_a_unique_name`, `Drops_an_ambiguous_name`, `MembersAsync_reads_email`.
- [ ] **Step 2: Run** `--filter "TeamMappingTests|ShiftsClientTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.** CEO mapping runs in the background after start (Jira people for the name fallback: `AssignableUsersAsync` over `ProjectKeys`), saves `Settings.Team`, then `Changed`.
- [ ] **Step 4: Verify the email lookup on the real site** with one read-only request for a known colleague's email (ask the user first; real Jira is live). Record the result in the ledger; if search by hidden email returns nothing, rule: name fallback only, and tell the user.
- [ ] **Step 5: Run** tests and build. Expected: PASS.
- [ ] **Step 6: Commit** `feat: Jira team per role (just me, or mapped from Microsoft for the CEO)`.

### Task 6: The gates in the app

**Files (each gate asks `Roles.For(AppHost.Role, …)` once when built):**
- `src/Crew.App/Views/MainWindow.cs`: top bar — Reports (`ShowReports` also needs `Reports`), Pull Requests (`ShowPrs` also needs `PullRequests`), Run (`RunCommand`), Discord (`Discord`), Inbox (`Inbox`); `RenderBoard`/`RenderViewFilter`: `Board == Own` → treat as `BoardMineOnly` and hide the view picker; `Board == None` → CEO Home (team clock list + Reports button).
- `src/Crew.App/Views/MainWindow.Pins.cs`: a pinned tab whose feature is denied isn't restored.
- `src/Crew.App/Views/ClockButton.cs`: `_myChip` only with `OwnClock`; `_teamChip`, strip and bell only with `TeamClock`.
- `src/Crew.App/Services/TeamsClock.cs`: skip `LoadTeamAsync` without `TeamClock`; `ClockInAsync`/`ClockOutAsync`/`BreakAsync` no-op without `OwnClock`.
- `src/Crew.App/Services/PollLoop.cs`: `Notify` drops toasts when `TeamAlerts == None`.
- `src/Crew.App/Views/IssuePage.cs`: Plan with Claude, Open with Claude, Create git branch only with `Git`.
- `src/Crew.App/Services/WidgetHost.cs`: `"clock"` case throws `ArgumentException("not available for your role")` without `WidgetClock`.
- `src/Crew.App/Views/SettingsPage.cs`: Team section only with the `Team` setup step; Projects section only with `Git`.

- [ ] **Step 1:** Implement the gates file by file; build after each file.
- [ ] **Step 2:** Manual check with a temporary title override: set `JobTitle` in settings.json to each title in turn, restart, and compare each screen with the spec table. (Restore the real title afterwards.)
- [ ] **Step 3: Commit** `feat: show each role only its features`.

### Task 7: Setup wizard by role

**Files:**
- Modify: `src/Crew.App/Views/SettingsPage.Onboarding.cs`, `src/Crew.App/App.xaml.cs`

**Interfaces:**
- Consumes: Task 2 `Roles.SetupSteps`, `Onboarding.AtStart(..., role)`; Task 3 `ReadTitleAsync`, `FixRole`.

- [ ] **Step 1:** Teams step first; after it passes, read the title, `FixRole`, and recompute the remaining steps from `SetupSteps(role)`. CEO/COO keep the team pick (it is the team whose status they see); its note no longer mentions clocking in for them.
- [ ] **Step 2:** `App.xaml.cs` passes the role into `Onboarding.AtStart`.
- [ ] **Step 3:** Build; Settings → Run setup with a CEO title override: Teams, Jira, AI, Widgets only.
- [ ] **Step 4: Commit** `feat: setup asks only your role's steps`.

### Task 8: End-to-end check with the user

- [ ] Ask before installing over the user's Crew. Then walk the spec table with them, one role at a time (title override), plus: offline start, first run in a clean profile, and the CEO report people.
