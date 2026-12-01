using Crew.Core.Board;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Tests;

public class BoardFilterTests
{
    private static CrewSettings S(Action<CrewSettings>? f = null)
    {
        var s = new CrewSettings
        {
            ProjectKeys = ["PROJ"],
            Team = [new("a1", "Ann"), new("b1", "Bob")],
            InProgressStatuses = ["In Progress"],
        };
        f?.Invoke(s);
        return s;
    }

    private static JiraIssue I(string key, string? type) =>
        new(key, "s", "In Progress", null, null, DateTimeOffset.UtcNow, null, 0, 0, Type: type);

    [Fact]
    public void Group_LimitsBoardToItsMembers_AndSurvivesSaving()
    {
        var s = S(x =>
        {
            x.Team = [new("a1", "Ann", "Backend"), new("b1", "Bob", "Mobile"), new("c1", "Cat", "backend ")];
            x.BoardGroup = "Backend";
        });
        Assert.Equal(["Backend", "Mobile"], TeamGroups.Names(s.Team));
        Assert.Equal(["a1", "c1"], BoardFilter.Shown(s).Select(m => m.AccountId));
        Assert.Contains("assignee in (\"a1\",\"c1\")", BoardFilter.Jql(S(x => { x.Team = s.Team; x.BoardGroup = "Backend"; x.BoardStatus = BoardFilter.Open; })));
        Assert.Equal(3, BoardFilter.Shown(S(x => { x.Team = s.Team; x.BoardGroup = "Gone"; })).Count); // empty group: everyone

        var path = Path.Combine(Path.GetTempPath(), "crew-groups-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        try
        {
            var store = new SettingsStore(path);
            store.Save(s);
            var back = store.Load();
            Assert.Equal("Mobile", back.Team.Single(m => m.AccountId == "b1").Group);
            Assert.Equal("Backend", back.BoardGroup);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Defaults_TeamUsesSnapshot_MineShowsAllOpen()
    {
        Assert.Equal(BoardFilter.Working, BoardFilter.Status(S()));
        Assert.False(BoardFilter.NeedsSearch(S()));
        var mine = S(s => s.BoardMineOnly = true);
        Assert.Equal(BoardFilter.Open, BoardFilter.Status(mine));
        Assert.True(BoardFilter.NeedsSearch(mine));
        Assert.True(BoardFilter.NeedsSearch(S(s => s.BoardStatus = BoardFilter.ToDo)));
    }

    [Theory]
    [InlineData(BoardFilter.ToDo, "statusCategory = \"To Do\"")]
    [InlineData(BoardFilter.InProgress, "status = \"In Progress\"")]
    [InlineData(BoardFilter.Open, "statusCategory != Done")]
    [InlineData(BoardFilter.Done, "statusCategory = Done AND statusCategoryChangedDate >= -7d")]
    [InlineData(BoardFilter.Working, "status in (\"In Progress\")")]
    public void Jql_Status(string status, string clause) =>
        Assert.Contains(" AND " + clause + " ORDER BY", BoardFilter.Jql(S(s => s.BoardStatus = status)));

    [Fact]
    public void Jql_Who()
    {
        Assert.StartsWith("project in (\"PROJ\") AND assignee in (\"a1\",\"b1\") AND", BoardFilter.Jql(S()));
        Assert.Contains("AND assignee = currentUser() AND", BoardFilter.Jql(S(s => s.BoardMineOnly = true)));
        Assert.Contains("AND assignee = \"b1\" AND", BoardFilter.Jql(S(s => s.BoardMember = "b1")));
    }

    [Fact]
    public void Unassigned_SearchesIssuesWithNoAssignee_AllOpenByDefault()
    {
        var u = S(s => s.BoardUnassigned = true);
        Assert.True(BoardFilter.NeedsSearch(u));
        Assert.Equal(BoardFilter.Open, BoardFilter.Status(u));
        Assert.Contains("AND assignee is EMPTY AND statusCategory != Done ORDER BY", BoardFilter.Jql(u));
        Assert.False(BoardFilter.Unassigned(S(s => { s.BoardUnassigned = true; s.BoardMineOnly = true; })));
    }

    [Fact]
    public void Types_AndByType()
    {
        var issues = new[] { I("P-1", "Bug"), I("P-2", "Task"), I("P-3", "bug"), I("P-4", null) };
        Assert.Equal(["Bug", "Story", "Task"], BoardFilter.Types(issues, "Story"));
        Assert.Equal(["P-1", "P-3"], BoardFilter.ByType(issues, "BUG").Select(i => i.Key));
        Assert.Equal(4, BoardFilter.ByType(issues, null).Count);
    }
}
