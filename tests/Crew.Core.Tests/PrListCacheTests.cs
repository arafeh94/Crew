using Crew.Core.Git;

namespace Crew.Core.Tests;

public class PrListCacheTests
{
    private static PrDetails Pr(int n, DateTimeOffset at) => new(new PullRequest(n, "t", "h", "dev", "u", "ann", false), "C:/r",
        ["bug"], [], [new PrReviewer("sam", PrReviewState.Approved)], "", "MERGEABLE", 1, 2, 3, at, "OPEN");

    [Fact]
    public void Lists_survive_a_restart_and_the_key_ignores_repo_order()
    {
        var file = Path.Combine(Path.GetTempPath(), $"prcache-{Guid.NewGuid():N}.json");
        try
        {
            var at = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
            var key = PrListCache.Key(["C:/b", "C:/A"], new PrFilter(Author: "@me"));
            Assert.Equal(key, PrListCache.Key(["C:/a/", "C:/B"], new PrFilter(Author: "@me")));
            Assert.NotEqual(key, PrListCache.Key(["C:/a", "C:/b"], new PrFilter()));

            new PrListCache(file).Put(key, [Pr(7, at)], at);
            var e = new PrListCache(file).Get(key);
            Assert.NotNull(e);
            Assert.Equal(at, e.FetchedAt);
            var pr = Assert.Single(e.Prs);
            Assert.Equal(7, pr.Pr.Number);
            Assert.Equal(["bug"], pr.Labels);
            Assert.Equal(PrReviewState.Approved, pr.Reviewers[0].State);
            Assert.True(pr.CanMerge);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void A_pull_request_read_again_unchanged_has_the_same_content()
    {
        var at = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        var (one, again) = (Pr(7, at), Pr(7, at));
        Assert.NotEqual(one, again); // the record compares its lists by reference: why every fetch redrew every row
        Assert.True(PullRequestBoard.SameContent(one, again));
        Assert.False(PullRequestBoard.SameContent(one, Pr(8, at)));
        Assert.False(PullRequestBoard.SameContent(one, Pr(7, at.AddMinutes(1))));
        Assert.False(PullRequestBoard.SameContent(one, again with { Labels = ["bug", "ui"] }));
        Assert.False(PullRequestBoard.SameContent(one, again with { Reviewers = [new PrReviewer("sam", PrReviewState.Pending)] }));
        Assert.False(PullRequestBoard.SameContent(one, again with { Mergeable = "CONFLICTING" }));
    }

    [Fact]
    public async Task Lists_put_at_the_same_time_are_all_in_the_file()
    {
        var file = Path.Combine(Path.GetTempPath(), $"prcache-{Guid.NewGuid():N}.json");
        try
        {
            var at = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
            var cache = new PrListCache(file);
            await Task.WhenAll(Enumerable.Range(0, 12).Select(n => Task.Run(() => cache.Put("k" + n, [Pr(n, at)], at))));
            var read = new PrListCache(file);
            Assert.All(Enumerable.Range(0, 12), n => Assert.Equal(n, Assert.Single(read.Get("k" + n)!.Prs).Pr.Number));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void A_merged_pull_request_leaves_every_open_list()
    {
        var at = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        var cache = new PrListCache(Path.Combine(Path.GetTempPath(), $"prcache-{Guid.NewGuid():N}.json")); // never written
        cache.Keep([new("open", [Pr(7, at), Pr(8, at)]), new("mine", [Pr(7, at)]), new("merged", [Pr(7, at) with { State = "MERGED" }])], at);
        cache.Remove("c:/R", 7);
        Assert.Equal([8], cache.Get("open")!.Prs.Select(p => p.Pr.Number));
        Assert.Empty(cache.Get("mine")!.Prs);
        Assert.Single(cache.Get("merged")!.Prs);
        Assert.Equal(PrListCache.Key(["C:/r"], new PrFilter()), PrListCache.Key(["C:/r"], new PrFilter(Hidden: true))); // one list for both
    }

    [Fact]
    public void Keeps_only_the_most_recent_lists()
    {
        var file = Path.Combine(Path.GetTempPath(), $"prcache-{Guid.NewGuid():N}.json");
        try
        {
            var cache = new PrListCache(file, keep: 2);
            var at = DateTimeOffset.Now;
            cache.Put("a", [], at.AddMinutes(-2));
            cache.Put("b", [], at.AddMinutes(-1));
            cache.Put("c", [], at);
            var again = new PrListCache(file, keep: 2);
            Assert.Null(again.Get("a"));
            Assert.NotNull(again.Get("c"));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void A_broken_file_is_an_empty_cache()
    {
        var file = Path.Combine(Path.GetTempPath(), $"prcache-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, "{not json");
        try { Assert.Null(new PrListCache(file).Get("x")); }
        finally { File.Delete(file); }
    }
}

public class PrListCacheOpenTests
{
    private static PrDetails Pr(int n, string repo, string state, DateTimeOffset at, string title = "t") => new(new PullRequest(n, title, "h", "dev", "u", "ann", false), repo,
        [], [], [], "", "MERGEABLE", 1, 2, 3, at, state);

    [Fact]
    public void Open_lists_each_open_pull_request_once_from_the_newest_fetch()
    {
        var file = Path.Combine(Path.GetTempPath(), $"prcache-{Guid.NewGuid():N}.json");
        var t = new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);
        var cache = new PrListCache(file);
        cache.Keep([new("old", [Pr(1, "C:/a", "OPEN", t, "old title"), Pr(2, "C:/a", "MERGED", t)])], t);
        cache.Keep([new("new", [Pr(1, "c:/A", "OPEN", t.AddMinutes(5), "new title"), Pr(3, "C:/b", "OPEN", t.AddMinutes(1)), Pr(1, "C:/b", "OPEN", t)])], t.AddHours(1));
        var open = cache.Open();
        Assert.Equal([(1, "new title"), (3, "t"), (1, "t")], open.Select(p => (p.Pr.Number, p.Pr.Title)));
    }
}
