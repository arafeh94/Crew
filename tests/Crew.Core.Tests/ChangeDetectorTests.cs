using Crew.Core.Changes;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.State;

namespace Crew.Core.Tests;

public class ChangeDetectorTests
{
    internal static readonly JiraUser Sara = new("a1", "Sara Jones");
    internal static readonly JiraUser Fred = new("a2", "Fred");
    internal static readonly JiraUser Outsider = new("zz", "Outsider");
    internal static readonly DateTimeOffset T0 = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    internal static CrewSettings TestSettings() => new()
    {
        Team = [new("a1", "Sara"), new("a2", "Fred")],
        MyAccountId = "me",
    };

    internal static JiraIssue Issue(JiraUser? assignee) => new("PROJ-1", "Fix login", "In Progress", assignee, null, T0, null, 0, 0);

    internal static ChangeHistory Status(JiraUser author, string from, string to, string id = "h1") =>
        new(id, author, T0, [new ChangeItem("status", "1", from, "3", to)]);

    [Fact]
    public void Detect_ToInProgressByMember_IsStarted()
    {
        var e = Assert.Single(ChangeDetector.Detect(Issue(Sara), Status(Sara, "To Do", "In Progress"), TestSettings()));
        Assert.Equal(EventKind.Started, e.Kind);
        Assert.Equal("Sara", e.Member.DisplayName); // name from settings, not Jira
        Assert.False(e.ByMe);
    }

    [Fact]
    public void Detect_StatusCaseInsensitive()
    {
        var e = Assert.Single(ChangeDetector.Detect(Issue(Sara), Status(Sara, "To Do", "in progress"), TestSettings()));
        Assert.Equal(EventKind.Started, e.Kind);
    }

    [Fact]
    public void Detect_MoveByOtherPerson_IsStatusChanged_WithActor()
    {
        var e = Assert.Single(ChangeDetector.Detect(Issue(Sara), Status(Fred, "To Do", "In Progress"), TestSettings()));
        Assert.Equal(EventKind.StatusChanged, e.Kind);
        Assert.Equal("a2", e.Actor!.AccountId);
        Assert.Equal(("To Do", "In Progress"), (e.From, e.To));
    }

    [Fact]
    public void Detect_NonMember_Ignored() =>
        Assert.Empty(ChangeDetector.Detect(Issue(Outsider), Status(Outsider, "To Do", "In Progress"), TestSettings()));

    [Fact]
    public void Detect_Reassign_YieldsUnassignedAndAssigned()
    {
        var h = new ChangeHistory("h1", Outsider, T0, [new ChangeItem("assignee", "a1", "Sara Jones", "a2", "Fred")]);
        var events = ChangeDetector.Detect(Issue(Fred), h, TestSettings());
        Assert.Equal(2, events.Count);
        Assert.Equal((EventKind.Unassigned, "a1"), (events[0].Kind, events[0].Member.AccountId));
        Assert.Equal((EventKind.Assigned, "a2"), (events[1].Kind, events[1].Member.AccountId));
    }

    [Fact]
    public void Detect_IgnoresOtherFields()
    {
        var h = new ChangeHistory("h1", Sara, T0,
            [new ChangeItem("summary", null, "a", null, "b"), new ChangeItem("priority", "1", "Low", "2", "High")]);
        Assert.Empty(ChangeDetector.Detect(Issue(Sara), h, TestSettings()));
    }

    [Fact]
    public void ShouldToast_MyChange_FalseByDefault()
    {
        var me = new JiraUser("me", "Me");
        var e = Assert.Single(ChangeDetector.Detect(Issue(Sara), Status(me, "In Progress", "In Review"), TestSettings()));
        Assert.True(e.ByMe);
        Assert.False(ChangeDetector.ShouldToast(e, TestSettings()));
        var s = TestSettings(); s.AlertOnMyChanges = true;
        Assert.True(ChangeDetector.ShouldToast(e, s));
    }
}
