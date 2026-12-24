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
        foreach (var m in Bridge.Methods) Assert.Contains($"call('{m}'", Bridge.Script);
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
            [], null, [], [], new ContextTheme("Dark", true, new Dictionary<string, string>()), new ContextWindow(800, 600, "normal"),
            [new ContextStatusFilter("Active", ["To Do", "In Progress"])]);
        using var doc = JsonDocument.Parse(WidgetContext.Serialize(ctx));
        Assert.Equal("Active", doc.RootElement.GetProperty("statusFilters")[0].GetProperty("name").GetString());
        Assert.Equal("In Progress", doc.RootElement.GetProperty("statusFilters")[0].GetProperty("statuses")[1].GetString());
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
    public void ParseSetCookie_reads_the_attributes()
    {
        var now = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        var c = FrameHeaders.ParseSetCookie("sid=abc=1; Domain=.github.com; Path=/x; Max-Age=60; Secure; HttpOnly; SameSite=None", new Uri("https://github.com/login"), now);
        Assert.NotNull(c);
        Assert.Equal("sid", c.Name);
        Assert.Equal("abc=1", c.Value);
        Assert.Equal(".github.com", c.Domain);
        Assert.Equal("/x", c.Path);
        Assert.Equal(now.AddSeconds(60), c.Expires);
        Assert.True(c.Secure);
        Assert.True(c.HttpOnly);
        Assert.Equal("None", c.SameSite);
    }

    [Fact]
    public void ParseSetCookie_defaults_to_the_request_host_and_root_path()
    {
        var c = FrameHeaders.ParseSetCookie("a=1; Expires=Wed, 09 Jun 2027 10:18:14 GMT", new Uri("https://example.com/p/q"), DateTimeOffset.UnixEpoch);
        Assert.Equal("example.com", c!.Domain);
        Assert.Equal("/", c.Path);
        Assert.Equal(new DateTimeOffset(2027, 6, 9, 10, 18, 14, TimeSpan.Zero), c.Expires);
        Assert.False(c.Secure);
        Assert.Null(FrameHeaders.ParseSetCookie("novalue", new Uri("https://example.com"), DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public void Folders_and_storage_are_bridge_methods_and_documented()
    {
        foreach (var m in new[] { "pickFolder", "folders", "listFiles", "forgetFolder", "storageGet", "storageSet", "storageRemove", "storageKeys" })
            Assert.Contains(m, Bridge.Methods);
        foreach (var s in new[] { "crew.pickFolder()", "crew.folders()", "crew.listFiles(", "crew.forgetFolder(", "crew.storage.get(", "crew.storage.set(", "crew.storage.remove(", "crew.storage.keys()" })
            Assert.Contains(s, WidgetPrompt.Reference());
        Assert.Contains("storage: Object.freeze(", Bridge.Script);
    }

    [Fact]
    public void Files_are_bridge_methods_and_documented()
    {
        foreach (var m in new[] { "filesList", "filesGet", "filesSave", "filesRemove", "filesDownload", "filesOpen", "filesReveal", "filesExport" })
            Assert.Contains(m, Bridge.Methods);
        foreach (var s in new[] { "crew.files.save(", "crew.files.get(", "crew.files.list(", "crew.files.remove(", "crew.files.download(", "crew.files.open(", "crew.files.reveal(", "crew.files.export(" })
            Assert.Contains(s, WidgetPrompt.Reference());
        Assert.Contains("files: Object.freeze(", Bridge.Script);
    }

    [Fact]
    public void Comment_and_attachment_are_bridge_methods_and_documented()
    {
        Assert.Contains("comment", Bridge.Methods);
        Assert.Contains("attachment", Bridge.Methods);
        Assert.Contains("crew.comment(", WidgetPrompt.Reference());
        Assert.Contains("crew.attachment(", WidgetPrompt.Reference());
    }

    [Fact]
    public void WidgetComment_reads_files_and_mentions()
    {
        var options = JsonDocument.Parse("""
            {"files":[{"name":"log.txt","type":"text/plain","data":"aGk="},{"name":"x.bin","data":""}],
             "mentions":[{"accountId":"acc-9","displayName":"Nora Vale"},{"accountId":"","displayName":"skip"}]}
            """).RootElement;
        var (files, mentions) = WidgetComment.Read(options);
        Assert.Equal(2, files.Count);
        Assert.Equal("log.txt", files[0].FileName);
        Assert.Equal("text/plain", files[0].ContentType);
        Assert.Equal("hi"u8.ToArray(), files[0].Data);
        Assert.Equal("application/octet-stream", files[1].ContentType);
        Assert.Equal([new Crew.Core.Settings.TeamMember("acc-9", "Nora Vale")], mentions);
        Assert.Empty(WidgetComment.Read(default).Files);
    }

    [Theory]
    [InlineData("""{"files":[{"name":"a.png","data":"not base64!"}]}""")]
    [InlineData("""{"files":[{"data":"aGk="}]}""")]
    public void WidgetComment_rejects_a_bad_file(string json)
    {
        Assert.Throws<ArgumentException>(() => WidgetComment.Read(JsonDocument.Parse(json).RootElement));
    }

    [Fact]
    public void WidgetComment_DataUrl()
    {
        Assert.Equal("data:image/png;base64,aGk=", WidgetComment.DataUrl("hi"u8.ToArray(), "image/png"));
        Assert.Equal("data:application/octet-stream;base64,", WidgetComment.DataUrl([], null));
    }

    [Fact]
    public void Microsoft_is_a_bridge_method_named_for_its_service_and_documented()
    {
        // Named for the account it goes through, as crew.jira is: crew.microsoft, not "graph".
        Assert.Contains("microsoft", Bridge.Methods);
        Assert.DoesNotContain("graph", Bridge.Methods);
        Assert.Contains("microsoft: (method, path, body, options) => call('microsoft'", Bridge.Script);
        Assert.Contains("crew.microsoft(method, path, body?, {scope?})", WidgetPrompt.Reference());
        Assert.Contains("crew.shareFile(name, text, userIds)", WidgetPrompt.Reference());
    }

    [Fact]
    public void JiraProjects_and_reportBug_are_bridge_methods_and_documented()
    {
        Assert.Contains("jiraProjects", Bridge.Methods);
        Assert.Contains("reportBug", Bridge.Methods);
        Assert.Contains("crew.jiraProjects()", WidgetPrompt.Reference());
        Assert.Contains("crew.reportBug({project, summary, description, labels?, files?})", WidgetPrompt.Reference());
    }

    [Fact]
    public void WidgetBugReport_reads_a_bug_as_written()
    {
        var report = JsonDocument.Parse("""
            {"project":"conn","summary":"Upload fails","description":"Steps:\r\n- open\n\n```json\n{\"a\": 1}\n```\n",
             "labels":["connect", " from-widget ", "", "connect"],
             "files":[{"name":"log.txt","type":"text/plain","data":"aGk="}]}
            """).RootElement;
        var (draft, files) = WidgetBugReport.Read(report, ["PROJ", "CONN"]);
        Assert.Equal("CONN", draft.ProjectKey);
        Assert.Equal("bug", draft.Type);
        Assert.Null(draft.Assignee);
        Assert.Null(draft.DraftedBy);
        Assert.Equal("Upload fails", draft.Summary);
        Assert.Equal("Steps:\n- open\n\n```json\n{\"a\": 1}\n```", draft.Description);
        Assert.Equal(["connect", "from-widget"], draft.Labels!);
        Assert.Equal("log.txt", Assert.Single(files).FileName);
    }

    [Fact]
    public void WidgetBugReport_without_labels_or_files()
    {
        var (draft, files) = WidgetBugReport.Read(JsonDocument.Parse("""{"project":"PROJ","summary":"x","labels":null}""").RootElement, ["PROJ"]);
        Assert.Null(draft.Labels);
        Assert.Equal("", draft.Description);
        Assert.Empty(files);
    }

    [Fact]
    public void WidgetBugReport_clips_a_long_summary_to_what_Jira_gets()
    {
        var summary = string.Join(' ', Enumerable.Repeat("word", 60));
        var (draft, _) = WidgetBugReport.Read(JsonDocument.Parse($$"""{"project":"PROJ","summary":"{{summary}}"}""").RootElement, ["PROJ"]);
        Assert.True(draft.Summary.Length <= Crew.Core.Issues.QuickIssueService.CreateMax);
    }

    [Theory]
    [InlineData("""{"project":"OTHER","summary":"x"}""", "OTHER isn't one of Crew's Jira projects: PROJ")]
    [InlineData("""{"summary":"x"}""", "needs a project")]
    [InlineData("""{"project":"PROJ","summary":"  "}""", "needs a summary")]
    [InlineData("""{"project":"PROJ","summary":"x","labels":["two words"]}""", "has a space")]
    [InlineData("""{"project":"PROJ","summary":"x","labels":"one"}""", "array of strings")]
    [InlineData("""{"project":"PROJ","summary":"x","files":[{"name":"a.png","data":"not base64!"}]}""", "isn't base64")]
    [InlineData("""[]""", "reportBug takes")]
    public void WidgetBugReport_rejects_a_bad_report(string json, string error)
    {
        var ex = Assert.Throws<ArgumentException>(() => WidgetBugReport.Read(JsonDocument.Parse(json).RootElement, ["PROJ"]));
        Assert.Contains(error, ex.Message);
    }

    [Fact]
    public void Script_only_runs_in_the_top_frame()
    {
        Assert.Contains("window !== window.top", Bridge.Script);
    }

    [Fact]
    public void FrameHeaders_drop_a_csp_that_only_had_frame_ancestors()
    {
        Assert.Empty(FrameHeaders.Strip([("content-security-policy", "frame-ancestors 'self'")]));
    }

    [Fact]
    public void TabButtons_the_older_call_still_reads_tab_buttons()
    {
        var list = WidgetButtons.Read(JsonDocument.Parse("""[{"id":"toggle","icon":"\uE768","label":"Play"},{"id":"next","icon":"\uE893"}]""").RootElement, ButtonPlaces.Tab);
        Assert.Equal([new WidgetButton("toggle", "tab", "\uE768", "Play"), new WidgetButton("next", "tab", "\uE893", "next")], list);
        Assert.Empty(WidgetButtons.Read(JsonDocument.Parse("[]").RootElement, ButtonPlaces.Tab));
        Assert.Empty(WidgetButtons.Read(default, ButtonPlaces.Tab));
        Assert.Throws<ArgumentException>(() => WidgetButtons.Read(JsonDocument.Parse("""[{"icon":"x"}]""").RootElement, ButtonPlaces.Tab));
        Assert.Throws<ArgumentException>(() => WidgetButtons.Read(JsonDocument.Parse("""[{"id":"a","icon":"play"}]""").RootElement, ButtonPlaces.Tab));
        Assert.Throws<ArgumentException>(() => WidgetButtons.Read(JsonDocument.Parse("""[{"id":"a","icon":"x"},{"id":"a","icon":"y"}]""").RootElement, ButtonPlaces.Tab));
        Assert.Throws<ArgumentException>(() => WidgetButtons.Read(JsonDocument.Parse("""[{"id":"a","icon":"x"},{"id":"b","icon":"x"},{"id":"c","icon":"x"},{"id":"d","icon":"x"}]""").RootElement, ButtonPlaces.Tab));
        Assert.Contains("tabButtons", Bridge.Methods);
        Assert.Contains("buttons", Bridge.Methods);
        Assert.Contains("crew.buttons(", WidgetPrompt.Reference());
    }
}
