using Crew.Core.Board;
using Crew.Core.Jira;
using static Crew.Core.Tests.ChangeDetectorTests;

namespace Crew.Core.Tests;

public class TeamCountsTests
{
    private static JiraIssue I(string key, JiraUser who, string status, string cat, DateTimeOffset updated, DateTimeOffset? scd = null) =>
        new(key, "s", status, who, null, updated, scd, 0, 0, StatusCategory: cat);

    [Fact]
    public void Counts_PerPerson()
    {
        var issues = new List<JiraIssue>
        {
            I("A-1", Sara, "To Do", "new", T0),
            I("A-2", Sara, "Backlog", "new", T0),
            I("A-3", Sara, "In Progress", "indeterminate", T0.AddHours(-2)),
            I("A-4", Sara, "In Progress", "indeterminate", T0) with { Due = DateOnly.FromDateTime(T0.LocalDateTime).AddDays(-4) }, // stale: 4 days past due
            I("A-5", Sara, "In Review", "indeterminate", T0),                     // open, but not "in progress"
            I("A-6", Sara, "Done", "done", T0, T0.AddDays(-2)),                   // done this week
            I("A-7", Sara, "Done", "done", T0, T0.AddDays(-20)),                  // too old
            I("B-1", Fred, "To Do", "new", T0),
        };
        var rows = TeamCounts.Build(issues, TestSettings(), T0);
        var s = rows[0];
        Assert.Equal(("Sara", 2, 2, 1, 1), (s.Member.DisplayName, s.ToDo, s.InProgress, s.Stale, s.Done));
        Assert.Equal(1, s.OpenByStatus!["In Review"]);
        Assert.Equal(2, s.OpenByStatus["In Progress"]);
        Assert.False(s.OpenByStatus.ContainsKey("Done"));
        Assert.Equal((1, 0, 0, 0), (rows[1].ToDo, rows[1].InProgress, rows[1].Stale, rows[1].Done));
        Assert.Contains("assignee%20%3D%20%22a1%22", s.Url);
    }

    [Fact]
    public void Jql_TeamWork() =>
        Assert.Equal("project in (\"I\") AND assignee in (\"a1\") AND (statusCategory != Done OR updated >= -7d)", Jql.TeamWork(["I"], ["a1"], 7));
}
