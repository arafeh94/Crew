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

    [Fact]
    public void Request_changes_needs_a_reason()
    {
        Assert.Equal(["pr", "review", "866", "--request-changes", "--body", "Rename the flag"], PullRequests.RequestChangesArgs(866, "  Rename the flag "));
        Assert.Throws<ArgumentException>(() => PullRequests.RequestChangesArgs(866, "  "));
    }

    [Fact] public void List_args_carry_the_filter()
    {
        var a = PullRequests.ListArgs(new PrFilter("open", Author: "ann", Label: "bug", Assignee: "bob", Review: "requested-me", Search: "login"));
        Assert.Equal(["pr", "list", "--state", "open", "--limit", "100"], a.Take(6));
        Assert.Contains("--json", a);
        Assert.Equal("ann", a[a.ToList().IndexOf("--author") + 1]);
        Assert.Equal("bug", a[a.ToList().IndexOf("--label") + 1]);
        Assert.Equal("bob", a[a.ToList().IndexOf("--assignee") + 1]);
        Assert.Equal("login review-requested:@me", a[a.ToList().IndexOf("--search") + 1]);
    }

    [Fact] public void Finds_the_issue_a_pull_request_is_for()
    {
        Assert.Equal("INSTRUCT-1091", PullRequests.IssueKeyOf(Pr(1, "x", "INSTRUCT-1091: Add help tickets")));
        Assert.Equal("INSTRUCT-1091", PullRequests.IssueKeyOf(Pr(1, "feature/instruct-1091-help-tickets", "Add help tickets")));
        Assert.Equal("PR-7", PullRequests.IssueKeyOf(Pr(1, "feature/PR-1-x", "Fix PR-7 typo"))); // the title wins
        Assert.Null(PullRequests.IssueKeyOf(Pr(1, "dev", "Bump deps to 2.0")));
    }

    [Fact] public void Merged_and_closed_lists_ask_for_fewer_prs()
    {
        Assert.Equal("40", PullRequests.ListArgs(new PrFilter("merged"))[5]);
        Assert.Equal("40", PullRequests.ListArgs(new PrFilter("all"))[5]);
    }

    private sealed class FlakyGh(int failures, string output) : IGitRunner
    {
        public int Calls;
        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct) =>
            ++Calls <= failures ? throw new InvalidOperationException("HTTP 502: 502 Bad Gateway (https://api.github.com/graphql)") : Task.FromResult(output);
    }

    [Fact] public async Task A_bad_gateway_is_tried_once_more()
    {
        var once = new FlakyGh(1, "[{\"number\":1},{\"number\":2}]");
        Assert.Equal(2, (await new PullRequests(once).ListAsync("C:/r", new PrFilter(), CancellationToken.None)).Count);
        Assert.Equal(2, once.Calls);
        var twice = new FlakyGh(2, "[]");
        await Assert.ThrowsAsync<InvalidOperationException>(() => new PullRequests(twice).ListAsync("C:/r", new PrFilter(), CancellationToken.None));
        Assert.False(PullRequests.IsTransient("gh: not logged in"));
    }

    [Fact] public void Json_fields_include_review_and_merge_state()
    {
        var json = PullRequests.ListArgs(new PrFilter())[PullRequests.ListArgs(new PrFilter()).ToList().IndexOf("--json") + 1];
        foreach (var f in new[] { "labels", "assignees", "reviewRequests", "latestReviews", "reviewDecision", "mergeable", "comments", "additions", "deletions", "updatedAt", "state" })
            Assert.Contains(f, json.Split(','));
    }

    [Fact] public void Reviewer_states_latest_wins_and_rerequest_after_changes_is_review_again()
    {
        var d = PullRequests.ParseDetails("C:/r", """
            [{"number":1,"title":"t","headRefName":"h","baseRefName":"dev","url":"u","author":{"login":"ann"},"isDraft":false,
              "labels":[{"name":"bug"}],"assignees":[{"login":"bob"}],"comments":[{},{}],"additions":5,"deletions":2,"updatedAt":"2026-12-03T10:00:00Z","state":"OPEN",
              "reviewDecision":"REVIEW_REQUIRED","mergeable":"MERGEABLE",
              "latestReviews":[{"author":{"login":"sam"},"state":"APPROVED"},{"author":{"login":"moe"},"state":"CHANGES_REQUESTED"}],
              "reviewRequests":[{"login":"moe"},{"login":"zed"}]}]
            """)[0];
        Assert.Equal([("sam", PrReviewState.Approved), ("moe", PrReviewState.ReviewAgain), ("zed", PrReviewState.Pending)],
                     d.Reviewers.Select(r => (r.Login, r.State)));
        Assert.Equal(["bug"], d.Labels); Assert.Equal(2, d.Comments); Assert.Equal(5, d.Additions);
    }

    [Fact] public void Commits_after_changes_requested_mean_review_again()
    {
        PrDetails D(string commitAt) => PullRequests.ParseDetails("r", $$"""
            [{"number":905,"title":"t","headRefName":"h","baseRefName":"dev","url":"u","author":{"login":"marwa"},"isDraft":false,
              "reviewDecision":"CHANGES_REQUESTED","mergeable":"MERGEABLE",
              "latestReviews":[{"author":{"login":"arafeh94"},"state":"CHANGES_REQUESTED","submittedAt":"2026-12-15T20:37:26Z"}],
              "commits":[{"committedDate":"2026-12-15T13:09:28Z"},{"committedDate":"{{commitAt}}"}]}]
            """)[0];
        var after = D("2026-12-15T21:14:25Z");
        Assert.Equal(new PrReviewer("arafeh94", PrReviewState.ReviewAgain, 1), after.Reviewers[0]);
        Assert.Equal("changes requested", after.MergeBlocker); // still blocked until approved, as on GitHub
        Assert.Equal(PrReviewState.ChangesRequested, D("2026-12-15T19:00:00Z").Reviewers[0].State);
    }

    [Fact] public void Commits_read_from_graphql_too()
    {
        var d = PullRequests.ParseDetails("r", """
            [{"number":1,"title":"t","headRefName":"h","baseRefName":"dev","url":"u","author":{"login":"a"},"isDraft":false,"reviewDecision":"CHANGES_REQUESTED","mergeable":"MERGEABLE",
              "latestReviews":{"nodes":[{"author":{"__typename":"User","login":"me"},"state":"CHANGES_REQUESTED","submittedAt":"2026-12-15T20:00:00Z"}]},
              "commits":{"nodes":[{"commit":{"committedDate":"2026-12-15T21:00:00Z"}},{"commit":{"committedDate":"2026-12-15T22:00:00Z"}}]}}]
            """)[0];
        Assert.Equal(new PrReviewer("me", PrReviewState.ReviewAgain, 2), d.Reviewers[0]);
    }

    [Fact] public void A_list_never_asks_for_commits_one_pull_request_does()
    {
        Assert.DoesNotContain("commits", PullRequests.ListFields.Split(','));
        Assert.Contains("commits", PullRequests.DetailFields.Split(','));
    }

    [Fact] public void Review_args()
    {
        Assert.Equal(["pr", "review", "905", "--approve"], PullRequests.ReviewArgs(905, true, null));
        Assert.Equal(["pr", "review", "905", "--request-changes", "--body", "Hash the secret"], PullRequests.ReviewArgs(905, false, "  Hash the secret "));
    }

    [Fact] public async Task Request_changes_needs_a_comment() =>
        await Assert.ThrowsAsync<ArgumentException>(() => new PullRequests(new NoGh()).ReviewAsync("r", 1, false, " ", CancellationToken.None));

    private sealed class NoGh : IGitRunner
    {
        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct) => throw new InvalidOperationException("gh not expected");
    }

    [Fact] public void Cannot_merge_when_conflicting_or_unknown()
    {
        PrDetails D(string dec, string m, bool draft = false) => PullRequests.ParseDetails("r", $$"""[{"number":1,"title":"t","headRefName":"h","baseRefName":"dev","url":"u","author":{"login":"a"},"isDraft":{{(draft ? "true" : "false")}},"reviewDecision":"{{dec}}","mergeable":"{{m}}"}]""")[0];
        Assert.True(D("APPROVED", "MERGEABLE").CanMerge);
        Assert.False(D("APPROVED", "CONFLICTING").CanMerge);
        Assert.False(D("APPROVED", "UNKNOWN").CanMerge);
        Assert.False(D("REVIEW_REQUIRED", "MERGEABLE").CanMerge);
        Assert.False(D("APPROVED", "MERGEABLE", draft: true).CanMerge);
    }

    [Fact] public void Merges_without_approval_when_the_repo_requires_none_unless_changes_are_requested()
    {
        PrDetails D(string dec, string m, bool draft = false) => PullRequests.ParseDetails("r", $$"""[{"number":1,"title":"t","headRefName":"h","baseRefName":"dev","url":"u","author":{"login":"a"},"isDraft":{{(draft ? "true" : "false")}},"reviewDecision":"{{dec}}","mergeable":"{{m}}"}]""")[0];
        Assert.True(D("", "MERGEABLE").CanMerge); // no branch protection: GitHub leaves the decision empty
        Assert.Null(D("APPROVED", "MERGEABLE").MergeBlocker);
        Assert.Equal("changes requested", D("CHANGES_REQUESTED", "MERGEABLE").MergeBlocker);
        Assert.Equal("changes requested", (D("", "MERGEABLE") with { Reviewers = [new PrReviewer("sam", PrReviewState.ChangesRequested)] }).MergeBlocker);
        Assert.Equal("needs approval", D("REVIEW_REQUIRED", "MERGEABLE").MergeBlocker);
        Assert.Equal("conflicts with dev", D("", "CONFLICTING").MergeBlocker);
        Assert.Equal("GitHub is still checking it", D("", "UNKNOWN").MergeBlocker);
        Assert.Equal("draft", D("", "MERGEABLE", draft: true).MergeBlocker);
    }

    [Fact] public void Close_args_add_a_comment_only_when_given()
    {
        Assert.Equal(["pr", "close", "843"], PullRequests.CloseArgs(843, null));
        Assert.Equal(["pr", "close", "843"], PullRequests.CloseArgs(843, "  "));
        Assert.Equal(["pr", "close", "843", "--comment", "Done in #850"], PullRequests.CloseArgs(843, " Done in #850 "));
    }

    [Fact] public void Merge_args_add_delete_branch_and_subject()
    {
        Assert.Equal(["pr", "merge", "843", "--squash", "--delete-branch", "--subject", "T (#843)"], PullRequests.MergeArgs(843, "squash", true, "T (#843)"));
        Assert.Equal(["pr", "merge", "7", "--merge"], PullRequests.MergeArgs(7, "merge", false, null));
        Assert.Equal(["pr", "merge", "7", "--merge"], PullRequests.MergeArgs(7, "bogus", false, null));
    }

    private sealed class RecordingGh(string slug) : IGitRunner
    {
        public readonly List<IReadOnlyList<string>> Calls = [];
        public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct)
        {
            Calls.Add(args);
            return Task.FromResult(args[0] == "repo" ? slug + Environment.NewLine : "");
        }
    }

    [Fact] public async Task Deleting_the_branch_names_the_repo_so_gh_leaves_the_local_clone_alone()
    {
        var gh = new RecordingGh("o/r");
        await new PullRequests(gh).MergeAsync("C:/code/r", 843, "squash", deleteBranch: true, "T (#843)", CancellationToken.None);
        Assert.Equal(["pr", "merge", "843", "--squash", "--repo", "o/r", "--delete-branch", "--subject", "T (#843)"], gh.Calls[^1]);

        var keep = new RecordingGh("o/r");
        await new PullRequests(keep).MergeAsync("C:/code/r", 7, "merge", deleteBranch: false, null, CancellationToken.None);
        Assert.Equal([["pr", "merge", "7", "--merge"]], keep.Calls); // no lookup when the branch stays
    }

    [Fact] public async Task Deleting_the_branch_refuses_when_gh_names_no_repo()
    {
        var gh = new RecordingGh("");
        await Assert.ThrowsAsync<InvalidOperationException>(() => new PullRequests(gh).MergeAsync("C:/code/r", 843, "squash", true, null, CancellationToken.None));
        Assert.DoesNotContain(gh.Calls, c => c[1] == "merge");
    }
}
