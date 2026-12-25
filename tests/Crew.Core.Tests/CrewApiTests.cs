using System.Collections.Specialized;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Api;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Polling;
using Crew.Core.Settings;
using Crew.Core.State;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using static Crew.Core.Tests.ChangeDetectorTests;

namespace Crew.Core.Tests;

public sealed class CrewApiTests : IDisposable
{
    private readonly SqliteConnection _keepAlive;
    private readonly FakeHost _host;
    private readonly CrewApi _api;

    public CrewApiTests()
    {
        var cs = $"Data Source=api-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        _keepAlive = new SqliteConnection(cs);
        _keepAlive.Open();
        _host = new FakeHost(new StateStore(cs));
        _api = new CrewApi(_host, new FakeTimeProvider(T0));
        _host.State.SaveBoard([
            Issue(Sara) with { Key = "PROJ-1", Updated = T0.AddDays(-5), StatusCategoryChanged = T0.AddDays(-5), Due = DateOnly.FromDateTime(T0.LocalDateTime).AddDays(-5) }, // stale: 5 days past due
            Issue(Sara) with { Key = "PROJ-2", Summary = "Second", Updated = T0.AddHours(-1) },
        ]);
    }

    public void Dispose() { _host.State.Dispose(); _keepAlive.Dispose(); }

    private async Task<(int Status, JsonElement Body)> Call(string method, string path, string query = "", string? body = null)
    {
        var q = System.Web.HttpUtility.ParseQueryString(query);
        var r = await _api.HandleAsync(method, path, q, CancellationToken.None, body);
        var json = JsonSerializer.Serialize(r.Body, ApiServer.Json);
        return (r.Status, JsonDocument.Parse(json).RootElement.Clone());
    }

    [Fact]
    public async Task Scroll_test_runs_the_apps_scroll_and_is_absent_without_one()
    {
        var was = CrewApi.ScrollTest;
        try
        {
            CrewApi.ScrollTest = null;
            Assert.Equal(404, (await Call("POST", "/api/test/scroll", body: "{\"kind\":\"jump\"}")).Status);
            string? got = null;
            CrewApi.ScrollTest = b => { got = b; return "jump scroll of Files starting"; };
            var (status, body) = await Call("POST", "/api/test/scroll", body: "{\"kind\":\"jump\"}");
            Assert.Equal(200, status);
            Assert.Equal("jump scroll of Files starting", body.GetProperty("started").GetString());
            Assert.Equal("{\"kind\":\"jump\"}", got);
        }
        finally { CrewApi.ScrollTest = was; }
    }

    [Fact]
    public async Task Board_ListsEveryMember_WithTasks()
    {
        var (status, body) = await Call("GET", "/api/board");
        Assert.Equal(200, status);
        Assert.Equal(2, body.GetArrayLength());
        var sara = body[0];
        Assert.Equal("Sara", sara.GetProperty("name").GetString());
        var tasks = sara.GetProperty("tasks");
        Assert.Equal(2, tasks.GetArrayLength());
        var stale = tasks.EnumerateArray().Single(t => t.GetProperty("key").GetString() == "PROJ-1");
        Assert.True(stale.GetProperty("stale").GetBoolean());
        Assert.Equal("5d", stale.GetProperty("inStatus").GetString());
        Assert.Equal("https://example.atlassian.net/browse/PROJ-1", stale.GetProperty("url").GetString());
        Assert.Equal(0, body[1].GetProperty("tasks").GetArrayLength()); // Fred: nothing in progress
    }

    [Fact]
    public async Task Board_FilterByNameOrAccountId()
    {
        Assert.Equal(1, (await Call("GET", "/api/board", "member=fred")).Body.GetArrayLength());
        Assert.Equal("Sara", (await Call("GET", "/api/board", "member=a1")).Body[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task InProgress_IsFlatList()
    {
        var (_, body) = await Call("GET", "/api/in-progress");
        Assert.Equal(2, body.GetArrayLength());
        Assert.Equal("a1", body[0].GetProperty("accountId").GetString());
        Assert.NotNull(body[0].GetProperty("task").GetProperty("key").GetString());
    }

    [Fact]
    public async Task Events_UseToastText_AndFilters()
    {
        _host.State.AddEvents([
            new CrewEvent("h1", "PROJ-1", "Fix login", EventKind.Started, new JiraUser("a1", "Sara"), new JiraUser("a1", "Sara"), "To Do", "In Progress", T0.AddHours(-2), false),
            new CrewEvent("h2", "PROJ-3", "Other", EventKind.Assigned, new JiraUser("a2", "Fred"), new JiraUser("zz", "Boss"), null, null, T0.AddHours(-1), false),
        ]);
        var (status, all) = await Call("GET", "/api/events");
        Assert.Equal(200, status);
        Assert.Equal(2, all.GetArrayLength());
        Assert.Equal("PROJ-3 assigned to Fred", all[0].GetProperty("title").GetString()); // newest first
        Assert.Equal("assigned", all[0].GetProperty("kind").GetString());

        var (_, sara) = await Call("GET", "/api/events", "member=Sara");
        Assert.Equal("Sara started PROJ-1", Assert.Single(sara.EnumerateArray()).GetProperty("title").GetString());

        var (_, recent) = await Call("GET", "/api/events", "since=" + Uri.EscapeDataString(T0.AddMinutes(-90).ToString("O")));
        Assert.Equal(1, recent.GetArrayLength());

        Assert.Equal(1, (await Call("GET", "/api/events", "limit=1")).Body.GetArrayLength());
        Assert.Equal(400, (await Call("GET", "/api/events", "limit=abc")).Status);
        Assert.Equal(400, (await Call("GET", "/api/events", "since=yesterday-ish")).Status);
    }

    [Fact]
    public async Task Actions_404UntilGenerated_ThenPost()
    {
        Assert.Equal(404, (await Call("GET", "/api/actions")).Status);
        var (status, body) = await Call("POST", "/api/actions");
        Assert.Equal(200, status);
        Assert.Equal("All good", body.GetProperty("headline").GetString());
        Assert.Equal("opencode", body.GetProperty("provider").GetString());
        var card = body.GetProperty("cards")[0];
        Assert.Equal("Ask Sara what is left", card.GetProperty("action").GetString());
        Assert.Equal("https://example.atlassian.net/browse/PROJ-1", card.GetProperty("url").GetString());
        Assert.Equal("All good", (await Call("GET", "/api/actions")).Body.GetProperty("headline").GetString());
    }

    [Fact]
    public async Task Comments_PostToIssue_ReportsMentions()
    {
        var (status, body) = await Call("POST", "/api/issues/PROJ-24/comments", body: """{"text":"@Sara what is left?"}""");
        Assert.Equal(201, status);
        Assert.Equal("PROJ-24", body.GetProperty("issueKey").GetString());
        Assert.Equal("a1", body.GetProperty("mentioned")[0].GetProperty("accountId").GetString());
        Assert.Equal(("PROJ-24", "@Sara what is left?"), _host.Comments[0]);
        Assert.Equal(400, (await Call("POST", "/api/issues/PROJ-24/comments", body: "{}")).Status);
        Assert.Equal(405, (await Call("GET", "/api/issues/PROJ-24/comments")).Status);
    }

    [Fact]
    public async Task Open_TakesThisSitesLinksOnly()
    {
        var (status, body) = await Call("POST", "/api/open", body: """{"url":"https://example.atlassian.net/browse/PROJ-24"}""");
        Assert.Equal(200, status);
        Assert.Equal("PROJ-24", body.GetProperty("issueKey").GetString());
        Assert.Equal(200, (await Call("POST", "/api/open", body: """{"key":"proj-7"}""")).Status);
        Assert.Equal(["PROJ-24", "PROJ-7"], _host.Opened);
        Assert.Equal(404, (await Call("POST", "/api/open", body: """{"url":"https://other.atlassian.net/browse/PROJ-24"}""")).Status);
        Assert.Equal(400, (await Call("POST", "/api/open", body: "{}")).Status);
        Assert.Equal(405, (await Call("GET", "/api/open")).Status);
    }

    [Fact]
    public async Task Actions_ShowTaken_AfterCommentOrDone()
    {
        await Call("POST", "/api/actions");
        Assert.Equal(JsonValueKind.Null, (await Call("GET", "/api/actions")).Body.GetProperty("cards")[0].GetProperty("taken").ValueKind);

        await Call("POST", "/api/issues/proj-1/comments", body: """{"text":"@Sara what is left?"}""");
        var taken = (await Call("GET", "/api/actions")).Body.GetProperty("cards")[0].GetProperty("taken");
        Assert.Equal("comment", taken.GetProperty("kind").GetString());
        Assert.Equal("https://x/c", taken.GetProperty("url").GetString());

        var (status, done) = await Call("POST", "/api/actions/done", body: """{"issueKey":"PROJ-1","note":"talked in person"}""");
        Assert.Equal(200, status);
        Assert.Equal("PROJ-1", done.GetProperty("target").GetString());
        Assert.Equal("done", (await Call("GET", "/api/actions")).Body.GetProperty("cards")[0].GetProperty("taken").GetProperty("kind").GetString());
        Assert.Equal(400, (await Call("POST", "/api/actions/done", body: "{}")).Status);
    }

    [Fact]
    public async Task Unassigned_ThenAssignByHandle()
    {
        var (s1, list) = await Call("GET", "/api/unassigned");
        Assert.Equal(200, s1);
        Assert.Equal("PROJ-50", list[0].GetProperty("key").GetString());

        var (s2, body) = await Call("POST", "/api/issues/proj-50/assign", body: """{"assignee":"@fred"}""");
        Assert.Equal(200, s2);
        Assert.Equal("Fred", body.GetProperty("assignee").GetProperty("name").GetString());
        Assert.Equal(("PROJ-50", "a2"), _host.Assigned[0]);
        Assert.Equal("assigned", _host.State.LastAction("person:Fred", T0.AddDays(-1))!.Kind);

        Assert.Equal(400, (await Call("POST", "/api/issues/PROJ-50/assign", body: """{"assignee":"@ghost"}""")).Status);
        Assert.Equal(400, (await Call("POST", "/api/issues/PROJ-50/assign", body: "{}")).Status);
    }

    [Fact]
    public async Task Transition_And_Insight()
    {
        var (s1, moved) = await Call("POST", "/api/issues/proj-24/transition", body: """{"transition":"Done"}""");
        Assert.Equal(200, s1);
        Assert.Equal("Done", moved.GetProperty("status").GetString());
        Assert.Equal(400, (await Call("POST", "/api/issues/PROJ-24/transition", body: """{"transition":"Nowhere"}""")).Status);
        Assert.Equal(400, (await Call("POST", "/api/issues/PROJ-24/transition", body: "{}")).Status);

        var (s2, ins) = await Call("GET", "/api/issues/PROJ-24/insight");
        Assert.Equal(200, s2);
        Assert.Equal(("critical", "transition", "Done"), (ins.GetProperty("health").GetString(), ins.GetProperty("actions")[0].GetProperty("type").GetString(), ins.GetProperty("actions")[0].GetProperty("status").GetString()));
        Assert.Equal(200, (await Call("POST", "/api/issues/PROJ-24/unassign")).Status);
    }

    [Fact]
    public async Task Mentions_SuggestTypesAndPeople()
    {
        var (status, body) = await Call("GET", "/api/mentions", "q=@");
        Assert.Equal(200, status);
        Assert.Equal("@bug", body[0].GetProperty("handle").GetString());
        Assert.Equal("type", body[0].GetProperty("kind").GetString());
        Assert.Equal("@sara", (await Call("GET", "/api/mentions", "q=sar")).Body[0].GetProperty("handle").GetString());
    }

    [Fact]
    public async Task Issues_DraftThenCreateFromText_OrFromFields()
    {
        var (ds, draft) = await Call("POST", "/api/issues/draft", body: """{"text":"@bug @fred \"save button broken\""}""");
        Assert.Equal(200, ds);
        Assert.Equal(("bug", "Fred", "Save button broken"), (draft.GetProperty("type").GetString(), draft.GetProperty("assignee").GetProperty("name").GetString(), draft.GetProperty("summary").GetString()));
        Assert.Empty(_host.Created);

        var (cs, created) = await Call("POST", "/api/issues", body: """{"text":"@bug @fred \"save button broken\""}""");
        Assert.Equal(201, cs);
        Assert.Equal("PROJ-2000", created.GetProperty("key").GetString());

        var (fs, _) = await Call("POST", "/api/issues", body: """{"type":"task","assignee":"@sara","summary":"Write docs","description":"Docs for the API"}""");
        Assert.Equal(201, fs);
        Assert.Equal(("task", "a1", "Write docs"), (_host.Created[1].Type, _host.Created[1].Assignee!.AccountId, _host.Created[1].Summary));
        Assert.Null(_host.Created[1].Parent);

        var (ps, withParent) = await Call("POST", "/api/issues", body: """{"type":"task","summary":"Date column","parent":"proj-12"}""");
        Assert.Equal(201, ps);
        Assert.Equal("PROJ-12", _host.Created[2].Parent);
        Assert.Equal("PROJ-12", withParent.GetProperty("draft").GetProperty("parent").GetString());

        Assert.Equal(400, (await Call("POST", "/api/issues", body: "not json")).Status);
        Assert.Equal(400, (await Call("POST", "/api/issues", body: """{"text":"@bug @nobody \"x\""}""")).Status);
        Assert.Equal(400, (await Call("POST", "/api/issues", body: """{"type":"epic","summary":"x"}""")).Status);
    }

    [Fact]
    public async Task Brief_Unavailable_Is503()
    {
        _host.BriefFails = true;
        var (status, body) = await Call("POST", "/api/actions");
        Assert.Equal(503, status);
        Assert.Equal("Actions unavailable: quota", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Refresh_ReturnsPollSummary()
    {
        var (status, body) = await Call("POST", "/api/refresh");
        Assert.Equal(200, status);
        Assert.True(body.GetProperty("ok").GetBoolean());
        _host.Configured = false;
        Assert.Equal(409, (await Call("POST", "/api/refresh")).Status);
    }

    [Fact]
    public async Task Health_Team_AndRouting()
    {
        var (_, health) = await Call("GET", "/api/health");
        Assert.Equal("starting", health.GetProperty("status").GetString());
        Assert.Equal(2, health.GetProperty("teamSize").GetInt32());
        Assert.Equal(2, (await Call("GET", "/api/team")).Body.GetArrayLength());
        Assert.Equal(404, (await Call("GET", "/api/nope")).Status);
        Assert.Equal(405, (await Call("DELETE", "/api/board")).Status);
        Assert.Equal(405, (await Call("POST", "/api/board")).Status);
        Assert.Equal(200, (await Call("GET", "/API/Board/")).Status); // case and trailing slash tolerant
    }

    [Fact]
    public async Task Server_ServesJsonOverLoopback()
    {
        var port = FreePort();
        await using var server = ApiServer.Start(_api, port);
        using var http = new HttpClient();
        var resp = await http.GetAsync($"http://127.0.0.1:{port}/api/board");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.StartsWith("application/json", resp.Content.Headers.ContentType!.ToString());
        var body = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(2, body.GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"http://localhost:{port}/nope")).StatusCode);
    }

    private static readonly string[] McpTools =
    [
        "open_issue", "open_diff", "open_tab", "get_file_skill", "browser", "current_tab",
        "search_issues", "get_issue", "get_changelog", "get_workflow", "get_transitions", "get_editable_fields",
        "create_issue", "update_issue", "add_comment", "attach_files", "edit_comment", "delete_comment", "transition", "assign", "delete_issue",
        "team", "board", "activity", "projects",
        "list_prs", "merge_pr", "database_schema", "terminal_output", "project_run",
    ];

    [Fact]
    public void Mcp_OffersItsTools()
    {
        Assert.Equal(McpTools, new CrewMcp(_host, _api).ToolNames);
    }

    [Fact]
    public async Task Ask_Crew_runs_the_tools_from_inside_and_reads_with_the_reading_ones_only()
    {
        var mcp = new CrewMcp(_host, _api);
        Assert.Contains("[reads] team(", mcp.ToolLines());
        Assert.DoesNotContain("[reads] delete_issue(", mcp.ToolLines());
        Assert.InRange(mcp.ToolLines().Length, 1000, 7000); // it is in every question's prompt
        Assert.NotEmpty(await mcp.RunToolAsync("team", "", readOnly: true, default));
        await Assert.ThrowsAnyAsync<Exception>(() => mcp.RunToolAsync("open_issue", "{\"key\":\"A-1\"}", readOnly: true, default));
        Assert.Contains("A-1", await mcp.RunToolAsync("open_issue", "{\"key\":\"A-1\"}", readOnly: false, default));
    }

    [Fact]
    public async Task Mcp_entry_offers_three_tools_that_find_describe_and_call_the_rest()
    {
        var port = FreePort();
        await using var server = ApiServer.Start(_api, port, new CrewMcp(_host, _api), "secret-key");
        using var http = new HttpClient();
        async Task<string> Post(string json, string key = "secret-key")
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/mcp/entry") { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
            req.Headers.Accept.ParseAdd("application/json");
            req.Headers.Accept.ParseAdd("text/event-stream");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
            using var resp = await http.SendAsync(req);
            return resp.StatusCode == HttpStatusCode.OK ? await resp.Content.ReadAsStringAsync() : resp.StatusCode.ToString();
        }
        Assert.Equal("Unauthorized", await Post("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", "wrong"));

        var hello = await Post("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}""");
        Assert.Contains("crew_find_tools", hello);
        var list = await Post("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        Assert.All(CrewMcp.EntryToolNames, t => Assert.Contains($"\"{t}\"", list));
        Assert.DoesNotContain("\"edit_issue\"", list); // the rest load when asked
        Assert.All(CrewMcp.DirectTools, t => Assert.Contains($"\"{t}\"", list)); // the busy ones are there as they are

        var found = await Post("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"crew_find_tools","arguments":{"query":"browser console"}}}""");
        Assert.Contains("browser(action", found); // with its arguments: no describe needed
        var all = await Post("""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"crew_find_tools","arguments":{}}}""");
        Assert.All(McpTools, t => Assert.Contains(t + "(", all));

        var described = await Post("""{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"crew_describe_tool","arguments":{"name":"open_issue"}}}""");
        Assert.Contains("key", described);
        Assert.Contains("No Crew tool nope", await Post("""{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"crew_describe_tool","arguments":{"name":"nope"}}}"""));

        var called = await Post("""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"crew_call_tool","arguments":{"name":"open_issue","arguments":{"key":"proj-7"}}}}""");
        Assert.Contains("opened PROJ-7", called);
        // Arguments sent as a JSON string are read too; ones that aren't an object say so.
        var texted = await Post("""{"jsonrpc":"2.0","id":12,"method":"tools/call","params":{"name":"crew_call_tool","arguments":{"name":"open_issue","arguments":"{\"key\":\"proj-9\"}"}}}""");
        Assert.Contains("opened PROJ-9", texted);
        Assert.Contains("must be an object", await Post("""{"jsonrpc":"2.0","id":13,"method":"tools/call","params":{"name":"crew_call_tool","arguments":{"name":"open_issue","arguments":"proj-9"}}}"""));

        // The database's tables: names first, then the ones asked for.
        var tables = await Post("""{"jsonrpc":"2.0","id":14,"method":"tools/call","params":{"name":"database_schema","arguments":{"project":"shop"}}}""");
        Assert.Contains("2 tables: users, orders", tables);
        Assert.DoesNotContain("user_id", tables);
        Assert.Contains("user_id -> users.id", (await Post("""{"jsonrpc":"2.0","id":15,"method":"tools/call","params":{"name":"database_schema","arguments":{"project":"shop","tables":["orders"]}}}""")).Replace("\\u003E", ">"));
        Assert.Contains("No project nope", await Post("""{"jsonrpc":"2.0","id":16,"method":"tools/call","params":{"name":"database_schema","arguments":{"project":"nope"}}}"""));

        // A screenshot comes back as a picture, no file to read after it.
        var seen = await Post("""{"jsonrpc":"2.0","id":17,"method":"tools/call","params":{"name":"browser","arguments":{"action":"screenshot"}}}""");
        Assert.Contains("\"type\":\"image\"", seen);
        Assert.Contains("\"data\":\"AQID\"", seen);

        // A project's terminal, read through the entry by naming the project: its numbered lines, filtered.
        var log = await Post("""{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{"name":"crew_call_tool","arguments":{"name":"terminal_output","arguments":{"project":"schools_backend","filter":"404"}}}}""");
        Assert.Contains("1 of 3 lines hold", log);
        Assert.Contains("2  GET /v1/models 404", log);
        Assert.Contains("PROJ-7", _host.Opened);

        // A failing tool's own words come back.
        ((Fakes.FakeJira)_host.Jira).RawAnswer = (400, """{"errorMessages":[],"errors":{"customfield_10050":"Specify a valid value for QA"}}""");
        var refused = await Post("""{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"crew_call_tool","arguments":{"name":"get_editable_fields","arguments":{"key":"proj-1"}}}}""");
        Assert.Contains("Specify a valid value for QA", refused);
        ((Fakes.FakeJira)_host.Jira).RawAnswer = (200, "{}");

        // The read-only entry: only the tools that read, and nothing else runs through it.
        async Task<string> Read(string json)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/mcp/entry/read") { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
            req.Headers.Accept.ParseAdd("application/json");
            req.Headers.Accept.ParseAdd("text/event-stream");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "secret-key");
            using var resp = await http.SendAsync(req);
            return await resp.Content.ReadAsStringAsync();
        }
        var reads = await Read("""{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"crew_find_tools","arguments":{}}}""");
        Assert.Contains("get_issue(key", reads);
        Assert.Contains("database_schema(project", reads);
        Assert.DoesNotContain("\"browser\"", await Read("""{"jsonrpc":"2.0","id":18,"method":"tools/list"}"""));
        Assert.DoesNotContain("add_comment(", reads);
        Assert.DoesNotContain("browser(", reads);
        _host.Opened.Clear();
        var refusedWrite = await Read("""{"jsonrpc":"2.0","id":10,"method":"tools/call","params":{"name":"crew_call_tool","arguments":{"name":"open_issue","arguments":{"key":"proj-8"}}}}""");
        Assert.Contains("can only read", refusedWrite);
        Assert.Empty(_host.Opened);
    }

    [Fact]
    public async Task Mcp_NeedsTheKey_ThenListsAndRunsTools()
    {
        var port = FreePort();
        await using var server = ApiServer.Start(_api, port, new CrewMcp(_host, _api), "secret-key");
        using var http = new HttpClient();
        async Task<(HttpStatusCode Status, string Body)> Post(string? key, string json, string? terminal = null)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/mcp") { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
            if (terminal is not null) req.Headers.Add(ApiServer.TerminalHeader, terminal);
            req.Headers.Accept.ParseAdd("application/json");
            req.Headers.Accept.ParseAdd("text/event-stream");
            if (key is not null) req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
            using var resp = await http.SendAsync(req);
            return (resp.StatusCode, await resp.Content.ReadAsStringAsync());
        }
        const string init = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}""";
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(null, init)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post("wrong", init)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Http(http, $"http://127.0.0.1:{port}/api/board")).StatusCode); // /api stays open

        var hello = await Post("secret-key", init);
        Assert.Equal(HttpStatusCode.OK, hello.Status);
        Assert.Contains("Diff viewer", hello.Body); // the instructions travel with the handshake

        var list = await Post("secret-key", """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        Assert.All(McpTools, t => Assert.Contains($"\"{t}\"", list.Body));

        var call = await Post("secret-key", """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"open_issue","arguments":{"key":"proj-7"}}}""");
        Assert.Contains("opened PROJ-7", call.Body);
        Assert.Contains("PROJ-7", _host.Opened);

        await Post("secret-key", """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"open_diff","arguments":{"repo":"web","branch":"uat","base":"app"}}}""");
        Assert.Contains("compare:web:app...uat", _host.Opened);

        // From a Crew terminal (its own config adds the header): the diff goes over that terminal.
        var over = await Post("secret-key", """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"open_diff","arguments":{"issue_key":"proj-9"}}}""", "ab12cd34");
        Assert.Contains("over this terminal", over.Body);
        Assert.Contains("diff:PROJ-9@ab12cd34", _host.Opened);

        // The tab the user has open: an issue tab comes with the issue, read from Jira.
        ((Fakes.FakeJira)_host.Jira).Details["PROJ-1"] = new IssueDetail("PROJ-1", "Login fails", "In Progress", null, "Task", null, null, null, T0, T0, null, "", [], 0);
        _host.Tab = new CrewTab("issue", "PROJ-1 · Login fails", "main", IssueKey: "PROJ-1");
        var tab = await Post("secret-key", """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"current_tab","arguments":{}}}""");
        Assert.Contains("PROJ-1", tab.Body);
        Assert.Contains("In Progress", tab.Body);

        // Settings: named, never read out.
        _host.Tab = new CrewTab("settings", "Settings", "main", Text: "token-like text");
        var settings = await Post("secret-key", """{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"current_tab","arguments":{}}}""");
        Assert.DoesNotContain("token-like text", settings.Body);
        Assert.Contains("shared with agents", settings.Body);

        // A failure carries Jira's own words, not the SDK's "An error occurred invoking".
        ((Fakes.FakeJira)_host.Jira).RawAnswer = (400, """{"errorMessages":[],"errors":{"customfield_10050":"Specify a valid value for QA"}}""");
        var refused = await Post("secret-key", """{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"get_editable_fields","arguments":{"key":"proj-1"}}}""");
        Assert.Contains("Specify a valid value for QA", refused.Body);
        ((Fakes.FakeJira)_host.Jira).RawAnswer = (200, "{}");

        // File skills: from the installed handlers, by file; the list without one; a clear answer for none.
        var skillDir = Directory.CreateTempSubdirectory("crew-skill-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(skillDir, "skill.md"), "# FigCraft\nA ZIP with document.json.");
            _host.InstalledHandlers = [new Crew.Core.Handlers.FileHandler("figcraft", "FigCraft", "", "", skillDir, "viewer", [".figcraft"], [], [],
                Skill: Path.Combine(skillDir, "skill.md"))];
            var skill = await Post("secret-key", """{"jsonrpc":"2.0","id":10,"method":"tools/call","params":{"name":"get_file_skill","arguments":{"file":"designs/des.figcraft"}}}""");
            Assert.Contains("A ZIP with document.json.", skill.Body);
            var kinds = await Post("secret-key", """{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{"name":"get_file_skill","arguments":{}}}""");
            Assert.Contains("FigCraft: .figcraft", kinds.Body);
            var none = await Post("secret-key", """{"jsonrpc":"2.0","id":12,"method":"tools/call","params":{"name":"get_file_skill","arguments":{"file":"a.fig"}}}""");
            Assert.Contains("No installed file handler has a skill for a.fig. Kinds with one: FigCraft", none.Body);
        }
        finally { Directory.Delete(skillDir, true); }

        // The browser: one tool, its action and fields passed on; a screenshot's file named for the agent to read.
        var clicked = await Post("secret-key", """{"jsonrpc":"2.0","id":13,"method":"tools/call","params":{"name":"browser","arguments":{"action":"Click","target":"e12"}}}""");
        Assert.Contains("done click", clicked.Body);
        Assert.Equal(("click", "e12"), (_host.Browsed[^1].Action, _host.Browsed[^1].Target));
        var shot = await Post("secret-key", """{"jsonrpc":"2.0","id":14,"method":"tools/call","params":{"name":"browser","arguments":{"action":"screenshot","full":true}}}""");
        Assert.Contains("Screenshot: C:/shots/1.png", shot.Body);
        Assert.True(_host.Browsed[^1].Full);
        await Post("secret-key", """{"jsonrpc":"2.0","id":15,"method":"tools/call","params":{"name":"browser","arguments":{"action":"network"}}}""");
        Assert.True(_host.Browsed[^1].Full); // every request unless only failures are asked for

        var projects = await Post("secret-key", """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"projects","arguments":{}}}""");
        Assert.Contains("PROJ", projects.Body); // the Jira projects Crew watches (the fake Jira gives the key as the name)
    }

    private static Task<HttpResponseMessage> Http(HttpClient http, string url) => http.GetAsync(url);

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private sealed class FakeHost(StateStore state) : ICrewMcpHost
    {
        public IJiraClient Jira { get; } = new Fakes.FakeJira();
        public Task<string?> OpenDiffAsync(string issueKey, string? terminal, CancellationToken ct) { Opened.Add("diff:" + issueKey + At(terminal)); return Task.FromResult<string?>(null); }
        public Task<string?> OpenPrDiffAsync(string repo, int number, string? terminal, CancellationToken ct) { Opened.Add($"pr:{repo}#{number}" + At(terminal)); return Task.FromResult<string?>(null); }
        public Task<string?> OpenCompareAsync(string repo, string branch, string? baseBranch, string? terminal, CancellationToken ct) { Opened.Add($"compare:{repo}:{baseBranch}...{branch}" + At(terminal)); return Task.FromResult<string?>(null); }
        private static string At(string? terminal) => terminal is null ? "" : "@" + terminal;
        public CrewTab Tab { get; set; } = new("board", "Crew", "main");
        public Task<CrewTab> CurrentTabAsync(CancellationToken ct) => Task.FromResult(Tab);
        public bool OpenTab(string name) => name == "inbox";
        public Task<object> PullRequestsAsync(string? repo, string state, CancellationToken ct) => Task.FromResult<object>(Array.Empty<object>());
        public Task<string> MergePrAsync(string repo, int number, string method, CancellationToken ct) => Task.FromResult("merged");
        public Task<object> ProjectRunAsync(Crew.Core.Projects.ProjectRunCall call, CancellationToken ct) => Task.FromResult<object>("ok");
        public IReadOnlyList<Crew.Core.Terminal.TerminalInfo> Terminals() =>
            [new("ab12", "Run schools_backend", true, null, "schools_backend"), new("cd34", "Run schools_web", true, null, "schools_web")];
        public string? TerminalTail(string id, int chars) => id == "ab12" ? "INFO: started\nGET /v1/models 404\nERROR boom\n" : null;
        public IReadOnlyList<Crew.Core.Handlers.FileHandler> InstalledHandlers { get; set; } = [];
        public List<Crew.Core.Browser.BrowserCall> Browsed { get; } = [];
        public Task<Crew.Core.Browser.BrowserReply> BrowserAsync(Crew.Core.Browser.BrowserCall call, CancellationToken ct)
        {
            Browsed.Add(call);
            return Task.FromResult(new Crew.Core.Browser.BrowserReply("done " + call.Action, call.Action == "screenshot" ? "C:/shots/1.png" : null, call.Action == "screenshot" ? [1, 2, 3] : null));
        }
        public Task<(string? Where, Crew.Core.Sql.SqlSchemaInfo? Schema, string? Error)> DatabaseAsync(string project, string? file, CancellationToken ct) =>
            Task.FromResult<(string?, Crew.Core.Sql.SqlSchemaInfo?, string?)>(project != "shop" ? (null, null, "No project " + project) : ("SQLite, file \"shop.db\"",
                new([new("users", "main", ["id"]), new("orders", "main", ["id", "user_id"])], [new("orders", "user_id", "users", "id")]), null));

        public CrewSettings Settings { get; } = TestSettings();
        public StateStore State { get; } = state;
        public PollResult? Last { get; private set; }
        public bool Configured { get; set; } = true;
        public bool IsConfigured => Configured;
        public bool BriefFails { get; set; }

        public List<IssueDraft> Created { get; } = [];

        public (ActionBrief Brief, string Provider, string Model, DateTimeOffset At)? LastBrief()
        {
            if (State.LoadBrief() is not { } b) return null;
            return (JsonSerializer.Deserialize<ActionBrief>(b.Json, BriefService.Json)!, b.Provider, b.Model, b.At);
        }

        public Task<(IssueDraft? Draft, string? Error)> DraftIssueAsync(string text, CancellationToken ct)
        {
            var (cmd, error) = QuickIssueParser.Parse(text, Settings.Team);
            if (cmd is null) return Task.FromResult<(IssueDraft?, string?)>((null, error));
            return Task.FromResult<(IssueDraft?, string?)>((new IssueDraft("PROJ", cmd.Type, cmd.Assignee, QuickIssueService.Fallback(cmd.Text), cmd.Text, cmd.Text, null), null));
        }

        public List<(string Key, string Text)> Comments { get; } = [];

        public void MarkActionDone(string target, string note) => State.RecordAction(target, "done", note, null, T0);
        public void ClearAiCache() => State.ClearAiCache();

        public List<(string Key, string AccountId)> Assigned { get; } = [];
        public List<(string Key, string Transition)> Moved { get; } = [];

        public Task UnassignAsync(string issueKey, CancellationToken ct) => Task.CompletedTask;

        public Task<Transition> TransitionAsync(string issueKey, string transitionOrStatus, CancellationToken ct)
        {
            if (!transitionOrStatus.Equals("done", StringComparison.OrdinalIgnoreCase)) throw new JiraException(400, "can't move there");
            Moved.Add((issueKey.ToUpperInvariant(), transitionOrStatus));
            return Task.FromResult(new Transition("31", "Done", "Done", "done"));
        }

        public Task<(IssueContext Context, IssueInsight Insight)> InsightAsync(string issueKey, CancellationToken ct, bool force = false)
        {
            var ctx = new IssueContext(new IssueDetail(issueKey.ToUpperInvariant(), "S", "In Progress", null, "Task", null, null, null, T0, T0, null, "", [], 0), [], [new Transition("31", "Done", "Done", "done")]);
            var ins = new IssueInsight("Stalled.", "critical", [new SuggestedAction("transition", "Close as done", "Finished", null, ctx.Transitions[0], null)], "p/m", null);
            return Task.FromResult((ctx, ins));
        }

        public Task<IReadOnlyList<JiraIssue>> UnassignedAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<JiraIssue>>([Issue(null) with { Key = "PROJ-50", Summary = "Free task", Status = "To Do" }]);

        public Task AssignAsync(string issueKey, TeamMember member, CancellationToken ct)
        {
            Assigned.Add((issueKey.ToUpperInvariant(), member.AccountId));
            State.RecordAction(Crew.Core.State.ActionTaken.TargetOf(null, member.DisplayName), "assigned", issueKey.ToUpperInvariant(), "u", T0);
            return Task.CompletedTask;
        }

        public List<string> Opened { get; } = [];
        public void OpenIssue(string issueKey) => Opened.Add(issueKey);

        public Task<PostedComment> PostCommentAsync(string issueKey, string text, CancellationToken ct)
        {
            Comments.Add((issueKey.ToUpperInvariant(), text));
            State.RecordAction(issueKey, "comment", text, "https://x/c", T0);
            return Task.FromResult(new PostedComment(issueKey.ToUpperInvariant(), "9", "u"));
        }

        public Task<CreatedIssue> CreateIssueAsync(IssueDraft draft, CancellationToken ct)
        {
            Created.Add(draft);
            return Task.FromResult(new CreatedIssue($"PROJ-{2000 + Created.Count - 1}", "u"));
        }

        public Task<PollResult?> RefreshAsync(CancellationToken ct)
        {
            Last = new PollResult(true, null, false, [], [], false, State.LoadBoard(), T0);
            return Task.FromResult<PollResult?>(Last);
        }

        public Task<BriefOutcome> GenerateBriefAsync(CancellationToken ct, bool force = false)
        {
            if (BriefFails) return Task.FromResult(new BriefOutcome(null, null, null, "Actions unavailable: quota"));
            var brief = new ActionBrief("All good", [new ActionCard("PROJ-1", "Sara", "Stale", "Ask Sara what is left", "@Sara what is left?", "high")]);
            State.SaveBrief(JsonSerializer.Serialize(brief, BriefService.Json), "opencode", "m-free", T0);
            return Task.FromResult(new BriefOutcome(brief, "opencode", "m-free", null));
        }
    }
}
