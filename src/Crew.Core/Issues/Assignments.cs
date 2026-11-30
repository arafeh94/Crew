using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Issues;

/// <summary>Hands existing unassigned work to a team member.</summary>
public class AssignmentService(IJiraClient jira)
{
    public const int MaxCandidates = 25;

    /// <summary>Unassigned To Do issues in the configured projects, highest priority first.</summary>
    public Task<IReadOnlyList<JiraIssue>> CandidatesAsync(CrewSettings s, CancellationToken ct) =>
        jira.SearchAsync(Jql.Unassigned(s.ProjectKeys), ct, MaxCandidates);

    public async Task AssignAsync(string issueKey, TeamMember member, CancellationToken ct)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(issueKey, @"^[A-Za-z][A-Za-z0-9_]*-\d+$"))
            throw new JiraException(400, $"\"{issueKey}\" is not an issue key.");
        await jira.AssignAsync(issueKey.ToUpperInvariant(), member.AccountId, ct);
    }
}
