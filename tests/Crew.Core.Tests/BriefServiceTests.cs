using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.State;
using Crew.Core.Tests.Fakes;
using static Crew.Core.Tests.ChangeDetectorTests;

namespace Crew.Core.Tests;

public class BriefServiceTests
{
    private static readonly JsonElement BriefJson = JsonDocument.Parse("""
        {"headline":"All good","members":[{"name":"Sara","now":"PROJ-1","moved":"No changes","risk":null}],"risks":[]}
        """).RootElement.Clone();

    private static AskResult Ok(string provider = "opencode", string model = "m-free") => new(null, BriefJson, provider, model, null, 900);
    private static AskResult Fail(string error) => new(null, null, null, null, error, 10);

    private readonly FakeRelay _relay = new();
    private BriefService Svc => new(_relay);

    private Task<BriefOutcome> Generate(CrewSettings s) =>
        Svc.GenerateAsync([Issue(Sara)], [], s, T0, CancellationToken.None);

    [Fact]
    public async Task Brief_Auto_UsesRouteAndReadonly()
    {
        _relay.Results.Enqueue(Ok());
        var o = await Generate(TestSettings());
        var req = Assert.Single(_relay.Requests);
        Assert.Equal(("team-watch", "readonly", (string?)null), (req.Route, req.Mode, req.Provider));
        Assert.NotNull(req.Schema);
        Assert.Equal("All good", o.Brief!.Headline);
        Assert.Null(o.Brief.Members[0].Risk);
        Assert.Equal(("opencode", "m-free"), (o.Provider, o.Model));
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
        Assert.Equal("Brief unavailable: tunnel down", o.Unavailable);
        Assert.Null(o.Brief);
    }

    [Fact]
    public async Task Brief_AllFail_ReturnsUnavailable()
    {
        _relay.Results.Enqueue(Fail("quota"));
        var o = await Generate(TestSettings());
        Assert.Equal("Brief unavailable: quota", o.Unavailable);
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
    public void Prompt_ContainsMembersTasksAndStaleMarks()
    {
        var board = new List<JiraIssue>
        {
            new("PROJ-7", "Old thing", "In Progress", Sara, "High", T0.AddDays(-4), T0.AddDays(-5), 2, 1),
        };
        var events = new List<CrewEvent> { new("h1", "PROJ-8", "New", EventKind.Started, new JiraUser("a2", "Fred"), new JiraUser("a2", "Fred"), "To Do", "In Progress", T0.AddHours(-2), false) };
        var p = BriefPrompt.Build(board, events, TestSettings().Team, 3, T0);
        var line = p.Split('\n').Single(l => l.Contains("PROJ-7"));
        Assert.Contains("STALE", line);
        Assert.Contains("subtasks 1/2", line);
        Assert.Contains("* Sara", p);
        Assert.Contains("* Fred", p);
        Assert.Contains("Fred started PROJ-8", p);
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
