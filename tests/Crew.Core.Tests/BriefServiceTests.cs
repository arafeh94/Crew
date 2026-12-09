using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Jira;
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
        Svc.GenerateAsync([Issue(Sara)], [], s, T0, CancellationToken.None);

    [Fact]
    public async Task One_prompt_holds_the_data_and_asks_for_few_brief_cards()
    {
        // Read at once, the model answers in about 8 s; handed files it spent 22 s searching them.
        _relay.Results.Enqueue(Ok());
        await Generate(TestSettings());
        var req = Assert.Single(_relay.Requests);
        Assert.Contains("TEAM MEMBERS AND IN-PROGRESS WORK", req.Prompt);
        Assert.Contains("PROJ-", req.Prompt);
        Assert.Contains(BriefPrompt.Brief, req.Prompt);
        Assert.Contains("at most 5 concrete follow-ups", req.Prompt);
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
    public async Task Cards_InventedKeysDropped_SortedByPriority_PriorityNormalized()
    {
        _relay.Results.Enqueue(new AskResult(null, Cards("""
            [{"issueKey":"PROJ-1","person":"Sara","issue":"x","action":"low one","comment":null,"priority":"low"},
             {"issueKey":"PROJ-404","person":"Sara","issue":"x","action":"invented","comment":null,"priority":"high"},
             {"issueKey":null,"person":"Fred","issue":"nothing in progress","action":"Give Fred a task","comment":"","priority":"URGENT"},
             {"issueKey":"proj-1","person":"Sara","issue":"x","action":"high one","comment":"@Sara hi","priority":"High"}]
            """), "p", "m", null, 1));
        var cards = (await Generate(TestSettings())).Brief!.Cards;
        Assert.Equal(new[] { "high one", "Give Fred a task", "low one" }, cards.Select(c => c.Action));
        Assert.Equal("PROJ-1", cards[0].IssueKey);
        Assert.Equal("medium", cards[1].Priority);
        Assert.Null(cards[1].Comment);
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
    public async Task Cards_ActionsFilteredByCardKind()
    {
        _relay.Results.Enqueue(new AskResult(null, Cards("""
            [{"issueKey":"PROJ-1","person":"Sara","issue":"stale","action":"Follow up","priority":"high","actions":[
                {"type":"comment","label":"Ask Sara","comment":"@Sara update?","transition":null,"assignee":null},
                {"type":"transition","label":"","comment":null,"transition":"Done","assignee":null},
                {"type":"assign","label":"x","comment":null,"transition":null,"assignee":"Sara"},
                {"type":"new_task","label":"x","comment":null,"transition":null,"assignee":null}]},
             {"issueKey":null,"person":"Fred","issue":"idle","action":"Give Fred work","priority":"medium","actions":[
                {"type":"assign_work","label":"Give Fred a task","comment":null,"transition":null,"assignee":null},
                {"type":"comment","label":"x","comment":"hi","transition":null,"assignee":null},
                {"type":"new_task","label":"","comment":null,"transition":null,"assignee":null}]}]
            """), "p", "m", null, 1));
        var cards = (await Generate(TestSettings())).Brief!.Cards;
        // assigning the current assignee and person-only types are dropped on issue cards
        Assert.Equal(new[] { "comment", "transition" }, cards[0].Actions!.Select(a => a.Type));
        Assert.Equal(("Move to Done", "Done"), (cards[0].Actions![1].Label, cards[0].Actions![1].Transition));
        // issue-only types are dropped on person cards
        Assert.Equal(new[] { "assign_work", "new_task" }, cards[1].Actions!.Select(a => a.Type));
        Assert.Equal("New task for them", cards[1].Actions![1].Label);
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
        var events = Enumerable.Range(0, 200).Select(n => new CrewEvent($"h{n}", $"PROJ-{n}", "Thing", EventKind.Commented, fred, fred,
            null, "pasted log line\n" + new string('x', 5000), T0.AddMinutes(-n), false)).ToList();
        var p = BriefPrompt.Build([], events, TestSettings().Team, 3, T0);
        Assert.True(p.Length < 40_000, $"prompt is {p.Length} chars");
        Assert.Contains($"({200 - BriefPrompt.ChangesShown} earlier changes left out)", p);
        Assert.Contains("PROJ-0 ", p); // the latest change is kept
        Assert.DoesNotContain("PROJ-199 ", p); // the oldest is left out
    }

    [Fact]
    public void Prompt_ContainsMembersTasksAndFlags()
    {
        var board = new List<JiraIssue>
        {
            new("PROJ-7", "Old thing", "In Progress", Sara, "High", T0.AddDays(-4), T0.AddDays(-5), 2, 1, DescriptionChars: 0, Due: DateOnly.FromDateTime(T0.LocalDateTime).AddDays(-4)),
            new("PROJ-9", "Short", "In Progress", Sara, null, T0, T0, 0, 0, DescriptionChars: 20),
        };
        var events = new List<CrewEvent> { new("h1", "PROJ-8", "New", EventKind.Started, new JiraUser("a2", "Fred"), new JiraUser("a2", "Fred"), "To Do", "In Progress", T0.AddHours(-2), false) };
        var p = BriefPrompt.Build(board, events, TestSettings().Team, 3, T0);
        var line = p.Split('\n').Single(l => l.Contains("PROJ-7"));
        Assert.Contains("STALE (4 days past due", line);
        Assert.Contains("NO DESCRIPTION", line);
        Assert.Contains("subtasks 1/2", line);
        Assert.Contains("SHORT DESCRIPTION (20 chars)", p.Split('\n').Single(l => l.Contains("PROJ-9")));
        Assert.Contains("* Sara", p);
        Assert.Contains("* Fred", p);
        Assert.Contains("Fred started PROJ-8", p);
    }

    [Fact]
    public void Prompt_IncludesLatestComments_AndTheDoneRule()
    {
        var board = new List<JiraIssue> { new("PROJ-7", "Export", "In Progress", Sara, null, T0.AddDays(-2), T0.AddDays(-5), 0, 0) };
        var comments = new Dictionary<string, IReadOnlyList<IssueComment>>
        {
            ["PROJ-7"] = [
                new IssueComment(new JiraUser("a2", "Fred"), T0.AddDays(-3), "Started"),
                new IssueComment(new JiraUser("a2", "Fred"), T0.AddDays(-2), "Old one"),
                new IssueComment(new JiraUser("a2", "Fred"), T0.AddDays(-1), "Another"),
                new IssueComment(new JiraUser("a3", "QA"), T0.AddHours(-5), "Tested on staging,\nall good. Finished."),
            ],
        };
        var p = BriefPrompt.Build(board, [], TestSettings().Team, 3, T0, comments);
        Assert.Contains("QA: Tested on staging, all good. Finished.", p);
        Assert.DoesNotContain("Started", p); // only the latest 3
        Assert.Contains("READ THE COMMENTS", p);
        Assert.Contains("transition to Done", p);
    }

    [Fact]
    public void Prompt_ShowsOtherOpenWork_SoPeopleInReviewAreNotIdle()
    {
        var openWork = new Dictionary<string, IReadOnlyDictionary<string, int>>
        {
            ["a2"] = new Dictionary<string, int> { ["In Review"] = 1, ["Paused"] = 3, ["To Do"] = 11 },
        };
        var p = BriefPrompt.Build([Issue(Sara)], [], TestSettings().Team, 3, T0, null, openWork);
        Assert.Contains("nothing in progress (other open work: To Do 11, Paused 3, In Review 1)", p);
        Assert.Contains("idle ONLY if", p);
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
