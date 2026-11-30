using Crew.Core.Changes;
using Crew.Core.Jira;
using Crew.Core.State;

namespace Crew.Core.Tests;

public class EventTextTests
{
    private static readonly JiraUser sara = new("a1", "Sara");
    private static readonly JiraUser fred = new("a2", "Fred");

    private static CrewEvent Ev(EventKind kind, JiraUser? actor = null) =>
        new("h1", "PROJ-1", "Fix login", kind, sara, actor ?? sara, "In Progress", "In Review", DateTimeOffset.UnixEpoch, false);

    [Fact] public void Started() => Assert.Equal(("Sara started PROJ-1", "Fix login"), EventText.For(Ev(EventKind.Started)));
    [Fact] public void MovedBySelf() => Assert.Equal("Sara moved PROJ-1: In Progress → In Review", EventText.For(Ev(EventKind.StatusChanged, actor: sara)).Title);
    [Fact] public void MovedByOther() => Assert.Equal("Fred moved Sara's PROJ-1: In Progress → In Review", EventText.For(Ev(EventKind.StatusChanged, actor: fred)).Title);
    [Fact] public void Assigned() => Assert.Equal(("PROJ-1 assigned to Sara", "Fix login · by Fred"), EventText.For(Ev(EventKind.Assigned, actor: fred)));
    [Fact] public void Unassigned() => Assert.Equal("Sara unassigned from PROJ-1", EventText.For(Ev(EventKind.Unassigned, actor: fred)).Title);
    [Fact] public void Batch() => Assert.Equal(("7 team updates", "Open Crew to see them all"), EventText.Batch(7));
}
