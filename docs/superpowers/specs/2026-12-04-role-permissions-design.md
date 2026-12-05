# Role permissions: what each job title sees in Crew

## Intent

Crew shows the same app to everyone today. The company has fixed roles (CEO, COO, Team Lead, Developer, Intern,
Customer Support, Quality Assurance) and each needs a different slice: the CEO follows attendance and reports, not
Jira tasks; leads run the board; developers work their own tasks; support and QA never touch git. Crew reads the
person's job title from Microsoft (filled in by the company's admin in Entra) and shows only what that role needs.

## Goals, non-goals, anti-goals

- Goal: one permission table, decided by job title, that every feature asks.
- Goal: setup asks each role only the steps it needs.
- Non-goal: data security. Crew is a local app on each person's PC with their own Jira and Microsoft sign-in; the
  gate decides what Crew shows and offers, not what the account can reach.
- Anti-goal: a role check spread through the code, or a role that changes while the app runs.
- Anti-goal: a list of allowed titles anyone can edit in their own Settings.

## Roles

From Microsoft Graph `/me` `jobTitle` (needs only `User.Read`, already granted), matched whole, case ignored:

| Title | Role |
|---|---|
| `CEO` | Ceo |
| `COO` | Coo |
| `Team Lead` | TeamLead |
| `Developer` | Developer |
| `Intern` | Intern |
| anything else, blank, not connected to Microsoft (Customer Support, Quality Assurance, typos, new titles) | Support |

## Permissions

| Feature | CEO | COO | Team Lead | Developer | Intern | Support |
|---|---|---|---|---|---|---|
| Own clock (clock in/break/out, today's hours) | no | no | yes | yes | yes | yes |
| Team clock status (strip, team list, attendance bell) | yes | yes | yes | no | no | no |
| Monthly reports | yes | yes | no | no | no | no |
| Home board | none (CEO Home) | all | all | own | own | own |
| Assign / Give work | yes | yes | yes | yes | yes | yes |
| Quick issue | yes | yes | yes | yes | yes | yes |
| AI action cards | all | all | all | own | own | own |
| Teammate alerts | none | all | all | own | own | own |
| Daily team brief | yes | yes | yes | yes | yes | yes |
| Inbox | no | yes | yes | yes | yes | yes |
| Discord meet | no | yes | yes | yes | yes | yes |
| Pull Requests (diffs, merge) | no | yes | yes | no | no | no |
| Git on tasks (Create git branch, Plan/Open with Claude) | no | yes | yes | yes | yes | no |
| Run project command | no | yes | yes | no | no | no |
| Widgets (build, install) | yes | yes | yes | yes | yes | yes |
| Widget clock actions (`crew.clock`) | no | no | yes | yes | yes | yes |

- The COO gets everything, always, including features added later, except the own clock.
- "Own" = the signed-in Jira user's tasks (Crew already knows the Jira account: `MyAccountId`). No name mapping.

### Setup steps by role (Microsoft first)

| Step | CEO | COO | Team Lead | Developer | Intern | Support |
|---|---|---|---|---|---|---|
| Microsoft Teams | yes | yes | yes | yes | yes | yes |
| Jira | yes | yes | yes | yes | yes | yes |
| Team (pick Jira people) | no | yes | yes | no | no | no |
| Project folders, base branches | no | yes | yes | yes | yes | no |
| AI | yes | yes | yes | yes | yes | yes |
| Widgets (optional) | yes | yes | yes | yes | yes | yes |

Required (forced at start until done): Microsoft Teams, Jira, AI, and Team for COO and Team Lead. First-run-only
behaviour of optional steps is unchanged.

## How access is checked

- Core: `Role`, `Feature`, `Access { None, Own, All }`; `Roles.FromTitle(title)`, `Roles.For(role, feature)`,
  `Roles.Can(role, feature)`, `Roles.SetupSteps(role)`. One table; tests cover every cell above.
- App: `AppHost.Role`, fixed for the session. Each gate asks `Can`/`For` once when its view is built. No role
  events, no re-checks while running. A lookup in memory: no performance cost.

## Where the role comes from

- `ShiftsClient.MeAsync` also selects `jobTitle` (the call Crew already makes). The last title read is saved in
  settings (`JobTitle`).
- Read once per app start, never every 5 minutes. A title changed in Entra applies at the next start.
- Started by the user (window shows): a **splash** (Crew's existing logo animation, page colour, no white flash)
  while Crew waits up to 2 s for the fresh title; then the window opens with that role. Slow or offline: the saved
  title.
- Started to tray (Windows sign-in) or by the Widgets board: no splash; the same read (up to 2 s) happens before
  anything role-based is built.
- First run (no saved title): setup's Microsoft step (now step 1) reads it; it applies when setup finishes.

## The Jira team per role

Everything downstream (board, alerts, action cards, brief, reports) already works on `Settings.Team`. Instead of
special cases, the team itself depends on the role:

- COO, Team Lead: the team they pick (as today).
- Developer, Intern, Support: just themselves. "Own" board, alerts, cards and brief follow from that.
- CEO: filled automatically at start from the Microsoft Teams team's members, each found in Jira by **email**
  (same company email on both), falling back to today's name matching (`WorkHours.Match`). The CEO picks nothing.
  To verify while building: Jira's user search finds a user by email even when their profile hides it.

## Approaches considered

- Gate by job title (picked): the admin already fills titles; no new permission.
- Entra app role (`Crew.Lead`): built for yes/no access, but one more thing to manage; not wanted.
- Reporting line (`/me/directReports`): leads see their own people; not wanted.

## Decided along the way

- Team clock data is not read at all for roles without Team clock status (no calls for nothing). Builder's call,
  recorded here.
- A widget's `crew.clock(...)` for CEO and COO answers "not available for your role".

## Left to the builder

- What the CEO's Home looks like beyond "team clock + a way to reports".
- Exact wording on hidden-feature edge cases (a pinned Reports tab, an open PR tab) as long as they close quietly.
