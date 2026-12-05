using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Settings;

namespace Crew.Core.Tests;

public class DecisionSetupTests
{
    // What Relay's describe returns for Jeff's triage.route (shortened) and for the guard (fixed yes/no, defaults).
    private const string Triage = """
        {"function":"jeff.support.triage.route","aliases":["triage.route"],"interface":"route",
         "input":{"name":"message","description":"The ticket or email as received."},
         "context":[{"name":"company","required":true,"description":"One sentence about the organisation."},
                    {"name":"channel","required":true,"description":"Where the message came from."},
                    {"name":"tone","required":false,"description":"How formal the team is."}],
         "labels":{"from":"caller","pass":"an object","max":3,"reserved_keys":["other","flag_ignore"]}}
        """;
    private const string Guard = """
        {"function":"jeff.safety.guard.attempt","input":{"name":"text","description":"The text to check."},
         "context":[{"name":"application","required":false,"description":"What the AI is used for.","default":"An agent."}],
         "labels":{"from":"fixed","pass":"nothing","options":"true / false (a yes-or-no decision)"}}
        """;

    private static DecisionFunction Fn(string json) => DecisionSetup.Parse(JsonDocument.Parse(json).RootElement)!;

    [Fact]
    public void Parse_ReadsFunctionContextAndLabels()
    {
        var f = Fn(Triage);
        Assert.Equal(("jeff.support.triage.route", "message"), (f.Id, f.InputName));
        Assert.Equal(["company", "channel", "tone"], f.Context.Select(c => c.Name));
        Assert.Equal([true, true, false], f.Context.Select(c => c.Required));
        Assert.True(f.TakesActions);
        Assert.Equal(3, f.MaxLabels);

        var g = Fn(Guard);
        Assert.False(g.TakesActions);
        Assert.Empty(g.FixedOptions); // a yes-or-no decision lists no options
        Assert.Equal("An agent.", g.Context[0].Default);
        Assert.Null(DecisionSetup.Parse(JsonDocument.Parse("""{"error":"unknown function"}""").RootElement));
    }

    [Fact]
    public void Actions_AreTheFiveFlags_AndFitTheFunction()
    {
        Assert.Equal(["flag perfect", "flag ignore", "flag delete", "flag report", "flag notify"], DecisionSetup.Actions.Select(a => a.Label));
        // Reserved keys are left out, then the function's maximum applies; a fixed-option function takes none.
        Assert.Equal(["flag_perfect", "flag_delete", "flag_report"], DecisionSetup.Options(Fn(Triage), DecisionSetup.Actions).Select(a => a.Key));
        Assert.Empty(DecisionSetup.Options(Fn(Guard), DecisionSetup.Actions));
    }

    [Fact]
    public void ContextSchema_HasEveryField_RequiringTheRequiredOnes()
    {
        var s = DecisionSetup.ContextSchema(Fn(Triage));
        Assert.Equal(["company", "channel", "tone"], s.GetProperty("properties").EnumerateObject().Select(p => p.Name));
        Assert.Equal(["company", "channel"], s.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
        var prompt = DecisionSetup.ContextPrompt("We're a bakery; this came by email.", Fn(Triage));
        Assert.Contains("- tone (optional): How formal the team is.", prompt);
        Assert.EndsWith("We're a bakery; this came by email." + Environment.NewLine, prompt);
    }

    [Fact]
    public void TryParseContext_KeepsKnownNonBlankFields()
    {
        var f = Fn(Triage);
        var json = JsonDocument.Parse("""{"company":" A small bakery. ","channel":"email","tone":"","made_up":"x"}""").RootElement;
        Assert.True(DecisionSetup.TryParseContext(new AskResult(null, json, "p", "m", null, 1), f, out var c));
        Assert.Equal(new Dictionary<string, string> { ["company"] = "A small bakery.", ["channel"] = "email" }, c);
        // Plain answers (fenced JSON) work too; nothing usable is a failure.
        Assert.True(DecisionSetup.TryParseContext(new AskResult("```json\n{\"channel\":\"chat\"}\n```", null, null, null, null, 1), f, out c));
        Assert.Equal("chat", c!["channel"]);
        Assert.False(DecisionSetup.TryParseContext(new AskResult("no idea", null, null, null, null, 1), f, out _));
    }

    [Fact]
    public async Task WriteContextAsync_AsksTheChainWithTheSchema()
    {
        var relay = new ContextRelay("""{"company":"A bakery.","channel":"email"}""");
        var s = new CrewSettings { AiChain = [new ModelRef("opencode", "m1")] };
        var (c, error) = await DecisionSetup.WriteContextAsync(relay, "bakery, email", Fn(Triage), s, CancellationToken.None);
        Assert.Null(error);
        Assert.Equal("A bakery.", c!["company"]);
        var asked = Assert.Single(relay.Asked);
        Assert.Equal(("opencode", "m1"), (asked.Provider, asked.Model));
        Assert.Equal(["company", "channel"], asked.Schema!.Value.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public void Missing_AndPrompt()
    {
        var f = Fn(Triage);
        Assert.Equal(["channel"], DecisionSetup.Missing(f, new Dictionary<string, string> { ["company"] = "A bakery." }));
        Assert.Empty(DecisionSetup.Missing(Fn(Guard), null)); // its field has a default

        var prompt = JsonDocument.Parse(DecisionSetup.Prompt(f, "Where is my order?",
            new Dictionary<string, string> { ["company"] = "A bakery.", ["channel"] = "email", ["stale"] = "x" }, DecisionSetup.Actions)).RootElement;
        Assert.Equal("Where is my order?", prompt.GetProperty("input").GetString());
        Assert.Equal(["company", "channel"], prompt.GetProperty("context").EnumerateObject().Select(p => p.Name));
        Assert.Equal("flag perfect", prompt.GetProperty("labels").GetProperty("flag_perfect").GetString());
        // A fixed-option function gets no labels, and no context when none is set.
        var guard = JsonDocument.Parse(DecisionSetup.Prompt(Fn(Guard), "hi", null, DecisionSetup.Actions)).RootElement;
        Assert.Equal(["input"], guard.EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public void ParseModels_ReadsKind_DefaultGenerative()
    {
        var list = RelayClient.ParseModels("""
            [{"provider":"jeff","kind":"decision","default":"f1","models":[{"model":"f1","free":false,"source":"command"}]},
             {"provider":"opencode","default":"m1","models":[]}]
            """);
        Assert.True(list[0].IsDecision);
        Assert.False(list[1].IsDecision); // an older Relay sends no kind
        Assert.True(ModelCatalog.Build(list, []).Single(c => c.Model == "f1").Decision);
    }

    [Fact]
    public void ParseDescribe_GivesTheDescriptionOrTheReason()
    {
        var d = RelayClient.ParseDescribe("""{"provider":"jeff","model":"f1","ok":true,"description":{"function":"f1"}}""", false);
        Assert.Equal("f1", d.GetProperty("function").GetString());
        var e = Assert.Throws<InvalidOperationException>(() =>
            RelayClient.ParseDescribe("""{"provider":"jeff","ok":false,"description":{"error":"unknown function 'x'"}}""", true));
        Assert.Equal("unknown function 'x'", e.Message);
        Assert.Equal("not supported by opencode", Assert.Throws<InvalidOperationException>(() => RelayClient.ParseDescribe("not supported by opencode", true)).Message);
    }

    private sealed class ContextRelay(string json) : IRelay
    {
        public List<AskRequest> Asked { get; } = [];
        public Task<IReadOnlyList<RelayProviderModels>> ModelsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<RelayProviderModels>>([]);
        public Task<AskResult> AskAsync(AskRequest r, CancellationToken ct)
        {
            Asked.Add(r);
            return Task.FromResult(new AskResult(null, JsonDocument.Parse(json).RootElement.Clone(), r.Provider, r.Model, null, 1));
        }
    }
}
