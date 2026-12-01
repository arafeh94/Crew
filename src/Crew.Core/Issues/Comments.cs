using System.Text.RegularExpressions;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Issues;

/// <summary>Posts a comment on a Jira issue, turning "@Sam" / "@sam.astor" into real mentions of team members.</summary>
public partial class CommentService(IJiraClient jira)
{
    public const int MaxLength = 5000;

    public async Task<PostedComment> PostAsync(string issueKey, string text, IReadOnlyList<TeamMember> team, CancellationToken ct)
    {
        text = Ai.Highlights.Strip(text).Trim(); // highlight markers are for Crew's UI, never for Jira
        if (text.Length == 0) throw new JiraException(400, "The comment is empty.");
        if (text.Length > MaxLength) throw new JiraException(400, $"The comment is longer than {MaxLength} characters.");
        if (!IssueKey().IsMatch(issueKey)) throw new JiraException(400, $"\"{issueKey}\" is not an issue key.");
        return await jira.AddCommentAsync(issueKey.ToUpperInvariant(), Body(text, team), ct);
    }

    /// <summary>The ADF body; exposed for tests.</summary>
    public static object Body(string text, IReadOnlyList<TeamMember> team) =>
        Adf.FromTextWithMentions(text, word =>
        {
            var (m, _) = Handles.Resolve(word, team);
            return m is null ? null : new Adf.Mention(m.AccountId, m.DisplayName);
        });

    /// <summary>Team members a comment would mention (for the confirm box).</summary>
    public static IReadOnlyList<TeamMember> Mentioned(string text, IReadOnlyList<TeamMember> team) =>
        Mention().Matches(text)
            .Select(x => Handles.Resolve(x.Groups[1].Value.TrimEnd('.', '-', '_'), team).Member)
            .OfType<TeamMember>()
            .DistinctBy(m => m.AccountId)
            .ToList();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*-\d+$")]
    private static partial Regex IssueKey();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])@([\p{L}\p{N}._-]+)")]
    private static partial Regex Mention();
}
