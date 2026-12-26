using System.Collections.Specialized;
using System.Globalization;
using Crew.Core.Ai;
using Crew.Core.Board;
using Crew.Core.Changes;
using Crew.Core.Issues;
using Crew.Core.Jira;
using System.Text.Json;
using Crew.Core.Polling;
using Crew.Core.Settings;
using Crew.Core.State;

namespace Crew.Core.Api;

/// <summary>What the API needs from the running app.</summary>
public interface ICrewApiHost
{
    CrewSettings Settings { get; }
    StateStore State { get; }
    PollResult? Last { get; }
    bool IsConfigured { get; }
    (ActionBrief Brief, string Provider, string Model, DateTimeOffset At)? LastBrief();

    /// <summary>Polls now (with toasts, like the tray's Refresh now) and returns the result.</summary>
    Task<PollResult?> RefreshAsync(CancellationToken ct);

    /// <summary>force = ask the AI even if nothing changed since the saved answer.</summary>
    Task<BriefOutcome> GenerateBriefAsync(CancellationToken ct, bool force = false);

    Task<(IssueDraft? Draft, string? Error)> DraftIssueAsync(string text, CancellationToken ct);
    Task<CreatedIssue> CreateIssueAsync(IssueDraft draft, CancellationToken ct);

    /// <summary>Posts a comment; "@name" of team members become real Jira mentions.</summary>
    Task<PostedComment> PostCommentAsync(string issueKey, string text, CancellationToken ct);

    /// <summary>Marks an action card as handled ("done") without posting anything to Jira.</summary>
    void MarkActionDone(string target, string note);

    /// <summary>Forgets saved AI answers (cards and insights).</summary>
    void ClearAiCache();

    Task<IReadOnlyList<JiraIssue>> UnassignedAsync(CancellationToken ct);

    /// <summary>Assigns the issue in Jira and records it as an action taken for that person.</summary>
    Task AssignAsync(string issueKey, TeamMember member, CancellationToken ct);

    Task UnassignAsync(string issueKey, CancellationToken ct);

    /// <summary>Moves the issue using the allowed transition whose name or target status matches. Returns it.</summary>
    Task<Transition> TransitionAsync(string issueKey, string transitionOrStatus, CancellationToken ct);

    /// <summary>Reads the issue (description, history, comments, transitions) and asks the AI for a summary and actions.</summary>
    Task<(IssueContext Context, IssueInsight Insight)> InsightAsync(string issueKey, CancellationToken ct, bool force = false);

    /// <summary>Brings Crew to the front with the issue open.</summary>
    void OpenIssue(string issueKey);
}

public record ApiResponse(int Status, object Body);

/// <summary>Routes Crew's local HTTP API. Read-only over Jira; secrets are never returned.</summary>
public sealed class CrewApi(ICrewApiHost host, TimeProvider clock)
{
    public const string Version = "1";

    public static readonly string[] Endpoints =
    [
        "GET  /api/health",
        "GET  /api/team",
        "GET  /api/board[?member=]",
        "GET  /api/in-progress[?member=]",
        "GET  /api/events[?limit=&since=&member=]",
        "GET  /api/actions",
        "POST /api/actions",
        "POST /api/actions/done   {\"issueKey\": \"PROJ-24\"} or {\"person\": \"Fred\"}",
        "POST /api/cache/clear",
        "GET  /api/unassigned",
        "POST /api/issues/{key}/assign     {\"assignee\": \"@tom\"}",
        "POST /api/issues/{key}/unassign",
        "POST /api/issues/{key}/transition {\"transition\": \"Done\"}",
        "GET  /api/issues/{key}/insight",
        "GET  /api/mentions[?q=]",
        "POST /api/issues/draft   {\"text\": \"@bug @sam \\\"...\\\"\"}",
        "POST /api/issues         {\"text\": ...} or a draft",
        "POST /api/issues/{key}/comments   {\"text\": \"@sam what is left here?\"}",
        "POST /api/refresh",
        "POST /api/open   {\"url\": \"https://site.atlassian.net/browse/PROJ-24\"} or {\"key\": \"PROJ-24\"}",
        "POST /api/test/scroll   {\"kind\": \"wheel\"} or {\"kind\": \"jump\"}: the Git tab's Files scrolled in code, timed in crew.log",
    ];

    public async Task<ApiResponse> HandleAsync(string method, string path, NameValueCollection query, CancellationToken ct, string? body = null)
    {
        var get = method.Equals("GET", StringComparison.OrdinalIgnoreCase);
        var post = method.Equals("POST", StringComparison.OrdinalIgnoreCase);
        path = "/" + path.Trim('/').ToLowerInvariant();
        if (IssuePath(path, "comments") is { } commentKey)
            return post ? await PostCommentAsync(commentKey, body, ct) : new ApiResponse(405, new { error = $"{method} is not allowed on {path}", endpoints = Endpoints });
        if (IssuePath(path, "assign") is { } assignKey)
            return post ? await AssignAsync(assignKey, body, ct) : new ApiResponse(405, new { error = $"{method} is not allowed on {path}", endpoints = Endpoints });
        if (IssuePath(path, "unassign") is { } unassignKey)
            return post ? await JiraCallAsync(async () => { await host.UnassignAsync(unassignKey, ct); return Ok(new { issueKey = unassignKey.ToUpperInvariant(), assignee = (object?)null }); }) : new ApiResponse(405, new { error = $"{method} is not allowed on {path}" });
        if (IssuePath(path, "transition") is { } moveKey)
            return post ? await TransitionAsync(moveKey, body, ct) : new ApiResponse(405, new { error = $"{method} is not allowed on {path}" });
        if (IssuePath(path, "insight") is { } insightKey)
            return get ? await InsightAsync(insightKey, ct, query["force"] is "true" or "1") : new ApiResponse(405, new { error = $"{method} is not allowed on {path}" });
        return path switch
        {
            "/" or "/api" when get => Ok(new { name = "Crew", version = Version, endpoints = Endpoints }),
            "/api/health" when get => Ok(Health()),
            "/api/team" when get => Ok(host.Settings.Team.Select(m => new { accountId = m.AccountId, name = m.DisplayName })),
            "/api/board" when get => Ok(Board(query["member"])),
            "/api/in-progress" when get => Ok(InProgress(query["member"])),
            "/api/events" when get => Events(query),
            "/api/actions" when get => Brief(),
            "/api/actions" when post => await GenerateBriefAsync(ct, query["force"] is "true" or "1"),
            "/api/actions/done" when post => MarkDone(body),
            "/api/unassigned" when get => await UnassignedAsync(ct),
            "/api/cache/clear" when post => ClearCache(),
            "/api/mentions" when get => Ok(Handles.Suggest(query["q"]?.TrimStart('@') ?? "", host.Settings.Team)
                .Select(m => new { handle = "@" + m.Handle, label = m.Label, kind = m.IsType ? "type" : "person" })),
            "/api/issues/draft" when post => await DraftIssueAsync(body, ct),
            "/api/issues" when post => await CreateIssueAsync(body, ct),
            "/api/refresh" when post => await RefreshAsync(ct),
            "/api/open" when post => Open(body),
            "/api/test/scroll" when post => ScrollTest is { } test ? Ok(new { started = test(body) }) : new ApiResponse(404, new { error = "No scroll test in this build" }),
            "/api/health" or "/api/team" or "/api/board" or "/api/in-progress" or "/api/events" or "/api/actions" or "/api/actions/done" or "/api/unassigned" or "/api/cache/clear" or "/api/mentions"
                or "/api/issues/draft" or "/api/issues" or "/api/refresh" or "/api/open" or "/" or "/api" =>
                new ApiResponse(405, new { error = $"{method} is not allowed on {path}", endpoints = Endpoints }),
            _ => new ApiResponse(404, new { error = $"No endpoint {path}", endpoints = Endpoints }),
        };
    }

    private static ApiResponse Ok(object body) => new(200, body);

    private object Health()
    {
        var last = host.Last;
        var status = !host.IsConfigured ? "not-configured" : last is null ? "starting" : last.Ok ? "ok" : "error";
        return new
        {
            status,
            version = Version,
            lastPoll = last?.At,
            lastPollOk = last?.Ok,
            error = last is { Ok: false } ? last.Error : null,
            authError = last?.AuthError ?? false,
            teamSize = host.Settings.Team.Count,
            projects = host.Settings.ProjectKeys,
        };
    }

    private IEnumerable<MemberRow> Rows(string? member) =>
        BoardView.Build(host.State.LoadBoard(), host.Settings, clock.GetUtcNow())
            .Where(r => Matches(member, r.Member.AccountId, r.Member.DisplayName));

    private object Board(string? member) => Rows(member).Select(r => new
    {
        accountId = r.Member.AccountId,
        name = r.Member.DisplayName,
        tasks = r.Tasks.Select(Task),
    });

    private object InProgress(string? member) => Rows(member).SelectMany(r => r.Tasks.Select(t => new
    {
        accountId = r.Member.AccountId,
        name = r.Member.DisplayName,
        task = Task(t),
    }));

    private static object Task(TaskRow t) => new
    {
        key = t.Key,
        summary = t.Summary,
        status = t.Status,
        priority = t.Priority,
        inStatus = BoardView.FormatDuration(t.InStatus),
        inStatusSeconds = (long)t.InStatus.TotalSeconds,
        subtasksDone = t.SubtasksDone,
        subtasksTotal = t.SubtasksTotal,
        stale = t.Stale,
        url = t.Url,
    };

    private ApiResponse Events(NameValueCollection q)
    {
        var limit = 50;
        if (q["limit"] is { } l && (!int.TryParse(l, NumberStyles.Integer, CultureInfo.InvariantCulture, out limit) || limit < 1))
            return new ApiResponse(400, new { error = "limit must be a positive integer" });
        limit = Math.Min(limit, StateStore.FeedLimit);

        DateTimeOffset? since = null;
        if (q["since"] is { } s)
        {
            if (!DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
                return new ApiResponse(400, new { error = "since must be an ISO-8601 date/time, e.g. 2026-11-30T09:00:00Z" });
            since = parsed;
        }

        var member = q["member"];
        var events = host.State.RecentEvents(StateStore.FeedLimit, since)
            .Where(e => member is null || e.Kind == EventKind.Notice || Matches(member, e.Member.AccountId, e.Member.DisplayName))
            .Take(limit)
            .Select(e =>
            {
                var (title, body) = EventText.For(e);
                return new
                {
                    id = e.HistoryId,
                    kind = KindName(e.Kind),
                    issueKey = e.IssueKey == "" ? null : e.IssueKey,
                    summary = e.Summary,
                    member = e.Kind == EventKind.Notice ? null : new { accountId = e.Member.AccountId, name = e.Member.DisplayName },
                    actor = e.Actor is null ? null : new { accountId = e.Actor.AccountId, name = e.Actor.DisplayName },
                    from = e.From,
                    to = e.To,
                    at = e.At,
                    byMe = e.ByMe,
                    title,
                    body,
                    url = e.IssueKey == "" ? null : host.Settings.IssueUrl(e.IssueKey),
                };
            });
        return Ok(events.ToList());
    }

    private ApiResponse Brief() =>
        host.LastBrief() is { } b
            ? Ok(BriefBody(b.Brief, b.Provider, b.Model, b.At, false))
            : new ApiResponse(404, new { error = "No action cards yet. POST /api/actions to generate them." });

    private async Task<ApiResponse> GenerateBriefAsync(CancellationToken ct, bool force)
    {
        var o = await host.GenerateBriefAsync(ct, force);
        return o.Brief is { } b
            ? Ok(BriefBody(b, o.Provider ?? "?", o.Model ?? "?", o.At ?? clock.GetUtcNow(), o.Cached))
            : new ApiResponse(503, new { error = o.Unavailable });
    }

    private object BriefBody(ActionBrief b, string provider, string model, DateTimeOffset at, bool cached) => new
    {
        cached,
        headline = b.Headline,
        cards = b.Cards.Select(c => new
        {
            issueKey = c.IssueKey,
            role = c.Role,
            person = c.Person,
            issue = c.Issue,
            action = c.Action,
            comment = c.Comment,
            priority = c.Priority,
            url = c.IssueKey is null ? null : host.Settings.IssueUrl(c.IssueKey),
            taken = Taken(c, at),
            actions = (c.Actions ?? []).Select(a => new { type = a.Type, label = a.Label, comment = a.Comment, transition = a.Transition, assignee = a.Assignee }),
        }),
        provider,
        model,
        at,
    };

    /// <summary>"/api/issues/proj-24/comments" → "proj-24".</summary>
    private static string? IssuePath(string path, string action)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 4 && parts[0] == "api" && parts[1] == "issues" && parts[3] == action ? parts[2] : null;
    }

    private async Task<ApiResponse> UnassignedAsync(CancellationToken ct)
    {
        if (!host.IsConfigured) return new ApiResponse(409, new { error = "Crew is not connected to Jira yet; open Settings." });
        try
        {
            var list = await host.UnassignedAsync(ct);
            return Ok(list.Select(i => new { key = i.Key, summary = i.Summary, status = i.Status, priority = i.Priority, url = host.Settings.IssueUrl(i.Key) }));
        }
        catch (JiraException ex) { return new ApiResponse(502, new { error = ex.Message }); }
        catch (HttpRequestException ex) { return new ApiResponse(502, new { error = "Can't reach Jira: " + ex.Message }); }
    }

    private sealed record AssignRequest(string? Assignee);
    private sealed record TransitionRequest(string? Transition);

    private async Task<ApiResponse> JiraCallAsync(Func<Task<ApiResponse>> call)
    {
        if (!host.IsConfigured) return new ApiResponse(409, new { error = "Crew is not connected to Jira yet; open Settings." });
        try { return await call(); }
        catch (JiraException ex) { return new ApiResponse(ex.Status == 404 ? 404 : ex.Status is >= 400 and < 500 && !ex.IsAuth ? 400 : 502, new { error = ex.Message }); }
        catch (HttpRequestException ex) { return new ApiResponse(502, new { error = "Can't reach Jira: " + ex.Message }); }
    }

    private async Task<ApiResponse> TransitionAsync(string key, string? body, CancellationToken ct)
    {
        TransitionRequest? req = null;
        try { if (!string.IsNullOrWhiteSpace(body)) req = JsonSerializer.Deserialize<TransitionRequest>(body, BriefService.Json); }
        catch (JsonException) { }
        if (req is not { Transition: { Length: > 0 } name })
            return new ApiResponse(400, new { error = "Send JSON {\"transition\": \"Done\"} (a transition name or target status)" });
        return await JiraCallAsync(async () =>
        {
            var t = await host.TransitionAsync(key, name, ct);
            return Ok(new { issueKey = key.ToUpperInvariant(), transition = t.Name, status = t.ToStatus });
        });
    }

    private Task<ApiResponse> InsightAsync(string key, CancellationToken ct, bool force) => JiraCallAsync(async () =>
    {
        var (ctx, ins) = await host.InsightAsync(key, ct, force);
        return Ok(new
        {
            issueKey = ctx.Issue.Key,
            cached = ins.Cached,
            at = ins.At,
            summary = ins.Summary,
            health = ins.Health,
            unavailable = ins.Unavailable,
            draftedBy = ins.DraftedBy,
            actions = ins.Actions.Select(a => new
            {
                type = a.Type,
                label = a.Label,
                reason = a.Reason,
                comment = a.Comment,
                transition = a.Transition?.Name,
                status = a.Transition?.ToStatus,
                assignee = a.Assignee is null ? null : new { accountId = a.Assignee.AccountId, name = a.Assignee.DisplayName },
            }),
            transitions = ctx.Transitions.Select(t => new { name = t.Name, status = t.ToStatus }),
        });
    });

    private async Task<ApiResponse> AssignAsync(string key, string? body, CancellationToken ct)
    {
        AssignRequest? req = null;
        try { if (!string.IsNullOrWhiteSpace(body)) req = JsonSerializer.Deserialize<AssignRequest>(body, BriefService.Json); }
        catch (JsonException) { }
        if (req is not { Assignee: { Length: > 0 } who })
            return new ApiResponse(400, new { error = "Send JSON {\"assignee\": \"@tom\"} (an @handle or accountId)" });
        if (!host.IsConfigured) return new ApiResponse(409, new { error = "Crew is not connected to Jira yet; open Settings." });
        var member = host.Settings.Team.FirstOrDefault(m => m.AccountId == who);
        if (member is null)
        {
            var (m, err) = Handles.Resolve(who.TrimStart('@'), host.Settings.Team);
            if (m is null) return new ApiResponse(400, new { error = err });
            member = m;
        }
        try
        {
            await host.AssignAsync(key, member, ct);
            return Ok(new { issueKey = key.ToUpperInvariant(), assignee = new { accountId = member.AccountId, name = member.DisplayName }, url = host.Settings.IssueUrl(key.ToUpperInvariant()) });
        }
        catch (JiraException ex) { return new ApiResponse(ex.Status == 404 ? 404 : ex.Status is >= 400 and < 500 && !ex.IsAuth ? 400 : 502, new { error = ex.Message }); }
        catch (HttpRequestException ex) { return new ApiResponse(502, new { error = "Can't reach Jira: " + ex.Message }); }
    }

    private ApiResponse ClearCache()
    {
        host.ClearAiCache();
        return Ok(new { cleared = true });
    }

    private sealed record CommentRequest(string? Text);

    /// <summary>The action that carried out the card since the AI wrote it (<paramref name="suggestedAt"/>), or null.</summary>
    private object? Taken(ActionCard c, DateTimeOffset suggestedAt) =>
        CardDone.For(c, host.State.Actions(ActionTaken.TargetOf(c.IssueKey, c.Person), suggestedAt), suggestedAt) is { } t
            ? new { kind = t.Kind, note = t.Note, url = t.Url, at = t.At }
            : null;

    private sealed record DoneRequest(string? IssueKey, string? Person, string? Note);

    private ApiResponse MarkDone(string? body)
    {
        DoneRequest? req = null;
        try { if (!string.IsNullOrWhiteSpace(body)) req = JsonSerializer.Deserialize<DoneRequest>(body, BriefService.Json); }
        catch (JsonException) { }
        if (req is null || (string.IsNullOrWhiteSpace(req.IssueKey) && string.IsNullOrWhiteSpace(req.Person)))
            return new ApiResponse(400, new { error = "Send JSON {\"issueKey\": \"PROJ-24\"} or {\"person\": \"Fred\"}, optional \"note\"" });
        var target = ActionTaken.TargetOf(string.IsNullOrWhiteSpace(req.IssueKey) ? null : req.IssueKey.Trim(), req.Person?.Trim() ?? "");
        host.MarkActionDone(target, req.Note ?? "Marked done");
        return Ok(new { target = target.ToUpperInvariant(), kind = "done" });
    }

    private async Task<ApiResponse> PostCommentAsync(string key, string? body, CancellationToken ct)
    {
        CommentRequest? req = null;
        try { if (!string.IsNullOrWhiteSpace(body)) req = JsonSerializer.Deserialize<CommentRequest>(body, BriefService.Json); }
        catch (JsonException) { }
        if (req is not { Text: { Length: > 0 } text })
            return new ApiResponse(400, new { error = "Send JSON {\"text\": \"@sam what is left here?\"}" });
        if (!host.IsConfigured) return new ApiResponse(409, new { error = "Crew is not connected to Jira yet; open Settings." });
        try
        {
            var posted = await host.PostCommentAsync(key, text, ct);
            return new ApiResponse(201, new
            {
                issueKey = posted.IssueKey,
                id = posted.Id,
                url = posted.Url,
                mentioned = CommentService.Mentioned(text, host.Settings.Team).Select(m => new { accountId = m.AccountId, name = m.DisplayName }),
            });
        }
        catch (JiraException ex) { return new ApiResponse(ex.Status == 404 ? 404 : ex.Status is >= 400 and < 500 && !ex.IsAuth ? 400 : 502, new { error = ex.Message }); }
        catch (HttpRequestException ex) { return new ApiResponse(502, new { error = "Can't reach Jira: " + ex.Message }); }
    }

    private sealed record OpenRequest(string? Url, string? Key);

    /// <summary>
    /// A scripted scroll of a list in the app, to measure it without anyone at the mouse (the app sets it): takes the
    /// request's body ({"kind":"wheel"|"jump"}), says what it started; its numbers go to crew.log.
    /// </summary>
    public static Func<string?, string>? ScrollTest { get; set; }

    /// <summary>Opens a Jira link (of this site) or key in Crew; 404 for other links, which stay in the browser.</summary>
    private ApiResponse Open(string? body)
    {
        OpenRequest? req = null;
        try { if (!string.IsNullOrWhiteSpace(body)) req = JsonSerializer.Deserialize<OpenRequest>(body, BriefService.Json); }
        catch (JsonException) { }
        if (req is null || (string.IsNullOrWhiteSpace(req.Url) && string.IsNullOrWhiteSpace(req.Key)))
            return new ApiResponse(400, new { error = "Send JSON {\"url\": \"https://site.atlassian.net/browse/PROJ-24\"}" });
        if (!host.IsConfigured) return new ApiResponse(409, new { error = "Crew is not connected to Jira yet; open Settings." });
        var key = req.Url is { Length: > 0 } url
            ? IssueLinks.Key(url, host.Settings.JiraBaseUrl)
            : IssueLinks.Key(IssueLinks.Crew(req.Key!.Trim()), host.Settings.JiraBaseUrl);
        if (key is null) return new ApiResponse(404, new { error = "Not an issue on this Jira site" });
        host.OpenIssue(key);
        return Ok(new { issueKey = key });
    }

    private sealed record IssueRequest(string? Text, string? Type, string? Assignee, string? Summary, string? Description, string? Project, string? Parent = null);

    private static IssueRequest? ReadIssueRequest(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try { return JsonSerializer.Deserialize<IssueRequest>(body, BriefService.Json); }
        catch (JsonException) { return null; }
    }

    private static object DraftBody(IssueDraft d) => new
    {
        project = d.ProjectKey,
        type = d.Type,
        assignee = d.Assignee is null ? null : new { accountId = d.Assignee.AccountId, name = d.Assignee.DisplayName },
        summary = d.Summary,
        description = d.Description,
        note = d.Note,
        draftedBy = d.DraftedBy,
        parent = d.Parent,
    };

    private async Task<ApiResponse> DraftIssueAsync(string? body, CancellationToken ct)
    {
        if (ReadIssueRequest(body) is not { Text: { Length: > 0 } text })
            return new ApiResponse(400, new { error = "Send JSON {\"text\": \"@bug @sam \\\"what is broken\\\"\"}" });
        var (draft, error) = await host.DraftIssueAsync(text, ct);
        return draft is null ? new ApiResponse(400, new { error }) : Ok(DraftBody(draft));
    }

    /// <summary>{"text": "..."} drafts with AI and creates in one call; or send the (edited) draft fields to create as-is.</summary>
    private async Task<ApiResponse> CreateIssueAsync(string? body, CancellationToken ct)
    {
        var req = ReadIssueRequest(body);
        if (req is null) return new ApiResponse(400, new { error = "Send JSON {\"text\": ...} or {\"type\", \"assignee\", \"summary\", \"description\"}" });
        if (!host.IsConfigured) return new ApiResponse(409, new { error = "Crew is not connected to Jira yet; open Settings." });

        IssueDraft draft;
        if (!string.IsNullOrWhiteSpace(req.Summary))
        {
            var type = (req.Type ?? "task").TrimStart('@').ToLowerInvariant();
            if (!Handles.Types.Contains(type)) return new ApiResponse(400, new { error = $"type must be one of: {string.Join(", ", Handles.Types)}" });
            TeamMember? assignee = null;
            if (!string.IsNullOrWhiteSpace(req.Assignee))
            {
                assignee = host.Settings.Team.FirstOrDefault(m => m.AccountId == req.Assignee);
                if (assignee is null)
                {
                    var (m, err) = Handles.Resolve(req.Assignee.TrimStart('@'), host.Settings.Team);
                    if (m is null) return new ApiResponse(400, new { error = err });
                    assignee = m;
                }
            }
            var project = req.Project ?? host.Settings.ProjectKeys.FirstOrDefault();
            if (project is null) return new ApiResponse(409, new { error = "No Jira project configured." });
            draft = new IssueDraft(project, type, assignee, req.Summary.Trim(), req.Description ?? "", req.Description ?? "", null);
        }
        else if (!string.IsNullOrWhiteSpace(req.Text))
        {
            var (d, error) = await host.DraftIssueAsync(req.Text, ct);
            if (d is null) return new ApiResponse(400, new { error });
            draft = d;
        }
        else return new ApiResponse(400, new { error = "Send either \"text\" or \"summary\"." });
        if (!string.IsNullOrWhiteSpace(req.Parent)) draft = draft with { Parent = req.Parent.Trim().ToUpperInvariant() };

        try
        {
            var created = await host.CreateIssueAsync(draft, ct);
            return new ApiResponse(201, new { key = created.Key, url = created.Url, draft = DraftBody(draft) });
        }
        catch (JiraException ex) { return new ApiResponse(ex.IsAuth ? 502 : ex.Status is >= 400 and < 500 ? 400 : 502, new { error = ex.Message }); }
        catch (HttpRequestException ex) { return new ApiResponse(502, new { error = "Can't reach Jira: " + ex.Message }); }
    }

    private async Task<ApiResponse> RefreshAsync(CancellationToken ct)
    {
        if (!host.IsConfigured) return new ApiResponse(409, new { error = "Crew is not connected to Jira yet; open Settings." });
        var r = await host.RefreshAsync(ct);
        if (r is null) return new ApiResponse(503, new { error = "Poll did not run" });
        return new ApiResponse(r.Ok ? 200 : 502, new
        {
            ok = r.Ok,
            error = r.Error,
            authError = r.AuthError,
            at = r.At,
            newEvents = r.NewEvents.Count,
            inProgress = r.Board.Count,
        });
    }

    private static bool Matches(string? member, string accountId, string name) =>
        string.IsNullOrWhiteSpace(member)
        || member.Equals(accountId, StringComparison.OrdinalIgnoreCase)
        || member.Equals(name, StringComparison.OrdinalIgnoreCase);

    private static string KindName(EventKind k) => k switch
    {
        EventKind.Started => "started",
        EventKind.StatusChanged => "statusChanged",
        EventKind.Assigned => "assigned",
        EventKind.Unassigned => "unassigned",
        EventKind.Commented => "commented",
        EventKind.Replied => "replied",
        _ => "notice",
    };
}
