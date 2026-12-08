using System.Text.Json;
using Crew.Core.Jira;
using Crew.Core.Tests.Fakes;
using Xunit;

namespace Crew.Core.Tests;

public class WorkLinksTests
{
    private static readonly LinkType Blocks = new("10000", "Blocks", "is blocked by", "blocks");
    private static readonly LinkType Relates = new("10003", "Relates", "relates to", "relates to");

    /// <summary>One entry of Jira's "issuelinks", naming the other issue on <paramref name="side"/> (inwardIssue or outwardIssue).</summary>
    private static string Link(string id, LinkType t, string side, string key, string summary = "Other", string status = "To Do") =>
        JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["id"] = id,
            ["type"] = new { id = t.Id, name = t.Name, inward = t.Inward, outward = t.Outward },
            [side] = new { key, fields = new { summary, status = new { name = status, statusCategory = new { key = "new" } }, issuetype = new { name = "Task" } } },
        });

    private static string Issue(params string[] links) => "{\"fields\":{\"issuelinks\":[" + string.Join(",", links) + "]}}";

    [Fact]
    public void An_outward_issue_reads_with_the_outward_words_an_inward_one_with_the_inward()
    {
        using var doc = JsonDocument.Parse($"[{Link("1", Blocks, "outwardIssue", "P-2", "Toolbar")},{Link("2", Blocks, "inwardIssue", "P-3", status: "In Progress")}]");
        var links = WorkLinks.Parse(doc.RootElement);

        Assert.Equal(("1", "blocks", "P-2", "Toolbar", "Task"), (links[0].Id, links[0].Relation, links[0].Key, links[0].Summary, links[0].Type));
        Assert.Equal(("is blocked by", "P-3", "In Progress", "new"), (links[1].Relation, links[1].Key, links[1].Status, links[1].StatusCategory));
        Assert.Equal(["blocks", "is blocked by"], WorkLinks.Groups(links).Select(g => g.Relation));
    }

    [Fact]
    public void Relations_go_both_ways_once_when_alike_and_the_last_used_first()
    {
        var all = WorkLinks.Relations([Blocks, Relates]);
        Assert.Equal(["blocks", "is blocked by", "relates to"], all.Select(r => r.Label));

        var again = WorkLinks.Relations([Blocks, Relates], lastUsed: "10000:in");
        Assert.Equal(["is blocked by", "blocks", "relates to"], again.Select(r => r.Label));
    }

    [Fact]
    public void The_body_puts_this_issue_on_the_side_that_reads_the_relation_and_swap_turns_it()
    {
        using var body = JsonDocument.Parse(WorkLinks.Body(new LinkRelation(Blocks, true), "p-1", "P-2"));
        Assert.Equal("10000", body.RootElement.GetProperty("type").GetProperty("id").GetString());
        Assert.Equal("P-1", body.RootElement.GetProperty("inwardIssue").GetProperty("key").GetString());
        Assert.Equal("P-2", body.RootElement.GetProperty("outwardIssue").GetProperty("key").GetString());

        using var swapped = JsonDocument.Parse(WorkLinks.Body(new LinkRelation(Blocks, true), "P-1", "P-2", swap: true));
        Assert.Equal("P-2", swapped.RootElement.GetProperty("inwardIssue").GetProperty("key").GetString());
    }

    [Fact]
    public async Task A_link_jira_reads_the_wrong_way_is_made_again_turned_and_the_turn_is_kept()
    {
        var jira = new FakeJira();
        var posts = 0;
        jira.RawRoute = (method, path) =>
        {
            if (method == "POST" && path == "/rest/api/2/issueLink") { posts++; return (201, ""); }
            if (method == "DELETE" && path == "/rest/api/2/issueLink/50") return (204, "");
            if (method == "GET" && path.EndsWith("fields=issuelinks"))
                // The first link comes back reading the other way ("is blocked by"); the second right.
                return (200, posts == 1 ? Issue(Link("50", Blocks, "inwardIssue", "P-2")) : Issue(Link("51", Blocks, "outwardIssue", "P-2")));
            return null;
        };

        var (links, swap) = await WorkLinks.MakeAsync(jira, new LinkRelation(Blocks, true), "P-1", "P-2", [], swap: false, CancellationToken.None);

        Assert.True(swap);
        var link = Assert.Single(links);
        Assert.Equal(("51", "blocks"), (link.Id, link.Relation));
        Assert.Equal(["POST", "GET", "DELETE", "POST", "GET"], jira.RawCalls.Select(c => c.Method));
    }

    [Fact]
    public async Task A_link_that_reads_right_is_kept_as_is()
    {
        var jira = new FakeJira
        {
            RawRoute = (method, path) => method == "GET" ? (200, Issue(Link("9", Relates, "inwardIssue", "P-7"), Link("60", Relates, "outwardIssue", "P-2"))) : (201, ""),
        };

        var (links, swap) = await WorkLinks.MakeAsync(jira, new LinkRelation(Relates, true), "P-1", "P-2", ["9"], swap: false, CancellationToken.None);

        Assert.False(swap);
        Assert.Equal(2, links.Count);
        Assert.Equal(["POST", "GET"], jira.RawCalls.Select(c => c.Method));
    }
}
