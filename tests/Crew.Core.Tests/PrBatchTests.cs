using Crew.Core.Git;

namespace Crew.Core.Tests;

/// <summary>The Pull Requests page's one GitHub call per repo: what it asks, and each view's list out of the answer.</summary>
public class PrBatchTests
{
    private static string Query(params PrFilter[] filters) => PrBatch.Args(filters)[3];

    [Fact]
    public void The_open_list_answers_by_author_label_assignee_and_drafts()
    {
        var q = Query(new PrFilter(), new PrFilter(Author: "@me"), new PrFilter(Label: "bug"), new PrFilter(Assignee: "bob"),
            new PrFilter(Search: "draft:true"), new PrFilter(Hidden: true));
        Assert.DoesNotContain("v0:", q); // nothing else is asked
        Assert.DoesNotContain("search(", q);
        Assert.Contains("open: pullRequests(states:OPEN,first:100", q);
        Assert.Equal(["api", "graphql", "-f"], PrBatch.Args([new PrFilter()]).Take(3));
    }

    [Fact]
    public void Other_filters_get_their_own_part_of_the_same_call()
    {
        var review = new PrFilter(Review: "requested-me");
        var args = PrBatch.Args([review, new PrFilter("merged"), review]);
        Assert.Contains("v0: search(query:$q0,type:ISSUE,first:100)", args[3]);
        Assert.Contains("v1: pullRequests(states:[MERGED],first:40", args[3]);
        Assert.DoesNotContain("v2:", args[3]); // asked once
        Assert.Contains("q0=repo:{owner}/{repo} is:pr is:open review-requested:@me sort:created-desc", args);
        // "Can it merge" is slow for GitHub and means nothing for a merged one.
        Assert.Contains("mergeable", args[3][..args[3].IndexOf("fragment Done", StringComparison.Ordinal)]);
        Assert.DoesNotContain("mergeable", args[3][args[3].IndexOf("fragment Done", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void Search_text_carries_the_whole_filter()
    {
        Assert.Equal("repo:{owner}/{repo} is:pr is:merged author:ann label:\"needs work\" assignee:bob review:approved login sort:updated-asc",
            PrBatch.SearchText(new PrFilter("merged", "ann", "needs work", "bob", "approved", "login sort:updated-asc")));
        Assert.Equal("repo:{owner}/{repo} is:pr author:ann sort:created-desc", PrBatch.SearchText(new PrFilter("all", "ann")));
    }

    [Fact]
    public void Reads_graphql_the_way_gh_lists_it()
    {
        const string json = """
            {"data":{"viewer":{"login":"ann"},"repository":{"mergeCommitAllowed":true,"squashMergeAllowed":true,"rebaseMergeAllowed":false,
              "open":{"nodes":[
                {"number":1,"title":"t","headRefName":"h","baseRefName":"dev","url":"u","author":{"__typename":"User","login":"ann"},"isDraft":true,
                 "labels":{"nodes":[{"name":"Bug"}]},"assignees":{"nodes":[{"login":"bob"}]},"comments":{"totalCount":3},"additions":5,"deletions":2,
                 "updatedAt":"2026-12-03T10:00:00Z","state":"OPEN","reviewDecision":null,"mergeable":"MERGEABLE",
                 "latestReviews":{"nodes":[{"author":{"__typename":"User","login":"sam"},"state":"APPROVED"},{"author":{"__typename":"User","login":"moe"},"state":"CHANGES_REQUESTED"}]},
                 "reviewRequests":{"nodes":[{"requestedReviewer":{"login":"moe"}},{"requestedReviewer":{"slug":"backend"}},{"requestedReviewer":null}]}},
                {"number":2,"title":"bump","headRefName":"h2","baseRefName":"dev","url":"u","author":{"__typename":"Bot","login":"dependabot"},"isDraft":false,"updatedAt":"2026-12-02T10:00:00Z","state":"OPEN"}]}}}}
            """;
        PrFilter mine = new(Author: "@me"), bugs = new(Label: "bug"), drafts = new(Search: "draft:true"), bots = new(Author: "app/dependabot"), bob = new(Assignee: "Bob");
        var r = PrBatch.Read("C:/r", [mine, bugs, drafts, bots, bob], json);
        var pr = Assert.Single(r.Lists[mine]);
        Assert.Equal([("sam", PrReviewState.Approved), ("moe", PrReviewState.ReviewAgain), ("backend", PrReviewState.Pending)], pr.Reviewers.Select(x => (x.Login, x.State)));
        Assert.Equal((3, 5, 2, "", "MERGEABLE"), (pr.Comments, pr.Additions, pr.Deletions, pr.ReviewDecision, pr.Mergeable));
        Assert.Equal(1, Assert.Single(r.Lists[bugs]).Pr.Number);
        Assert.Equal(1, Assert.Single(r.Lists[drafts]).Pr.Number);
        Assert.Equal(1, Assert.Single(r.Lists[bob]).Pr.Number);
        Assert.Equal("app/dependabot", Assert.Single(r.Lists[bots]).Pr.Author); // as gh names a bot
        Assert.Equal(["merge", "squash"], r.Allowed.Order());
    }
}
