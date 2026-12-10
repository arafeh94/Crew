using Crew.Core.Board;
using Crew.Core.Jira;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class HomeSearchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static readonly BoardSearch.Names Names = new(["To Do", "In Progress", "In Review", "Done"], ["Bug", "Story"], ["High", "Low"],
        [("id-lamia", "Lamia Eid"), ("id-tarek", "Tarek AlSaleh")]);

    private static JiraIssue I(string key, string? category = null, string? type = null, string summary = "x") =>
        new(key, summary, "S", null, null, Now, null, 0, 0, StatusCategory: category, Type: type);

    private static string? Jql(string text) => BoardSearch.Jql(text, ["P"], Names);

    [Fact]
    public void A_word_is_looked_for_whole_and_as_a_start_with_no_filter_but_the_projects()
    {
        Assert.Equal("project in (\"P\",\"Q\") AND ((summary ~ \"login\" OR summary ~ \"login*\")) ORDER BY updated DESC",
            BoardSearch.Jql(" login ", ["P", "Q"], Names));
    }

    [Fact]
    public void A_word_can_name_a_status_type_priority_or_person()
    {
        Assert.Contains("OR status in (\"In Review\")", Jql("review"));
        Assert.Contains("OR issuetype in (\"Bug\")", Jql("bug"));
        Assert.Contains("OR priority in (\"High\")", Jql("HIGH"));
        Assert.Contains("OR assignee in (\"id-lamia\")", Jql("lamia"));
        Assert.DoesNotContain("assignee", Jql("login"));
    }

    [Fact]
    public void A_key_or_just_its_number_finds_the_issue()
    {
        Assert.Contains("OR key = \"P-232\"", Jql("p-232"));
        Assert.Contains("OR key in (\"P-232\",\"Q-232\")", BoardSearch.Jql("232", ["P", "Q"], Names));
    }

    [Fact]
    public void Every_word_must_match_and_words_Jira_does_not_index_are_left_out()
    {
        var jql = Jql("actions to the page")!;
        Assert.Contains("\"actions*\"", jql);
        Assert.Contains(") AND (", jql);
        Assert.Contains("\"page*\"", jql);
        Assert.DoesNotContain("\"to\"", jql);
        Assert.DoesNotContain("\"the\"", jql);
        Assert.Contains("\"to*\"", Jql("to")); // alone, it may be the start of a word
    }

    [Fact]
    public void Nothing_typed_can_break_out_of_the_query()
    {
        Assert.Null(Jql("  \" ~ * ( "));
        Assert.Null(BoardSearch.Jql("login", [], Names));
        Assert.Contains("(summary ~ \"x\" OR summary ~ \"x*\")", Jql("x\")"));
        Assert.Contains("((summary ~ \"sign\" OR summary ~ \"sign*\") AND (summary ~ \"up\" OR summary ~ \"up*\"))", Jql("sign-up"));
        Assert.Contains("\"access_token*\"", Jql("access_token"));
    }

    [Fact]
    public void Merge_shows_each_issue_once_with_Jiras_copy_first()
    {
        var merged = BoardSearch.Merge([I("P-1", summary: "new")], [I("p-1", summary: "old"), I("P-2"), I("P-3", type: "Disable")]);
        Assert.Equal(["P-1", "P-2"], merged.Select(i => i.Key));
        Assert.Equal("new", merged[0].Summary);
    }

    [Fact]
    public void A_watch_made_here_shows_until_Jiras_search_has_it()
    {
        WatchEdit[] edits = [new(I("P-9"), true, Now), new(I("P-1"), false, Now)];
        Assert.Equal(["P-9", "P-2"], BoardWatches.With([I("P-1"), I("P-2")], edits, Now.AddSeconds(30)).Select(i => i.Key));
        Assert.Equal(["P-1", "P-2"], BoardWatches.With([I("P-1"), I("P-2")], edits, Now.AddMinutes(3)).Select(i => i.Key));
        Assert.Equal(["P-9"], BoardWatches.With([I("P-9")], edits, Now).Select(i => i.Key));
    }

    [Fact]
    public void An_issue_that_left_the_list_is_looked_for_among_the_done_unless_unwatched_here()
    {
        var edits = new Dictionary<string, WatchEdit> { ["P-1"] = new(I("P-1"), false, Now) };
        Assert.True(BoardWatches.Left([I("P-1"), I("P-2")], [I("P-1")], edits));
        Assert.False(BoardWatches.Left([I("P-1"), I("P-2")], [I("P-2")], edits));
        Assert.False(BoardWatches.Left([I("P-2")], [I("P-2"), I("P-3")], edits));
    }

    [Fact]
    public void Done_issues_are_watched_but_not_listed() =>
        Assert.Equal(["P-1", "P-3"], BoardWatches.Open([I("P-1", "new"), I("P-2", "done"), I("P-3")]).Select(i => i.Key));

    [Fact]
    public async Task Watch_and_unwatch_call_Jira_as_the_user()
    {
        var fake = new FakeJira { RawAnswer = (204, "") };
        IJiraClient jira = fake;
        await jira.WatchAsync("P-1", "me:1", on: true, CancellationToken.None);
        await jira.WatchAsync("P-1", "me:1", on: false, CancellationToken.None);
        Assert.Equal(("POST", "/rest/api/3/issue/P-1/watchers", "\"me:1\""), fake.RawCalls[0]);
        Assert.Equal(("DELETE", "/rest/api/3/issue/P-1/watchers?accountId=me%3A1", (string?)null), fake.RawCalls[1]);
        fake.RawAnswer = (403, "");
        await Assert.ThrowsAsync<JiraException>(() => jira.WatchAsync("P-1", "me:1", on: true, CancellationToken.None));
    }
}
