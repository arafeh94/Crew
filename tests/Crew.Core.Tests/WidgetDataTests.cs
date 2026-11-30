using System.Text.Json;
using Crew.Core.Board;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.State;
using static Crew.Core.Tests.ChangeDetectorTests;

namespace Crew.Core.Tests;

public class WidgetDataTests
{
    private static TaskRow Task(string key, string summary = "Fix login", bool stale = false) =>
        new(key, summary, "In Progress", null, TimeSpan.FromHours(1), 0, 0, stale, "u");

    private static MemberRow Row(string name, params TaskRow[] tasks) => new(new TeamMember(name, name), tasks);

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    private static IReadOnlyList<MemberRow> Ten() => Enumerable.Range(0, 10).Select(i => Row($"M{i}", Task($"K-{i}"))).ToList();

    private static IReadOnlyList<CrewEvent> Events(int n) => Enumerable.Range(0, n)
        .Select(i => new CrewEvent($"h{i}", $"K-{i}", "S", EventKind.Started, new JiraUser("a", "Ann"), new JiraUser("a", "Ann"), "To Do", "In Progress", T0.AddMinutes(i), false))
        .ToList();

    [Fact]
    public void Medium_TakesFirst4Members()
    {
        var d = Parse(WidgetData.Build(Ten(), Events(5), large: false, T0));
        Assert.Equal(4, d.GetProperty("members").GetArrayLength());
        Assert.Equal(0, d.GetProperty("events").GetArrayLength());
    }

    [Fact]
    public void Large_IncludesLast3Events()
    {
        var d = Parse(WidgetData.Build(Ten(), Events(5), large: true, T0.AddMinutes(10)));
        Assert.Equal(8, d.GetProperty("members").GetArrayLength());
        var ev = d.GetProperty("events");
        Assert.Equal(3, ev.GetArrayLength());
        Assert.Equal("Ann started K-4", ev[0].GetProperty("title").GetString());
        Assert.Equal("6m ago", ev[0].GetProperty("ago").GetString());
    }

    [Fact]
    public void TruncatesSummaryAt40()
    {
        var d = Parse(WidgetData.Build([Row("A", Task("K-1", new string('x', 60)))], [], false, T0));
        var s = d.GetProperty("members")[0].GetProperty("summary").GetString()!;
        Assert.Equal(40, s.Length);
        Assert.EndsWith("…", s);
    }

    [Fact]
    public void MemberWithoutTask_ShowsNothingInProgress()
    {
        var m = Parse(WidgetData.Build([Row("A")], [], false, T0)).GetProperty("members")[0];
        Assert.Equal("", m.GetProperty("key").GetString());
        Assert.Equal("Nothing in progress", m.GetProperty("summary").GetString());
    }

    [Fact]
    public void MultipleTasks_SetsMore()
    {
        var m = Parse(WidgetData.Build([Row("A", Task("K-1"), Task("K-2", stale: true), Task("K-3"))], [], false, T0)).GetProperty("members")[0];
        Assert.Equal("+2", m.GetProperty("more").GetString());
        Assert.True(m.GetProperty("stale").GetBoolean());
    }
}
