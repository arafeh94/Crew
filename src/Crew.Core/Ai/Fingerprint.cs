using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.State;

namespace Crew.Core.Ai;

/// <summary>
/// Fingerprints of everything an AI answer depends on. Same fingerprint = unchanged request = reuse the
/// saved answer, whatever the day. Only real changes (issue data, comments, team, model) cause a new AI call.
/// </summary>
public static class Fingerprint
{
    public static string Actions(IReadOnlyList<JiraIssue> board, IReadOnlyList<CrewEvent> events,
        IReadOnlyDictionary<string, IReadOnlyList<IssueComment>>? comments, CrewSettings s, DateTimeOffset now,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>>? openWork = null,
        IReadOnlyDictionary<string, Git.GitFacts>? git = null, string? gitHistory = null)
    {
        var sb = Common(s, now);
        if (git is not null)
            foreach (var (_, g) in git.OrderBy(kv => kv.Key, StringComparer.Ordinal)) AppendGit(sb, g);
        if (gitHistory is not null) sb.Append("gh:").Append(gitHistory).Append('\n');
        if (openWork is not null)
            foreach (var (who, byStatus) in openWork.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                foreach (var (status, n) in byStatus.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                    sb.Append("w:").Append(who).Append('|').Append(status).Append('=').Append(n).Append('\n');
        sb.Append("stale:").Append(s.StaleDays).Append('\n');
        foreach (var i in board.OrderBy(i => i.Key, StringComparer.Ordinal))
        {
            sb.Append(i.Key).Append('|').Append(i.Status).Append('|').Append(i.Assignee?.AccountId).Append('|')
              .Append(Time(i.Updated)).Append('|').Append(i.DescriptionChars).Append('|').Append(i.SubtasksDone).Append('/').Append(i.SubtasksTotal);
            if (comments is not null && comments.TryGetValue(i.Key, out var list))
                foreach (var c in list.OrderBy(c => c.Created)) sb.Append('|').Append(Time(c.Created)).Append(c.Text.Length);
            sb.Append('\n');
        }
        foreach (var e in events.OrderBy(e => e.HistoryId, StringComparer.Ordinal)) sb.Append("ev:").Append(e.HistoryId).Append(e.Kind).Append('\n');
        return Hash(sb);
    }

    public static string Issue(IssueContext ctx, CrewSettings s, DateTimeOffset now)
    {
        var i = ctx.Issue;
        var sb = Common(s, now);
        sb.Append(i.Key).Append('|').Append(Time(i.Updated)).Append('|').Append(i.Status).Append('|').Append(i.Assignee?.AccountId)
          .Append('|').Append(i.Priority).Append('|').Append(i.CommentTotal).Append('|').Append(i.Description.Length).Append('\n');
        foreach (var c in i.Comments.OrderBy(c => c.Created)) sb.Append("c:").Append(Time(c.Created)).Append(c.Text.Length).Append('\n');
        foreach (var h in ctx.History.OrderBy(h => h.Id, StringComparer.Ordinal)) sb.Append("h:").Append(h.Id).Append('\n');
        foreach (var t in ctx.Transitions.OrderBy(t => t.Id, StringComparer.Ordinal)) sb.Append("t:").Append(t.Id).Append(t.ToStatus).Append('\n');
        if (ctx.Git is { } g) AppendGit(sb, g);
        return Hash(sb);
    }

    private static StringBuilder Common(CrewSettings s, DateTimeOffset now)
    {
        var sb = new StringBuilder();
        sb.Append("v6|").Append(s.AiProvider).Append('/').Append(s.AiModel).Append('\n');
        foreach (var m in s.Team) sb.Append("m:").Append(m.AccountId).Append('=').Append(m.DisplayName).Append('\n');
        return sb;
    }

    /// <summary>Git facts change the answer: a new commit, a merge, a new branch.</summary>
    private static void AppendGit(StringBuilder sb, Git.GitFacts g)
    {
        sb.Append("g:").Append(g.IssueKey).Append('\n');
        foreach (var b in g.Branches.OrderBy(b => b.Repo + "/" + b.Name, StringComparer.Ordinal))
            sb.Append("gb:").Append(b.Repo).Append('/').Append(b.Name).Append('|').Append(Time(b.LastCommit)).Append('|').Append(b.State).Append('\n');
        foreach (var c in g.Commits.OrderBy(c => c.Hash, StringComparer.Ordinal)) sb.Append("gc:").Append(c.Hash).Append('|').Append(string.Join(",", c.Targets)).Append('\n');
    }

    private static string Time(DateTimeOffset t) => t.UtcTicks.ToString(CultureInfo.InvariantCulture);

    private static string Hash(StringBuilder sb) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
}
