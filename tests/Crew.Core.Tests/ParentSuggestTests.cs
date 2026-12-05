using Crew.Core.Issues;
using Crew.Core.Jira;
using Xunit;

namespace Crew.Core.Tests;

public class ParentSuggestTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private static JiraIssue I(string key, string summary, string type = "Task", int daysAgo = 1) =>
        new(key, summary, "To Do", null, null, T0.AddDays(-daysAgo), null, 0, 0, Type: type);

    private static readonly JiraIssue[] Open =
    [
        I("P-1", "Monthly performance report"),
        I("P-2", "Export invoices to CSV", "Epic"),
        I("P-3", "Login page redesign", "Story"),
        I("P-4", "Teams time clock sync"),
    ];

    [Fact]
    public void Best_finds_the_issue_with_the_same_words()
    {
        Assert.Equal("P-2", ParentSuggest.Best("Invoice export: add the date column", Open)?.Key);
        Assert.Equal("P-3", ParentSuggest.Best("Login button misaligned on the redesigned page", Open)?.Key);
    }

    [Fact]
    public void Words_match_on_their_first_letters()
    {
        // "exporting" and "export" share their first five letters.
        Assert.Equal("P-2", ParentSuggest.Best("Exporting invoices fails for large months", Open)?.Key);
    }

    [Fact]
    public void Nothing_alike_suggests_nothing()
    {
        Assert.Null(ParentSuggest.Best("Upgrade the build server", Open));
        Assert.Null(ParentSuggest.Best("", Open));
        Assert.Null(ParentSuggest.Best("the and to", Open));
    }

    [Fact]
    public void The_issue_itself_is_never_its_parent()
    {
        Assert.NotEqual("P-1", ParentSuggest.Best("Monthly performance report", Open, self: "P-1")?.Key);
    }

    [Fact]
    public void An_epic_wins_a_tie_with_a_task()
    {
        var issues = new[] { I("P-10", "Checkout flow", "Task"), I("P-11", "Checkout flow", "Epic") };
        Assert.Equal("P-11", ParentSuggest.Best("Checkout flow: card errors", issues)?.Key);
    }

    [Fact]
    public void Rank_puts_the_most_alike_first()
    {
        var ranked = ParentSuggest.Rank("performance report for the team", Open);
        Assert.Equal("P-1", ranked[0].Issue.Key);
        Assert.True(ranked[0].Score > (ranked.Count > 1 ? ranked[1].Score : 0));
    }
}
