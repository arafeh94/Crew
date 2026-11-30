using System.Collections.Specialized;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Api;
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
            Issue(Sara) with { Key = "PROJ-1", Updated = T0.AddDays(-5), StatusCategoryChanged = T0.AddDays(-5) },
            Issue(Sara) with { Key = "PROJ-2", Summary = "Second", Updated = T0.AddHours(-1) },
        ]);
    }

    public void Dispose() { _host.State.Dispose(); _keepAlive.Dispose(); }

    private async Task<(int Status, JsonElement Body)> Call(string method, string path, string query = "")
    {
        var q = System.Web.HttpUtility.ParseQueryString(query);
        var r = await _api.HandleAsync(method, path, q, CancellationToken.None);
        var json = JsonSerializer.Serialize(r.Body, ApiServer.Json);
        return (r.Status, JsonDocument.Parse(json).RootElement.Clone());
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
    public async Task Brief_404UntilGenerated_ThenPost()
    {
        Assert.Equal(404, (await Call("GET", "/api/brief")).Status);
        var (status, body) = await Call("POST", "/api/brief");
        Assert.Equal(200, status);
        Assert.Equal("All good", body.GetProperty("headline").GetString());
        Assert.Equal("opencode", body.GetProperty("provider").GetString());
        Assert.Equal("All good", (await Call("GET", "/api/brief")).Body.GetProperty("headline").GetString());
    }

    [Fact]
    public async Task Brief_Unavailable_Is503()
    {
        _host.BriefFails = true;
        var (status, body) = await Call("POST", "/api/brief");
        Assert.Equal(503, status);
        Assert.Equal("Brief unavailable: quota", body.GetProperty("error").GetString());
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

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private sealed class FakeHost(StateStore state) : ICrewApiHost
    {
        public CrewSettings Settings { get; } = TestSettings();
        public StateStore State { get; } = state;
        public PollResult? Last { get; private set; }
        public bool Configured { get; set; } = true;
        public bool IsConfigured => Configured;
        public bool BriefFails { get; set; }

        public (TeamBrief Brief, string Provider, string Model, DateTimeOffset At)? LastBrief()
        {
            if (State.LoadBrief() is not { } b) return null;
            return (JsonSerializer.Deserialize<TeamBrief>(b.Json, BriefService.Json)!, b.Provider, b.Model, b.At);
        }

        public Task<PollResult?> RefreshAsync(CancellationToken ct)
        {
            Last = new PollResult(true, null, false, [], [], false, State.LoadBoard(), T0);
            return Task.FromResult<PollResult?>(Last);
        }

        public Task<BriefOutcome> GenerateBriefAsync(CancellationToken ct)
        {
            if (BriefFails) return Task.FromResult(new BriefOutcome(null, null, null, "Brief unavailable: quota"));
            var brief = new TeamBrief("All good", [new MemberBrief("Sara", "PROJ-1", "No changes", null)], []);
            State.SaveBrief(JsonSerializer.Serialize(brief, BriefService.Json), "opencode", "m-free", T0);
            return Task.FromResult(new BriefOutcome(brief, "opencode", "m-free", null));
        }
    }
}
