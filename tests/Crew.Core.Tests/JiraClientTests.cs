using System.Net;
using System.Text;
using Crew.Core.Jira;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class JiraClientTests
{
    private static string Issue(string key, string extraFields = "") => $$$"""
        {"key":"{{{key}}}","fields":{"summary":"S {{{key}}}","status":{"name":"In Progress"},
         "assignee":{"accountId":"a1","displayName":"Sara"},"priority":{"name":"High"},
         "updated":"2026-11-30T10:00:00.000+0200"{{{extraFields}}} } }
        """;

    private static (JiraClient, FakeHttpHandler) Client()
    {
        var h = new FakeHttpHandler();
        return (new JiraClient(new HttpClient(h), "https://x.atlassian.net/", "me@x.com", "tok"), h);
    }

    [Fact]
    public async Task RawAsync_returns_status_and_body_without_throwing()
    {
        var (c, h) = Client();
        h.Respond("""{"x":1}""", HttpStatusCode.NotFound);
        var (status, body) = await c.RawAsync("POST", "/rest/api/3/issue", """{"a":1}""", CancellationToken.None);
        Assert.Equal(404, status);
        Assert.Equal("""{"x":1}""", body);
        Assert.Equal("https://x.atlassian.net/rest/api/3/issue", h.Requests[0].RequestUri!.ToString());
        Assert.Equal(HttpMethod.Post, h.Requests[0].Method);
        Assert.Equal("Basic", h.Requests[0].Headers.Authorization!.Scheme);
        Assert.Equal("""{"a":1}""", h.Bodies[0]);
        await Assert.ThrowsAsync<ArgumentException>(() => c.RawAsync("GET", "/wiki/x", null, CancellationToken.None));
    }

    [Fact]
    public void Jql_Changes_UsesRelativeMinutes() =>
        Assert.Equal("project in (\"PROJ\") AND updated >= -12m ORDER BY updated ASC", Jql.Changes(new[] { "PROJ" }, 12));

    [Fact]
    public void Jql_Board_QuotesAndEscapes() =>
        Assert.Equal("project in (\"PROJ\") AND assignee in (\"a1\",\"a2\") AND status in (\"In Progress\",\"QA \\\"x\\\"\")",
            Jql.Board(new[] { "PROJ" }, new[] { "a1", "a2" }, new[] { "In Progress", "QA \"x\"" }));

    [Fact]
    public async Task A_retired_issue_types_statuses_and_the_type_are_left_out()
    {
        var (c, h) = Client();
        h.Respond("""[{"name":"Task","statuses":[{"name":"In Review","statusCategory":{"key":"indeterminate"}}]},{"name":"Disable","statuses":[{"name":"Ready For QA","statusCategory":{"key":"indeterminate"}},{"name":"In Review","statusCategory":{"key":"indeterminate"}}]}]""");
        Assert.Equal(["In Review"], (await c.StatusesAsync("P", CancellationToken.None)).Select(s => s.Name));
        h.Respond("""{"issueTypes":[{"id":"1","name":"Task","subtask":false},{"id":"2","name":"Disable","subtask":false}]}""");
        Assert.Equal(["Task"], (await c.IssueTypesAsync("P", CancellationToken.None)).Select(t => t.Name));
        var parked = new JiraIssue("P-1", "Old", "To Do", null, null, DateTimeOffset.UnixEpoch, null, 0, 0, Type: "Disable");
        var live = parked with { Key = "P-2", Type = "Task" };
        Assert.Equal(["P-2"], Crew.Core.Board.BoardFilter.Live([parked, live]).Select(i => i.Key));
    }

    [Fact]
    public async Task Count_asks_Jira_for_the_number_only()
    {
        var (c, h) = Client();
        h.Respond("""{"count":153}""");
        Assert.Equal(153, await c.CountAsync("status = \"Done\" ORDER BY updated DESC", CancellationToken.None));
        Assert.Equal("https://x.atlassian.net/rest/api/3/search/approximate-count", h.Requests[0].RequestUri!.ToString());
        Assert.Equal("status = \"Done\"", System.Text.Json.JsonDocument.Parse(h.Bodies[0]!).RootElement.GetProperty("jql").GetString());
    }

    [Fact]
    public async Task Search_FollowsNextPageToken()
    {
        var (c, h) = Client();
        h.Respond($$"""{"issues":[{{Issue("I-1")}},{{Issue("I-2")}}],"nextPageToken":"t2","isLast":false}""")
         .Respond($$"""{"issues":[{{Issue("I-3")}}],"isLast":true}""");
        var issues = await c.SearchAsync("project = I", CancellationToken.None);
        Assert.Equal(3, issues.Count);
        Assert.Contains("nextPageToken=t2", h.Requests[1].RequestUri!.Query);
        Assert.StartsWith("https://x.atlassian.net/rest/api/3/search/jql?", h.Requests[0].RequestUri!.ToString());
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero), issues[0].Updated);
        Assert.Equal("Sara", issues[0].Assignee!.DisplayName);
        Assert.Equal("High", issues[0].Priority);
    }

    [Fact]
    public async Task Comments_of_many_issues_in_one_search()
    {
        var (c, h) = Client();
        const string comment = """{"id":"9","author":{"accountId":"a1","displayName":"Sara"},"created":"2026-11-30T08:00:00.000+0000","body":{"type":"doc","version":1,"content":[{"type":"paragraph","content":[{"type":"text","text":"Done and merged."}]}]}}""";
        h.Respond("""{"issues":[{"key":"I-1","fields":{"comment":{"comments":[""" + comment + """],"total":1}}},{"key":"I-2","fields":{"comment":{"comments":[""" +
            comment + """],"total":30}}},{"key":"I-3","fields":{"comment":{"comments":[],"total":0}}}],"isLast":true}""");

        var found = await c.CommentsOfAsync(["I-1", "I-2", "I-3"], CancellationToken.None);

        var query = Uri.UnescapeDataString(Assert.Single(h.Requests).RequestUri!.Query);
        Assert.Contains("key in (I-1,I-2,I-3)", query);
        Assert.Contains("fields=comment", query);
        var one = found["I-1"];
        Assert.Equal(("Sara", "Done and merged.", 1), (Assert.Single(one.Comments).Author!.DisplayName, one.Comments[0].Text, one.Total));
        Assert.Equal(30, found["I-2"].Total); // more than returned: the caller reads that issue on its own
        Assert.Empty(found["I-3"].Comments);
    }

    [Fact]
    public async Task Search_ParsesSubtasksAndStatusCategoryDate()
    {
        var (c, h) = Client();
        const string sub = """{"fields":{"status":{"statusCategory":{"key":"%"}}}}""";
        var subs = string.Join(",", sub.Replace("%", "done"), sub.Replace("%", "done"), sub.Replace("%", "indeterminate"));
        h.Respond($$"""{"issues":[{{Issue("I-1", $",\"statuscategorychangedate\":\"2026-11-28T09:00:00.000+0000\",\"subtasks\":[{subs}]")}}],"isLast":true}""");
        var i = (await c.SearchAsync("x", CancellationToken.None)).Single();
        Assert.Equal(3, i.SubtasksTotal);
        Assert.Equal(2, i.SubtasksDone);
        Assert.Equal(new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero), i.StatusCategoryChanged);
    }

    [Fact]
    public async Task Search_ReadsTheDueDate()
    {
        var (c, h) = Client();
        h.Respond($$"""{"issues":[{{Issue("I-1", ",\"duedate\":\"2026-12-04\"")}},{{Issue("I-2", ",\"duedate\":null")}}],"isLast":true}""");
        var found = await c.SearchAsync("x", CancellationToken.None);
        Assert.Equal(new DateOnly(2026, 12, 4), found[0].Due);
        Assert.Null(found[1].Due);
        Assert.Contains("duedate", h.Requests[0].RequestUri!.Query);
    }

    [Fact]
    public async Task Changelog_PagesWithStartAt()
    {
        var (c, h) = Client();
        string Page(int from, int count, bool last) =>
            $$"""{"startAt":{{from}},"maxResults":100,"total":150,"isLast":{{(last ? "true" : "false")}},"values":[{{string.Join(",", Enumerable.Range(from, count).Select(n =>
                $$"""{"id":"{{n}}","author":{"accountId":"a1","displayName":"S"},"created":"2026-11-30T10:00:00.000+0000","items":[{"field":"status","from":"1","fromString":"To Do","to":"3","toString":"In Progress"}]}"""))}}]}""";
        h.Respond(Page(0, 100, false)).Respond(Page(100, 50, true));
        var hist = await c.ChangelogAsync("I-1", CancellationToken.None);
        Assert.Equal(150, hist.Count);
        Assert.Equal(2, h.Requests.Count);
        Assert.Contains("startAt=100", h.Requests[1].RequestUri!.Query);
        Assert.Equal("In Progress", hist[0].Items[0].ToText);
    }

    [Fact]
    public async Task SendsBasicAuthHeader()
    {
        var (c, h) = Client();
        h.Respond("""{"accountId":"me","displayName":"Me"}""");
        var me = await c.MyselfAsync(CancellationToken.None);
        Assert.Equal("me", me.AccountId);
        var auth = h.Requests[0].Headers.Authorization!;
        Assert.Equal("Basic", auth.Scheme);
        Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes("me@x.com:tok")), auth.Parameter);
    }

    [Fact]
    public async Task AnonymousFallback_200WithFailedLogin_IsAuthError()
    {
        // Jira Cloud returns an empty anonymous result instead of 401 for some endpoints.
        var (c, h) = Client();
        h.Respond("""{"issues":[],"isLast":true}""", HttpStatusCode.OK, ("X-Seraph-LoginReason", "AUTHENTICATED_FAILED"));
        var ex = await Assert.ThrowsAsync<JiraException>(() => c.SearchAsync("x", CancellationToken.None));
        Assert.True(ex.IsAuth);
        Assert.Contains("rejected the API token", ex.Message);
    }

    [Fact]
    public async Task Captcha_403_SaysSignInInBrowser()
    {
        var (c, h) = Client();
        h.Respond("{}", HttpStatusCode.Forbidden, ("X-Seraph-LoginReason", "AUTHENTICATION_DENIED"));
        var ex = await Assert.ThrowsAsync<JiraException>(() => c.MyselfAsync(CancellationToken.None));
        Assert.True(ex.IsAuth);
        Assert.Contains("CAPTCHA", ex.Message);
    }

    [Fact]
    public async Task Status401_ThrowsAuthJiraException()
    {
        var (c, h) = Client();
        h.Respond("{}", HttpStatusCode.Unauthorized);
        var ex = await Assert.ThrowsAsync<JiraException>(() => c.MyselfAsync(CancellationToken.None));
        Assert.True(ex.IsAuth);
    }
}
