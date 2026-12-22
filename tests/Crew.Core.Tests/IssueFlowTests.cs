using Crew.Core.Git;
using Crew.Core.Widgets;

namespace Crew.Core.Tests;

public class IssueFlowTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "crew-flow-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private static GitThread Thread(params ChatTurn[] turns) =>
        new("t1", "Plan INSTRUCT-1261: Route attached files by school", "feature/INSTRUCT-1261", T0, T0, GitThreadState.Done, null, turns, IssueKey: "INSTRUCT-1261");

    private static ChatTurn User(string text, int min) => new(ChatTurn.User, text, T0.AddMinutes(min));
    private static ChatTurn Plan(int min) => new(ChatTurn.Claude, "1. Pick the bucket by school.", T0.AddMinutes(min), ReadOnly: true);
    private static ChatTurn Change(string outcome, int min) => new("change", "card" + min, T0.AddMinutes(min), Plan: ["Route by school", "", "dev", "a91c2e4", outcome]);

    [Fact]
    public void Steps_are_read_from_the_thread_and_the_next_follows_the_furthest_done()
    {
        var planned = Thread(User("plan it", 0), Plan(1));
        Assert.Equal([IssueStep.Plan], IssueFlow.Done(planned));
        Assert.Equal(IssueStep.Build, IssueFlow.Next(IssueFlow.Done(planned)));

        // A change that failed or was undone isn't built.
        var undone = Thread(User("plan it", 0), Plan(1), User(GitAssist.DoIt, 2), Change("undone", 3));
        Assert.DoesNotContain(IssueStep.Build, IssueFlow.Done(undone));

        var built = Thread(User("plan it", 0), Plan(1), User(GitAssist.DoIt, 2), Change("committed", 3));
        Assert.Equal(IssueStep.Test, IssueFlow.Next(IssueFlow.Done(built)));

        // Tests asked, still waiting: not done. Answered: done.
        var testing = Thread([.. built.Turns, User(IssueFlow.TestRequest, 4)]);
        Assert.DoesNotContain(IssueStep.Test, IssueFlow.Done(testing));
        var tested = Thread([.. testing.Turns, Change("nochange", 5)]);
        Assert.Equal(IssueStep.Pr, IssueFlow.Next(IssueFlow.Done(tested)));

        // A skipped step stays skipped: a PR made without testing offers Jira next.
        var pr = built with { PrNumber = 891 };
        Assert.Equal(IssueStep.Jira, IssueFlow.Next(IssueFlow.Done(pr)));
        Assert.Null(IssueFlow.Next(IssueFlow.Done(pr.Mark(IssueFlow.Reported))));
        Assert.Equal(IssueStep.Plan, IssueFlow.Next(IssueFlow.Done(Thread())));
    }

    [Fact]
    public void Build_on_main_makes_the_branch_first()
    {
        var planned = IssueFlow.Done(Thread(Plan(1)));
        Assert.True(IssueFlow.NeedsBranch("main", "main", planned));
        Assert.False(IssueFlow.NeedsBranch("feature/INSTRUCT-1261", "main", planned));
        Assert.False(IssueFlow.NeedsBranch("main", "main", new HashSet<IssueStep> { IssueStep.Plan, IssueStep.Build }));
        Assert.False(IssueFlow.NeedsBranch("main", null, planned));
    }

    [Fact]
    public void Texts_carry_the_issue_key()
    {
        Assert.Equal("INSTRUCT-1261: Route attached files by school", IssueFlow.PrTitle("INSTRUCT-1261", "Route attached files by school"));
        Assert.Equal("INSTRUCT-1261 route files", IssueFlow.PrTitle("INSTRUCT-1261", " INSTRUCT-1261 route files "));
        Assert.Equal("Route attached files by school", IssueFlow.Topic("INSTRUCT-1261", "Plan INSTRUCT-1261: Route attached files by school"));
        Assert.Equal("Something else", IssueFlow.Topic("INSTRUCT-1261", "Something else"));
        Assert.Equal("PR #891: Route files https://github.com/o/r/pull/891", IssueFlow.PrLine(891, "Route files ", "https://github.com/o/r/pull/891"));
        Assert.Contains("End with this line as it is: PR #891: Route files", IssueFlow.ReportQuestion("INSTRUCT-1261", IssueFlow.PrLine(891, "Route files", null)));
        // Share without an issue: a summary for the team, with the thread's commits as they are.
        var share = IssueFlow.ReportQuestion(null, null, ["a1b2c3d Route files"]);
        Assert.StartsWith("Write a short summary of what was done in this conversation, to share", share);
        Assert.Contains("Then these commit lines as they are:\na1b2c3d Route files\n", share);
        Assert.Equal("### Route files\n\nRoutes moved.\n- tests pass\n- docs\n", IssueFlow.Markdown(" Route files ", "Routes moved.\r\n\u00B7 tests pass\n  \u00B7 docs\n"));
        Assert.StartsWith("Plan (from Crew's Ask Claude):\n\n1.", IssueFlow.PlanComment(" 1. Pick it "));
    }

    [Fact]
    public void A_thread_is_found_by_its_issue_across_repos_and_kept_with_its_marks()
    {
        var store = new GitThreadStore(_dir);
        var older = Thread(Plan(1)) with { Id = "old", Updated = T0 };
        var newer = Thread(Plan(1)) with { Id = "new", Updated = T0.AddHours(1), PrNumber = 891 };
        store.Put(@"C:\code\api", older);
        store.Put(@"C:\code\web", newer.Mark(IssueFlow.PlanPosted).Mark(IssueFlow.PlanPosted));
        store.Put(@"C:\code\web", Thread() with { Id = "agent", Updated = T0.AddHours(2), ParentId = "new" }); // an agent's never

        var again = new GitThreadStore(_dir); // read back from the files
        var found = again.ForIssue([@"C:\code\api", @"C:\code\web"], "instruct-1261");
        Assert.Equal((@"C:\code\web", "new"), (found?.Repo, found?.Thread.Id));
        Assert.Equal(891, found?.Thread.PrNumber);
        Assert.Equal([IssueFlow.PlanPosted], found?.Thread.Marks);
        Assert.Null(again.ForIssue([@"C:\code\api"], "INSTRUCT-9"));
    }
}
