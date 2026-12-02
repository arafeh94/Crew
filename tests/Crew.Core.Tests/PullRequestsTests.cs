using Crew.Core.Git;

namespace Crew.Core.Tests;

public class PullRequestsTests
{
    private static PullRequest Pr(int n, string head, string title = "x") => new(n, title, head, "dev", $"https://github.com/o/r/pull/{n}", "ann", false);

    [Fact]
    public void Parses_gh_output()
    {
        var prs = PullRequests.Parse("""[{"number":12,"title":"Add login","headRefName":"feature/P-1-login","baseRefName":"dev","url":"u","author":{"login":"ann"},"isDraft":true}]""");
        Assert.Equal(12, prs[0].Number);
        Assert.Equal("feature/P-1-login", prs[0].Head);
        Assert.Equal("ann", prs[0].Author);
        Assert.True(prs[0].Draft);
    }

    [Fact]
    public void Finds_the_issues_pull_request()
    {
        var prs = new[] { Pr(1, "feature/P-10-other"), Pr(2, "feature/P-1-login"), Pr(3, "fix/misc", "P-7 typo") };
        Assert.Equal(2, PullRequests.ForIssue(prs, "P-1")!.Number);          // P-10 doesn't count as P-1
        Assert.Equal(3, PullRequests.ForIssue(prs, "p-7")!.Number);          // by title
        Assert.Equal(1, PullRequests.ForIssue(prs, "P-1", "feature/P-10-other")!.Number); // Crew's branch wins
        Assert.Null(PullRequests.ForIssue(prs, "P-99"));
        Assert.Null(PullRequests.ForIssue([Pr(1, "a/P-1"), Pr(2, "b/P-1")], "P-1")); // ambiguous
    }

    [Fact]
    public void Reads_allowed_methods()
    {
        Assert.Equal(["squash"], PullRequests.Allowed("""{"mergeCommitAllowed":false,"squashMergeAllowed":true,"rebaseMergeAllowed":false}""").Order());
        Assert.Equal(3, PullRequests.Allowed("{}").Count);
    }

    [Fact]
    public void Picks_an_allowed_merge_method()
    {
        Assert.Equal("--merge", PullRequests.MethodFlag("""{"mergeCommitAllowed":true,"squashMergeAllowed":true}"""));
        Assert.Equal("--squash", PullRequests.MethodFlag("""{"mergeCommitAllowed":false,"squashMergeAllowed":true,"rebaseMergeAllowed":true}"""));
        Assert.Equal("--rebase", PullRequests.MethodFlag("""{"mergeCommitAllowed":false,"squashMergeAllowed":false,"rebaseMergeAllowed":true}"""));
    }
}
