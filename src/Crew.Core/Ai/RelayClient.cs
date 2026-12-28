using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Crew.Core.Ai;

/// <summary>Relay over MCP streamable HTTP. Connects lazily and reconnects once on a transport failure.</summary>
public sealed class RelayClient(Uri endpoint, string key) : IRelay, IRelayTasks, IAsyncDisposable
{
    public static readonly Uri DefaultEndpoint = new("http://127.0.0.1:4791/mcp");
    public const string NotRunning = "Relay is not running";

    /// <summary>Free models can be slow on big prompts; the library default (100 s) is too short.</summary>
    public static readonly TimeSpan CallTimeout = TimeSpan.FromMinutes(5);

    /// <summary>
    /// An ask that works (<see cref="AskRequest.TimeLimit"/>: an install, a build, agents) takes as long as it needs: the
    /// user stops it, and Relay ends one that has gone quiet.
    /// </summary>
    public static readonly TimeSpan NoLimit = Timeout.InfiniteTimeSpan;
    public const string TooSlow = "the model took more than 5 minutes; try again or pick a faster model in Settings";
    public const string Interrupted = "the call to Relay was interrupted before the model answered; try again";

    /// <summary>Where asks without tools run (<see cref="NoTools.Folder"/>); null: in Relay's empty folder, as any other.</summary>
    public string? NoToolsFolder { get; init; }

    /// <summary>Crew's own tools as they are reached now, for the requests that bring them; null (or null from it): Crew's API is off.</summary>
    public Func<OwnTools?>? Tools { get; init; }

    /// <summary>Called (from a background thread) when Relay answered without looking at the tools a request brought: it's older than that.</summary>
    public Action? ToolsIgnored { get; init; }

    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private McpClient? _client;

    public Task<IReadOnlyList<RelayProviderModels>> ModelsAsync(CancellationToken ct) => ModelsAsync(false, ct);

    public Task<IReadOnlyList<RelayProviderModels>> RefreshModelsAsync(CancellationToken ct) => ModelsAsync(true, ct);

    private async Task<IReadOnlyList<RelayProviderModels>> ModelsAsync(bool refresh, CancellationToken ct)
    {
        var (text, isError) = await CallAsync("models", refresh ? new() { ["refresh"] = true } : new Dictionary<string, object?>(), ct);
        if (isError) throw new InvalidOperationException(text);
        return ParseModels(text);
    }

    /// <summary>Each provider's sign-in, asked now: "signed_in", "signed_out", "not_applicable" (needs none) or "unknown".</summary>
    public async Task<IReadOnlyDictionary<string, string>> SignInsAsync(CancellationToken ct)
    {
        var (text, isError) = await CallAsync("auth_status", new Dictionary<string, object?>(), ct);
        if (isError) throw new InvalidOperationException(text);
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.EnumerateArray().Where(p => Str(p, "provider") is not null)
            .ToDictionary(p => Str(p, "provider")!, p => p.TryGetProperty("auth", out var a) ? Str(a, "state") ?? "unknown" : "unknown");
    }

    /// <summary>
    /// Relay's decision providers (Jeff): their models are decision functions. Relay's plain `models` call leaves them
    /// out; an older Relay ignores `kind` and answers with untagged (generative) providers, which are dropped here.
    /// </summary>
    public async Task<IReadOnlyList<RelayProviderModels>> DecisionModelsAsync(CancellationToken ct)
    {
        var (text, isError) = await CallAsync("models", new Dictionary<string, object?> { ["kind"] = RelayProviderModels.Decision }, ct);
        if (isError) throw new InvalidOperationException(text);
        return ParseModels(text).Where(p => p.IsDecision).ToList();
    }

    /// <summary>What one model expects (Relay's `describe`): for a Jeff function, its input, context fields and labels.</summary>
    public async Task<JsonElement> DescribeAsync(string provider, string model, CancellationToken ct)
    {
        var (text, isError) = await CallAsync("describe", new Dictionary<string, object?> { ["provider"] = provider, ["model"] = model }, ct);
        return ParseDescribe(text, isError);
    }

    /// <summary>Relay's describe answer: {provider, model, ok, description}. The description, or the reason there is none.</summary>
    public static JsonElement ParseDescribe(string text, bool isError)
    {
        JsonElement? d = null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("description", out var x)) d = x.Clone();
        }
        catch (JsonException) { /* a plain error message */ }
        if (!isError && d is { ValueKind: JsonValueKind.Object } ok) return ok;
        throw new InvalidOperationException(
            d is { ValueKind: JsonValueKind.Object } e && Str(e, "error") is { } why ? why
            : d is { ValueKind: JsonValueKind.String } s ? s.GetString()!
            : text.Contains("describe", StringComparison.OrdinalIgnoreCase) && text.Contains("not found", StringComparison.OrdinalIgnoreCase) ? "this Relay can't describe models yet; update Relay"
            : text);
    }

    /// <summary>
    /// Asks once. A session to carry on that is gone (its CLI cleaned it up) is asked again in a new one, with the
    /// request's whole prompt (<see cref="AskRequest.FreshPrompt"/>).
    /// </summary>
    public async Task<AskResult> AskAsync(AskRequest r, CancellationToken ct)
    {
        var a = await AskLoggedAsync(r, ct);
        return r is { Session: not null, FreshPrompt: { } whole, Follow: null } && SessionGone(a)
            ? await AskLoggedAsync(r with { Session = null, FreshPrompt = null, Prompt = whole }, ct)
            : a;
    }

    /// <summary>The model was never asked, because the session to carry on isn't there ("No conversation found with session ID").</summary>
    public static bool SessionGone(AskResult a) => a is { Error: { } why, TokensIn: 0, TokensOut: 0 }
        && !why.StartsWith("relay restarted", StringComparison.OrdinalIgnoreCase) // it was asked, and may have changed files: not again
        && (why.Contains("conversation found", StringComparison.OrdinalIgnoreCase) || why.Contains("session", StringComparison.OrdinalIgnoreCase)
            || why.Contains("[resume]", StringComparison.Ordinal));

    /// <summary>One ask, recorded in the AI log (<see cref="AiLog.Current"/>) from start to answer.</summary>
    private async Task<AskResult> AskLoggedAsync(AskRequest r, CancellationToken ct)
    {
        var log = AiLog.Current;
        var call = log?.Start("ask", r.Prompt, r.Route, r.Provider, r.Model, r.Mode, r.Attachments?.Count ?? 0, r.Session is not null);
        // What the model does on the way is kept with the call: it's what tells a dear answer from a cheap one.
        var steps = new List<string>();
        if (call is not null && r.OnStep is { } follow)
            r = r with { OnStep = step => { lock (steps) steps.Add(AiLog.ShortStep(step)); follow(step); } };
        List<string> Steps() { lock (steps) return [.. steps]; }
        var sw = Stopwatch.StartNew();
        try
        {
            var a = await AskOnceAsync(r, ct);
            if (call is not null) log!.End(call, AiLog.AnswerOf(a), a.Error, a.Provider, a.Model, a.DurationMs, a.TokensIn, a.TokensOut, a.TokensCached, a.Calls, Steps());
            return a;
        }
        catch (Exception ex)
        {
            if (call is not null) log!.End(call, null, ex is OperationCanceledException ? "Cancelled" : ex.Message, null, null, sw.ElapsedMilliseconds, steps: Steps());
            throw;
        }
    }

    private async Task<AskResult> AskOnceAsync(AskRequest r, CancellationToken ct)
    {
        var args = new Dictionary<string, object?> { ["prompt"] = r.Prompt };
        if (r.Mode is { Length: > 0 } mode) args["mode"] = mode;
        if (r.Route != null) args["route"] = r.Route;
        if (r.Provider != null) args["provider"] = r.Provider;
        if (r.Model != null) args["model"] = r.Model;
        if (r.Schema is { } schema) args["schema"] = schema;
        if (r.Attachments is { Count: > 0 } files) args["attachments"] = files.Select(f => new Dictionary<string, object?> { ["path"] = f }).ToList();
        var cwd = r.Cwd ?? (r.Tools || NoToolsFolder is null ? null : NoTools.Folder(NoToolsFolder));
        if (cwd is not null) args["cwd"] = cwd;
        var brought = Bring(args, r.OwnTools, r.Tools);
        if (r.Session is { Length: > 0 } session) args["session"] = session;
        if (r.SideOf is { Length: > 0 } side) args["btw"] = side;
        if (r.OnText is not null || r.OnStep is not null || r.OnEvent is not null) args["stream"] = true; // else Relay sends nothing before the answer
        if (r.OnEvent is not null) args["events"] = true;
        if (r.Agents is { } agents) args["agents"] = agents; // an older Relay runs it without
        if (r.Team is { Count: > 0 } team)
            args["team"] = team.Select(m =>
            {
                var one = new Dictionary<string, object?> { ["name"] = m.Name, ["role"] = m.Role, ["about"] = m.About, ["mode"] = m.Mode };
                if (m.Provider is not null) one["provider"] = m.Provider;
                if (m.Provider is not null && m.Model is not null) one["model"] = m.Model;
                return one;
            }).ToList();
        if (r.Team is { Count: > 0 } && r.Conversation is { Length: > 0 } thread) args["conversation"] = thread; // an older Relay's agents start over

        if (r is { OwnCopies: true, Team.Count: > 0 }) args["isolate"] = true;
        if (r.Questions) args["questions"] = true;
        var own = r.Lasts ? Guid.NewGuid().ToString("N")[..16] : null;
        if (own is not null) args["job"] = own; // sent twice, it's still one ask

        var limit = r.TimeLimit ?? CallTimeout;
        var sw = Stopwatch.StartNew();
        var job = r.Follow;
        var heard = r.OnEvent;
        if (r.Lasts) heard = e => { if (e.Job is { } id) job = id; r.OnEvent?.Invoke(e); };
        try
        {
            var (text, isError) = await PickUpAsync(() => job is null ? CallAsync("ask", args, ct, r.OnText, r.OnStep, limit, heard)
                : CallAsync("follow", new Dictionary<string, object?> { ["job"] = job, ["stream"] = true, ["events"] = true }, ct, r.OnText, r.OnStep, limit, heard),
                () => job is not null, () => r.OnEvent?.Invoke(new RelayEvent { Again = true }), ct);
            if (!isError)
            {
                if (brought && r.Follow is null && !SaysServers(text)) ToolsIgnored?.Invoke();
                return ParseAsk(text, sw.ElapsedMilliseconds);
            }
            // A refused ask comes back as Relay's whole answer (JSON): show its message, not the JSON.
            var refused = ParseAsk(text, sw.ElapsedMilliseconds);
            return new AskResult(null, null, refused.Provider ?? r.Provider, refused.Model ?? r.Model, refused.Error ?? text, sw.ElapsedMilliseconds,
                refused.TokensIn, refused.TokensOut);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested && (job is not null || own is not null))
        {
            // Hanging up doesn't end one that lasts: it's told to. An older Relay doesn't know it, and ended it already.
            _ = EndJobAsync(job ?? "ask-" + own);
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or McpException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            var message = ex switch
            {
                HttpRequestException => NotRunning,
                // Only a call that ran the full time limit is "too slow"; one cut short was interrupted (e.g. the
                // connection closed), which says nothing about the model.
                OperationCanceledException when limit != NoLimit && sw.Elapsed >= limit - TimeSpan.FromSeconds(5) => TooSlow,
                OperationCanceledException => Interrupted,
                _ => ex.Message,
            };
            return new AskResult(null, null, r.Provider, r.Model, message, sw.ElapsedMilliseconds);
        }
    }

    /// <summary>
    /// Adds what the request has to say about tools: Crew's own servers, or for one that needs none, no tools at all. Both
    /// optional: a provider that can't do it answers all the same, and an older Relay doesn't read them. The key goes
    /// nowhere else, not into the AI log either.
    /// </summary>
    private bool Bring(Dictionary<string, object?> args, bool own, bool any)
    {
        if (!any)
        {
            args["tools"] = Array.Empty<string>();
            args["optional"] = new[] { "tools" };
        }
        if (!any || !own || Tools?.Invoke() is not { } tools) return false;
        args["mcp_servers"] = tools.Servers();
        args["optional"] = new[] { "mcp_servers" };
        return true;
    }

    /// <summary>A Relay that takes servers names those a run had in its result, also when that's none.</summary>
    private static bool SaysServers(string result)
    {
        try
        {
            using var doc = JsonDocument.Parse(result);
            return doc.RootElement.ValueKind != JsonValueKind.Object || doc.RootElement.TryGetProperty("mcp_servers", out _);
        }
        catch (JsonException) { return true; }
    }

    /// <summary>How long an ask that lasts waits for a Relay that is there but turns Crew away. One that isn't there is waited for until Stop: it goes on with the ask when it's back.</summary>
    private static readonly TimeSpan TurnedAway = TimeSpan.FromMinutes(3);

    /// <summary>Makes the call, and again whenever the connection was lost, as long as <paramref name="lasts"/> says Relay still has the ask.</summary>
    private async Task<(string Text, bool IsError)> PickUpAsync(Func<Task<(string, bool)>> call, Func<bool> lasts, Action again, CancellationToken ct)
    {
        var lost = Stopwatch.StartNew();
        while (true)
        {
            var began = lost.Elapsed;
            try { return await call(); }
            catch (Exception ex) when (lasts() && !ct.IsCancellationRequested && ex is HttpRequestException or McpException or IOException or OperationCanceledException or ObjectDisposedException)
            {
                if (lost.Elapsed - began > TimeSpan.FromSeconds(30)) lost.Restart(); // it was connected until now
                if (ex is HttpRequestException { StatusCode: not null } && lost.Elapsed > TurnedAway) throw;
                await ResetAsync();
                await Task.Delay(TimeSpan.FromSeconds(lost.Elapsed < TimeSpan.FromMinutes(1) ? 1 : 5), ct);
                again();
            }
        }
    }

    /// <summary>Asks stopped while Relay was away, kept here until it was told, also after Crew restarts; null: only in memory.</summary>
    public string? StopsFile { get; init; }

    private readonly HashSet<string> _stops = [];
    private volatile bool _closed;

    /// <summary>Goes on telling Relay to end the asks that were stopped before Crew closed.</summary>
    public void ResumeStops()
    {
        if (StopsFile is null) return;
        try { foreach (var id in File.Exists(StopsFile) ? File.ReadAllLines(StopsFile) : []) if (id.Length > 0) _ = EndJobAsync(id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void KeepStop(string id, bool on)
    {
        lock (_stops)
        {
            if (!(on ? _stops.Add(id) : _stops.Remove(id)) || StopsFile is null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StopsFile)!);
                File.WriteAllLines(StopsFile, _stops);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Ends an ask that lasts, however long Relay is away: it would go on with it when it's back.</summary>
    private async Task EndJobAsync(string id)
    {
        KeepStop(id, true);
        var refused = 0;
        var since = Stopwatch.StartNew();
        while (!_closed && since.Elapsed < TimeSpan.FromDays(1))
        {
            try
            {
                if (!(await CallAsync("cancel", new Dictionary<string, object?> { ["task_id"] = id }, CancellationToken.None, limit: TimeSpan.FromSeconds(30))).IsError) break;
                if (++refused == 10) break; // Relay doesn't know it: it never started
            }
            catch (Exception ex) when (ex is HttpRequestException or McpException or IOException or OperationCanceledException or ObjectDisposedException) { await ResetIfIdleAsync(); }
            await Task.Delay(TimeSpan.FromSeconds(since.Elapsed < TimeSpan.FromMinutes(1) ? 1 : 5)); // or stopped as it was being started
        }
        if (!_closed) KeepStop(id, false); // closed: the connection after this one goes on from the file
    }

    /// <summary>A lost connection is dropped, unless other calls use it.</summary>
    private Task ResetIfIdleAsync() => Volatile.Read(ref _calls) == 0 ? ResetAsync() : Task.CompletedTask;

    public async Task<bool> StopAgentAsync(string agent, CancellationToken ct)
    {
        try { return !(await CallAsync("stop_agent", new Dictionary<string, object?> { ["agent"] = agent }, ct, limit: TimeSpan.FromSeconds(20))).IsError; }
        catch (Exception ex) when (ex is HttpRequestException or McpException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested)) { return false; }
    }

    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30);

    public async Task<bool> RespondAsync(string task, string answer, CancellationToken ct) =>
        await TryAsync("respond", new() { ["task_id"] = task, ["answer"] = answer }, ct) is not null;

    public async Task<bool> ReadLogAsync(string task, AgentLog log, CancellationToken ct)
    {
        while (true)
        {
            if (await TryAsync("task_log", new() { ["task_id"] = task, ["since"] = log.Next, ["stream"] = "work" }, ct) is not { } text) return false;
            var piece = ParseTaskLog(text, log.Next);
            log.Add(piece.Text, piece.Next);
            if (!piece.More) return true;
        }
    }

    public async Task<AgentChanges?> AgentChangesAsync(string task, long firstTurn, long lastTurn, CancellationToken ct)
    {
        var args = new Dictionary<string, object?> { ["task_id"] = task, ["files"] = true, ["from_turn"] = Math.Max(1, firstTurn) };
        if (lastTurn > 0) args["to_turn"] = lastTurn;
        return await TryAsync("task_changes", args, ct) is { } text ? AgentChanges.Parse(text) : null;
    }

    public async Task<IReadOnlyList<RelayTaskRow>?> TaskRowsAsync(string state, CancellationToken ct) =>
        await TryAsync("tasks", new() { ["state"] = state, ["limit"] = 50 }, ct) is { } text ? RelayTaskRow.Parse(text) : null;

    public async Task<RelayTaskPlace?> TaskPlaceAsync(string task, CancellationToken ct) =>
        await TryAsync("task_status", new() { ["task_id"] = task }, ct) is { } text ? RelayTaskPlace.Parse(text) : null;

    public async Task<bool> StopTaskAsync(string task, CancellationToken ct) => await TryAsync("cancel", new() { ["task_id"] = task }, ct) is not null;

    /// <summary>A quick call; null when it was refused or Relay is away.</summary>
    private async Task<string?> TryAsync(string tool, Dictionary<string, object?> args, CancellationToken ct)
    {
        try
        {
            var (text, isError) = await CallAsync(tool, args, ct, limit: Soon);
            return isError ? null : text;
        }
        catch (Exception ex) when (ex is HttpRequestException or McpException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested)) { return null; }
    }

    public async Task<string> RunTaskAsync(RelayTaskRequest r, CancellationToken ct)
    {
        var args = new Dictionary<string, object?> { ["prompt"] = r.Prompt, ["cwd"] = r.Cwd, ["mode"] = r.Mode, ["notify"] = false };
        if (r.Route != null) args["route"] = r.Route;
        if (r.Provider != null) args["provider"] = r.Provider;
        if (r.Model != null) args["model"] = r.Model;
        Bring(args, r.OwnTools, any: true);
        var call = AiLog.Current?.Start("task", r.Prompt, r.Route, r.Provider, r.Model, r.Mode);
        try
        {
            var text = await TaskCallAsync("run_task", args, ct);
            using var doc = JsonDocument.Parse(text);
            var id = Str(doc.RootElement, "task_id") ?? throw new RelayTaskException("Relay didn't return a task id");
            if (call is not null) _taskCalls[id] = (call, Stopwatch.StartNew());
            return id;
        }
        catch (Exception ex)
        {
            if (call is not null) AiLog.Current!.End(call, null, ex.Message, null, null, 0);
            throw;
        }
    }

    public async Task ContinueTaskAsync(string taskId, string prompt, CancellationToken ct)
    {
        var known = _taskCalls.TryGetValue(taskId, out var was) ? was.Call : null;
        var call = AiLog.Current?.Start("task", prompt, known?.Route, known?.Provider, known?.Model, "allow");
        try
        {
            await TaskCallAsync("continue_task", new Dictionary<string, object?> { ["task_id"] = taskId, ["prompt"] = prompt }, ct);
            if (call is not null) _taskCalls[taskId] = (call, Stopwatch.StartNew());
        }
        catch (Exception ex)
        {
            if (call is not null) AiLog.Current!.End(call, null, ex.Message, null, null, 0);
            throw;
        }
    }

    /// <summary>The AI log's call for each task still running (ended when its result comes).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (AiCall Call, Stopwatch Time)> _taskCalls = new();

    public async Task<RelayTaskResult> TaskResultAsync(string taskId, int waitSeconds, CancellationToken ct)
    {
        var r = ParseTaskResult(await TaskCallAsync("task_result", new Dictionary<string, object?> { ["task_id"] = taskId, ["wait_s"] = waitSeconds }, ct));
        if (r.State is "done" or "failed" or "cancelled" && _taskCalls.TryRemove(taskId, out var t) && AiLog.Current is { } log)
            log.End(t.Call, r.Answer, r.State == "done" ? null : r.Error ?? r.State, null, null, t.Time.ElapsedMilliseconds);
        return r;
    }

    public Task CancelTaskAsync(string taskId, CancellationToken ct) =>
        TaskCallAsync("cancel", new Dictionary<string, object?> { ["task_id"] = taskId }, ct);

    public async Task<RelayTaskLog> TaskLogAsync(string taskId, long since, CancellationToken ct) =>
        ParseTaskLog(await TaskCallAsync("task_log", new Dictionary<string, object?> { ["task_id"] = taskId, ["since"] = since, ["stream"] = "events" }, ct), since);

    public static RelayTaskLog ParseTaskLog(string json, long since)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        var next = r.TryGetProperty("next", out var n) && n.TryGetInt64(out var v) ? v : since;
        var more = r.TryGetProperty("more", out var m) && m.ValueKind == JsonValueKind.True;
        return new RelayTaskLog(Str(r, "text") ?? "", next, more, Str(r, "state") ?? "");
    }

    private async Task<string> TaskCallAsync(string tool, Dictionary<string, object?> args, CancellationToken ct)
    {
        (string Text, bool IsError) result;
        try { result = await CallAsync(tool, args, ct); }
        catch (Exception ex) when (ex is HttpRequestException or McpException or IOException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new RelayTaskException(ex is HttpRequestException ? NotRunning : ex is TaskCanceledException ? Interrupted : ex.Message);
        }
        if (result.IsError) throw new RelayTaskException(result.Text);
        return result.Text;
    }

    public static RelayTaskResult ParseTaskResult(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        IReadOnlyList<string> List(string name) =>
            r.TryGetProperty("changes", out var c) && c.ValueKind == JsonValueKind.Object && c.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
                : [];
        return new RelayTaskResult(Str(r, "task_id") ?? "", Str(r, "state") ?? "", Str(r, "answer"), Str(r, "error"), List("added"), List("modified"));
    }

    /// <param name="limit">How long the call may take: <see cref="CallTimeout"/> unless an ask says longer.</param>
    private async Task<(string Text, bool IsError)> CallAsync(string tool, Dictionary<string, object?> args, CancellationToken ct, Action<string>? onText = null,
        Action<string>? onStep = null, TimeSpan? limit = null, Action<RelayEvent>? onEvent = null)
    {
        using var timed = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timed.CancelAfter(limit ?? CallTimeout);
        Interlocked.Increment(ref _calls);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                var client = await ConnectAsync(timed.Token);
                try
                {
                    var progress = onText is null && onStep is null && onEvent is null ? null : new TextProgress(new StreamedText(onText ?? (_ => { }), onStep, onEvent));
                    var result = await client.CallToolAsync(tool, args, progress, cancellationToken: timed.Token);
                    var text = string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
                    return (text, result.IsError == true);
                }
                catch (Exception ex) when (attempt == 0 && ex is HttpRequestException or IOException or ObjectDisposedException or ClientTransportClosedException)
                {
                    await ResetAsync();
                }
            }
        }
        finally { Interlocked.Decrement(ref _calls); }
    }

    /// <summary>The calls running now.</summary>
    private int _calls;

    /// <summary>Closes the connection once no call has used it for <paramref name="quiet"/>: work still running on it goes on.</summary>
    public async Task CloseWhenIdleAsync(TimeSpan quiet)
    {
        do await Task.Delay(quiet);
        while (Volatile.Read(ref _calls) > 0);
        await DisposeAsync();
    }

    /// <summary>An ask's progress messages: each carries new text, and the position it ends at.</summary>
    private sealed class TextProgress(StreamedText text) : IProgress<ProgressNotificationValue>
    {
        public void Report(ProgressNotificationValue value) => text.Add((long)value.Progress, value.Message);
    }

    private async Task<McpClient> ConnectAsync(CancellationToken ct)
    {
        if (_client != null) return _client;
        // Connecting has a limit even for an ask that has none: a Relay that doesn't answer would hold it forever.
        using var timed = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timed.CancelAfter(CallTimeout);
        ct = timed.Token;
        await _connectGate.WaitAsync(ct);
        try
        {
            if (_client != null) return _client;
            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = endpoint,
                Name = "crew",
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {key}" },
            }, new HttpClient { Timeout = NoLimit }, null, true); // each call's own limit is in CallAsync
            _client = await McpClient.CreateAsync(transport, new McpClientOptions
            {
                ClientInfo = new Implementation { Name = "crew", Version = "1.0" },
            }, cancellationToken: ct);
            return _client;
        }
        finally { _connectGate.Release(); }
    }

    private async Task ResetAsync()
    {
        var c = Interlocked.Exchange(ref _client, null);
        if (c != null) { try { await c.DisposeAsync(); } catch { /* already broken */ } }
    }

    public ValueTask DisposeAsync()
    {
        _closed = true;
        return new(ResetAsync());
    }

    public static IReadOnlyList<RelayProviderModels> ParseModels(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray().Select(p => new RelayProviderModels(
            Str(p, "provider") ?? "",
            Str(p, "default"),
            p.TryGetProperty("models", out var ms) && ms.ValueKind == JsonValueKind.Array
                ? ms.EnumerateArray().Select(m => new RelayModel(Str(m, "model") ?? "", m.TryGetProperty("free", out var f) && f.ValueKind == JsonValueKind.True, Str(m, "source") ?? "")).ToList()
                : [],
            Str(p, "error"),
            Str(p, "kind") ?? RelayProviderModels.Generative)).ToList();
    }

    /// <summary>Parses Relay's ask result: {answer, json, provider, model, error, duration_ms, ...}. Plain text becomes the answer.</summary>
    public static AskResult ParseAsk(string text, long elapsedMs)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(text); }
        catch (JsonException) { return new AskResult(text, null, null, null, null, elapsedMs); }
        using (doc)
        {
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return new AskResult(text, null, null, null, null, elapsedMs);
            JsonElement? json = r.TryGetProperty("json", out var j) && j.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? j.Clone() : null;
            var duration = r.TryGetProperty("duration_ms", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt64() : elapsedMs;
            var error = Str(r, "error");
            if (error is null && r.TryGetProperty("error", out var eo) && eo.ValueKind == JsonValueKind.Object)
                error = Str(eo, "message") ?? eo.GetRawText();
            long Num(string name) => r.TryGetProperty(name, out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt64(out var v) ? v : 0;
            return new AskResult(Str(r, "answer"), json, Str(r, "provider"), Str(r, "model"), error, duration, Num("tokens_in"), Num("tokens_out"),
                Num("tokens_cached"), (int)Math.Min(int.MaxValue, Num("calls")), Num("context"), Str(r, "session"));
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
