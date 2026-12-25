using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Ask;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class AskCrewTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 18, 0, 0, TimeSpan.Zero);

    private static JiraIssue Issue(string key, string title, string who) => new(key, title, "In Progress", new JiraUser(who, who), "High", Now, null, 0, 0);

    private static AskFacts Facts(AskPlace? place = null) => new("Mona", "Mona", Now, place ?? AskPlace.Everything,
        [Issue("INS-2", "Slow search", "Layla"), Issue("INS-1", "Import fails", "Mona")], [("Layla Hammoud", "id-layla"), ("Nour Saadieh", "id-nour")], [("Release team", true)], ["backend"], ["To Do", "In QA", "Ready For Release"], ["INS"]);

    private static AskResult Says(string json) => new(json, JsonDocument.Parse(json).RootElement, "p", "m", null, 1);

    private static Task<(AskReply? Reply, string? Error)> Ask(FakeRelay relay, Func<AskRead, CancellationToken, Task<string>>? read = null, AskPlace? place = null) =>
        AskCrew.AskAsync(relay, "What's left on this?", Facts(place), [], read ?? ((_, _) => throw new InvalidOperationException("not asked")), new CrewSettings(), CancellationToken.None);

    [Fact]
    public async Task It_reads_what_the_model_asks_for_then_answers()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(Says("""{"read":[{"what":"issue","id":"INS-1"},{"what":"passwords","id":"x"}],"answer":"","issues":[],"next":[],"steps":[]}"""));
        relay.Results.Enqueue(Says("""{"read":[],"answer":"One test is missing.","issues":["ins-1","nonsense"],"next":[{"label":"Ask Layla","say":"Ask Layla about INS-1"}],"steps":[]}"""));
        var asked = new List<AskRead>();
        var (reply, _) = await Ask(relay, (r, _) => { asked.Add(r); return Task.FromResult("Comment: write the test"); });
        Assert.Equal(new AskRead("issue", "INS-1"), Assert.Single(asked)); // never something Crew doesn't offer
        Assert.DoesNotContain("write the test", relay.Requests[0].Prompt);
        Assert.Contains("write the test", relay.Requests[1].Prompt);
        Assert.Equal("One test is missing.", reply!.Answer);
        Assert.Equal(["INS-1"], reply.Issues);
        Assert.Single(reply.Next);
    }

    [Fact]
    public async Task It_stops_reading_after_the_last_round()
    {
        var relay = new FakeRelay();
        for (var i = 0; i < AskCrew.Rounds; i++)
            relay.Results.Enqueue(Says($$"""{"read":[{"what":"search","id":"{{i}}"}],"answer":"So far.","issues":[],"next":[],"steps":[]}"""));
        var (reply, _) = await Ask(relay, (_, _) => throw new IOException("offline"));
        Assert.Equal("So far.", reply!.Answer);
        Assert.Contains("couldn't read it: offline", relay.Requests[^1].Prompt);
        Assert.Equal(AskCrew.Rounds, relay.Requests.Count);
    }

    [Fact]
    public async Task Steps_that_miss_something_or_are_unknown_are_dropped()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(Says("""
            {"read":[],"answer":"Two things.","issues":[],"next":[{"label":"x","say":"y"}],"steps":[
              {"type":"move","issue":"INS-1","to":"In review","text":""},
              {"type":"move","issue":"that one","to":"Done","text":""},
              {"type":"message","issue":"","to":"Layla Hammoud","text":""},
              {"type":"delete","issue":"INS-1","to":"","text":""},
              {"type":"message","issue":"","to":"Layla Hammoud","text":"Ready for review."}]}
            """));
        var (reply, _) = await Ask(relay);
        Assert.Equal([new AskStep("move", "INS-1", "In review", ""), new AskStep("message", "", "Layla Hammoud", "Ready for review.")], reply!.Steps);
        Assert.Empty(reply.Next); // the steps' own buttons are enough
    }

    [Fact]
    public async Task A_group_is_a_search_and_anything_else_a_jira_call()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(Says("""
            {"read":[],"answer":"One go.","issues":[],"next":[],"steps":[
              {"type":"move","issue":"","jql":"status = \"In QA\"","to":"Ready For Release","text":"","title":""},
              {"type":"priority","issue":"INS-1, ins-2","jql":"status = Done","to":"High","text":"","title":""},
              {"type":"jira","issue":"INS-1","jql":"","to":"PUT /rest/api/3/issue/{key}","text":"{\"update\":{}}","title":"Add a label"},
              {"type":"jira","issue":"","jql":"","to":"PUT /rest/api/3/issue/{key}","text":"","title":"No issue"},
              {"type":"jira","issue":"INS-1","jql":"","to":"GET /rest/api/3/issue/{key}","text":"","title":"Not a change"},
              {"type":"jira","issue":"INS-1","jql":"","to":"DELETE https://evil.test/rest/","text":"","title":"Elsewhere"},
              {"type":"merge","issue":"","jql":"","to":"backend#412","text":"squash","title":""},
              {"type":"due","issue":"INS-1","jql":"","to":"tomorrow","text":"","title":""}]}
            """));
        var (reply, _) = await Ask(relay);
        Assert.Equal(["move", "priority", "jira", "merge"], reply!.Steps.Select(x => x.Type));
        Assert.Equal("status = \"In QA\"", reply.Steps[0].Jql);
        Assert.Equal(("INS-1,INS-2", ""), (reply.Steps[1].Issue, reply.Steps[1].Jql)); // named issues, never a wider search beside them
        Assert.Contains("Layla Hammoud = id-layla", relay.Requests[0].Prompt);
        Assert.Contains("Ready For Release", relay.Requests[0].Prompt);
    }

    [Fact]
    public async Task Crews_own_tools_are_steps_and_showing_something_needs_no_approval()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(Says("""
            {"read":[],"answer":"","issues":[],"next":[],"steps":[
              {"type":"tool","issue":"","jql":"","to":"browser","text":"{\"action\":\"open\"}","title":"Open the app"},
              {"type":"tool","issue":"","jql":"","to":"open_diff","text":"","title":"Show it"},
              {"type":"tool","issue":"","jql":"","to":"browser","text":"[1]","title":"Not an object"}]}
            """));
        var (reply, _) = await Ask(relay);
        Assert.Equal(["browser", "open_diff"], reply!.Steps.Select(x => x.To));
        Assert.Equal([false, true], reply.Steps.Select(AskSteps.Shows));
    }

    [Fact]
    public void The_prompt_says_which_tab_and_puts_my_issues_first()
    {
        var p = AskCrew.Prompt("Move this", Facts(new AskPlace(AskPlaceKind.Issue, "INS-2", "INS-2", "Slow search", "the third row")), [new AskTurn("Hi", "Hello")], [], false);
        Assert.Contains("issue: INS-2", p);
        Assert.Contains("the third row", p);
        Assert.True(p.IndexOf("INS-2 | ", StringComparison.Ordinal) < p.IndexOf("INS-1 | ", StringComparison.Ordinal)); // the tab's own before mine
        var home = AskCrew.Prompt("Hi", Facts(), [], [], false);
        Assert.True(home.IndexOf("INS-1 | ", StringComparison.Ordinal) < home.IndexOf("INS-2 | ", StringComparison.Ordinal));
        Assert.Contains("Mona (me)", home);
    }

    [Fact]
    public void A_name_two_people_share_is_nobody()
    {
        string[] people = ["Layla Hammoud", "Mohamad Hammoud", "Nour Saadieh"];
        Assert.Equal("Layla Hammoud", AskCrew.Named("layla", people, x => x));
        Assert.Equal("Nour Saadieh", AskCrew.Named("@Nour Saadieh", people, x => x));
        Assert.Null(AskCrew.Named("Hammoud", people, x => x));
        Assert.Null(AskCrew.Named("Lay", people, x => x));
    }
}
