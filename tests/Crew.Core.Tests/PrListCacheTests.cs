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
