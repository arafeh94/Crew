using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Crew.Core.Browser;
using Crew.Core.Git;

namespace Crew.Core.Tests;

/// <summary>Crew's browser beyond the log: routes (Fetch), emulation, the page scripts' answers, tabs and Ask Claude's text.</summary>
public sealed class BrowserToolsTests
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Theory]
    [InlineData("*/api/*", "http://localhost:3000/api/users", true)]
    [InlineData("*/api/*", "http://localhost:3000/app.js", false)]
    [InlineData("/api/users", "http://localhost:3000/api/users?page=2", true)] // no wildcard: contains
    [InlineData("http://x/a?c", "http://x/abc", true)] // ? is one character
    [InlineData("*.png", "http://x/a.png", true)]
    [InlineData("*.png", "http://x/a.png.js", false)]
    public void A_route_pattern_matches_addresses_as_Fetch_does(string pattern, string url, bool matches) =>
        Assert.Equal(matches, BrowserRoutes.Matches(pattern, url));

    [Fact]
    public void Routes_block_mock_or_add_headers_and_the_newest_wins()
    {
        var routes = new BrowserRoutes();
        Assert.NotNull(routes.Add("*/api/*", false, null, null, null).Error); // nothing to do
        Assert.NotNull(routes.Add("*", false, 99, null, null).Error);
        var (block, _) = routes.Add("*.png", true, null, null, null);
        var (mock, _) = routes.Add("/api/users", false, 201, """{"users":[]}""", J("""{"x-mock":"1"}"""));
        var (auth, _) = routes.Add("*/api/admin*", false, null, null, J("""{"Authorization":"Bearer t"}"""));
        Assert.Equal(["r1", "r2", "r3"], new[] { block!.Id, mock!.Id, auth!.Id });
        Assert.Equal("""{"patterns":[{"urlPattern":"*.png","requestStage":"Request"},{"urlPattern":"*/api/users*","requestStage":"Request"},{"urlPattern":"*/api/admin*","requestStage":"Request"}]}""", routes.EnableParams());

        var (method, args, by) = routes.Answer("""{"requestId":"7","request":{"url":"http://h/logo.png","headers":{}}}""");
        Assert.Equal(("Fetch.failRequest", "r1"), (method, by!.Id));
        Assert.Contains("BlockedByClient", args);

        (method, args, by) = routes.Answer("""{"requestId":"8","request":{"url":"http://h/api/users","headers":{}}}""");
        Assert.Equal("Fetch.fulfillRequest", method);
        var f = JsonNode.Parse(args)!;
        Assert.Equal(201, f["responseCode"]!.GetValue<int>());
        Assert.Equal("""{"users":[]}""", Encoding.UTF8.GetString(Convert.FromBase64String(f["body"]!.GetValue<string>())));
        var headers = f["responseHeaders"]!.AsArray().ToDictionary(h => h!["name"]!.GetValue<string>(), h => h!["value"]!.GetValue<string>());
        Assert.Equal("application/json", headers["content-type"]);
        Assert.Equal("1", headers["x-mock"]);
        Assert.Equal("*", headers["access-control-allow-origin"]);

        (method, args, _) = routes.Answer("""{"requestId":"9","request":{"url":"http://h/api/admin/x","headers":{"Accept":"*/*"}}}""");
        Assert.Equal("Fetch.continueRequest", method);
        var sent = JsonNode.Parse(args)!["headers"]!.AsArray().Select(h => h!["name"] + "=" + h["value"]).ToList();
        Assert.Equal(["Accept=*/*", "Authorization=Bearer t"], sent);

        (method, args, by) = routes.Answer("""{"requestId":"10","request":{"url":"http://h/other","headers":{}}}""");
        Assert.Equal(("Fetch.continueRequest", """{"requestId":"10"}""", null), (method, args, by));

        // The newest matching route wins.
        routes.Add("*", true, null, null, null);
        Assert.Equal("Fetch.failRequest", routes.Answer("""{"requestId":"11","request":{"url":"http://h/api/users"}}""").Method);
        Assert.Contains("r2: */api/users* → answered 201", routes.Text());
        Assert.Contains("(1 hit)", routes.Text());
        Assert.Equal(1, routes.Remove("r4"));
        Assert.Equal(3, routes.Remove(null));
        Assert.Equal(0, routes.Count);
    }

    [Fact]
    public void Emulating_a_device_sets_its_screen_touch_and_user_agent_and_reset_drops_all()
    {
        var emu = new BrowserEmulation();
        var (calls, error) = emu.Apply(J("""{"device":"iphone","color_scheme":"dark","timezone":"Asia/Tokyo","network":"slow-3g","cpu":4}"""));
        Assert.Null(error);
        var methods = calls.Select(c => c.Method).ToList();
        Assert.Equal(["Emulation.setDeviceMetricsOverride", "Emulation.setTouchEmulationEnabled", "Emulation.setUserAgentOverride",
            "Emulation.setEmulatedMedia", "Emulation.setTimezoneOverride", "Network.emulateNetworkConditions", "Emulation.setCPUThrottlingRate"], methods);
        Assert.Equal("""{"width":390,"height":844,"deviceScaleFactor":3,"mobile":true}""", calls[0].Params);
        Assert.Contains("iPhone", calls[2].Params);
        Assert.Equal("""{"media":"","features":[{"name":"prefers-color-scheme","value":"dark"}]}""", calls[3].Params);
        Assert.Contains("\"latency\":2000", calls[5].Params);
        Assert.Contains("screen 390×844 @3x mobile", emu.Text());

        // A later emulate keeps what's set: the media call still has dark mode.
        (calls, _) = emu.Apply(J("""{"reduced_motion":"reduce","width":500}"""));
        Assert.Equal("""{"width":500,"height":844,"deviceScaleFactor":3,"mobile":true}""", calls[0].Params);
        Assert.Contains("prefers-color-scheme", calls[1].Params);
        Assert.Contains("prefers-reduced-motion", calls[1].Params);

        Assert.NotNull(emu.Apply(J("""{"device":"nokia"}""")).Error);
        Assert.NotNull(emu.Apply(J("""{"geolocation":{"latitude":200,"longitude":0}}""")).Error);
        Assert.NotNull(emu.Apply(J("""{"network":"dialup"}""")).Error);
        Assert.NotNull(emu.Apply(J("""{"nothing":1}""")).Error);
        (calls, _) = emu.Apply(J("""{"geolocation":{"latitude":48.85,"longitude":2.35}}"""));
        Assert.Equal("""{"latitude":48.85,"longitude":2.35,"accuracy":50}""", calls[0].Params);
        Assert.NotNull(emu.Geolocation);

        Assert.False(emu.Cleared);
        emu.Apply(J("""{"color_scheme":"none"}"""));
        Assert.True(emu.Cleared); // the page keeps a media query it read until it reloads
        (calls, _) = emu.Apply(J("""{"reset":true}"""));
        Assert.Contains(calls, c => c.Method == "Emulation.clearDeviceMetricsOverride");
        Assert.False(emu.Any);
        Assert.StartsWith("Nothing emulated", emu.Text());
    }

    [Fact]
    public void Offline_and_a_custom_network_are_in_bytes_a_second()
    {
        var emu = new BrowserEmulation();
        Assert.Contains("\"offline\":true", emu.Apply(J("""{"network":"offline"}""")).Calls[0].Params);
        Assert.Contains("\"downloadThroughput\":125000", emu.Apply(J("""{"network":{"latency":100,"download":1000}}""")).Calls[0].Params);
        Assert.Contains("\"offline\":false", emu.Apply(J("""{"network":"none"}""")).Calls[0].Params);
        Assert.Null(emu.Network);
    }

    [Fact]
    public void Requests_keep_their_headers_body_timing_and_redirects()
    {
        var log = new BrowserLog();
        log.Take("Network.requestWillBeSent", """{"requestId":"5","type":"Fetch","timestamp":100.0,"request":{"method":"POST","url":"http://h/api/login","headers":{"Content-Type":"application/json"},"postData":"{\"user\":\"ann\"}","hasPostData":true}}""");
        log.Take("Network.responseReceived", """{"requestId":"5","response":{"status":401,"statusText":"Unauthorized","mimeType":"application/json","headers":{"WWW-Authenticate":"Bearer"},"remoteIPAddress":"127.0.0.1","remotePort":3000}}""");
        log.Take("Network.loadingFinished", """{"requestId":"5","timestamp":100.25,"encodedDataLength":2048}""");
        // A redirect: the first hop ends with 302, the second is the request now.
        log.Take("Network.requestWillBeSent", """{"requestId":"6","type":"Document","timestamp":101,"request":{"method":"GET","url":"http://h/old"}}""");
        log.Take("Network.requestWillBeSent", """{"requestId":"6","type":"Document","timestamp":101.1,"request":{"method":"GET","url":"http://h/new"},"redirectResponse":{"status":302,"headers":{"Location":"/new"}}}""");

        var login = log.Request("5")!;
        Assert.Equal((401, 250, 2048L), (login.Status, login.Ms, login.Size));
        var text = BrowserLog.RequestText(login, "{\n  \"error\": \"bad\"\n}");
        Assert.Contains("401 Unauthorized · Fetch · 250 ms · 2 KB · 127.0.0.1:3000", text);
        Assert.Contains("  Content-Type: application/json", text);
        Assert.Contains("Request body:\n{\"user\":\"ann\"}", text.Replace("\r", ""));
        Assert.Contains("  WWW-Authenticate: Bearer", text);
        Assert.Contains("Response body:", text);

        var list = log.NetworkText();
        Assert.Contains("[5] POST 401 Fetch http://h/api/login  application/json · 250 ms · 2 KB", list);
        Assert.Contains("[6] GET 302 Document http://h/old  → /new", list);
        Assert.Contains("[6] GET pending Document http://h/new", list);
        Assert.Equal("[5] POST 401 Fetch http://h/api/login  application/json · 250 ms · 2 KB", log.NetworkText(filter: "login"));
        Assert.Equal(1, log.InFlight(DateTimeOffset.Now)); // /new
        Assert.False(log.Idle(DateTimeOffset.Now, TimeSpan.FromMilliseconds(500)));
    }

    [Fact]
    public void A_response_body_reads_as_text_or_as_its_size()
    {
        Assert.Equal("{\n  \"a\": 1\n}", BrowserLog.BodyText("""{"body":"{\"a\":1}","base64Encoded":false}""", "application/json").Replace("\r", ""));
        Assert.Equal("hi", BrowserLog.BodyText($$"""{"body":"{{Convert.ToBase64String("hi"u8.ToArray())}}","base64Encoded":true}""", "text/plain"));
        Assert.Equal("(binary, 3 B, image/png)", BrowserLog.BodyText($$"""{"body":"{{Convert.ToBase64String(new byte[] { 1, 2, 3 })}}","base64Encoded":true}""", "image/png"));
        Assert.EndsWith("… (cut: 30 characters)", BrowserLog.BodyText($$"""{"body":"{{new string('x', 30)}}"}""", "text/plain", max: 10));
    }

    [Fact]
    public void An_uncaught_error_keeps_its_stack_and_the_console_filters()
    {
        var log = new BrowserLog();
        log.Take("Runtime.exceptionThrown", """
            {"exceptionDetails":{"text":"Uncaught","url":"http://h/main.js","lineNumber":3,"columnNumber":4,
             "exception":{"description":"TypeError: x is undefined\n    at render (http://h/main.js:4:5)\n    at main (http://h/main.js:9:1)"}}}
            """);
        log.Take("Runtime.consoleAPICalled", """{"type":"error","args":[{"type":"string","value":"boom"}],"stackTrace":{"callFrames":[{"functionName":"save","url":"http://h/a.js","lineNumber":1,"columnNumber":2}]}}""");
        log.Take("Runtime.consoleAPICalled", """{"type":"log","args":[{"type":"string","value":"hello"}]}""");
        var e = log.Console()[0];
        Assert.Equal("Uncaught TypeError: x is undefined", e.Text);
        Assert.Equal("at render (http://h/main.js:4:5)\nat main (http://h/main.js:9:1)", e.Stack);
        Assert.Equal("at save (http://h/a.js:2:3)", log.Console()[1].Stack);
        var errors = log.ConsoleText(filter: "error");
        Assert.Contains("    at render (http://h/main.js:4:5)", errors);
        Assert.DoesNotContain("hello", errors);
        Assert.StartsWith("No console line has", log.ConsoleText(filter: "nothing"));
    }

    [Fact]
    public void Page_scripts_carry_their_arguments_as_JSON()
    {
        Assert.Contains("\"#size\"", BrowserScripts.Select("#size", "L"));
        Assert.Contains("\"L \\u0022large\\u0022\"", BrowserScripts.Select("#size", "L \"large\""));
        Assert.Contains("[\"color\",\"display\"]", BrowserScripts.Inspect("e3", ["color", "display"]));
        Assert.Contains("\"font-size\"", BrowserScripts.Inspect("e3"));
        Assert.Contains("sessionStorage", BrowserScripts.Storage(true, null));
        Assert.Contains("const key = \"token\";", BrowserScripts.Storage(false, "token"));
        Assert.Contains("const v = null;", BrowserScripts.SetStorage(false, "token", null));
        Assert.Contains("\"a\\u0027b\"", BrowserScripts.Find("a'b"));
        Assert.Contains("const find = (t) =>", BrowserScripts.FileInput("input[type=file]"));
    }

    [Fact]
    public void The_scripts_answers_read_for_the_agent()
    {
        var inspect = BrowserScripts.InspectText("""
            {"tag":"button","attributes":{"id":"save","class":"btn"},"path":"form#f > button#save.btn","box":{"x":10,"y":20,"width":80,"height":30},
             "visible":true,"inView":true,"covered":"div.overlay","focused":false,"disabled":true,"children":0,"text":"Save","html":"<button id=\"save\">Save</button>",
             "htmlCut":false,"styles":{"display":"block","color":"rgb(0, 0, 0)"}}
            """);
        Assert.Contains("<button> at 10,20 size 80×30 · visible, covered by div.overlay, disabled", inspect);
        Assert.Contains("Attributes: id=\"save\" class=\"btn\"", inspect);
        Assert.Contains("Styles: display: block; color: rgb(0, 0, 0)", inspect);
        Assert.Equal("Nothing matches x.", BrowserScripts.InspectText("""{"error":"Nothing matches x."}"""));

        Assert.Equal("http://h's localStorage, 1 key:\n- token = abc", BrowserScripts.StorageText("""{"origin":"http://h","count":1,"items":{"token":"abc"}}""", false));
        Assert.Equal("http://h's sessionStorage is empty.", BrowserScripts.StorageText("""{"origin":"http://h","count":0,"items":{}}""", true));
        Assert.Equal("http://h's localStorage has no k.", BrowserScripts.StorageText("""{"origin":"http://h","key":"k","value":null}""", false));

        var perf = BrowserScripts.PerformanceText("""
            {"nav":{"ttfb":12.4,"domReady":200,"load":350.6,"transfer":4096,"type":"navigate"},"fcp":180,"lcp":420,"cls":0.02,"longTasks":{"count":1,"ms":75},
             "resources":{"count":2,"bytes":3072,"slowest":[{"url":"http://h/a.js","ms":120,"type":"script"}]},"heap":{"used":1048576,"total":2097152},"nodes":321}
            """, """{"metrics":[{"name":"ScriptDuration","value":0.5},{"name":"LayoutCount","value":7}]}""");
        Assert.Contains("first byte 12 ms, DOM ready 200 ms, load 351 ms, document 4 KB", perf);
        Assert.Contains("first contentful 180 ms, largest contentful 420 ms; layout shift 0.02", perf);
        Assert.Contains("  120 ms script http://h/a.js", perf);
        Assert.Contains("JS heap: 1 MB used of 2 MB", perf);
        Assert.Contains("script 500 ms, layout — (7 layouts)", perf);
    }

    [Fact]
    public void Tabs_downloads_and_the_ask_read_plainly()
    {
        var tabs = BrowserText.Tabs([
            new BrowserTabInfo("t1", "http://localhost:5173/", "Shop", true, "Git files · shop", Project: @"C:\code\shop", Errors: 2),
            new BrowserTabInfo("t2", "https://pay.example/checkout", "", false, "Browser tab", Opener: "t1", Dialog: "confirm \"Pay?\""),
        ]);
        Assert.Contains("* t1 http://localhost:5173/ · Shop  (Git files · shop, project shop, 2 errors)", tabs);
        Assert.Contains("- t2 https://pay.example/checkout  (Browser tab, opened by t1, dialog open: confirm \"Pay?\")", tabs);
        Assert.StartsWith("No tabs open", BrowserText.Tabs([]));

        Assert.Equal("- completed C:\\Users\\a\\Downloads\\r.pdf (2 KB) from http://h/r.pdf in t1",
            BrowserText.Downloads([new BrowserDownload(@"C:\Users\a\Downloads\r.pdf", "http://h/r.pdf", "completed", 2048, 2048, DateTimeOffset.Now, "t1")]));
        Assert.Equal("confirm \"Delete it?\"", new BrowserDialog("confirm", "Delete it?", null, DateTimeOffset.Now).Describe());
        Assert.Equal("prompt \"Name?\" (default \"Ann\")", new BrowserDialog("prompt", "Name?", "Ann", DateTimeOffset.Now).Describe());

        var log = new BrowserLog();
        log.Take("Runtime.exceptionThrown", """{"exceptionDetails":{"text":"Uncaught","exception":{"description":"Error: boom"}}}""");
        log.Take("Network.requestWillBeSent", """{"requestId":"9","type":"Fetch","request":{"method":"GET","url":"http://h/api"}}""");
        log.Take("Network.responseReceived", """{"requestId":"9","response":{"status":500}}""");
        var ask = BrowserText.Ask("t3", "http://h/", "Home", log.Console(), log.Requests());
        Assert.Contains("tab t3: http://h/ (\"Home\")", ask);
        Assert.Contains("- Uncaught Error: boom", ask);
        Assert.Contains("- GET http://h/api → 500 [9]", ask);
        Assert.Contains("browser tool (tab t3)", ask);
    }

    [Fact]
    public void Actions_say_whether_they_show_or_only_read()
    {
        Assert.True(new BrowserCall("click").Shows);
        Assert.False(new BrowserCall("console").Shows);
        Assert.True(new BrowserCall("tabs").Reads);
        Assert.False(new BrowserCall("eval").Reads);
        foreach (var a in BrowserCall.Actions.Split(", ")) Assert.Matches("^[a-z_]+$", a);
    }

    [Fact]
    public void Ask_Claude_in_Auto_is_pointed_at_the_browser_and_the_projects_pages()
    {
        var state = new GitState("shop", "main", false, [], [], Browser: [new BrowserTabInfo("t4", "http://localhost:5173/", "Shop", false, "Git files · shop", Errors: 3)]);
        var auto = GitAssist.Prompt(state, [], "fix the cart", DateTimeOffset.Now, reads: true, changes: true);
        Assert.Contains(GitAgent.BrowserGuide.Trim(), auto);
        Assert.Contains("- t4: http://localhost:5173/ (3 console or network errors)", auto);
        var readOnly = GitAssist.Prompt(state, [], "why?", DateTimeOffset.Now, reads: true, changes: false);
        Assert.DoesNotContain(GitAgent.BrowserGuide.Trim(), readOnly);
        // Whose setup it is, in every mode: their own local apps' accounts and tokens are theirs to read.
        Assert.Contains(GitAgent.OwnSetupGuide.Trim(), auto);
        Assert.Contains(GitAgent.OwnSetupGuide.Trim(), readOnly);
        // The browser skill comes with the project's open pages, in Auto; read only is told to switch.
        Assert.Contains(GitAgent.BrowserSkill.Trim(), auto);
        Assert.Contains("never in Downloads", auto); // what it makes stays in the repository
        Assert.Contains("never downloaded through the page", GitAgent.BrowserSkill);
        Assert.DoesNotContain(GitAgent.BrowserSkill.Trim(), readOnly);
        Assert.Contains("switch to Auto", readOnly);
        Assert.DoesNotContain(GitAgent.BrowserSkill.Trim(), GitAssist.Prompt(state with { Browser = null }, [], "fix", DateTimeOffset.Now, reads: true, changes: true));
    }
}
