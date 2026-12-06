# Crew tools for agents (MCP)

## Intent

Agents Crew starts (merge commands, Run a command, Open with Claude, AI review, later the in-app terminal) should be
able to use all of Crew, not just the shell: open an issue in a Crew tab, show changes in Crew's Diff viewer instead
of printing a diff, work in Jira through Crew with full rights, and use what Crew knows (board, team, activity, action
cards, pull requests).

## Goals, non-goals, anti-goals

- Goal: one MCP server inside Crew whose tools cover Crew's capabilities, given to every Claude agent Crew starts.
- Goal: full Jira access through Crew, including edit and delete (decided by the owner).
- Goal: guidance with the tools, so the agent knows when to use Crew (e.g. "show diffs in Crew").
- Non-goal: OpenCode and Codex for now (no per-session MCP flag confirmed); they keep running as today.
- Non-goal: agents Crew didn't start. Nothing is added to the user's global Claude config or to any repo.
- Anti-goal: a way for other programs or web pages on the PC to delete Jira issues as the user.

## Constraints

- Crew's existing local API (`/api/*`) stays open as it is (AGENTS.md, "open on purpose").
- Destructive tools need no Crew-side confirm: Claude Code asks the user before each tool call unless they allow it.
- Tools act as the Jira user Crew signs in as. They never return the Jira token or the Relay key.

## Approaches

- **A. An MCP endpoint inside Crew (picked).** `http://127.0.0.1:<api port>/mcp` on Crew's local API server, served
  with the MCP SDK Crew already ships (`ModelContextProtocol` 2.4.0; `StreamableHttpServerTransport` works without
  ASP.NET). Tools run inside Crew, so they can open tabs and the Diff viewer directly.
- B. A separate `crew-mcp` stdio program forwarding to `/api/*`: every capability would need a REST endpoint too, and
  one more program to ship.
- C. A skill only, calling `/api/*` with curl: no tools, limited to what the REST API does.

The owner picked A.

## Design

**Endpoint and key.** `/mcp` on the same listener as `/api/*` (needs Settings → Local API on). Every `/mcp` request
must carry `Authorization: Bearer <key>`, else 401. The key: 32 random bytes made once, kept in Windows Credential
Locker as `Crew/Mcp`, never shown. A request without it gets 401 and nothing runs.

**Giving it to agents.** When Crew starts Claude (`ClaudeLauncher`), it adds `--mcp-config <file>`: a JSON file in
Crew's LocalState, `{"mcpServers":{"crew":{"type":"http","url":"http://127.0.0.1:<port>/mcp","headers":{"Authorization":"Bearer <key>"}}}}`,
written when the API starts. Not added when the local API is off.

**Guidance (the app skill).** The server's MCP `instructions` tell the agent what Crew is and when to use it: open
issues and diffs in Crew rather than printing them, read the board and activity from Crew, act in Jira through Crew's
tools. Each tool has its own description.

**Tools: 20, picked by the owner from a longer list** (each schema costs context in every session, so the set is
kept small). Names are `snake_case`; inputs are JSON objects; outputs JSON (the same shapes as `/api/*` where one
exists).

| Group | Tools |
|---|---|
| Show in Crew (3) | `open_issue(key)`; `open_diff(issue_key?, repo?, pr?)` (an issue's branches, or one pull request); `open_tab(name)` (inbox, pull_requests, reports, settings) |
| Jira read (4) | `search_issues(jql, max?)`; `get_issue(key)` (fields, description, status, assignee, and its comments with their ids); `get_transitions(key)`; `get_editable_fields(key)` |
| Jira write (8) | `create_issue(project, type, summary, description?, assignee?, fields?)`; `update_issue(key, fields?, description?)`; `add_comment(key, text)`; `edit_comment(key, id, text)`; `delete_comment(key, id)`; `transition(key, status)`; `assign(key, account_id)` (null unassigns); `delete_issue(key, delete_subtasks?)` |
| Crew knows (4) | `team()` (names and account ids); `board(member?)` (with what's in progress); `activity(since?, member?)`; `projects()` (added later: code folders and the Jira projects Crew watches, since agents couldn't tell which projects are the user's) |
| Git (2) | `list_prs(repo?, state?)`; `merge_pr(repo, number, method)` (GitHub's methods; then the usual follow-up) |

Left out (the agent can do without them, or `/api/*` still has them): changelog, issue types, statuses, priorities,
assignable users, attachments, AI issue drafting, action cards, unassigned, refresh, health, projects.

Edit comment, delete comment, delete issue and create issue go through the Jira client's `RawAsync` (no new client
methods).

**Added 2026-12-06 (24 tools), from an agent's report of what it missed** (`JiraTools` in `src/Crew.Core/Api`):
`get_changelog(key, fields?)` (who changed what, oldest first); `get_workflow(project, issue_type?)` (every status and
move per workflow, Jira admins only); `get_editable_fields` gives each field's type, allowed values and `set_as` (the
value shape `update_issue` takes); `search_issues(jql, fields?, max?, page_token?, count_only?)` (picked fields made
short, at most 100 a page); `transition` and `update_issue` take `keys` (up to 100, a result each); `get_issue(key,
properties?)` reads issue properties ("*" for all). Every tool's failure carries its own text (Jira's words), not the
SDK's "An error occurred invoking".

**Where the code is (as built).** `Crew.Core/Api/CrewMcp.cs`: the 20 tools, the instructions, and `ICrewMcpHost`
(Jira, open diff / PR diff / page, list and merge pull requests), which `AppHost` implements. `ApiServer` serves `/mcp`
(stateless streamable HTTP: POST only, answered as server-sent events; key compared in constant time). `LocalApi`
makes the key and writes `LocalState\crew-mcp.json`; `ClaudeLauncher` adds `--mcp-config` for Claude Code.

## Left to the builder

- Stateless vs session transport: the SDK's default for `StreamableHttpServerTransport`; sessions only if needed.
- Tool input schemas from the SDK's attributes or hand-written; descriptions one or two lines each.
- Tests in Crew.Core.Tests: auth (no key → 401, wrong key → 401, right key → tools/list), tools/list names, and a
  handler test per group against the existing fakes.
- `delete_issue` refuses an issue with subtasks unless `delete_subtasks: true` (Jira's own rule, passed through).
