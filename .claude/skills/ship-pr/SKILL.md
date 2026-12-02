---
name: ship-pr
description: How a collaborator ships a change to Crew - always as a pull request, never a push to main. Use when a collaborator (anyone but the owner, arafeh94) asks to "ship", commit and push, or hand in work on Crew.
---

# Ship a change to Crew (collaborators): always a pull request

For collaborators, shipping Crew work means opening a pull request against `main`. A collaborator never pushes to
`main` directly and never merges their own pull request: the owner (arafeh94) reviews and merges. Only the owner ships
straight to `main`.

## Steps

1. **Start from the latest main.**
   ```powershell
   git fetch origin
   git checkout -b <short-topic> origin/main
   ```
   If you already have a branch, rebase it on `origin/main` first. One topic per branch.

2. **Check it.**
   - `dotnet test tests\Crew.Core.Tests` passes. A change to Crew.Core logic comes with a test.
   - `powershell -ExecutionPolicy Bypass -File build\package.ps1 -Install` ends with `0 Error(s)` and `Installed.`
   - The change works in the running app (see "Dev loop" in AGENTS.md). Say in the PR if you couldn't check it.
   - `git diff` has no secrets: no Jira API token, no Relay key, nothing from `%LOCALAPPDATA%\Packages\Crew_*`.

3. **Commit.** A short title (what changed), then a few lines on why. Agents end the message with their
   `Co-Authored-By:` line.

4. **Push the branch and open the pull request.**
   ```powershell
   git push -u origin <short-topic>
   gh pr create --base main --title "<what changed>" --body "<what, why, how you checked it>"
   ```
   The body says what changed, why, and how it was checked (tests, build, what you looked at in the app).

5. **Stop there.** Give the pull request link. Don't merge it, and don't push to `main`.

## Never

- `git push origin main`, or any push to `main`.
- Force-pushing someone else's branch, or `main`.
- Merging your own pull request.
- Skipping hooks (`--no-verify`) or signing.
