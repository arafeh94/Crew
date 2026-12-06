using Crew.Core.Issues;
using Crew.Core.Jira;

namespace Crew.Core.Tests;

/// <summary>
/// Moves are picked by ID (every move out of Paused is named "Resume"), and a paused task offers Resume back to the
/// status a Jira automation saved before the pause (the statusBeforePause issue property).
/// </summary>
public class ResumeMovesTests
{
    // INSTRUCT's Paused: six moves, all named "Resume", each to its own status.
    private static readonly Transition[] FromPaused =
    [
        new("71", "Resume", "Planning", "indeterminate"),
        new("72", "Resume", "In Progress", "indeterminate"),
        new("73", "Resume", "In Review", "indeterminate"),
        new("74", "Resume", "In DEV QA", "indeterminate"),
        new("75", "Resume", "In QA", "indeterminate"),
        new("76", "Resume", "Ready for Release", "indeterminate"),
        new("81", "Cancel", "Cancelled", "done"),
    ];

    [Fact]
    public void Moves_sharing_a_name_each_go_to_their_own_status()
    {
        foreach (var t in FromPaused)
            Assert.Equal(t.ToStatus, InsightService.FindTransition(t.Id, FromPaused)?.ToStatus);
        // By name alone, the first "Resume" wins: why the menu picks by ID.
        Assert.Equal("Planning", InsightService.FindTransition("Resume", FromPaused)?.ToStatus);
    }

    [Fact]
    public void Id_before_name_and_name_or_status_still_work()
    {
        var moves = new Transition[] { new("31", "Start", "In Progress", null), new("40", "31", "In Review", null) };
        Assert.Equal("In Progress", InsightService.FindTransition("31", moves)?.ToStatus); // the ID, not the move named "31"
        Assert.Equal("In Progress", InsightService.FindTransition("start", moves)?.ToStatus); // by name
        Assert.Equal("In Review", InsightService.FindTransition("in review", moves)?.ToStatus); // by target status
        Assert.Null(InsightService.FindTransition("Done", moves));
    }

    [Fact]
    public void Resume_goes_back_to_the_status_saved_before_the_pause()
    {
        var resume = Workflow.Resume("Paused", FromPaused, "In QA");
        Assert.Equal(("75", "In QA"), (resume?.Id, resume?.ToStatus));
        Assert.Equal("73", Workflow.Resume("Paused", FromPaused, " in review ")?.Id);
    }

    [Fact]
    public void A_paused_task_offers_resume_then_only_the_moves_that_stop_work()
    {
        var resume = Workflow.Resume("Paused", FromPaused, "In Progress");
        Assert.Equal(new[] { "In Progress", "Cancelled" }, Workflow.WhilePaused(FromPaused, resume).Select(t => t.ToStatus));
        Assert.Equal(FromPaused.Length, Workflow.WhilePaused(FromPaused, null).Count); // nothing saved: every move
    }

    [Theory]
    [InlineData("Paused", null)]          // paused before the automation saved anything
    [InlineData("Paused", "")]
    [InlineData("Paused", "Backlog")]     // no move from Paused goes there
    [InlineData("Paused", "Paused")]
    [InlineData("In Progress", "In QA")]  // not paused
    public void No_resume_without_a_saved_status_a_move_to_it_or_a_pause(string status, string? saved) =>
        Assert.Null(Workflow.Resume(status, FromPaused, saved));

    [Fact]
    public async Task The_saved_status_is_read_from_the_issue_property()
    {
        var jira = new Fakes.FakeJira { RawAnswer = (200, """{"key":"statusBeforePause","value":"In QA"}""") };
        IJiraClient client = jira;
        Assert.Equal("In QA", await client.IssuePropertyAsync("INSTRUCT-1", Workflow.StatusBeforePause, CancellationToken.None));
        Assert.Equal(("GET", "/rest/api/3/issue/INSTRUCT-1/properties/statusBeforePause", (string?)null), jira.RawCalls.Single());
        jira.RawAnswer = (404, """{"errorMessages":["The property with key 'statusBeforePause' does not exist."]}""");
        Assert.Null(await client.IssuePropertyAsync("INSTRUCT-1", Workflow.StatusBeforePause, CancellationToken.None));
        jira.RawAnswer = (200, """{"key":"statusBeforePause","value":""}""");
        Assert.Null(await client.IssuePropertyAsync("INSTRUCT-1", Workflow.StatusBeforePause, CancellationToken.None));
    }
}
