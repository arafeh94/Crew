using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Crew.Core.Ai;

namespace Crew.Core.Tests;

/// <summary>An ask's text while it is written, over the real MCP client: a small server answers the way Relay does.</summary>
public class RelayStreamTests
{
    [Fact]
    public async Task An_ask_that_wants_its_text_gets_it_before_the_answer()
    {
        using var relay = new StreamingRelay();
        await using var client = new RelayClient(relay.Address, "key");
        var seen = new List<string>();
        var answer = await client.AskAsync(new AskRequest("hi", null, "claude", null, "readonly", null, OnText: s =>
        {
            lock (seen) seen.Add(s);
            if (s == "Which → repos") relay.Heard.TrySetResult();
        }), CancellationToken.None);

        Assert.Null(answer.Error);
        Assert.Equal("Which → repos?", answer.Answer);
        Assert.True(relay.Streamed);
        lock (seen)
        {
            Assert.NotEmpty(seen);
            Assert.Equal("Which → repos", seen[^1]); // the pieces came out of order
            Assert.All(seen, s => Assert.StartsWith(s, "Which → repos"));
        }
    }

    [Fact]
    public async Task An_ask_that_does_not_want_it_is_sent_as_before()
    {
        using var relay = new StreamingRelay();
        await using var client = new RelayClient(relay.Address, "key");
        var answer = await client.AskAsync(new AskRequest("hi", null, "claude", null, "readonly", null), CancellationToken.None);
        Assert.Equal("Which → repos?", answer.Answer);
        Assert.False(relay.Streamed);
    }

    [Fact]
    public async Task An_ask_without_tools_runs_in_the_folder_that_turns_them_off()
    {
        var folder = Path.Combine(Path.GetTempPath(), "crew-no-tools-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var relay = new StreamingRelay();
            await using var client = new RelayClient(relay.Address, "key") { NoToolsFolder = folder };
            var ask = new AskRequest("hi", null, "claude", null, "readonly", null);

            await client.AskAsync(ask, CancellationToken.None);
            Assert.Null(relay.Cwd); // with tools: as always
            Assert.False(Directory.Exists(folder));

            await client.AskAsync(ask with { Tools = false }, CancellationToken.None);
            Assert.Equal(folder, relay.Cwd);
            using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, ".claude", "settings.json")));
            var denied = settings.RootElement.GetProperty("permissions").GetProperty("deny").EnumerateArray().Select(d => d.GetString()).ToList();
            Assert.Contains("Bash", denied);
            Assert.Contains("mcp__crew", denied);
            Assert.Contains("mcp__crew_read", denied); // the read-only modes' own server, ~0.8k tokens a call
            Assert.DoesNotContain("*", denied); // would also block the tool a schema is answered with
            Assert.DoesNotContain("StructuredOutput", denied);

            await client.AskAsync(ask with { Tools = false, Cwd = "C:/repo" }, CancellationToken.None);
            Assert.Equal("C:/repo", relay.Cwd); // its own folder wins
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task Crews_tools_go_with_the_requests_that_ask_for_them_and_no_other()
    {
        using var relay = new StreamingRelay { TakesServers = true };
        var old = 0;
        await using var client = new RelayClient(relay.Address, "key") { Tools = () => new OwnTools(4792, "secret"), ToolsIgnored = () => old++ };
        var ask = new AskRequest("hi", null, "claude", null, "readonly", null);

        await client.AskAsync(ask with { OwnTools = true }, CancellationToken.None);
        var servers = relay.Args.GetProperty("mcp_servers");
        Assert.Equal(["crew", "crew_read"], servers.EnumerateObject().Select(s => s.Name));
        Assert.Equal("http://127.0.0.1:4792/mcp/entry/read", servers.GetProperty("crew_read").GetProperty("url").GetString());
        Assert.Equal(["readonly"], servers.GetProperty("crew_read").GetProperty("modes").EnumerateArray().Select(m => m.GetString()!));
        Assert.DoesNotContain("readonly", servers.GetProperty("crew").GetProperty("modes").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal(3, servers.GetProperty("crew_read").GetProperty("allow").GetArrayLength());
        Assert.Equal(["crew_find_tools", "crew_describe_tool", "terminal_output", "database_schema", "search_issues", "get_issue"],
            servers.GetProperty("crew").GetProperty("allow").EnumerateArray().Select(t => t.GetString()!)); // not crew_call_tool: it can delete issues
        Assert.Equal("Bearer secret", servers.GetProperty("crew").GetProperty("headers").GetProperty("Authorization").GetString());
        Assert.Equal("mcp_servers", relay.Args.GetProperty("optional")[0].GetString()); // a provider that can't still answers

        await client.RunTaskAsync(new RelayTaskRequest("do it", "C:/repo", null, "claude", null, "auto") { OwnTools = true }, CancellationToken.None);
        Assert.True(relay.Args.TryGetProperty("mcp_servers", out _));

        await client.AskAsync(ask, CancellationToken.None);
        Assert.False(relay.Args.TryGetProperty("mcp_servers", out _));
        await client.RunTaskAsync(new RelayTaskRequest("build it", "C:/widget", null, "claude", null), CancellationToken.None);
        Assert.False(relay.Args.TryGetProperty("mcp_servers", out _));

        await client.AskAsync(ask with { Tools = false }, CancellationToken.None); // from the prompt alone: none at all
        Assert.Equal(0, relay.Args.GetProperty("tools").GetArrayLength());
        Assert.Equal("tools", relay.Args.GetProperty("optional")[0].GetString());
        Assert.False(relay.Args.TryGetProperty("mcp_servers", out _));
        Assert.Equal(0, old);
        Assert.DoesNotContain("secret", new OwnTools(4792, "secret").ToString());
    }

    [Fact]
    public async Task A_Relay_that_does_not_know_them_answers_and_is_reported()
    {
        using var relay = new StreamingRelay();
        var old = 0;
        await using var client = new RelayClient(relay.Address, "key") { Tools = () => new OwnTools(4792, "secret"), ToolsIgnored = () => old++ };
        var ask = new AskRequest("hi", null, "claude", null, "auto", null);

        await client.AskAsync(ask, CancellationToken.None);
        Assert.Equal(0, old); // it brought none
        Assert.Equal("Which → repos?", (await client.AskAsync(ask with { OwnTools = true }, CancellationToken.None)).Answer);
        Assert.Equal(1, old);
    }

    [Fact]
    public async Task With_Crews_api_off_there_is_nothing_to_bring()
    {
        using var relay = new StreamingRelay();
        var old = 0;
        await using var client = new RelayClient(relay.Address, "key") { Tools = () => null, ToolsIgnored = () => old++ };
        await client.AskAsync(new AskRequest("hi", null, "claude", null, "auto", null) { OwnTools = true }, CancellationToken.None);
        Assert.False(relay.Args.TryGetProperty("mcp_servers", out _));
        Assert.Equal(0, old);
    }

    [Fact]
    public async Task An_ask_with_no_limit_ends_when_Relay_goes_away()
    {
        using var relay = new StreamingRelay { Hangs = true };
        await using var client = new RelayClient(relay.Address, "key");
        var asked = client.AskAsync(new AskRequest("q", null, "claude", "opus", "auto", null, OnText: _ => { }, TimeLimit: RelayClient.NoLimit), CancellationToken.None);
        await relay.Asked.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await Task.Delay(300);
        Assert.False(asked.IsCompleted);
        relay.Dispose();
        var r = await asked.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.NotNull(r.Error);
        Assert.NotEqual(RelayClient.TooSlow, r.Error);
    }

    [Fact]
    public async Task An_old_connection_closes_only_after_its_calls()
    {
        using var relay = new StreamingRelay { Hangs = true };
        var client = new RelayClient(relay.Address, "key");
        using var stop = new CancellationTokenSource();
        var asked = client.AskAsync(new AskRequest("q", null, "claude", "opus", "auto", null, OnText: _ => { }, TimeLimit: RelayClient.NoLimit), stop.Token);
        await relay.Asked.Task.WaitAsync(TimeSpan.FromSeconds(20));
        var closing = client.CloseWhenIdleAsync(TimeSpan.FromMilliseconds(50));
        await Task.Delay(400);
        Assert.False(closing.IsCompleted);
        Assert.False(asked.IsCompleted);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
        await closing.WaitAsync(TimeSpan.FromSeconds(20));
    }

    private static AskRequest Lasting(Action<RelayEvent>? heard = null) =>
        new("q", null, "claude", "opus", "auto", null, TimeLimit: RelayClient.NoLimit, OnEvent: heard ?? (_ => { })) { Lasts = true };

    [Fact]
    public async Task An_ask_that_lasts_is_picked_up_when_the_connection_is_lost()
    {
        using var relay = new StreamingRelay { Breaks = true };
        await using var client = new RelayClient(relay.Address, "key");
        var heard = new System.Collections.Concurrent.ConcurrentQueue<RelayEvent>();
        var answer = await client.AskAsync(Lasting(e => { heard.Enqueue(e); if (e.Job is not null) relay.Heard.TrySetResult(); }), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Null(answer.Error);
        Assert.Equal("Which → repos?", answer.Answer);
        Assert.Contains(heard, e => e.Again);
        Assert.Equal("ask", relay.Calls.First());
        Assert.Equal("follow " + heard.First(e => e.Job is not null).Job, relay.Calls.Last());
        Assert.Single(relay.Calls, c => c == "ask");
    }

    [Fact]
    public async Task Stopping_an_ask_that_lasts_ends_it_in_Relay()
    {
        using var relay = new StreamingRelay { Hangs = true };
        await using var client = new RelayClient(relay.Address, "key");
        using var stop = new CancellationTokenSource();
        var asked = client.AskAsync(Lasting(), stop.Token);
        await relay.Asked.Task.WaitAsync(TimeSpan.FromSeconds(20));
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
        for (var i = 0; i < 100 && !relay.Calls.Any(c => c.StartsWith("cancel ask-", StringComparison.Ordinal)); i++) await Task.Delay(50);
        Assert.Contains(relay.Calls, c => c.StartsWith("cancel ask-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_stop_while_Relay_is_away_is_told_when_it_is_back()
    {
        var file = Path.Combine(Directory.CreateTempSubdirectory("crew-stops").FullName, "stops.txt");
        Uri address;
        using (var gone = new StreamingRelay { Hangs = true })
        {
            address = gone.Address;
            await using var client = new RelayClient(address, "key") { StopsFile = file };
            using var stop = new CancellationTokenSource();
            var known = new TaskCompletionSource();
            var asked = client.AskAsync(Lasting(e => { if (e.Job is not null) known.TrySetResult(); }), stop.Token);
            await known.Task.WaitAsync(TimeSpan.FromSeconds(20));
            gone.Dispose();
            await Task.Delay(1500);
            Assert.False(asked.IsCompleted); // it waits for Relay
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
            for (var i = 0; i < 100 && !File.Exists(file); i++) await Task.Delay(50);
        } // Crew closes too
        var id = Assert.Single(File.ReadAllLines(file));
        using var back = new StreamingRelay(address);
        await using var next = new RelayClient(address, "key") { StopsFile = file };
        next.ResumeStops();
        for (var i = 0; i < 200 && File.ReadAllText(file).Length > 0; i++) await Task.Delay(50);
        Assert.Contains("cancel " + id, back.Calls);
        Assert.Empty(File.ReadAllText(file));
    }

    [Theory]
    [InlineData("No conversation found with session ID: 1", true)]
    [InlineData("relay restarted and the agent is gone; continue_task resumes it if it has a session", false)]
    public void Only_a_question_that_was_never_asked_is_asked_again(string error, bool again) =>
        Assert.Equal(again, RelayClient.SessionGone(new AskResult(null, null, "claude", "opus", error, 5, 0, 0)));

    [Fact]
    public async Task One_asked_before_Crew_closed_is_followed_not_asked_again()
    {
        using var relay = new StreamingRelay();
        await using var client = new RelayClient(relay.Address, "key");
        var answer = await client.AskAsync(Lasting() with { Lasts = false, Follow = "ask-1" }, CancellationToken.None);
        Assert.Equal("Which → repos?", answer.Answer);
        Assert.Equal(["follow ask-1"], relay.Calls);
    }

    private sealed class StreamingRelay : IDisposable
    {
        private readonly HttpListener _http = new();
        public Uri Address { get; }
        /// <summary>The ask came with stream = true.</summary>
        public bool Streamed { get; private set; }
        /// <summary>The folder the last ask named.</summary>
        public string? Cwd { get; private set; }
        /// <summary>What the last ask or task sent along.</summary>
        public JsonElement Args { get; private set; }
        /// <summary>It takes a request's own servers, and says so in its result.</summary>
        public bool TakesServers { get; init; }

        /// <summary>An ask starts and never ends.</summary>
        public bool Hangs { get; init; }
        /// <summary>The connection of an ask is cut once its id is out.</summary>
        public bool Breaks { get; init; }
        /// <summary>The tools called, with the job or task they name.</summary>
        public System.Collections.Concurrent.ConcurrentQueue<string> Calls { get; } = new();
        public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public StreamingRelay(Uri? at = null)
        {
            var port = at?.Port ?? 0;
            if (port == 0)
            {
                var probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
            }
            Address = new Uri($"http://127.0.0.1:{port}/mcp");
            _http.Prefixes.Add($"http://127.0.0.1:{port}/");
            _http.Start();
            _ = Task.Run(async () =>
            {
                while (_http.IsListening)
                {
                    HttpListenerContext ctx;
                    try { ctx = await _http.GetContextAsync(); } catch { return; }
                    _ = Task.Run(() => HandleAsync(ctx));
                }
            });
        }

        private async Task HandleAsync(HttpListenerContext ctx)
        {
            try
            {
                if (ctx.Request.HttpMethod != "POST") { ctx.Response.StatusCode = 405; ctx.Response.Close(); return; }
                using var doc = await JsonDocument.ParseAsync(ctx.Request.InputStream);
                var r = doc.RootElement;
                if (!r.TryGetProperty("id", out var id)) { ctx.Response.StatusCode = 202; ctx.Response.Close(); return; }
                var p = r.TryGetProperty("params", out var ps) ? ps : default;
                switch (r.GetProperty("method").GetString())
                {
                    case "initialize":
                        await SendAsync(ctx, new { jsonrpc = "2.0", id, result = new { protocolVersion = p.GetProperty("protocolVersion").GetString(), capabilities = new { tools = new { } }, serverInfo = new { name = "relay", version = "1" } } });
                        break;
                    case "tools/call":
                        var (tool, about) = (p.GetProperty("name").GetString()!, p.GetProperty("arguments"));
                        Calls.Enqueue(tool switch { "follow" => "follow " + about.GetProperty("job").GetString(), "cancel" => "cancel " + about.GetProperty("task_id").GetString(), _ => tool });
                        if (Breaks && tool == "ask")
                        {
                            var at = p.GetProperty("_meta").GetProperty("progressToken");
                            await SendAsync(ctx, false, [new { jsonrpc = "2.0", method = "notifications/progress", @params = new { progressToken = at, progress = 1.0, message = "\u001d{\"job\": \"ask-" + about.GetProperty("job").GetString() + "\"}" } }]);
                            await Task.WhenAny(Heard.Task, Task.Delay(TimeSpan.FromSeconds(20)));
                            ctx.Response.Abort();
                            return;
                        }
                        if (Hangs && tool == "ask")
                        {
                            if (about.TryGetProperty("job", out var its))
                                await SendAsync(ctx, false, [new { jsonrpc = "2.0", method = "notifications/progress", @params = new { progressToken = p.GetProperty("_meta").GetProperty("progressToken"), progress = 1.0, message = "\u001d{\"job\": \"ask-" + its.GetString() + "\"}" } }]);
                            await SendAsync(ctx, false, [new { jsonrpc = "2.0", method = "notifications/message", @params = new { level = "info", data = "on it" } }]);
                            Asked.TrySetResult();
                            return;
                        }
                        var messages = new List<object>();
                        Args = about.Clone();
                        Cwd = p.GetProperty("arguments").TryGetProperty("cwd", out var cwd) ? cwd.GetString() : null;
                        if (p.GetProperty("arguments").TryGetProperty("stream", out var s) && s.GetBoolean())
                        {
                            Streamed = true;
                            var token = p.GetProperty("_meta").GetProperty("progressToken");
                            // "→" is 3 bytes: positions count bytes, not letters.
                            foreach (var (end, text) in new[] { (6, "Which "), (15, "repos"), (10, "→ ") })
                                messages.Add(new { jsonrpc = "2.0", method = "notifications/progress", @params = new { progressToken = token, progress = (double)end, message = text } });
                        }
                        // The client hands each piece over on its own thread, and drops those left when the answer is in:
                        // on a slow machine the answer waits until the text was heard.
                        if (messages.Count > 0)
                        {
                            await SendAsync(ctx, false, [.. messages]);
                            messages.Clear();
                            await Task.WhenAny(Heard.Task, Task.Delay(TimeSpan.FromSeconds(20)));
                        }
                        var result = new Dictionary<string, object> { ["answer"] = "Which → repos?", ["provider"] = "claude", ["model"] = "opus", ["duration_ms"] = 5, ["task_id"] = "t1" };
                        if (TakesServers) result["mcp_servers"] = Array.Empty<string>(); // it can, this provider can't
                        var body = JsonSerializer.Serialize(result);
                        messages.Add(new { jsonrpc = "2.0", id, result = new { content = new[] { new { type = "text", text = body } } } });
                        await SendAsync(ctx, [.. messages]);
                        break;
                    default:
                        await SendAsync(ctx, new { jsonrpc = "2.0", id, error = new { code = -32601, message = "no such method" } });
                        break;
                }
            }
            catch { try { ctx.Response.Abort(); } catch { } }
        }

        /// <summary>Set by the test once all the text came.</summary>
        public TaskCompletionSource Heard { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private static Task SendAsync(HttpListenerContext ctx, params object[] messages) => SendAsync(ctx, true, messages);

        private static async Task SendAsync(HttpListenerContext ctx, bool last, object[] messages)
        {
            if (ctx.Response.ContentType is null) ctx.Response.ContentType = "text/event-stream";
            foreach (var m in messages)
            {
                await ctx.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes($"event: message\ndata: {JsonSerializer.Serialize(m)}\n\n"));
                await ctx.Response.OutputStream.FlushAsync();
                await Task.Delay(60); // apart, as Relay sends them
            }
            if (last) ctx.Response.Close();
        }

        public void Dispose() => _http.Close();
    }
}
