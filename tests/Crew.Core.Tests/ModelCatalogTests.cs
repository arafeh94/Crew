using Crew.Core.Ai;

namespace Crew.Core.Tests;

public class ModelCatalogTests
{
    private static readonly string[] Local = ["claude-ollama-laptop"];

    private static IReadOnlyList<RelayProviderModels> Sample(string? laptopError = null) =>
    [
        new("opencode-go", "some-paid", [new("some-paid", false, "static")], null),
        new("opencode", "a-free", [new("z-paid", false, "url"), new("a-free", true, "url")], null),
        new("claude-ollama-laptop", "qwen3.5-9b-128k:latest", [new("qwen3.5-9b-128k:latest", false, "url")], laptopError),
    ];

    [Fact]
    public void Catalog_FirstIsAuto()
    {
        var first = ModelCatalog.Build(Sample(), Local)[0];
        Assert.Equal(("Auto (free → laptop Ollama)", null, null, true), (first.Label, first.Provider, first.Model, first.Selectable));
        Assert.True(first.IsAuto);
    }

    [Fact]
    public void Catalog_PaidModel_NotSelectable()
    {
        var c = ModelCatalog.Build(Sample(), Local).Single(x => x.Model == "some-paid");
        Assert.False(c.Selectable);
        // providers with something selectable come first
        Assert.Equal("opencode-go", ModelCatalog.Build(Sample(), Local)[^1].Provider);
    }

    [Fact]
    public void Catalog_LocalProvider_SelectableEvenIfNotFree() =>
        Assert.True(ModelCatalog.Build(Sample(), Local).Single(x => x.Model == "qwen3.5-9b-128k:latest").Selectable);

    [Fact]
    public void Catalog_ProviderError_MarksOffline()
    {
        var c = ModelCatalog.Build(Sample("tunnel down"), Local).Single(x => x.Provider == "claude-ollama-laptop");
        Assert.True(c.Offline);
    }

    [Fact]
    public void Catalog_FreeFirstWithinProvider()
    {
        var oc = ModelCatalog.Build(Sample(), Local).Where(x => x.Provider == "opencode").Select(x => x.Model).ToList();
        Assert.Equal(new[] { "a-free", "z-paid" }, oc);
    }

    [Fact]
    public void ParseModels_ReadsRelayShape()
    {
        var list = RelayClient.ParseModels("""
            [{"default":"m1","error":null,"fetched":"x","models":[{"free":true,"model":"m1","source":"url"}],"provider":"opencode"},
             {"default":null,"error":"offline","models":[],"provider":"claude-ollama-laptop"}]
            """);
        Assert.Equal(2, list.Count);
        Assert.True(list[0].Models[0].Free);
        Assert.Equal("offline", list[1].Error);
    }

    [Fact]
    public void ParseAsk_ReadsRelayShape()
    {
        var r = RelayClient.ParseAsk("""{"answer":"ok","json":{"a":1},"provider":"opencode","model":"m1","error":null,"duration_ms":1234}""", 5);
        Assert.Equal(("ok", "opencode", "m1", (string?)null, 1234L), (r.Answer, r.Provider, r.Model, r.Error, r.DurationMs));
        Assert.Equal(1, r.Json!.Value.GetProperty("a").GetInt32());
    }

    [Fact]
    public void ParseAsk_A_refused_ask_gives_its_message_not_the_JSON()
    {
        var r = RelayClient.ParseAsk("""{"answer":"","duration_ms":0,"error":{"kind":"config","message":"prompt is 90407 chars, too long"},"provider":"antigravity","model":"gemini-4-hydrogen-low"}""", 5);
        Assert.Equal(("prompt is 90407 chars, too long", "antigravity"), (r.Error, r.Provider));
    }
}
