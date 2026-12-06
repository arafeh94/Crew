using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Board;
using Crew.Core.Settings;
using Crew.Core.Tests.Fakes;
using Xunit;

namespace Crew.Core.Tests;

/// <summary>A status's icon from what its name means: the AI's pick, else its words, else Jira's category.</summary>
public class StatusIconsTests
{
    [Theory]
    [InlineData("Cancelled", "done", "cancelled")]     // in Jira's Done category, but not done
    [InlineData("Paused", "indeterminate", "paused")]  // not "in progress"
    [InlineData("On Hold", null, "paused")]
    [InlineData("In DEV QA", "indeterminate", "testing")]
    [InlineData("Ready For QA", null, "testing")]
    [InlineData("In QA", null, "testing")]
    [InlineData("In Progress", "indeterminate", "in-progress")]
    [InlineData("In Review", null, "review")]
    [InlineData("Won't Do", "done", "cancelled")]
    [InlineData("Done", "done", "done")]
    [InlineData("Released", "done", "released")]
    [InlineData("Blocked", null, "blocked")]
    [InlineData("To Do", "new", "to-do")]
    [InlineData("Backlog", "new", "backlog")]
    [InlineData("Kanban column 7", "indeterminate", "in-progress")] // no word fits: Jira's category
    [InlineData("Kanban column 7", null, StatusIcons.Other)]
    public void Words_then_category(string name, string? category, string icon) => Assert.Equal(icon, StatusIcons.For(name, category, null));

    [Fact]
    public void A_word_counts_only_at_the_start_of_a_word()
    {
        Assert.Null(StatusIcons.ByWords("Undevised"));     // not "dev"
        Assert.Null(StatusIcons.ByWords("Unblockable x"));  // not "block"
    }

    [Fact]
    public void The_ai_pick_wins_unless_it_found_nothing_fitting()
    {
        Assert.Equal("waiting", StatusIcons.For("In Progress", "indeterminate", "waiting"));
        Assert.Equal("in-progress", StatusIcons.For("In Progress", "indeterminate", StatusIcons.Other));
        Assert.Equal("in-progress", StatusIcons.For("In Progress", "indeterminate", "rocket")); // not an icon Crew has
    }

    [Fact]
    public void The_prompt_lists_every_icon_and_status()
    {
        var prompt = StatusIcons.Prompt(["In DEV QA", "Paused"]);
        Assert.All(StatusIcons.All, i => Assert.Contains($"- {i.Id}: ", prompt));
        Assert.Contains("- In DEV QA\n- Paused\n", prompt);
    }

    [Fact]
    public async Task One_ask_keeps_only_the_statuses_asked_and_icons_crew_has()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(new AskResult(null, JsonDocument.Parse("""{"icons":{"in dev qa":"testing","Paused":"paused","Invented":"done","Cancelled":"rocket"}}""").RootElement.Clone(), "p", "m", null, 1));
        var (picks, error) = await StatusIcons.PickAsync(relay, ["In DEV QA", "Paused", "Cancelled"], new CrewSettings(), CancellationToken.None);
        Assert.Null(error);
        Assert.Equal(new Dictionary<string, string> { ["In DEV QA"] = "testing", ["Paused"] = "paused" }, picks);
        Assert.Contains("- Cancelled\n", Assert.Single(relay.Requests).Prompt);
    }
}
