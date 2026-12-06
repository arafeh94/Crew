using System.Text.RegularExpressions;

namespace Crew.Core.AppChanges;

/// <summary>
/// What the agent is told in a change's rounds. The clone and branch are the change's own; any other copy of Crew on
/// the PC (the user's clone) is never touched.
/// </summary>
public static partial class AppChangePrompt
{
    /// <summary>Self heal's answer when the log shows nothing worth fixing (and nothing was asked).</summary>
    public const string NothingToFix = "NOTHING TO FIX";

    /// <summary>What the "open a pull request" round shows as the user's side.</summary>
    public const string PullRequestAsk = "It works: open a pull request.";

    /// <summary>The rules every round that changes code follows.</summary>
    private static string Rules(string clone, string branch) => $"""
        You are changing Crew, a WinUI 3 / .NET 8 Windows app for a team that works in Jira (C# in src\Crew.App and
        src\Crew.Core, tests in tests\Crew.Core.Tests). The user runs Crew on this PC. Rules:
        - Work only in the clone at {clone}, on the branch {branch}. Never touch another copy of Crew on this PC.
        - Building needs the .NET 8 SDK (`dotnet --list-sdks` shows 8.x). If it is missing, change nothing and reply
          that it's needed: winget install Microsoft.DotNet.SDK.8
        - Read AGENTS.md in the clone first and follow it: its UI rules, shared components and file encoding. For
          anything people see, follow .claude/skills/crew-ui/SKILL.md too.
        - A change to Crew.Core logic comes with a test.
        - Check it the way AGENTS.md says: `dotnet test tests\Crew.Core.Tests` passes and
          `dotnet build src\Crew.App\Crew.App.csproj -c Release -p:Platform=x64` builds.
        - Commit on {branch} (locally) with a message saying what changed and why.
        - Don't install Crew, don't start or stop it, and don't push: when you are done, Crew asks the user to restart
          it on your build and then asks them whether it works.
        - Don't ask questions: make sensible choices. Reply with two or three short lines: what you found and what you
          changed.
        """;

    private static string Setup(string clone, string branch, string origin, string? start) => $"""
        Set up first:
        1. If {clone} doesn't exist: git clone {origin} "{clone}"
        2. In the clone: git fetch origin, then git switch -C {branch} {StartAt(start)} (the clone is only for these
           changes: leftovers from an earlier one can go, with git reset --hard and git clean -fd).
        """;

    /// <summary>
    /// Where the branch starts: the commit the running Crew was built from, so the agent changes the code the user
    /// runs (and Restart keeps everything that build has); origin/main when that isn't known or isn't on origin.
    /// </summary>
    private static string StartAt(string? start) => string.IsNullOrWhiteSpace(start) ? "origin/main"
        : $"{start} (the commit the running Crew was built from; if git doesn't know it after the fetch, origin/main)";

    /// <summary>The task: heal from the log (and the user's words, if any), or build the idea.</summary>
    private static string Task(AppChangeKind kind, string request, string log)
    {
        var asked = request.Trim();
        if (kind == AppChangeKind.Idea) return "Build this into Crew:\n" + asked;
        var heal = $"""
            Heal Crew: read its log at {log} (newest lines at the end; the file is kept under 1 MB). Find the errors
            and failures it shows (exceptions, "failed", errors from Jira, git, Relay or WebView2, timeouts), group the
            ones with one cause, and fix the causes in the code. Skip what isn't Crew's fault (the network was down, a
            wrong password the user typed) and what only happened once long ago.
            If nothing in it is worth fixing{(asked.Length > 0 ? " and the user's words below name nothing to fix" : "")},
            change nothing and start your reply with {NothingToFix}.
            """;
        return asked.Length == 0 ? heal
            : heal + "\n\nThe user adds (do this first: it may be a problem to fix, or how to go about it):\n" + asked;
    }

    /// <param name="origin">Where to clone Crew from (the user's clone's origin).</param>
    /// <param name="log">Crew's crew.log.</param>
    /// <param name="start">The commit the running Crew was built from, or null: the branch starts from origin/main.</param>
    public static string First(AppChangeKind kind, string request, string clone, string branch, string origin, string log, string? start = null) =>
        $"{Rules(clone, branch)}\n\n{Setup(clone, branch, origin, start)}\n\n{Task(kind, request, log)}";

    /// <summary>"Not yet": the user restarted on the build and it doesn't work yet.</summary>
    public static string Again(string feedback, string clone, string branch) => $"""
        The user restarted Crew on your build. It isn't right yet: {feedback.Trim()}
        Change it in {clone} on {branch} the same way: test, build, commit. Don't install and don't push. Reply with two
        or three short lines.
        """;

    /// <summary>A fresh task for a change whose Relay task was lost: the rules again, and the work so far is on the branch.</summary>
    public static string Fresh(AppChangeKind kind, string request, string now, string clone, string branch, string origin, string log, string? start = null) => $"""
        {Rules(clone, branch)}

        Earlier rounds of this may be committed on {branch} in {clone}: carry on from there.
        1. If {clone} doesn't exist: git clone {origin} "{clone}"
        2. If the branch {branch} exists in the clone: git switch {branch}. Else: git fetch origin, then
           git switch -C {branch} {StartAt(start)}.

        What this is about:
        {Task(kind, request, log)}

        Now: {now.Trim()}
        """;

    /// <summary>The user confirmed it works: push the branch and open the pull request.</summary>
    public static string PullRequest(AppChangeKind kind, string clone, string branch) => $"""
        The user restarted Crew on your build and says it works. Open a pull request:
        1. In {clone}, commit anything left on {branch}.
        2. Push it: git push -u origin {branch}. If you may not push to origin, run gh repo fork --remote
           --remote-name fork and push to fork instead.
        3. gh pr create --base main --head {branch} (with <fork owner>:{branch} when you pushed to a fork). Title:
           {(kind == AppChangeKind.Heal ? "what was fixed" : "the feature")}. Body: {(kind == AppChangeKind.Heal ? "what was wrong (and what the log showed)" : "what the feature does")}, what changed, and how it
           was checked (the tests, the build, and the user tried it in the running app). End the body with: Opened
           from Crew's {(kind == AppChangeKind.Heal ? "Self heal" : "Idea!")}.
        Don't merge it. Reply with the pull request's URL on the last line.
        """;

    /// <summary>Self heal's agent found nothing to fix.</summary>
    public static bool SaysNothing(string? answer) =>
        answer is not null && answer.TrimStart().StartsWith(NothingToFix, StringComparison.OrdinalIgnoreCase);

    /// <summary>The last GitHub pull request URL in the agent's answer, or null.</summary>
    public static string? PrUrl(string? answer) =>
        answer is null ? null : PrPattern().Matches(answer).LastOrDefault()?.Value;

    [GeneratedRegex(@"https://github\.com/[\w.-]+/[\w.-]+/pull/\d+")]
    private static partial Regex PrPattern();
}
