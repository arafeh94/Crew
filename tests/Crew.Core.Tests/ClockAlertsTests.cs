using Crew.Core.Teams;

namespace Crew.Core.Tests;

public class ClockAlertsTests
{
    private static TeamClock P(string id, ClockState s) => new(id, id == "1" ? "Sam" : "Layla", s, DateTimeOffset.Now);

    [Fact] public void Finds_who_clocked_in_took_a_break_came_back_and_left()
    {
        Assert.Equal("Sam clocked in", Assert.Single(ClockAlerts.Changes([P("1", ClockState.Out)], [P("1", ClockState.In)])).Text);
        Assert.Equal("Sam is on a break", Assert.Single(ClockAlerts.Changes([P("1", ClockState.In)], [P("1", ClockState.Break)])).Text);
        Assert.Equal("Sam is back from a break", Assert.Single(ClockAlerts.Changes([P("1", ClockState.Break)], [P("1", ClockState.In)])).Text);
        Assert.Equal("Sam clocked out", Assert.Single(ClockAlerts.Changes([P("1", ClockState.In)], [P("1", ClockState.Out)])).Text);
    }

    [Fact] public void Nothing_changed_is_no_alert_and_a_newcomer_counts_from_out()
    {
        Assert.Empty(ClockAlerts.Changes([P("1", ClockState.In), P("2", ClockState.Out)], [P("1", ClockState.In), P("2", ClockState.Out)]));
        Assert.Empty(ClockAlerts.Changes([], [P("2", ClockState.Out)]));
        Assert.Equal("Layla clocked in", Assert.Single(ClockAlerts.Changes([P("1", ClockState.In)], [P("1", ClockState.In), P("2", ClockState.In)])).Text);
    }

    [Fact] public void One_notification_per_read()
    {
        var one = ClockAlerts.Notification([new ClockChange("1", "Sam", ClockState.Out, ClockState.In)]);
        Assert.Equal(("Sam clocked in", "Team attendance"), one);
        var two = ClockAlerts.Notification([new ClockChange("1", "Sam", ClockState.Out, ClockState.In), new ClockChange("2", "Layla", ClockState.In, ClockState.Break)]);
        Assert.Equal("2 changes on the team", two.Title);
        Assert.Equal("Sam clocked in\nLayla is on a break", two.Body);
    }
}
