using Crew.Core.Changes;
using Crew.Core.Git;

namespace Crew.Core.Tests;

public class ReviewNoticeTests
{
    private static ReviewProgress P(ReviewState state, int comments, int files, string? verdict, string? error = null) =>
        new("schools_web#895", 1, DateTimeOffset.Now, state, 5, 5, 0, comments, files, [], verdict, null, error, 0)
        { Title = "INSTRUCT-1091: Add help tickets", Prs = new Dictionary<string, int> { ["C:/r/schools_web"] = 895 } };

    [Fact]
    public void Finished_review_reads_like_the_inbox_rows()
    {
        var (title, body, target) = ReviewNotice.For(P(ReviewState.Done, 3, 2, "Mostly good. Two things to fix before merging.\nMore detail."));
        Assert.Equal("Crew AI finished reviewing INSTRUCT-1091: Add help tickets", title);
        Assert.Equal("Mostly good.\n3 comments added on 2 files", body);
        Assert.Equal("pr:C:/r/schools_web#895", target);
        Assert.Equal(("C:/r/schools_web", 895), ReviewNotice.ParsePr(target));
        Assert.Equal("schools_web#895", ReviewNotice.Label(ReviewNotice.ParsePr(target)!.Value));
        Assert.True(InboxMine.IsMine(title, "Sam"));
    }

    [Fact]
    public void No_comments_failed_reviews_and_issue_targets()
    {
        Assert.Equal("No comments added", ReviewNotice.For(P(ReviewState.Done, 0, 0, null)).Body);
        var failed = ReviewNotice.For(P(ReviewState.Failed, 0, 0, null, "Relay is not running"));
        Assert.Equal(("Crew AI couldn't review INSTRUCT-1091: Add help tickets", "Relay is not running"), (failed.Title, failed.Body));
        var issue = new ReviewProgress("INSTRUCT-7", 1, DateTimeOffset.Now, ReviewState.Done, 1, 1, 0, 1, 1, [], null, null, null, 0);
        Assert.Equal(("Crew AI finished reviewing INSTRUCT-7", "INSTRUCT-7"), (ReviewNotice.For(issue).Title, ReviewNotice.For(issue).Target));
        Assert.Null(ReviewNotice.ParsePr("INSTRUCT-7"));
    }
}
