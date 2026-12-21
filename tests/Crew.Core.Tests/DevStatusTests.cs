using System.Net;
using System.Text;
using System.Text.Json;
using Crew.Core.Git;
using Crew.Core.Jira;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class DevStatusTests
{
    // The Development field as Jira Cloud returns it (INSTRUCT-1243: two open pull requests through the GitHub app).
    private const string FieldValue =
        "{pullrequest={dataType=pullrequest, state=OPEN, stateCount=2}, json={\"cachedValue\":{\"errors\":[],\"summary\":{\"pullrequest\":{\"overall\":" +
        "{\"count\":2,\"lastUpdated\":\"2026-12-17T13:04:01.000+0200\",\"stateCount\":2,\"state\":\"OPEN\",\"dataType\":\"pullrequest\",\"open\":true}," +
        "\"byInstanceType\":{\"oAuth-com.github.integration.production\":{\"count\":2,\"name\":\"GitHub\"}}}}},\"isStale\":true}}";

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    private const string PullRequests = """
        {"errors":[],"detail":[{"pullRequests":[
          {"author":{"name":"said-asfour"},"id":"#41","name":"Lockdown: launch again","status":"MERGED",
           "source":{"branch":"INSTRUCT-1243-lockdown"},"destination":{"branch":"dev"},
           "url":"https://github.com/instructwin/schools_web/pull/41","lastUpdate":"2026-12-16T10:00:00.000+0200",
           "repositoryName":"instructwin/schools_web","repositoryUrl":"https://github.com/instructwin/schools_web"},
          {"author":{"name":"said-asfour"},"id":"#7","name":"Lockdown: the app side","status":"OPEN",
           "source":{"branch":"INSTRUCT-1243-app"},"destination":{"branch":"uat"},
           "url":"https://github.com/instructwin/schools_app/pull/7","lastUpdate":"2026-12-17T13:04:01.000+0200",
           "repositoryName":"instructwin/schools_app"}],
          "branches":[],"repositories":[]}]}
        """;

    private const string Branches = """
        {"errors":[],"detail":[{"branches":[
          {"name":"INSTRUCT-1243-app","url":"https://github.com/instructwin/schools_app/tree/INSTRUCT-1243-app",
           "repository":{"name":"instructwin/schools_app"},
           "lastCommit":{"id":"abc","authorTimestamp":"2026-12-18T09:00:00.000+0200","author":{"name":"said-asfour"}}},
          {"name":"INSTRUCT-1243-docs","url":"https://github.com/instructwin/docs/tree/INSTRUCT-1243-docs",
           "repository":{"name":"instructwin/docs"},"lastCommit":{"authorTimestamp":1766000000000}}],
          "pullRequests":[],"repositories":[]}]}
        """;

    private const string Commits = """
        {"errors":[],"detail":[{"repositories":[{"name":"instructwin/schools_web","commits":[
          {"id":"0123456789abcdef","displayId":"0123456","message":"INSTRUCT-1243 launch the lockdown browser again\n\nmore",
           "author":{"name":"said-asfour"},"authorTimestamp":"2026-12-16T09:00:00.000+0200"}]}],
          "branches":[],"pullRequests":[]}]}
        """;

    [Fact]
    public void FieldId_finds_the_Development_field_by_its_type()
    {
        var fields = Json("""
            [{"id":"summary","name":"Summary","schema":{"type":"string","system":"summary"}},
             {"id":"customfield_10100","name":"Development","schema":{"type":"string"}},
             {"id":"customfield_10000","name":"Dev panel","schema":{"type":"any","custom":"com.atlassian.jira.plugins.jira-development-integration-plugin:devsummarycf","customId":10000}}]
            """);
        Assert.Equal("customfield_10000", DevStatus.FieldId(fields));
        Assert.Null(DevStatus.FieldId(Json("""[{"id":"summary","name":"Summary","schema":{"type":"string"}}]""")));
    }

    [Fact]
    public void FromField_reads_Jira_Clouds_value()
    {
        var s = DevStatus.FromField(Json(JsonSerializer.Serialize(FieldValue)))!;
        Assert.Equal(2, s.PullRequests);
        Assert.Equal("OPEN", s.State);
        Assert.True(s.Any);
        Assert.Equal(["GitHub", "oAuth-com.github.integration.production"], s.ApplicationTypes);
    }

    [Fact]
    public void FromField_says_nothing_known_for_an_empty_field_and_unknown_for_garbage()
    {
        Assert.Same(DevSummary.None, DevStatus.FromField(Json("null")));
        Assert.Same(DevSummary.None, DevStatus.FromField(Json("\"{}\"")));
        Assert.Null(DevStatus.FromField(Json("\"{pullrequest={}, json={not json\"")));
    }

    [Fact]
    public void Summary_counts_branches_and_commits_too()
    {
        var s = DevStatus.Summary(Json("""
            {"errors":[],"summary":{
              "pullrequest":{"overall":{"count":0,"state":"OPEN"},"byInstanceType":{}},
              "branch":{"overall":{"count":2},"byInstanceType":{"GitHub":{"count":2,"name":"GitHub"}}},
              "repository":{"overall":{"count":5},"byInstanceType":{"GitHub":{"count":5,"name":"GitHub"}}}}}
            """));
        Assert.Equal((0, 2, 5), (s.PullRequests, s.Branches, s.Commits));
        Assert.Equal(["GitHub"], s.ApplicationTypes);
        Assert.False(DevStatus.Summary(Json("""{"errors":[],"summary":{}}""")).Any);
    }

    private static GitFacts Facts() => DevStatus.Facts("INSTRUCT-1243",
        DevStatus.Join([DevStatus.Detail(Json(PullRequests)), DevStatus.Detail(Json(Branches)), DevStatus.Detail(Json(Commits))]));

    [Fact]
    public void Facts_a_merged_pull_request_is_a_merged_branch_even_when_GitHub_deleted_it()
    {
        var web = Facts().Branches.Single(b => b.Repo == "schools_web");
        Assert.Equal("INSTRUCT-1243-lockdown", web.Name);
        Assert.True(web.Merged);
        Assert.Equal(["dev"], web.Into);
        Assert.Equal("merged into dev", web.State);
        Assert.Equal(41, web.Pr!.Number);
        Assert.Equal("said-asfour", web.Author);
    }

    [Fact]
    public void Facts_an_open_pull_request_joins_its_branch_and_says_where_it_goes()
    {
        var app = Facts().Branches.Single(b => b.Repo == "schools_app");
        Assert.False(app.Merged);
        Assert.Equal("pull request #7 open into uat", app.State);
        // The branch's last commit (Dec 18) is newer than the pull request's last update (Dec 17).
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.FromHours(2)), app.LastCommit);
    }

    [Fact]
    public void Facts_a_branch_without_a_pull_request_and_the_commits()
    {
        var f = Facts();
        Assert.True(f.FromJira);
        Assert.Equal(3, f.Branches.Count);
        var docs = f.Branches.Single(b => b.Repo == "docs");
        Assert.Equal("not merged", docs.State);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1766000000000), docs.LastCommit);
        var c = Assert.Single(f.Commits);
        Assert.Equal(("schools_web", "INSTRUCT-1243 launch the lockdown browser again"), (c.Repo, c.Subject));
        Assert.False(c.Merged);
    }

    [Fact]
    public void Facts_for_the_AI_say_where_they_come_from_and_claim_nothing_about_commits()
    {
        var text = Facts().ForPrompt(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        Assert.Contains("branch INSTRUCT-1243-app (schools_app)", text);
        Assert.Contains("not merged yet, pull request #7 open into uat", text);
        Assert.Contains("MERGED into dev", text);
        Assert.Contains("Jira's Development panel", text);
        Assert.DoesNotContain("\" — not merged yet", text); // a commit's merge state isn't known from Jira
    }

    [Fact]
    public void A_declined_pull_request_says_so()
    {
        var b = new GitBranch("web", "x", DateTimeOffset.MinValue, Pr: new GitPr("t", "DECLINED", "dev", "u", 3));
        Assert.Equal("pull request #3 declined", b.State);
    }

    [Theory]
    [InlineData("instructwin/schools_web", "schools_web")]
    [InlineData("https://github.com/instructwin/schools_web", "schools_web")]
    [InlineData("https://github.com/instructwin/schools_web/pull/41", "schools_web")]
    [InlineData("https://bitbucket.org/team/repo.git", "repo")]
    [InlineData("plain", "plain")]
    public void RepoName_is_the_repository_alone(string s, string expected) => Assert.Equal(expected, DevStatus.RepoName(s));

    // ------------------------------------------------------------------ the client

    /// <summary>Answers by address (the detail reads run at once, in any order).</summary>
    private sealed class Routes(Func<string, (HttpStatusCode, string)> answer) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.PathAndQuery;
            lock (Asked) Asked.Add(url);
            var (status, body) = answer(url);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static string Detail(string url) =>
        url.Contains("dataType=pullrequest") ? PullRequests : url.Contains("dataType=branch") ? Branches : Commits;

    [Fact]
    public async Task DevInfoAsync_reads_the_three_details_with_the_type_the_field_named()
    {
        var h = new Routes(url => (HttpStatusCode.OK, Detail(url)));
        var c = new JiraClient(new HttpClient(h), "https://x.atlassian.net", "me@x.com", "tok");
        var known = DevStatus.FromField(Json(JsonSerializer.Serialize(FieldValue)));
        var info = await c.DevInfoAsync("11448", known, CancellationToken.None);
        Assert.Equal((2, 2, 1), (info!.PullRequests.Count, info.Branches.Count, info.Commits.Count));
        Assert.Equal(3, h.Asked.Count); // no summary read: the field said it
        Assert.All(h.Asked, u => Assert.Contains("issueId=11448&applicationType=GitHub&dataType=", u));
    }

    [Fact]
    public async Task DevInfoAsync_asks_the_summary_when_the_field_is_unknown_and_tries_the_next_type()
    {
        var h = new Routes(url =>
            url.Contains("/issue/summary") ? (HttpStatusCode.OK, """
                {"summary":{"pullrequest":{"overall":{"count":2,"state":"OPEN"},"byInstanceType":{"github-app":{"count":2,"name":"GitHub App"}}}}}
                """)
            : url.Contains("applicationType=GitHub%20App") ? (HttpStatusCode.BadRequest, """{"errorMessages":["no such type"]}""")
            : (HttpStatusCode.OK, Detail(url)));
        var c = new JiraClient(new HttpClient(h), "https://x.atlassian.net", "me@x.com", "tok");
        var info = await c.DevInfoAsync("11448", null, CancellationToken.None);
        Assert.Equal(2, info!.PullRequests.Count);
        Assert.StartsWith("/rest/dev-status/latest/issue/summary?issueId=11448", h.Asked[0]);
        Assert.Contains(h.Asked, u => u.Contains("applicationType=github-app&dataType=pullrequest"));
    }

    [Fact]
    public async Task DevInfoAsync_asks_nothing_when_Jira_knows_of_nothing()
    {
        var h = new Routes(_ => throw new InvalidOperationException("no request expected"));
        var c = new JiraClient(new HttpClient(h), "https://x.atlassian.net", "me@x.com", "tok");
        Assert.Null(await c.DevInfoAsync("11448", DevSummary.None, CancellationToken.None));
    }

    [Fact]
    public async Task GetIssueAsync_reads_the_Development_field_once_it_is_known()
    {
        var h = new FakeHttpHandler()
            .Respond("""[{"id":"customfield_10000","name":"Development","schema":{"type":"any","custom":"com.atlassian.jira.plugins.jira-development-integration-plugin:devsummarycf"}}]""")
            .Respond($$$"""
                {"id":"11448","key":"INSTRUCT-1243","fields":{"summary":"Lockdown","status":{"name":"In Progress"},
                 "created":"2026-12-14T14:30:53.567+0200","updated":"2026-12-21T05:00:05.142+0200",
                 "customfield_10000":{{{JsonSerializer.Serialize(FieldValue)}}} } }
                """);
        var c = new JiraClient(new HttpClient(h), "https://x.atlassian.net", "me@x.com", "tok");
        await c.FindDevFieldAsync(CancellationToken.None);
        var issue = await c.GetIssueAsync("INSTRUCT-1243", CancellationToken.None);
        Assert.Contains(",customfield_10000", h.Requests[1].RequestUri!.Query);
        Assert.Equal("11448", issue.Id);
        Assert.Equal(2, issue.Dev!.PullRequests);
    }

    [Fact]
    public async Task GetIssueAsync_without_the_field_leaves_Dev_unknown()
    {
        var h = new FakeHttpHandler().Respond("""
            {"id":"7","key":"A-1","fields":{"summary":"s","status":{"name":"To Do"},"created":"2026-12-14T14:30:53.567+0200","updated":"2026-12-14T14:30:53.567+0200"}}
            """);
        var issue = await new JiraClient(new HttpClient(h), "https://x.atlassian.net", "me@x.com", "tok").GetIssueAsync("A-1", CancellationToken.None);
        Assert.Null(issue.Dev);
        Assert.DoesNotContain("customfield", h.Requests[0].RequestUri!.Query);
    }
}
