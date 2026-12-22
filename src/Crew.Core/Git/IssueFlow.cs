using Crew.Core.Widgets;

namespace Crew.Core.Git;

/// <summary>The steps from a Jira issue to its pull request, in a thread started from the issue.</summary>
public enum IssueStep { Plan, Build, Test, Pr, Jira }

/// <summary>
/// A thread started from an issue (its Start plan) carries the issue to a pull request one step at a time: Plan, Build,
/// Test, PR, Jira. Each is a click, never run by itself, and any can be skipped: the next one offered is the one after
/// the furthest done. What's done is read from the thread itself (its turns, its PR, its marks).
/// </summary>
public static class IssueFlow
{
    public static readonly IReadOnlyList<IssueStep> Steps = [IssueStep.Plan, IssueStep.Build, IssueStep.Test, IssueStep.Pr, IssueStep.Jira];

    /// <summary>Marks a thread keeps: its plan went to the issue as a comment; the issue heard how it ended.</summary>
    public const string PlanPosted = "plan-posted", Reported = "jira";

    /// <summary>What the Test step asks (in Auto): the repo's tests run, and what fails gets fixed.</summary>
    public const string TestRequest = "Run this repository's tests. If any fail, fix the code (or a test that is wrong) and run them again until they pass. Then say how many passed.";

    public static string Label(IssueStep s) => s switch
    {
        IssueStep.Plan => "Plan",
        IssueStep.Build => "Build",
        IssueStep.Test => "Test",
        IssueStep.Pr => "PR",
        _ => "Jira",
    };

    /// <summary>
    /// The steps the thread has done: Plan, an answer given read only; Build, a change Claude committed; Test, the test
    /// request answered; PR, a pull request from its branch; Jira, the issue told.
    /// </summary>
    public static IReadOnlySet<IssueStep> Done(GitThread t, string changeRole = "change")
    {
        var done = new HashSet<IssueStep>();
        var turns = t.Turns;
        if (turns.Any(x => x.Role == ChatTurn.Claude && x.ReadOnly && x.Error is null && x.Text.Length > 0)) done.Add(IssueStep.Plan);
        if (turns.Any(x => x.Role == changeRole && x.Plan is [_, _, _, { Length: > 0 }, "committed", ..])) done.Add(IssueStep.Build);
        var asked = turns.ToList().FindLastIndex(x => x.Role == ChatTurn.User && x.Text == TestRequest);
        if (asked >= 0 && turns.Skip(asked + 1).Any(x => x.Role != ChatTurn.User && x.Error is null)) done.Add(IssueStep.Test);
        if (t.PrNumber is not null) done.Add(IssueStep.Pr);
        if (t.Marked(Reported)) done.Add(IssueStep.Jira);
        return done;
    }

    /// <summary>The step to offer: the one after the furthest done (a skipped one stays skipped); null once Jira is done.</summary>
    public static IssueStep? Next(IReadOnlySet<IssueStep> done)
    {
        var furthest = Steps.Select((s, i) => (s, i)).Where(x => done.Contains(x.s)).Select(x => x.i).DefaultIfEmpty(-1).Max();
        return furthest + 1 < Steps.Count ? Steps[furthest + 1] : null;
    }

    /// <summary>
    /// Build on the repo's main branch makes the issue's branch first (Claude's change goes there, not on main): when
    /// the thread is on <paramref name="main"/> and nothing is built yet.
    /// </summary>
    public static bool NeedsBranch(string branch, string? main, IReadOnlySet<IssueStep> done) =>
        !done.Contains(IssueStep.Build) && main is not null && branch == main;

    /// <summary>A pull request's title with the issue's key first (how Jira links it), once.</summary>
    public static string PrTitle(string key, string title)
    {
        title = title.Trim();
        return title.StartsWith(key, StringComparison.OrdinalIgnoreCase) ? title : $"{key}: {title}";
    }

    /// <summary>The thread's title without Start plan's "Plan KEY: " (what the work is).</summary>
    public static string Topic(string key, string title)
    {
        var lead = $"Plan {key}:";
        return title.StartsWith(lead, StringComparison.OrdinalIgnoreCase) ? title[lead.Length..].Trim() : title.Trim();
    }

    /// <summary>Post plan's comment on the issue: the plan as Claude wrote it, said to come from Crew.</summary>
    public static string PlanComment(string plan) => "Plan (from Crew's Ask Claude):\n\n" + plan.Trim();

    /// <summary>
    /// What the thread's model is asked for Update Jira: a short comment for the issue from the conversation (what
    /// changed, how it was checked, the pull request), plain text, to edit before it posts.
    /// </summary>
    public static string ReportQuestion(string? key, string? prLine, IReadOnlyList<string>? commits = null) =>
        (key is null ? "Write a short summary of what was done in this conversation, to share with the team: one line on the change, then "
            : $"Write a short comment for Jira issue {key} saying what was done in this conversation: one line on the change, then ") +
        "two to four short bullet points (\"· \") on what changed and how it was checked (tests)." +
        (commits is { Count: > 0 } ? " Then these commit lines as they are:\n" + string.Join("\n", commits) + "\n" : "") +
        (prLine is null ? "" : $" End with this line as it is: {prLine}") +
        " Plain text, no Markdown headings, no greeting, nothing but the comment.";

    /// <summary>Share's Copy (spec 8): the thread's summary as Markdown, under its title, its "· " points as a list.</summary>
    public static string Markdown(string title, string summary)
    {
        var lines = summary.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimStart().StartsWith("\u00B7 ", StringComparison.Ordinal) ? "- " + l.TrimStart()[2..] : l);
        return $"### {title.Trim()}\n\n{string.Join("\n", lines).Trim()}\n";
    }

    /// <summary>The pull request's line for the Jira comment: "PR #891: title" and its link.</summary>
    public static string PrLine(int number, string title, string? url) =>
        url is { Length: > 0 } ? $"PR #{number}: {title.Trim()} {url}" : $"PR #{number}: {title.Trim()}";
}
