using Crew.Core.Board;
using Crew.Core.Jira;
using static Crew.Core.Tests.ChangeDetectorTests;

namespace Crew.Core.Tests;

public class BoardViewTests
{
    [Fact]
    public void Rows_Meta_EndsWithReporterThenAssignee()
    {
        var issue = Issue(Sara) with { Type = "Bug", Reporter = new JiraUser("r1", "Hani Sami"), StatusCategoryChanged = T0.AddHours(-4) };
        var row = BoardView.Rows([issue], TestSettings(), T0).Single();
        Assert.EndsWith("4h in status · Hani Sami · " + Sara.DisplayName, row.Meta());
        Assert.StartsWith("Bug · ", row.Meta());
        Assert.Equal("Bug · ", row.MetaBefore);
        Assert.StartsWith("Bug · " + row.Status + " · 4h in status", row.Meta());
        var nobody = BoardView.Rows([issue with { Assignee = null, Reporter = null }], TestSettings(), T0).Single();
        Assert.EndsWith("in status · Unassigned", nobody.Meta());
        Assert.Contains("in status · Due Dec 8 · ", (nobody with { Due = new DateOnly(2026, 12, 8) }).Meta());
    }

    [Fact]
    public void Build_IncludesMembersWithoutTasks()
    {
        var rows = BoardView.Build([Issue(Sara)], TestSettings(), T0);
        Assert.Equal(2, rows.Count);
        Assert.Equal("Sara", rows[0].Member.DisplayName);
        Assert.Single(rows[0].Tasks);
        Assert.Equal("Fred", rows[1].Member.DisplayName);
        Assert.Empty(rows[1].Tasks);
        Assert.Equal("https://example.atlassian.net/browse/PROJ-1", rows[0].Tasks[0].Url);
    }

    [Fact]
    public void Build_PutsPeopleWithIssuesBeforeThoseWithout()
    {
        var rows = BoardView.Build([Issue(Fred)], TestSettings(), T0); // the team is Sara, then Fred
        Assert.Equal(["Fred", "Sara"], rows.Select(r => r.Member.DisplayName));
    }

    [Fact]
    public void Build_StaleWhenStaleDaysPastTheDueDate()
    {
        var today = DateOnly.FromDateTime(T0.LocalDateTime);
        var late2 = Issue(Sara) with { Key = "A-1", Due = today.AddDays(-2) };
        var late3 = Issue(Sara) with { Key = "A-2", Due = today.AddDays(-3), Updated = T0 }; // updated today: still stale
        var noDue = Issue(Sara) with { Key = "A-3", Updated = T0.AddDays(-30) };              // no update for a month: not stale
        var tasks = BoardView.Build([late2, late3, noDue], TestSettings(), T0)[0].Tasks;
        Assert.False(tasks.Single(t => t.Key == "A-1").Stale);
        Assert.True(tasks.Single(t => t.Key == "A-2").Stale);
        Assert.False(tasks.Single(t => t.Key == "A-3").Stale);
    }

    [Fact]
    public void Staleness_DoneIsNeverStale_AndCountsDaysOverdue()
    {
        var today = DateOnly.FromDateTime(T0.LocalDateTime);
        var late = Issue(Sara) with { Due = today.AddDays(-5) };
        Assert.True(Staleness.IsStale(late, 3, T0));
        Assert.False(Staleness.IsStale(late with { StatusCategory = "done" }, 3, T0));
        Assert.Equal(5, Staleness.DaysOverdue(late, T0));
        Assert.Equal(0, Staleness.DaysOverdue(late with { Due = today.AddDays(2) }, T0));
    }

    [Fact]
    public void Build_InStatusUsesStatusCategoryDate()
    {
        var i = Issue(Sara) with { Updated = T0.AddHours(-1), StatusCategoryChanged = T0.AddHours(-30) };
        Assert.Equal(TimeSpan.FromHours(30), BoardView.Build([i], TestSettings(), T0)[0].Tasks[0].InStatus);
        var noScd = Issue(Sara) with { Updated = T0.AddHours(-1) };
        Assert.Equal(TimeSpan.FromHours(1), BoardView.Build([noScd], TestSettings(), T0)[0].Tasks[0].InStatus);
    }

    [Theory]
    [InlineData(45 * 60, "45m")]
    [InlineData(5 * 3600, "5h")]
    [InlineData(3.4 * 86400, "3d")]
    public void FormatDuration_Cases(double seconds, string expected) =>
        Assert.Equal(expected, BoardView.FormatDuration(TimeSpan.FromSeconds(seconds)));
}
