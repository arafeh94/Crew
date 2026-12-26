using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Board;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.State;
using Crew.Core.Tests.Fakes;
using static Crew.Core.Tests.ChangeDetectorTests;

namespace Crew.Core.Tests;

public class BriefServiceTests
{
    private static JsonElement Cards(string cardsJson) => JsonDocument.Parse($$"""{"headline":"Two things need you","cards":{{cardsJson}}}""").RootElement.Clone();

    private static readonly JsonElement BriefJson = Cards("""
        [{"issueKey":"PROJ-1","person":"Sara","issue":"Stale for 5 days","action":"Ask Sara what is left","comment":"@Sara what's left here?","priority":"high"}]
        """);

    private static AskResult Ok(string provider = "opencode", string model = "m-free") => new(null, BriefJson, provider, model, null, 900);
    private static AskResult Fail(string error) => new(null, null, null, null, error, 10);

    private readonly FakeRelay _relay = new();
    private BriefService Svc => new(_relay);

    private Task<BriefOutcome> Generate(Crew.Core.Settings.CrewSettings s) =>
        Svc.GenerateAsync([Mine("PROJ-1", "Dev")], Me, [], s, T0, CancellationToken.None);

    private static readonly TeamMember Me = new("me", "Mona");

    /// <summary>An open issue the user holds these roles on.</summary>
    private static MyDeadline Mine(string key, params string[] roles) => MineIn(key, "In Progress", roles);

    private static MyDeadline MineIn(string key, string status, params string[] roles) =>
        new(new JiraIssue(key, "Fix login", status, roles.Contains("Assignee") ? new JiraUser("me", "Mona") : Sara, null, T0, null, 0, 0, StatusCategory: "indeterminate"),
            roles, roles.Contains("Assignee"));

    private static Dictionary<string, IReadOnlyList<IssueComment>> Said(string key, string who, double daysAgo, string text = "Does it still fail?") =>
        new() { [key] = [new IssueComment(new JiraUser(who, who == "me" ? "Mona" : "Sara"), T0.AddDays(-daysAgo), text)] };

    [Fact]
    public async Task One_prompt_holds_the_data_and_asks_for_few_brief_cards()
    {
        // Read at once, the model answers in about 8 s; handed files it spent 22 s searching them.
        _relay.Results.Enqueue(Ok());
        await Generate(TestSettings());
        var req = Assert.Single(_relay.Requests);
        Assert.Contains("YOUR ISSUES", req.Prompt);
        Assert.Contains("PROJ-", req.Prompt);
        Assert.Contains(BriefPrompt.Brief, req.Prompt);
        Assert.Contains("at most 5, most important first", req.Prompt);
        Assert.Null(req.Cwd);
        Assert.Equal(5, BriefPrompt.Schema.GetProperty("properties").GetProperty("cards").GetProperty("maxItems").GetInt32());
    }

    [Fact]
    public async Task Brief_Auto_UsesRouteAndReadonly()
    {
        _relay.Results.Enqueue(Ok());
        var o = await Generate(TestSettings());
        var req = Assert.Single(_relay.Requests);
        Assert.Equal(("team-watch", "readonly", (string?)null), (req.Route, req.Mode, req.Provider));
        Assert.NotNull(req.Schema);
        Assert.Equal("Two things need you", o.Brief!.Headline);
        var card = Assert.Single(o.Brief.Cards);
        Assert.Equal(("PROJ-1", "Ask Sara what is left", "high"), (card.IssueKey, card.Action, card.Priority));
        Assert.Equal(("opencode", "m-free"), (o.Provider, o.Model));
    }

    [Fact]
    public async Task Cards_only_about_the_persons_issues_one_each_sorted_by_priority()
    {
        _relay.Results.Enqueue(new AskResult(null, Cards("""
            [{"issueKey":"PROJ-1","person":"Sara","issue":"x","action":"low one","comment":"@Sara hi","priority":"low"},
             {"issueKey":"PROJ-404","person":"Sara","issue":"x","action":"someone else's","comment":"@Sara hi","priority":"high"},
             {"issueKey":null,"person":"Fred","issue":"nothing in progress","action":"Give Fred a task","comment":"hi","priority":"high"},
             {"issueKey":"PROJ-2","person":"Sara","issue":"x","action":"nothing to click","comment":null,"priority":"high"},
             {"issueKey":"proj-3","person":"Sara","issue":"why","action":"high one","comment":"@Sara hi","priority":"High"},
             {"issueKey":"PROJ-3","person":"Sara","issue":"x","action":"again","comment":"@Sara hi","priority":"high"}]
            """), "p", "m", null, 1));
        var b = (await Svc.GenerateAsync([Mine("PROJ-1", "Dev"), Mine("PROJ-2", "Dev"), Mine("PROJ-3", "Dev")], Me, [], TestSettings(), T0, CancellationToken.None)).Brief!;
        Assert.Equal(new[] { "high one", "low one" }, b.Cards.Select(c => c.Action));
        Assert.Equal("PROJ-3", b.Cards[0].IssueKey);
        Assert.Equal("PROJ-3: why", b.Headline); // the AI's could name a dropped card
        Assert.True(b.Mine);
    }

    [Fact]
    public async Task No_issues_of_theirs_asks_no_AI()
    {
        var o = await Svc.GenerateAsync([], Me, [], TestSettings(), T0, CancellationToken.None);
        Assert.Empty(_relay.Requests);
        Assert.Empty(o.Brief!.Cards);
    }

    [Theory]
    [InlineData(2, 0)]  // they asked 2 days ago: not again
    [InlineData(8, 1)]  // a week later they may
    public async Task Nobody_is_asked_twice_in_a_week(double daysAgo, int cards)
    {
        _relay.Results.Enqueue(Ok());
        var o = await Svc.GenerateAsync([Mine("PROJ-1", "Lead")], Me, [], TestSettings(), T0, CancellationToken.None, Said("PROJ-1", "me", daysAgo));
        Assert.Equal(cards, o.Brief!.Cards.Count);
    }

    [Fact]
    public async Task A_move_the_issue_cannot_make_is_dropped()
    {
        _relay.Results.Enqueue(new AskResult(null, Cards("""
            [{"issueKey":"PROJ-1","role":"QA","person":"Sara","issue":"x","action":"Test it","priority":"high","actions":[
                {"type":"transition","label":"x","transition":"Shipped"},{"type":"transition","label":"x","transition":"in qa"}]}]
            """), "p", "m", null, 1));
        var o = await Svc.GenerateAsync([Mine("PROJ-1", "QA")], Me, [], TestSettings(), T0, CancellationToken.None, moves: _ => ["In QA", "Done"]);
        Assert.Contains("can move to: In QA, Done", _relay.Requests[0].Prompt);
        Assert.Equal("in qa", Assert.Single(Assert.Single(o.Brief!.Cards).Actions!).Transition);
    }

    [Theory]
    [InlineData("Dev", "In Progress", "Dev", "Assignee,Dev")]            // the AI's, when they hold it
    [InlineData("Lead", "Ready For QA", "QA", "Reporter,Dev,QA")]        // not theirs: the one the status names
    [InlineData(null, "In Progress", "Accessibility", "Assignee,Reporter,Accessibility")] // a role Crew never heard of
    [InlineData("Assignee", "New", "Lead", "Assignee,Lead")]             // "Assignee" says less than their field
    [InlineData("Reporter", "New", "Reporter", "Reporter,Dev")]
    [InlineData("Assignee", "New", "Assignee", "Assignee")]
    [InlineData("", "In Progress", "Reporter", "Reporter")]
    public void A_card_carries_a_role_they_hold(string? named, string status, string role, string roles) =>
        Assert.Equal(role, BriefPrompt.RoleOf(MineIn("PROJ-1", status, roles.Split(',')), named));

    [Fact]
    public void Issues_likeliest_to_need_them_come_first_whatever_the_role_is_called()
    {
        MyDeadline[] mine = [Mine("PROJ-1", "Reporter"), Mine("PROJ-2", "Assignee"), MineIn("PROJ-3", "Accessibility review", "Accessibility"), Mine("PROJ-4", "Lead")];
        var picked = BriefPrompt.Pick(mine, Said("PROJ-4", "a1", 1), "me", T0).Select(d => d.Issue.Key).ToList();
        Assert.Equal("PROJ-4", picked[0]); // someone wrote to it last
        Assert.Equal(["PROJ-2", "PROJ-3"], picked.Skip(1).Take(2).Order());
        Assert.Equal("PROJ-1", picked[3]);
        Assert.Equal(BriefPrompt.MaxIssues, BriefPrompt.Pick(Enumerable.Range(0, 90).Select(n => Mine($"PROJ-{n}", "Dev")).ToList(), null, "me", T0).Count);
    }

    [Fact]
    public void Prompt_gives_the_role_per_issue_and_marks_their_own_words()
    {
        var p = BriefPrompt.Build([Mine("PROJ-1", "Assignee", "Dev"), Mine("PROJ-2", "Accessibility")], Me, [], TestSettings().Team, T0, Said("PROJ-2", "me", 1));
        Assert.Contains("YOUR ROLE: Assignee, Dev; assignee: YOU", p.Split('\n').Single(l => l.StartsWith("- PROJ-1")));
        Assert.Contains("YOUR ROLE: Accessibility; assignee: Sara Jones; YOU WROTE LAST", p.Split('\n').Single(l => l.StartsWith("- PROJ-2")));
        Assert.Contains("1d ago YOU: Does it still fail?", p);
        Assert.DoesNotContain("team lead", p);
    }

    [Fact]
    public async Task Cards_NullItemsAreSkipped()
    {
        _relay.Results.Enqueue(new AskResult(null, Cards("""
            [null,
             {"issueKey":"PROJ-1","person":"Sara","issue":"x","action":"Ask Sara","comment":null,"priority":"high",
              "actions":[null,{"type":"comment","label":"Ask","comment":"@Sara status?"}]}]
            """), "p", "m", null, 1));
        var card = Assert.Single((await Generate(TestSettings())).Brief!.Cards);
        Assert.Equal("Ask Sara", card.Action);
        Assert.Equal("@Sara status?", Assert.Single(card.Actions!).Comment);
    }

    [Fact]
    public async Task Buttons_that_cannot_run_are_dropped()
    {
        _relay.Results.Enqueue(new AskResult(null, Cards("""
            [{"issueKey":"PROJ-1","person":"Sara","issue":"stale","action":"Follow up","priority":"high","actions":[
                {"type":"comment","label":"Ask Sara","comment":"@Sara update?","transition":null,"assignee":null},
                {"type":"transition","label":"","comment":null,"transition":"Done","assignee":null},
                {"type":"assign","label":"x","comment":null,"transition":null,"assignee":"Sara"},
                {"type":"new_task","label":"x","comment":null,"transition":null,"assignee":null}]}]
            """), "p", "m", null, 1));
        var card = Assert.Single((await Generate(TestSettings())).Brief!.Cards);
        // assigning the current assignee and unknown types are dropped
        Assert.Equal(new[] { "comment", "transition" }, card.Actions!.Select(a => a.Type));
        Assert.Equal(("Move to Done", "Done"), (card.Actions![1].Label, card.Actions![1].Transition));
    }

    [Fact]
    public async Task Brief_Pinned_UsesProviderModel()
    {
        _relay.Results.Enqueue(Ok("claude-ollama-laptop", "qwen"));
        var s = TestSettings(); s.AiProvider = "claude-ollama-laptop"; s.AiModel = "qwen";
        var o = await Generate(s);
        var req = Assert.Single(_relay.Requests);
        Assert.Equal(("claude-ollama-laptop", "qwen", (string?)null, "readonly"), (req.Provider, req.Model, req.Route, req.Mode));
        Assert.NotNull(o.Brief);
    }

    [Fact]
    public async Task Brief_PinnedFails_FallsBackToRoute()
    {
        _relay.Results.Enqueue(Fail("tunnel down"));
        _relay.Results.Enqueue(Ok());
        var s = TestSettings(); s.AiProvider = "claude-ollama-laptop"; s.AiModel = "qwen";
        var o = await Generate(s);
        Assert.Equal(2, _relay.Requests.Count);
        Assert.Equal("team-watch", _relay.Requests[1].Route);
        Assert.Equal("readonly", _relay.Requests[1].Mode);
        Assert.NotNull(o.Brief);
    }

    [Fact]
    public async Task Brief_PinnedFails_NoFallback_Unavailable()
    {
        _relay.Results.Enqueue(Fail("tunnel down"));
        var s = TestSettings(); s.AiProvider = "claude-ollama-laptop"; s.AiModel = "qwen"; s.AiFallbackToAuto = false;
        var o = await Generate(s);
        Assert.Single(_relay.Requests);
        Assert.Equal("Actions unavailable: tunnel down", o.Unavailable);
        Assert.Null(o.Brief);
    }

    [Fact]
    public async Task Brief_AllFail_ReturnsUnavailable()
    {
        _relay.Results.Enqueue(Fail("quota"));
        var o = await Generate(TestSettings());
        Assert.Equal("Actions unavailable: quota", o.Unavailable);
    }

    [Fact]
    public async Task Brief_FencedAnswerWithoutJson_Parsed()
    {
        _relay.Results.Enqueue(new AskResult("```json\n" + BriefJson.GetRawText() + "\n```", null, "p", "m", null, 1));
        Assert.NotNull((await Generate(TestSettings())).Brief);
    }

    [Fact]
    public async Task Test_SendsOkPrompt_NoSchema()
    {
        _relay.Results.Enqueue(new AskResult("ok", null, "opencode", "m", null, 1500));
        var r = await Svc.TestAsync(TestSettings(), CancellationToken.None);
        var req = Assert.Single(_relay.Requests);
        Assert.Equal(("Reply with the word ok.", (JsonElement?)null, "readonly"), (req.Prompt, req.Schema, req.Mode));
        Assert.Equal("ok", r.Answer);
    }

    [Fact]
    public void A_day_of_long_comments_keeps_the_prompt_small()
    {
        var fred = new JiraUser("a2", "Fred");
        var events = Enumerable.Range(0, 200).Select(n => new CrewEvent($"h{n}", "PROJ-1", $"Thing{n}.", EventKind.Commented, fred, fred,
            null, $"line {n}.\n" + new string('x', 5000), T0.AddMinutes(-n), false)).ToList();
        events.Add(new CrewEvent("other", "PROJ-9", "Not theirs", EventKind.Commented, fred, fred, null, "hi", T0, false));
        var p = BriefPrompt.Build([Mine("PROJ-1", "Dev")], Me, events, TestSettings().Team, T0);
        Assert.True(p.Length < 20_000, $"prompt is {p.Length} chars");
        Assert.Contains($"({200 - BriefPrompt.ChangesShown} earlier changes left out)", p);
        Assert.Contains("line 0.", p); // the latest change is kept
        Assert.DoesNotContain("line 199.", p); // the oldest is left out
        Assert.DoesNotContain("PROJ-9", p);
    }

    [Fact]
    [Trait("live", "1")]
    public async Task Live_ModelsAndAsk()
    {
        var key = Environment.GetEnvironmentVariable("RELAY_KEY");
        if (string.IsNullOrEmpty(key)) return; // live check only when a Relay key is provided
        await using var relay = new RelayClient(RelayClient.DefaultEndpoint, key);
        Assert.NotEmpty(await relay.ModelsAsync(CancellationToken.None));
        var r = await new BriefService(relay).TestAsync(TestSettings(), CancellationToken.None);
        Assert.Null(r.Error);
        Assert.Contains("ok", r.Answer ?? r.Json?.GetRawText() ?? "", StringComparison.OrdinalIgnoreCase);
    }
}
