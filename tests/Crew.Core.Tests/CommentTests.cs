using System.Net;
using System.Text.Json;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class CommentTests
{
    private static readonly List<TeamMember> Team = [new("s1", "sam.astor"), new("l1", "Lena Hart")];

    private static JsonElement Json(object o) => JsonDocument.Parse(JsonSerializer.Serialize(o)).RootElement;

    [Fact]
    public void Body_TurnsTeamAtNamesIntoMentions_KeepsOthersAsText()
    {
        var doc = Json(CommentService.Body("@Sam what is left? cc @lena, @nobody and me@mail.com", Team));
        var nodes = doc.GetProperty("content")[0].GetProperty("content");
        Assert.Equal("mention", nodes[0].GetProperty("type").GetString());
        Assert.Equal("s1", nodes[0].GetProperty("attrs").GetProperty("id").GetString());
        Assert.Equal("@sam.astor", nodes[0].GetProperty("attrs").GetProperty("text").GetString());
        Assert.Equal(" what is left? cc ", nodes[1].GetProperty("text").GetString());
        Assert.Equal("l1", nodes[2].GetProperty("attrs").GetProperty("id").GetString());
        Assert.Equal(", @nobody and me@mail.com", nodes[3].GetProperty("text").GetString()); // unknown and e-mail stay text
    }

    [Fact]
    public void Mentioned_ListsTeamMembersOnce()
    {
        var m = CommentService.Mentioned("@Sam and @sam.astor, also @Lena. @ghost", Team);
        Assert.Equal(new[] { "s1", "l1" }, m.Select(x => x.AccountId));
    }

    [Fact]
    public async Task Post_SendsAdfToIssueCommentEndpoint()
    {
        var h = new FakeHttpHandler().Respond("""{"id":"10500"}""", HttpStatusCode.Created);
        var jira = new JiraClient(new HttpClient(h), "https://x.atlassian.net", "e", "t");
        var posted = await new CommentService(jira).PostAsync("proj-24", "@Sam status?", Team, CancellationToken.None);
        Assert.Equal(("PROJ-24", "10500", "https://x.atlassian.net/browse/PROJ-24?focusedCommentId=10500"), (posted.IssueKey, posted.Id, posted.Url));
        Assert.EndsWith("/rest/api/3/issue/PROJ-24/comment", h.Requests[0].RequestUri!.AbsolutePath);
        var body = JsonDocument.Parse(h.Bodies[0]!).RootElement.GetProperty("body");
        Assert.Equal("doc", body.GetProperty("type").GetString());
        Assert.Equal("mention", body.GetProperty("content")[0].GetProperty("content")[0].GetProperty("type").GetString());
    }

    [Fact]
    public async Task Post_RejectsEmptyAndBadKeys()
    {
        var svc = new CommentService(new FakeJira());
        await Assert.ThrowsAsync<JiraException>(() => svc.PostAsync("PROJ-1", "  ", Team, CancellationToken.None));
        await Assert.ThrowsAsync<JiraException>(() => svc.PostAsync("not a key", "hi", Team, CancellationToken.None));
    }
}
