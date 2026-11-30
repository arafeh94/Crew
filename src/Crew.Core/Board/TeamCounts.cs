using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Board;

/// <summary>One row of widget mode: how much each person has in each state.</summary>
public record TeamCount(TeamMember Member, int ToDo, int InProgress, int Stale, int Done, string Url);

public static class TeamCounts
{
    public const int DoneDays = 7;

    /// <summary>
    /// To do = status category "new"; in progress = an in-progress status (settings) or category "indeterminate";
    /// stale = in progress with no update for StaleDays; done = moved to Done in the last 7 days.
    /// </summary>
    public static IReadOnlyList<TeamCount> Build(IReadOnlyList<JiraIssue> issues, CrewSettings s, DateTimeOffset now) =>
        s.Team.Select(m =>
        {
            var mine = issues.Where(i => i.Assignee?.AccountId == m.AccountId).ToList();
            bool Progress(JiraIssue i) => i.StatusCategory != "done" &&
                (s.InProgressStatuses.Any(x => x.Equals(i.Status, StringComparison.OrdinalIgnoreCase)) || i.StatusCategory == "indeterminate");
            var progress = mine.Where(Progress).ToList();
            return new TeamCount(
                m,
                mine.Count(i => i.StatusCategory == "new" && !Progress(i)),
                progress.Count,
                progress.Count(i => now - i.Updated > TimeSpan.FromDays(s.StaleDays)),
                mine.Count(i => i.StatusCategory == "done" && (i.StatusCategoryChanged ?? i.Updated) >= now.AddDays(-DoneDays)),
                OpenWorkUrl(s, m));
        }).ToList();

    /// <summary>Jira issue search for the person''s open work.</summary>
    public static string OpenWorkUrl(CrewSettings s, TeamMember m)
    {
        var jql = $"project in ({string.Join(",", s.ProjectKeys.Select(p => "\"" + p + "\""))}) AND assignee = \"{m.AccountId}\" AND statusCategory != Done ORDER BY status DESC, updated DESC";
        return $"{s.JiraBaseUrl.TrimEnd('/')}/issues/?jql={Uri.EscapeDataString(jql)}";
    }
}
