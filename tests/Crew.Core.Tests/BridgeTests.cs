using System.Text.Json;
using Crew.Core.Widgets;

namespace Crew.Core.Tests;

public class BridgeTests
{
    [Fact]
    public void Parse_reads_a_call()
    {
        var call = Bridge.Parse("""{"id":"1","method":"jira","args":["GET","/rest/api/3/myself"]}""", out var error);
        Assert.Null(error);
        Assert.NotNull(call);
        Assert.Equal("1", call.Id);
        Assert.Equal("jira", call.Method);
        Assert.Equal("GET", call.Args[0].GetString());
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("{}")]
    [InlineData("""{"id":"1"}""")]
    [InlineData("""{"method":"jira"}""")]
    [InlineData("[1,2]")]
    public void Parse_rejects_junk(string json)
    {
        Assert.Null(Bridge.Parse(json, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void Parse_without_args_gives_an_empty_array()
    {
        var call = Bridge.Parse("""{"id":"2","method":"ready"}""", out _);
        Assert.Equal(JsonValueKind.Array, call!.Args.ValueKind);
        Assert.Equal(0, call.Args.GetArrayLength());
    }

    [Fact]
    public void Reply_error_and_event_are_json()
    {
        using var reply = JsonDocument.Parse(Bridge.Reply("1", new { ok = true }));
        Assert.Equal("reply", reply.RootElement.GetProperty("type").GetString());
        Assert.Equal("1", reply.RootElement.GetProperty("id").GetString());
        Assert.True(reply.RootElement.GetProperty("result").GetProperty("ok").GetBoolean());

        using var error = JsonDocument.Parse(Bridge.Error("2", "unknown method x"));
        Assert.Equal("unknown method x", error.RootElement.GetProperty("error").GetString());

        using var ev = JsonDocument.Parse(Bridge.Event("clockIn", new { state = "in" }));
        Assert.Equal("event", ev.RootElement.GetProperty("type").GetString());
        Assert.Equal("clockIn", ev.RootElement.GetProperty("name").GetString());
        Assert.Equal("in", ev.RootElement.GetProperty("payload").GetProperty("state").GetString());
    }

    [Fact]
    public void Script_defines_every_method()
    {
        foreach (var m in Bridge.Methods) Assert.Contains(m + ":", Bridge.Script);
        Assert.Contains("chrome.webview.postMessage", Bridge.Script);
        Assert.Contains("on:", Bridge.Script);
        Assert.Contains("off:", Bridge.Script);
    }

    [Fact]
    public void Context_serializes_camel_case()
    {
        var ctx = new WidgetContext(
            new ContextUser("a1", "Me", "https://x.atlassian.net"),
            new ContextClock("break", null, 2.5),
            null,
            new ContextBoard(new ContextFilter(null, null, null, null, false, false, null), []),
            new ContextIssue("PROJ-1", "Fix it", "In Progress", "Me", "High", "Bug", "https://x/browse/PROJ-1"),
            [], null, [], [], new ContextTheme("Dark", true, new Dictionary<string, string>()), new ContextWindow(800, 600, "normal"));
        using var doc = JsonDocument.Parse(WidgetContext.Serialize(ctx));
        Assert.Equal("PROJ-1", doc.RootElement.GetProperty("focusedIssue").GetProperty("key").GetString());
        Assert.Equal("break", doc.RootElement.GetProperty("clock").GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("workHours").ValueKind);
    }

    [Fact]
    public void CssVariables_names_follow_the_palette()
    {
        var css = WidgetContext.CssVariables(new ContextTheme("Dark", true, new Dictionary<string, string> { ["Page"] = "#111111", ["AccentHover"] = "#222222", ["Text1"] = "#333333" }));
        Assert.StartsWith(":root{", css);
        Assert.Contains("--crew-page:#111111;", css);
        Assert.Contains("--crew-accent-hover:#222222;", css);
        Assert.Contains("--crew-text1:#333333;", css);
        Assert.Contains("color-scheme:dark;", css);
    }

    [Fact]
    public void FrameHeaders_drop_x_frame_options_and_frame_ancestors_only()
    {
        var kept = FrameHeaders.Strip([
            ("x-frame-options", "DENY"),
            ("Content-Security-Policy", "default-src 'self'; frame-ancestors 'none'; img-src *"),
            ("Set-Cookie", "a=1"),
        ]);
        Assert.Equal([("Content-Security-Policy", "default-src 'self'; img-src *"), ("Set-Cookie", "a=1")], kept);
    }

    [Fact]
    public void FrameHeaders_drop_a_csp_that_only_had_frame_ancestors()
    {
        Assert.Empty(FrameHeaders.Strip([("content-security-policy", "frame-ancestors 'self'")]));
    }
}
