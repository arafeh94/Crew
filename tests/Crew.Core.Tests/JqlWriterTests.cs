using Crew.Core.Ai;
using Crew.Core.Board;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Tests;

public class JqlWriterTests
{
    [Fact]
    public void Scope_keeps_the_search_inside_the_projects()
    {
        Assert.Equal("project in (\"INSTRUCT\") AND (assignee = \"a1\" AND type = Bug) ORDER BY created DESC",
            JqlWriter.Scope("assignee = \"a1\" AND type = Bug ORDER BY created DESC", ["INSTRUCT"]));
        Assert.Equal("project in (\"A\",\"B\") AND (project = X OR status = Done) ORDER BY updated DESC",
            JqlWriter.Scope("project = X OR status = Done; delete", ["A", "B"]));
        Assert.Equal("project in (\"A\") order by priority", JqlWriter.Scope("order by priority", ["A"]));
    }

    [Fact]
    public void Prompt_gives_people_ids_and_statuses()
    {
        var s = new CrewSettings { Team = [new("acc-1", "Layla Hammoud", "Dev")] };
        var p = JqlWriter.Prompt("bugs layla touched this week", [new JiraStatus("In QA", "indeterminate")], s, new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.Contains("- Layla Hammoud = acc-1 [Dev]", p);
        Assert.Contains("- In QA · indeterminate", p);
        Assert.Contains("Today: 2026-12-01", p);
    }

    [Fact]
    public void Parses_the_answer()
    {
        Assert.True(JqlWriter.TryParse(new AskResult("{\"jql\":\"type = Bug\",\"explanation\":\"Bugs\"}", null, null, null, null, 1), out var q));
        Assert.Equal("type = Bug", q!.Jql);
        Assert.False(JqlWriter.TryParse(new AskResult("{\"jql\":\"\",\"explanation\":\"\"}", null, null, null, null, 1), out _));
    }
}
