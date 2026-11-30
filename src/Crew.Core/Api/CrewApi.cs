using System.Collections.Specialized;
using System.Globalization;
using Crew.Core.Ai;
using Crew.Core.Board;
using Crew.Core.Changes;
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
    (TeamBrief Brief, string Provider, string Model, DateTimeOffset At)? LastBrief();

    /// <summary>Polls now (with toasts, like the tray's Refresh now) and returns the result.</summary>
    Task<PollResult?> RefreshAsync(CancellationToken ct);

    Task<BriefOutcome> GenerateBriefAsync(CancellationToken ct);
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
        "GET  /api/brief",
        "POST /api/brief",
        "POST /api/refresh",
    ];

    public async Task<ApiResponse> HandleAsync(string method, string path, NameValueCollection query, CancellationToken ct)
    {
        path = "/" + path.Trim('/').ToLowerInvariant();
        var get = method.Equals("GET", StringComparison.OrdinalIgnoreCase);
        var post = method.Equals("POST", StringComparison.OrdinalIgnoreCase);
        return path switch
        {
            "/" or "/api" when get => Ok(new { name = "Crew", version = Version, endpoints = Endpoints }),
            "/api/health" when get => Ok(Health()),
            "/api/team" when get => Ok(host.Settings.Team.Select(m => new { accountId = m.AccountId, name = m.DisplayName })),
            "/api/board" when get => Ok(Board(query["member"])),
            "/api/in-progress" when get => Ok(InProgress(query["member"])),
            "/api/events" when get => Events(query),
            "/api/brief" when get => Brief(),
            "/api/brief" when post => await GenerateBriefAsync(ct),
            "/api/refresh" when post => await RefreshAsync(ct),
            "/api/health" or "/api/team" or "/api/board" or "/api/in-progress" or "/api/events" or "/api/brief" or "/api/refresh" or "/" or "/api" =>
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
            ? Ok(BriefBody(b.Brief, b.Provider, b.Model, b.At))
            : new ApiResponse(404, new { error = "No brief yet. POST /api/brief to generate one." });

    private async Task<ApiResponse> GenerateBriefAsync(CancellationToken ct)
    {
        var o = await host.GenerateBriefAsync(ct);
        return o.Brief is { } b
            ? Ok(BriefBody(b, o.Provider ?? "?", o.Model ?? "?", clock.GetUtcNow()))
            : new ApiResponse(503, new { error = o.Unavailable });
    }

    private static object BriefBody(TeamBrief b, string provider, string model, DateTimeOffset at) => new
    {
        headline = b.Headline,
        members = b.Members,
        risks = b.Risks,
        provider,
        model,
        at,
    };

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
        _ => "notice",
    };
}
