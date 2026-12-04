using Crew.Core.Issues;

namespace Crew.Core.Tests;

public class IssueLinksTests
{
    private const string Site = "https://instructwin.atlassian.net";

    [Theory]
    [InlineData("https://instructwin.atlassian.net/browse/INSTRUCT-1066", "INSTRUCT-1066")]
    [InlineData("https://instructwin.atlassian.net/browse/instruct-1066?focusedCommentId=5", "INSTRUCT-1066")]
    [InlineData("https://INSTRUCTWIN.atlassian.net/browse/INSTRUCT-1066/", "INSTRUCT-1066")]
    [InlineData("https://instructwin.atlassian.net/jira/browse/INSTRUCT-476", "INSTRUCT-476")]
    [InlineData("https://instructwin.atlassian.net/jira/software/projects/INSTRUCT/boards/1?selectedIssue=INSTRUCT-613", "INSTRUCT-613")]
    [InlineData("https://instructwin.atlassian.net/issues/?jql=x&selectedIssue=instruct-130", "INSTRUCT-130")]
    [InlineData("crew://open/INSTRUCT-1066", "INSTRUCT-1066")]
    [InlineData("crew://INSTRUCT-1066", "INSTRUCT-1066")]
    public void Finds_the_key(string link, string key) => Assert.Equal(key, IssueLinks.Key(link, Site));

    [Theory]
    [InlineData("https://other.atlassian.net/browse/INSTRUCT-1066")]   // another Jira site
    [InlineData("https://instructwin.atlassian.net/jira/your-work")]
    [InlineData("https://instructwin.atlassian.net/jira/software/projects/INSTRUCT/boards/1?selectedIssue=")]
    [InlineData("https://instructwin.atlassian.net/browse/INSTRUCT")]
    [InlineData("crew://open/not a key")]
    [InlineData("")]
    [InlineData(null)]
    public void Ignores_other_links(string? link) => Assert.Null(IssueLinks.Key(link, Site));

    [Fact]
    public void Browser_links_are_marked()
    {
        Assert.Equal(Site + "/browse/P-1?crew=no", IssueLinks.ForBrowser(Site + "/browse/P-1"));
        Assert.Equal(Site + "/browse/P-1?x=1&crew=no", IssueLinks.ForBrowser(Site + "/browse/P-1?x=1"));
        Assert.Equal("crew://open/P-1", IssueLinks.Crew("P-1"));
    }
}
