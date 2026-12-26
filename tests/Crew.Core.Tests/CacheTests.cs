using Crew.Core.Ai;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.State;
using Microsoft.Data.Sqlite;
using static Crew.Core.Tests.ChangeDetectorTests;

namespace Crew.Core.Tests;

public class CacheTests
{
    private static IssueContext Ctx(DateTimeOffset updated, int comments = 1) => new(
        new IssueDetail("PROJ-1", "S", "In Progress", null, "Task", Sara, null, null, T0.AddDays(-9), updated, null, "desc",
            Enumerable.Range(0, comments).Select(i => new IssueComment(Fred, T0.AddDays(-i), "c" + i)).ToList(), comments),
        [new ChangeHistory("h1", Sara, T0, [])],
        [new Transition("31", "Done", "Done", "done")]);

    [Fact]
    public void IssueFingerprint_SameDataSame_AnyDay()
    {
        var s = TestSettings();
        Assert.Equal(Fingerprint.Issue(Ctx(T0), s, T0), Fingerprint.Issue(Ctx(T0), s, T0.AddDays(3)));
    }

    [Fact]
    public void IssueFingerprint_ChangesWithIssueCommentsTeamOrModel()
    {
        var s = TestSettings();
        var baseline = Fingerprint.Issue(Ctx(T0), s, T0);
        Assert.NotEqual(baseline, Fingerprint.Issue(Ctx(T0.AddMinutes(1)), s, T0));   // issue updated
        Assert.NotEqual(baseline, Fingerprint.Issue(Ctx(T0, comments: 2), s, T0));    // new comment
        var model = TestSettings(); model.AiProvider = "x"; model.AiModel = "y";
        Assert.NotEqual(baseline, Fingerprint.Issue(Ctx(T0), model, T0));
        var team = TestSettings(); team.Team.Add(new TeamMember("z", "Zed"));
        Assert.NotEqual(baseline, Fingerprint.Issue(Ctx(T0), team, T0));
    }

    [Fact]
    public void ActionsFingerprint_ChangesWhenBoardOrActivityChanges()
    {
        var s = TestSettings();
        static Crew.Core.Board.MyDeadline[] Mine(JiraIssue i, params string[] roles) => [new(i, roles, false)];
        var mine = Mine(Issue(Sara), "QA");
        var a = Fingerprint.Actions(mine, [], null, s, T0);
        Assert.Equal(a, Fingerprint.Actions(Mine(Issue(Sara), "QA"), [], null, s, T0.AddDays(1)));
        Assert.NotEqual(a, Fingerprint.Actions(Mine(Issue(Sara) with { Status = "In Review" }, "QA"), [], null, s, T0));
        Assert.NotEqual(a, Fingerprint.Actions(Mine(Issue(Sara), "Lead"), [], null, s, T0));
        var ev = new CrewEvent("h9", "PROJ-1", "S", EventKind.Started, Sara, Sara, null, null, T0, false);
        Assert.NotEqual(a, Fingerprint.Actions(mine, [ev], null, s, T0));
    }

    [Fact]
    public void StateCache_HitOnlyOnSameFingerprint()
    {
        var cs = $"Data Source=cache-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        using var keep = new SqliteConnection(cs);
        keep.Open();
        using var st = new StateStore(cs);
        Assert.Null(st.GetCached("insight:PROJ-1", "f1"));
        st.SetCached("insight:PROJ-1", "f1", "{\"x\":1}", T0);
        Assert.Equal(("{\"x\":1}", T0), st.GetCached("insight:PROJ-1", "f1"));
        Assert.Null(st.GetCached("insight:PROJ-1", "f2"));
        st.SetCached("insight:PROJ-1", "f2", "{\"x\":2}", T0);
        Assert.Null(st.GetCached("insight:PROJ-1", "f1")); // replaced
    }
}
