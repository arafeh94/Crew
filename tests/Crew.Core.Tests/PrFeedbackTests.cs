using Crew.Core.Git;
using Xunit;

namespace Crew.Core.Tests;

public class PrFeedbackTests
{
    private const string Checks = """
        {"data":{"repository":{"pullRequest":{"commits":{"nodes":[{"commit":{"statusCheckRollup":{"contexts":{"nodes":[
          {"__typename":"CheckRun","name":"test","conclusion":"FAILURE","status":"COMPLETED","detailsUrl":"https://github.com/o/r/actions/runs/111/job/222","checkSuite":{"workflowRun":{"workflow":{"name":"CI"}}}},
          {"__typename":"CheckRun","name":"lint","conclusion":"SUCCESS","status":"COMPLETED","detailsUrl":"https://github.com/o/r/actions/runs/111/job/223","checkSuite":{"workflowRun":{"workflow":{"name":"CI"}}}},
          {"__typename":"CheckRun","name":"e2e","conclusion":null,"status":"IN_PROGRESS","detailsUrl":"https://github.com/o/r/actions/runs/112/job/300","checkSuite":{"workflowRun":{"workflow":{"name":"E2E"}}}},
          {"__typename":"CheckRun","name":"docs","conclusion":"SKIPPED","status":"COMPLETED","detailsUrl":null,"checkSuite":null},
          {"__typename":"StatusContext","context":"ci/jenkins","state":"ERROR","targetUrl":"https://jenkins.example/job/9"}
        ]}}}}]}}}}}
        """;

    [Fact]
    public void Reads_the_head_commits_checks()
    {
        var checks = PrChecks.Parse(Checks);
        Assert.Equal(["CI / test", "CI / lint", "E2E / e2e", "docs", "ci/jenkins"], checks.Select(c => c.Label));
        Assert.Equal([PrCheck.Fail, PrCheck.Pass, PrCheck.Pending, PrCheck.Skip, PrCheck.Fail], checks.Select(c => c.State));
        Assert.Empty(PrChecks.Parse("""{"data":{"repository":{"pullRequest":{"commits":{"nodes":[{"commit":{"statusCheckRollup":null}}]}}}}}"""));
        Assert.Empty(PrChecks.Parse("""{"data":{"repository":{"pullRequest":null}}}"""));
    }

    [Fact]
    public void A_failed_actions_job_has_its_log_another_ci_doesnt()
    {
        var checks = PrChecks.Parse(Checks);
        Assert.Equal(["run", "view", "--job", "222", "--log-failed"], PrChecks.LogArgs(checks[0]));
        Assert.Equal(["run", "view", "77", "--log-failed"], PrChecks.LogArgs(new PrCheck("x", null, PrCheck.Fail, "https://github.com/o/r/actions/runs/77")));
        Assert.Null(PrChecks.LogArgs(checks[4]));
    }

    [Fact]
    public void The_log_loses_its_job_step_time_and_colours()
    {
        const string log = "test\tRun tests\t2026-12-01T10:00:00.1234567Z \u001b[31mFAIL\u001b[0m src/cart.test.js\r\n" +
                           "test\tRun tests\t2026-12-01T10:00:01.0000000Z   ● Cart › adds\n";
        Assert.Equal("FAIL src/cart.test.js\n  ● Cart › adds\n", PrChecks.CleanLog(log));
        // As gh gives it: a BOM before the first time, and Actions' folding marks.
        Assert.Equal("Current runner version: '2.338.2'\nRun npm test\nok\n",
            PrChecks.CleanLog("release\tUNKNOWN STEP\t\uFEFF2026-12-21T00:54:04.6603181Z Current runner version: '2.338.2'\n" +
                              "release\tUNKNOWN STEP\t2026-12-21T00:54:04.7360518Z ##[group]Run npm test\n" +
                              "release\tUNKNOWN STEP\t2026-12-21T00:54:04.8Z ##[endgroup]\n" +
                              "release\tUNKNOWN STEP\t2026-12-21T00:54:04.9Z ok\n"));
        var request = PrChecks.Request(12, PrChecks.Parse(Checks)[0], "boom");
        Assert.StartsWith("The CI check CI / test fails on pull request #12. Fix it.", request);
        Assert.Contains("Its page: https://github.com/o/r/actions/runs/111/job/222", request);
        Assert.Contains("```", request);
        Assert.Contains("not a GitHub Actions job", PrChecks.Request(12, PrChecks.Parse(Checks)[4], null));
    }

    private static ReviewThread Thread(string id, bool resolved, params (string Who, string Text)[] notes) =>
        new(id, "src/Cart.cs", 42, resolved, null, [.. notes.Select((n, i) => new ThreadNote(100 + i, n.Who, DateTimeOffset.UnixEpoch, n.Text, false))]);

    [Fact]
    public void Open_comments_become_rows_and_keep_their_state_when_read_again()
    {
        var threads = new[]
        {
            Thread("T1", false, ("dana", "Name it after the slug"), ("me", "Why?")),
            Thread("T2", true, ("dana", "Typo")),
            Thread("T3", false, ("lee", "Missing null check")),
            new ReviewThread("", "a.cs", 1, false, null, [new ThreadNote(0, "me", DateTimeOffset.UnixEpoch, "draft", false)]),
        };
        var rows = PrTodo.From(threads);
        Assert.Equal(["T1", "T3"], rows.Select(r => r.Thread));
        Assert.Equal((100L, "dana", "Name it after the slug", "dana: Name it after the slug\nme: Why?"), (rows[0].Comment, rows[0].Author, rows[0].Text, rows[0].Talk));
        Assert.Equal("Cart.cs:42", rows[0].Where);

        var worked = new[] { rows[0] with { State = TodoRow.Fixed, Commit = "6f13b17" }, rows[1] };
        var again = PrTodo.Merge(worked, [Thread("T1", false, ("dana", "Name it after the slug!")), Thread("T3", true, ("lee", "x")), Thread("T4", false, ("kim", "New"))]);
        Assert.Equal(["T1", "T3", "T4"], again.Select(r => r.Thread));
        Assert.Equal((TodoRow.Fixed, "6f13b17", "Name it after the slug!"), (again[0].State, again[0].Commit, again[0].Text));
        Assert.Equal(TodoRow.Resolved, again[1].State);
        Assert.Equal(TodoRow.Open, again[2].State);
        Assert.Equal(1, PrTodo.Waiting(again));
        Assert.Equal(again[0], PrTodo.Decode(PrTodo.Encode(again[0])));
        Assert.Null(PrTodo.Decode("not json"));
    }

    [Fact]
    public void A_row_asks_for_its_fix_and_its_reply()
    {
        var row = PrTodo.From([Thread("T1", false, ("dana", "Name it after the slug"))])[0];
        Assert.Equal("Address dana's comment on Cart.cs:42", PrTodo.FixQuestion(row));
        Assert.Contains("pull request #12, at src/Cart.cs line 42", PrTodo.FixRequest(12, row));
        Assert.EndsWith("dana: Name it after the slug", PrTodo.FixRequest(12, row));
        Assert.StartsWith("Address these 1 review comments on pull request #12", PrTodo.FixAllRequest(12, [row]));
        Assert.Equal("Done in 6f13b17.", PrTodo.Done("6f13b17"));
        Assert.Contains("dana: Name it after the slug", PrTodo.ReplyQuestion(row));
    }

    [Fact]
    public void The_branchs_pr_comes_first_among_the_suggestions()
    {
        var state = new GitState("C:/r", "feature", false, [new LocalBranch("feature", "origin/feature", 0, 0, false, "x", DateTimeOffset.UnixEpoch, true, "")], []);
        var list = GitAssist.Suggestions(state, "main", DateTimeOffset.UnixEpoch, new PrFeedback(12, 3, ["CI / test", "ci/jenkins"]));
        Assert.Equal((GitSuggestionKind.FixCi, "Fix CI: CI / test and 1 more failed on #12"), (list[0].Kind, list[0].Text));
        Assert.Equal((GitSuggestionKind.Comments, "Address 3 comments on #12"), (list[1].Kind, list[1].Text));
        Assert.DoesNotContain(GitAssist.Suggestions(state, "main", DateTimeOffset.UnixEpoch, new PrFeedback(12, 0, [])), s => s.Kind is GitSuggestionKind.Comments or GitSuggestionKind.FixCi);
    }
}
