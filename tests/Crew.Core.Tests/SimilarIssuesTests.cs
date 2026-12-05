using Crew.Core.Issues;
using Crew.Core.Jira;
using Xunit;

namespace Crew.Core.Tests;

public class SimilarIssuesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);

    private static JiraIssue I(string key, string summary, string status = "New", string category = "new", int daysAgo = 1) =>
        new(key, summary, status, null, null, T0.AddDays(-daysAgo), null, 0, 0, StatusCategory: category);

    // Real summaries from the INSTRUCT board.
    private static readonly JiraIssue[] Board =
    [
        I("INSTRUCT-1151", "Task asdas", "Won't Do", "done"),
        I("INSTRUCT-1142", "TAMM Data Deletion"),
        I("INSTRUCT-1140", "Script to simulate a full classroom with data to fill up reports", daysAgo: 3),
        I("INSTRUCT-1139", "Sync Packages from Production to dev", "In Review", "indeterminate"),
        I("INSTRUCT-1083", "Assignment flow", "In Progress", "indeterminate"),
        I("INSTRUCT-1090", "Old classroom reports export", "Won't Do", "done"),
    ];

    [Fact]
    public void Classroom_data_for_reports_finds_1140_first()
    {
        var found = SimilarIssues.Find("classroom data for reports", Board);
        Assert.Equal("INSTRUCT-1140", found[0].Issue.Key);
        Assert.Equal(3.5, found[0].Score); // three words, in order
        Assert.Contains("classroom", found[0].Matched);
        Assert.Equal("INSTRUCT-1142", found[1].Issue.Key); // "data"
    }

    [Fact]
    public void Done_issues_come_after_open_ones_even_with_a_higher_score()
    {
        var found = SimilarIssues.Find("classroom reports export", Board);
        Assert.Equal("INSTRUCT-1140", found[0].Issue.Key);
        Assert.Equal("INSTRUCT-1090", found[^1].Issue.Key);
        Assert.False(found[^1].Open);
    }

    [Fact]
    public void A_typed_key_adds_two()
    {
        var found = SimilarIssues.Find("see INSTRUCT-1083 again", Board);
        Assert.Equal(("INSTRUCT-1083", 2.0), (found[0].Issue.Key, found[0].Score));
    }

    [Fact]
    public void Small_and_short_words_alone_match_nothing()
    {
        Assert.Empty(SimilarIssues.Find("to a of the", Board));
        Assert.Empty(SimilarIssues.Find("", Board));
    }

    [Fact]
    public void A_plural_matches_its_singular()
    {
        Assert.Equal("INSTRUCT-1140", SimilarIssues.Find("report", Board)[0].Issue.Key);
        Assert.Equal("INSTRUCT-1139", SimilarIssues.Find("package syncing", Board)[0].Issue.Key);
    }

    [Fact]
    public void Spans_bold_the_matched_words()
    {
        var spans = SimilarIssues.Spans("TAMM Data Deletion", new HashSet<string> { "data" }).ToList();
        Assert.Equal([("TAMM ", false), ("Data", true), (" Deletion", false)], spans);
    }
}
