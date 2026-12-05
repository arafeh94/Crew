# Custom merge methods

## Intent

Merging a pull request in Crew means GitHub's merge, squash or rebase. The owner wants to define their own merge
methods too: a command with placeholders, run by a program (a shell or an agent such as Claude running a `/merge`
skill), offered next to GitHub's methods on every merge button in Crew.

## Goals, non-goals, anti-goals

- Goal: the user marks any project command as a merge method (a checkbox), and it shows on the merge button.
- Goal: every merge button in Crew works the same way and offers the same methods.
- Non-goal: knowing what a command does. Crew runs it; it doesn't know about any skill or program in particular.
- Anti-goal: anything built around one use case (one skill, one program, one repo).

## Approaches

- **A. A "Use as merge method" checkbox on project commands (picked).** One editor, one concept: the method is a
  project command, so it has its program, project and placeholders already, and shows for that project's pull requests.
- **B. Its own "Merge methods" list in Settings.** Methods could serve every project, but it duplicates project
  commands.

The user picked A.

## Design

**Settings → Projects → Commands.** Each command gets a checkbox, **Use as merge method**. A ticked command is a merge
method for its project's pull requests, titled by the command's title. Nothing else about commands changes: they still
show in the header's Run a project command too.

**Placeholders.** Filled by Crew from the pull request: `{pr}` (number), `{title}`, `{head}` (its branch), `{base}`
(target branch), `{repo}` (owner/name), `{url}`, `{issue}` (Jira key in its title or branch, empty if none). Kept from
project commands: `{branch}` / `{branch:Label}` picked from the base branches, and any other `{…}` typed when it runs
(asked once, before it starts).

**Running.** The same way a project command runs: a shell runs the command in the pull request's project folder; an
agent starts there with the command as its first message.

**One merge button everywhere.** A shared split button: the main part runs the method last picked, the arrow lists
GitHub's methods the repo allows, then the project's commands ticked as merge methods. The pick is remembered (setting
`MergeMethod` holds a GitHub id or a custom method's id). It replaces:
1. the issue page's Merge | ▾ (merge, squash, rebase);
2. the merge dialog's per-method buttons (Pull Requests list merge icon, Diff tab's Merge); the commit message and
   "Delete branch after merge" apply to GitHub's methods only;
3. the Diff tab's fixed "Squash and merge" for an issue's open pull requests: the chosen method runs once per
   pull request.

**After a custom method.** Crew doesn't assume it merged. It keeps checking the pull request on GitHub (the existing
refresh); once GitHub shows it merged, it does what it does after its own merges (move the task to QA when ticked,
note it on Jira). A toast says the method was started.

## Left to the builder

- The checkbox follows the project commands editor and Crew's UI rules (AGENTS.md, crew-ui skill). Setting:
  `ProjectCommand.Merge` (bool). A custom method's id in `MergeMethod`: `cmd:<project>|<title>`.
- Placeholder parsing extends `CommandInputs` (Crew.Core) with the pull request values; tests in Crew.Core.Tests.
- A deleted or unticked command that was last picked falls back to "merge".
