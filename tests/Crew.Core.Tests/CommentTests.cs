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

public class DiscordInviteTests
{
    private static readonly List<DiscordChannel> Channels =
    [
        new("discord", "Discord meet", "https://discord.gg/meet"),
        new("lounge", "Discord lounge", "https://discord.gg/lounge"),
    ];

    [Fact]
    public void Expand_TurnsHandlesIntoInvites_LeavesOtherWordsAlone()
    {
        var text = CommentService.ExpandDiscord("@sam can we talk? @Discord. Later @lounge, not me@discord or @discordia", Channels);
        Assert.Equal("@sam can we talk? join the Discord meet: https://discord.gg/meet. Later join the Discord lounge: https://discord.gg/lounge, not me@discord or @discordia", text);
    }

    [Fact]
    public void Invited_ListsEachChannelOnce()
    {
        var invited = CommentService.Invited("@lounge then @discord and @lounge again", Channels);
        Assert.Equal(new[] { "lounge", "discord" }, invited.Select(c => c.Handle));
    }

    [Fact]
    public void Body_MakesInviteLinkClickable()
    {
        var text = CommentService.ExpandDiscord("@discord now", Channels);
        var nodes = JsonDocument.Parse(JsonSerializer.Serialize(CommentService.Body(text, []))).RootElement.GetProperty("content")[0].GetProperty("content");
        Assert.Equal("join the Discord meet: ", nodes[0].GetProperty("text").GetString());
        Assert.Equal("https://discord.gg/meet", nodes[1].GetProperty("marks")[0].GetProperty("attrs").GetProperty("href").GetString());
        Assert.Equal(" now", nodes[2].GetProperty("text").GetString());
    }

    [Fact]
    public void WithoutInvites_DropsChannelHandles_KeepsPeople()
    {
        Assert.Equal("@me go to now", CommentService.WithoutInvites("@me go to @discord now", Channels));
        Assert.Equal("Join the Discord meet: https://discord.gg/meet", CommentService.InviteLines([Channels[0]]));
    }
}

public class BranchTagTests
{
    private static readonly IReadOnlyList<string> Bases = ["app", "uat", "dev", "release-1"];

    [Fact]
    public void Branch_tags_become_code()
    {
        Assert.Equal("Merged into `dev`, then `uat`.", Crew.Core.Issues.CommentService.ExpandBranches("Merged into @dev, then @UAT.", Bases));
        Assert.Equal("On `release-1` now", Crew.Core.Issues.CommentService.ExpandBranches("On @release-1 now", Bases));
        Assert.Equal("ask @devon and a@dev.com", Crew.Core.Issues.CommentService.ExpandBranches("ask @devon and a@dev.com", Bases));
    }

    [Fact]
    public void Tagged_branches_once_each_in_order()
    {
        Assert.Equal(new[] { "uat", "dev" }, Crew.Core.Issues.CommentService.TaggedBranches("@uat then @dev and @uat again @sara", Bases));
    }
}
