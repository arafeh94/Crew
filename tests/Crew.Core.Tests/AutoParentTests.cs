using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Jira;
using Xunit;

namespace Crew.Core.Tests;

public class AutoParentTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static JiraIssue I(string key, string summary, string type, int hoursAgo = 0) =>
        new(key, summary, "To Do", null, null, Now.AddHours(-hoursAgo), null, 0, 0, Type: type);

    private static DetailedIssue D(JiraIssue i, string? parent) => new(i, "", parent);

    [Fact]
    public void SprintEpics_are_the_sprints_epics_and_its_issues_epics_newest_first_once_each()
    {
        var open = new[] { I("P-1", "Payments", "Epic"), I("P-2", "Onboarding", "Epic"), I("P-3", "Reports", "Epic"), I("P-9", "A story", "Story") };
        var sprint = new[]
        {
            D(I("P-10", "Card form", "Task"), "P-2"),
            D(I("P-11", "Refunds", "Task"), "P-1"),
            D(I("P-12", "Welcome mail", "Task"), "P-2"),
            D(I("P-3", "Reports", "Epic"), null),
            D(I("P-13", "Sub of a story", "Task"), "P-9"), // a story is no epic
            D(I("P-14", "Closed epic's task", "Task"), "P-99"), // not open: not offered
        };
        var epics = AutoParent.SprintEpics(sprint, open);
        Assert.Equal(["P-2", "P-1", "P-3"], epics.Select(e => e.Key));
        Assert.Equal("Onboarding", epics[0].Title);
        Assert.DoesNotContain(AutoParent.SprintEpics(sprint, open, self: "P-2"), e => e.Key == "P-2");
    }

    [Fact]
    public void SprintEpics_stop_at_32_and_RecentEpics_stand_in()
    {
        var open = Enumerable.Range(1, 40).Select(n => I("P-" + n, "Epic " + n, "Epic", n)).ToList();
        var sprint = open.Select(e => D(e, null)).ToList();
        Assert.Equal(32, AutoParent.SprintEpics(sprint, open).Count);
        var recent = AutoParent.RecentEpics(open);
        Assert.Equal(32, recent.Count);
        Assert.Equal("P-1", recent[0].Key);
    }

    [Fact]
    public void Prompt_sends_the_question_the_options_and_the_issue_with_titles_only()
    {
        var keys = AutoParent.Keys([new("P-1", "Payments"), new("P-2", "Onboarding")]);
        var json = AutoParent.Prompt(new AutoAssign.Issue(null, "Refund button", "Add a refund button.", "Task"), keys);
        using var doc = JsonDocument.Parse(json);
        var input = doc.RootElement.GetProperty("input");
        Assert.Equal(["e1", "e2"], input.GetProperty("options").EnumerateArray().Select(x => x.GetString()));
        Assert.Contains("epic", input.GetProperty("instructions").GetString());
        using var state = JsonDocument.Parse(input.GetProperty("state").GetString()!);
        Assert.Equal("Refund button", state.RootElement.GetProperty("title").GetString());
        Assert.Equal("Add a refund button.", state.RootElement.GetProperty("description").GetString());
        Assert.Equal("Payments", doc.RootElement.GetProperty("labels").GetProperty("e1").GetString());
        Assert.False(doc.RootElement.TryGetProperty("context", out _));
    }

    [Fact]
    public void Read_takes_the_first_choice_or_the_best_scored_epic()
    {
        var keys = AutoParent.Keys([new("P-1", "Payments"), new("P-2", "Onboarding")]);
        var scores = new List<KeyValuePair<string, double>> { new("e2", 0.8), new("e1", 0.2) };
        var pick = AutoParent.Read(new DecisionEngine.Answer("e2", 0.8, false, scores), keys);
        Assert.Equal("P-2", pick!.Epic.Key);
        Assert.Equal("Strong fit", pick.Fit);
        Assert.Equal("P-2", AutoParent.Read(new DecisionEngine.Answer("unknown", null, true, scores), keys)!.Epic.Key);
        Assert.Null(AutoParent.Read(new DecisionEngine.Answer("x", null, true), keys));
        var run = new AutoParent.Run(new(null, "t", "", null), "sprint", [.. keys.Values], keys, new DecisionEngine.Answer("e2", 0.8, false, scores), pick, Now);
        Assert.Equal("P-2", run.Ranking[0].Epic.Key);
    }
}
