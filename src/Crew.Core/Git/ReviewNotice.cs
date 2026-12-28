using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>
/// The notification for a finished Claude review, in the Inbox and on Windows, shaped like the Inbox's other rows:
/// "Claude finished reviewing {title}", then Claude's assessment and how many comments it added. A click opens what
/// was reviewed: the pull request's diff (as a <see cref="PrPrefix"/> target), or the issue.
/// </summary>
public static partial class ReviewNotice
{
    /// <summary>The start of a target naming a pull request: "pr:{repo folder}#{number}".</summary>
    public const string PrPrefix = "pr:";

    public const string Finished = "Crew AI finished reviewing ";
    public const string Couldnt = "Crew AI couldn't review ";

    /// <summary>The longest assessment shown; Claude's full verdict is on the diff.</summary>
    public const int AssessmentMax = 220;

    public static (string Title, string Body, string? Target) For(ReviewProgress p)
    {
        var what = string.IsNullOrWhiteSpace(p.Title) ? p.Key : p.Title.Trim();
        if (p.State == ReviewState.Failed) return (Couldnt + what, p.Error ?? "The review stopped before it finished.", Target(p));
        static string S(int n, string word) => $"{n} {word}{(n == 1 ? "" : "s")}";
        var count = p.Comments == 0 ? "No comments added" : $"{S(p.Comments, "comment")} added on {S(p.CommentedFiles, "file")}";
        if (p.Failed > 0) count += $"; {S(p.Failed, "file")} couldn't be read";
        if (p.Refused > 0) count += $"; GitHub didn't take {p.Refused}, kept in Crew";
        if (p.FilesOnly) count += "; the check across files didn't finish";
        return (Finished + what, Assessment(p.Verdict) is { } a ? a + "\n" + count : count, Target(p));
    }

    /// <summary>Claude's verdict cut to its first sentence (at most <see cref="AssessmentMax"/> characters); null when there is none.</summary>
    public static string? Assessment(string? verdict)
    {
        if (string.IsNullOrWhiteSpace(verdict)) return null;
        var line = verdict.Trim().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0];
        var end = Sentence().Match(line);
        if (end.Success) line = line[..(end.Index + 1)];
        return line.Length <= AssessmentMax ? line : line[..(AssessmentMax - 1)].TrimEnd() + "…";
    }

    /// <summary>What a click opens: the first pull request reviewed, else the issue (when the key is one), else nothing.</summary>
    public static string? Target(ReviewProgress p)
    {
        if (p.Prs?.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase).FirstOrDefault() is { Key.Length: > 0 } first) return Pr(first.Key, first.Value);
        return IssueKey().IsMatch(p.Key) ? p.Key : null;
    }

    public static string Pr(string repo, int number) => $"{PrPrefix}{repo}#{number}";

    /// <summary>The repo folder and number of a <see cref="Pr"/> target; null for anything else (an issue key).</summary>
    public static (string Repo, int Number)? ParsePr(string? target)
    {
        if (target is null || !target.StartsWith(PrPrefix, StringComparison.Ordinal)) return null;
        var hash = target.LastIndexOf('#');
        return hash > PrPrefix.Length && int.TryParse(target[(hash + 1)..], out var n) ? (target[PrPrefix.Length..hash], n) : null;
    }

    /// <summary>"schools_web#895": a PR target as the Inbox shows it.</summary>
    public static string Label((string Repo, int Number) pr) => $"{Path.GetFileName(pr.Repo.TrimEnd('/', '\\'))}#{pr.Number}";

    public static bool IsReview(string title) =>
        title.StartsWith(Finished, StringComparison.Ordinal) || title.StartsWith(Couldnt, StringComparison.Ordinal)
        // Rows kept from before the AI was called Crew AI.
        || title.StartsWith("Claude finished reviewing ", StringComparison.Ordinal) || title.StartsWith("Claude couldn't review ", StringComparison.Ordinal);

    [GeneratedRegex(@"[.!?](\s|$)")]
    private static partial Regex Sentence();

    [GeneratedRegex(@"^[A-Z][A-Z0-9]+-\d+$")]
    private static partial Regex IssueKey();
}
