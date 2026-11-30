using System.Net;
using System.Text.Json;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class AssignmentTests
{
    [Fact]
    public void Jql_Unassigned_ToDoByPriority() =>
        Assert.Equal("project in (\"PROJ\") AND assignee is EMPTY AND statusCategory = \"To Do\" ORDER BY priority DESC, updated DESC",
            Jql.Unassigned(["PROJ"]));

    [Fact]
    public async Task JiraClient_Assign_PutsAccountId_AndAccepts204()
    {
        var h = new FakeHttpHandler().Respond("", HttpStatusCode.NoContent);
        var c = new JiraClient(new HttpClient(h), "https://x.atlassian.net", "e", "t");
        await c.AssignAsync("PROJ-5", "t1", CancellationToken.None);
        Assert.Equal(HttpMethod.Put, h.Requests[0].Method);
        Assert.EndsWith("/rest/api/3/issue/PROJ-5/assignee", h.Requests[0].RequestUri!.AbsolutePath);
        Assert.Equal("t1", JsonDocument.Parse(h.Bodies[0]!).RootElement.GetProperty("accountId").GetString());
    }

    [Fact]
    public async Task JiraClient_Search_StopsAtMax()
    {
        static string Issue(string k) => "{\"key\":\"" + k + "\",\"fields\":{\"summary\":\"s\",\"status\":{\"name\":\"To Do\"},\"updated\":\"2026-11-30T10:00:00.000+0000\"}}";
        var h = new FakeHttpHandler().Respond($$"""{"issues":[{{Issue("A-1")}},{{Issue("A-2")}},{{Issue("A-3")}}],"nextPageToken":"t2","isLast":false}""");
        var c = new JiraClient(new HttpClient(h), "https://x.atlassian.net", "e", "t");
        var r = await c.SearchAsync("x", CancellationToken.None, 2);
        Assert.Equal(2, r.Count);
        Assert.Single(h.Requests); // did not fetch page 2
    }

    [Fact]
    public async Task Service_AssignsUppercasedKey_RejectsBadKey()
    {
        var jira = new FakeJira();
        var svc = new AssignmentService(jira);
        await svc.AssignAsync("proj-5", new TeamMember("t1", "Tom"), CancellationToken.None);
        Assert.Equal(("PROJ-5", "t1"), jira.Assigned[0]);
        await Assert.ThrowsAsync<JiraException>(() => svc.AssignAsync("nope", new TeamMember("t1", "Tom"), CancellationToken.None));
    }
}
