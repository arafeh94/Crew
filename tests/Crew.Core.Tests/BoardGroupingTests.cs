using System.Text.Json;
using Crew.Core.Board;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Xunit;

namespace Crew.Core.Tests;

public class BoardGroupingTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);

    private static JiraIssue I(string key, string? epic = null, string? epicSummary = null) =>
        new(key, key, "In Progress", null, null, T0, T0, 0, 0, EpicKey: epic, EpicSummary: epicSummary);

    [Fact]
    public void ByEpic_GroupsByEpicTitle_WithNoEpicLast()
    {
        var groups = BoardGrouping.ByEpic([
            I("P-1"),
            I("P-2", "P-50", "Search"),
            I("P-3", "P-40", "Login revamp"),
            I("P-4", "P-50", "Search"),
            I("P-5", "P-60"),
        ]);

        Assert.Equal(["Login revamp · P-40", "P-60", "Search · P-50", BoardGrouping.NoEpic], groups.Select(g => g.Title));
        Assert.Equal(["P-2", "P-4"], groups[2].Issues.Select(i => i.Key));
        Assert.Equal("", groups[3].Key);
        Assert.Equal(["P-1"], groups[3].Issues.Select(i => i.Key));
    }

    [Fact]
    public void ByEpic_NoIssues_NoGroups() => Assert.Empty(BoardGrouping.ByEpic([]));

    [Fact]
    public void Current_FallsBackToTheDefault_ThenToUsers()
    {
        var s = new CrewSettings();
        Assert.Equal(BoardGrouping.Users, BoardGrouping.Current(s));
        s.BoardGroupByDefault = BoardGrouping.Epic;
        Assert.Equal(BoardGrouping.Epic, BoardGrouping.Current(s));
        s.BoardGroupBy = BoardGrouping.None;
        Assert.Equal(BoardGrouping.None, BoardGrouping.Current(s));
        s.BoardGroupBy = "nonsense";
        Assert.Equal(BoardGrouping.Users, BoardGrouping.Current(s));
    }

    private static JsonElement Fields(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void ParseEpic_ReadsAnEpicParent()
    {
        Assert.Equal(("P-40", "Login revamp"), JiraClient.ParseEpic(Fields("""{"parent":{"key":"P-40","fields":{"summary":"Login revamp","issuetype":{"name":"Epic","hierarchyLevel":1}}}}""")));
        // A renamed epic type still sits at Jira's epic level.
        Assert.Equal(("P-41", "Big"), JiraClient.ParseEpic(Fields("""{"parent":{"key":"P-41","fields":{"summary":"Big","issuetype":{"name":"Initiative","hierarchyLevel":1}}}}""")));
    }

    [Fact]
    public void ParseEpic_IgnoresATaskParentAndNoParent()
    {
        Assert.Null(JiraClient.ParseEpic(Fields("""{"parent":{"key":"P-7","fields":{"summary":"Task","issuetype":{"name":"Task","hierarchyLevel":0}}}}""")));
        Assert.Null(JiraClient.ParseEpic(Fields("""{"summary":"x"}""")));
    }
}
