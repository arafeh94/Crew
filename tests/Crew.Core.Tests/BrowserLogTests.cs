using Crew.Core.Browser;

namespace Crew.Core.Tests;

public sealed class BrowserLogTests
{
    [Fact]
    public void The_console_reads_DevTools_events_values_objects_and_uncaught_errors()
    {
        var log = new BrowserLog();
        log.Take("Runtime.consoleAPICalled", """
            {"type":"log","args":[{"type":"string","value":"user"},{"type":"number","value":42},
             {"type":"object","preview":{"properties":[{"name":"id","type":"number","value":"7"},{"name":"name","type":"string","value":"Ann"}],"overflow":true}}],
             "stackTrace":{"callFrames":[{"url":"http://localhost:5173/src/App.tsx","lineNumber":9}]}}
            """);
        log.Take("Runtime.consoleAPICalled", """{"type":"error","args":[{"type":"object","subtype":"array","preview":{"subtype":"array","properties":[{"name":"0","type":"number","value":"1"}]}}]}""");
        log.Take("Runtime.exceptionThrown", """
            {"exceptionDetails":{"text":"Uncaught","url":"http://localhost:5173/src/main.tsx","lineNumber":3,"columnNumber":4,
             "exception":{"description":"TypeError: Cannot read properties of undefined (reading 'map')"}}}
            """);
        log.Take("Log.entryAdded", """{"entry":{"level":"warning","text":"Mixed content","url":"http://x/","lineNumber":0}}""");
        log.Take("Runtime.consoleAPICalled", "not json");

        var lines = log.Console();
        Assert.Equal(["log", "error", "error", "warn"], lines.Select(l => l.Level));
        Assert.Equal("user 42 {id: 7, name: \"Ann\", …}", lines[0].Text);
        Assert.Equal("http://localhost:5173/src/App.tsx:10", lines[0].Where);
        Assert.Equal("[1]", lines[1].Text);
        Assert.Equal("Uncaught TypeError: Cannot read properties of undefined (reading 'map')", lines[2].Text);
        Assert.Equal("http://localhost:5173/src/main.tsx:4:5", lines[2].Where);
        Assert.Equal(2, log.Errors);
        Assert.Contains("ERROR Uncaught TypeError", log.ConsoleText());
        log.ClearConsole();
        Assert.Equal("The console is empty.", log.ConsoleText());
        Assert.Equal(0, log.Errors);
    }

    [Fact]
    public void Requests_end_with_a_status_or_why_they_failed()
    {
        var log = new BrowserLog();
        log.Take("Network.requestWillBeSent", """{"requestId":"1","type":"Fetch","request":{"method":"GET","url":"http://localhost:3000/api/users"}}""");
        log.Take("Network.responseReceived", """{"requestId":"1","response":{"status":500,"mimeType":"application/json"}}""");
        log.Take("Network.requestWillBeSent", """{"requestId":"2","type":"Script","request":{"method":"GET","url":"http://localhost:3000/app.js"}}""");
        log.Take("Network.responseReceived", """{"requestId":"2","response":{"status":200,"mimeType":"text/javascript"}}""");
        log.Take("Network.loadingFinished", """{"requestId":"2"}""");
        log.Take("Network.requestWillBeSent", """{"requestId":"3","type":"Fetch","request":{"method":"POST","url":"http://api.local/login"}}""");
        log.Take("Network.loadingFailed", """{"requestId":"3","errorText":"net::ERR_CONNECTION_REFUSED"}""");
        log.Take("Network.requestWillBeSent", """{"requestId":"4","type":"Image","request":{"method":"GET","url":"data:image/png;base64,AAAA"}}""");

        Assert.Equal(3, log.Requests().Count); // data: addresses aren't requests
        Assert.Equal(2, log.Errors);
        var problems = log.NetworkText(problems: true);
        Assert.Contains("GET 500 Fetch http://localhost:3000/api/users  application/json", problems);
        Assert.Contains("POST FAILED net::ERR_CONNECTION_REFUSED Fetch http://api.local/login", problems);
        Assert.DoesNotContain("app.js", problems);
        Assert.Contains("GET 200 Script http://localhost:3000/app.js", log.NetworkText());
    }

    [Theory]
    [InlineData("Enter", "Enter", "Enter", 13)]
    [InlineData("esc", "Escape", "Escape", 27)]
    [InlineData("a", "a", "KeyA", 65)]
    [InlineData("7", "7", "Digit7", 55)]
    [InlineData("F5", "F5", "F5", 116)]
    [InlineData("ArrowDown", "ArrowDown", "ArrowDown", 40)]
    public void Keys_have_their_DevTools_names(string name, string key, string code, int vk)
    {
        var k = BrowserScripts.KeyOf(name);
        Assert.Equal((key, code, vk), (k.Key, k.Code, k.VirtualKey));
    }

    [Fact]
    public void A_chord_is_its_modifiers_and_its_key()
    {
        Assert.Equal((10, "A"), BrowserScripts.Chord("Control+Shift+A"));
        Assert.Equal((0, "Enter"), BrowserScripts.Chord("Enter"));
        Assert.Contains("\"e12\"", BrowserScripts.Locate("e12"));
        Assert.Contains("\"text=Sign \\u0022in\\u0022\"", BrowserScripts.Locate("text=Sign \"in\"")); // a JS string, quotes escaped
        Assert.Contains("el.focus()", BrowserScripts.Focus("#email"));
        Assert.Contains("const max = 5000, all = false", BrowserScripts.SnapshotScript(5000));
        Assert.Contains("all = true", BrowserScripts.SnapshotScript(5000, all: true));
    }
}
