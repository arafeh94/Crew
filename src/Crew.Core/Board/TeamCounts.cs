using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Board;

/// <summary>One row of widget mode: how much each person has in each state.</summary>
/// <param name="OpenByStatus">Open (not done) work per status name, e.g. In Review 2, Paused 1, To Do 7.</param>
public record TeamCount(TeamMember Member, int ToDo, int InProgress, int Stale, int Done, string Url, IReadOnlyDictionary<string, int>? OpenByStatus = null);

public static class TeamCounts
{
    public const int DoneDays = 7;

    /// <summary>
    /// To do = status category "new"; in progress = one of the configured in-progress statuses (same as the board);
    /// stale = in progress and StaleDays past its due date (<see cref="Staleness"/>); done = moved to Done in the last 7 days.
    /// </summary>
    public static IReadOnlyList<TeamCount> Build(IReadOnlyList<JiraIssue> issues, CrewSettings s, DateTimeOffset now) =>
        s.Team.Select(m =>
        {
            var mine = issues.Where(i => i.Assignee?.AccountId == m.AccountId).ToList();
            bool Progress(JiraIssue i) => i.StatusCategory != "done" &&
                s.InProgressStatuses.Any(x => x.Equals(i.Status, StringComparison.OrdinalIgnoreCase));
            var progress = mine.Where(Progress).ToList();
            return new TeamCount(
                m,
                mine.Count(i => i.StatusCategory == "new" && !Progress(i)),
                progress.Count,
                progress.Count(i => Staleness.IsStale(i, s.StaleDays, now)),
                mine.Count(i => i.StatusCategory == "done" && (i.StatusCategoryChanged ?? i.Updated) >= now.AddDays(-DoneDays)),
                OpenWorkUrl(s, m),
                mine.Where(i => i.StatusCategory != "done")
                    .GroupBy(i => i.Status, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase));
        }).ToList();

    /// <summary>Jira issue search for the person''s open work.</summary>
    public static string OpenWorkUrl(CrewSettings s, TeamMember m)
    {
        var jql = $"project in ({string.Join(",", s.ProjectKeys.Select(p => "\"" + p + "\""))}) AND assignee = \"{m.AccountId}\" AND statusCategory != Done ORDER BY status DESC, updated DESC";
        return $"{s.JiraBaseUrl.TrimEnd('/')}/issues/?jql={Uri.EscapeDataString(jql)}";
    }
}
