using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Polling;
using Crew.Core.Settings;
using Crew.Core.State;

namespace Crew.App.Services;

/// <summary>Owns Crew's services. One per process.</summary>
public sealed class AppHost : Crew.Core.Api.ICrewApiHost
{
    /// <summary>Set by the app to its poll loop, so API refreshes toast like the tray's Refresh now.</summary>
    public Func<Task>? RefreshHook { get; set; }

    public event Action? SettingsReloaded;

    public async Task<PollResult?> RefreshAsync(CancellationToken ct)
    {
        if (RefreshHook is { } hook) await hook();
        else await PollAsync(ct);
        return Last;
    }

    public static AppHost Instance { get; } = new();

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private IRelay _relay = new MissingKeyRelay();

    private AppHost()
    {
        SettingsStore = new SettingsStore(Paths.Settings);
        Settings = SettingsStore.Load();
        State = StateStore.OpenFile(Paths.Db);
        Secrets = new VaultSecretStore();
        ReloadSettings();
    }

    public SettingsStore SettingsStore { get; }
    public CrewSettings Settings { get; private set; }
    public StateStore State { get; }
    public ISecretStore Secrets { get; }
    public IJiraClient Jira { get; private set; } = null!;
    public Poller Poller { get; private set; } = null!;
    public IRelay Relay => _relay;
    public BriefService Briefs { get; private set; } = null!;
    public QuickIssueService QuickIssues { get; private set; } = null!;
    public CommentService Comments { get; private set; } = null!;
    public AssignmentService Assignments { get; private set; } = null!;
    public InsightService Insights { get; private set; } = null!;

    public Task<IssueContext> LoadIssueAsync(string issueKey, CancellationToken ct) => Insights.LoadAsync(issueKey, ct);

    public Task<IssueInsight> AnalyzeIssueAsync(IssueContext ctx, CancellationToken ct) =>
        Insights.AnalyzeAsync(ctx, Settings, DateTimeOffset.UtcNow, ct);

    public async Task<(IssueContext Context, IssueInsight Insight)> InsightAsync(string issueKey, CancellationToken ct)
    {
        var ctx = await LoadIssueAsync(issueKey, ct);
        return (ctx, await AnalyzeIssueAsync(ctx, ct));
    }

    public async Task<Transition> TransitionAsync(string issueKey, string transitionOrStatus, CancellationToken ct)
    {
        var key = issueKey.ToUpperInvariant();
        var available = await Jira.TransitionsAsync(key, ct);
        var t = InsightService.FindTransition(transitionOrStatus, available)
            ?? throw new JiraException(400, $"{key} can't move to \"{transitionOrStatus}\" from its current status. It can move to: {string.Join(", ", available.Select(x => x.ToStatus).Distinct())}.");
        await Jira.TransitionAsync(key, t.Id, ct);
        State.RecordAction(key, "moved", t.ToStatus, Settings.IssueUrl(key), DateTimeOffset.UtcNow);
        ActionTaken?.Invoke();
        _ = RefreshAsync(CancellationToken.None);
        return t;
    }

    public async Task UnassignAsync(string issueKey, CancellationToken ct)
    {
        var key = issueKey.ToUpperInvariant();
        await Jira.AssignAsync(key, null, ct);
        State.RecordAction(key, "unassigned", "", Settings.IssueUrl(key), DateTimeOffset.UtcNow);
        ActionTaken?.Invoke();
        _ = RefreshAsync(CancellationToken.None);
    }

    public Task<IReadOnlyList<JiraIssue>> UnassignedAsync(CancellationToken ct) => Assignments.CandidatesAsync(Settings, ct);

    public async Task AssignAsync(string issueKey, TeamMember member, CancellationToken ct)
    {
        await Assignments.AssignAsync(issueKey, member, ct);
        var key = issueKey.ToUpperInvariant();
        var now = DateTimeOffset.UtcNow;
        State.RecordAction(Crew.Core.State.ActionTaken.TargetOf(null, member.DisplayName), "assigned", key, Settings.IssueUrl(key), now);
        State.RecordAction(key, "assigned", member.DisplayName, Settings.IssueUrl(key), now);
        ActionTaken?.Invoke();
        _ = RefreshAsync(CancellationToken.None);
    }

    public async Task<PostedComment> PostCommentAsync(string issueKey, string text, CancellationToken ct)
    {
        var posted = await Comments.PostAsync(issueKey, text, Settings.Team, ct);
        State.RecordAction(posted.IssueKey, "comment", text.Trim(), posted.Url, DateTimeOffset.UtcNow);
        ActionTaken?.Invoke();
        return posted;
    }

    public void MarkActionDone(string target, string note)
    {
        State.RecordAction(target, "done", note, null, DateTimeOffset.UtcNow);
        ActionTaken?.Invoke();
    }

    /// <summary>Raised after a comment is posted or a card is marked done (from the window or the API).</summary>
    public event Action? ActionTaken;

    public Task<(IssueDraft? Draft, string? Error)> DraftIssueAsync(string text, CancellationToken ct) =>
        QuickIssues.DraftAsync(text, Settings, ct);

    public async Task<CreatedIssue> CreateIssueAsync(IssueDraft draft, CancellationToken ct)
    {
        var created = await QuickIssues.CreateAsync(draft, ct);
        _ = RefreshAsync(CancellationToken.None); // show it on the board if it is already In Progress
        return created;
    }
    public PollResult? Last { get; private set; }

    /// <summary>Raised on a background thread after every poll.</summary>
    public event Action<PollResult>? Polled;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Settings.JiraEmail) && Secrets.Get(SecretNames.Jira) is not null;

    public void ReloadSettings()
    {
        Settings = SettingsStore.Load();
        Jira = new JiraClient(_http, Settings.JiraBaseUrl, Settings.JiraEmail, Secrets.Get(SecretNames.Jira) ?? "");
        Poller = new Poller(Jira, State, () => Settings, TimeProvider.System);

        var old = _relay;
        var key = Secrets.Get(SecretNames.Relay);
        _relay = key is null ? new MissingKeyRelay() : new RelayClient(RelayClient.DefaultEndpoint, key);
        Briefs = new BriefService(_relay);
        QuickIssues = new QuickIssueService(Jira, _relay);
        Comments = new CommentService(Jira);
        Assignments = new AssignmentService(Jira);
        Insights = new InsightService(Jira, _relay);
        if (old is IAsyncDisposable d) _ = d.DisposeAsync().AsTask();
        SettingsReloaded?.Invoke();
    }

    public async Task<PollResult?> PollAsync(CancellationToken ct)
    {
        if (!IsConfigured) return null;
        var r = await Poller.PollAsync(ct);
        Last = r;
        Polled?.Invoke(r);
        return r;
    }

    public async Task<BriefOutcome> GenerateBriefAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var board = State.LoadBoard();
        var comments = await LatestCommentsAsync(board, ct);
        var outcome = await Briefs.GenerateAsync(board, State.RecentEvents(StateStore.FeedLimit, now.AddHours(-24)), Settings, now, ct, comments);
        if (outcome.Brief is { } b)
            State.SaveBrief(JsonSerializer.Serialize(b, BriefService.Json), outcome.Provider ?? "?", outcome.Model ?? "?", now);
        BriefChanged?.Invoke(outcome);
        return outcome;
    }

    public event Action<BriefOutcome>? BriefChanged;

    /// <summary>Latest comments of each board issue for the action cards (4 Jira calls at a time; failures skipped).</summary>
    private async Task<IReadOnlyDictionary<string, IReadOnlyList<IssueComment>>> LatestCommentsAsync(IReadOnlyList<JiraIssue> board, CancellationToken ct)
    {
        var result = new System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<IssueComment>>();
        using var gate = new SemaphoreSlim(4);
        await Task.WhenAll(board.Select(async i =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var d = await Jira.GetIssueAsync(i.Key, ct);
                if (d.Comments.Count > 0) result[i.Key] = d.Comments.OrderBy(c => c.Created).TakeLast(BriefPrompt.CommentsPerIssue).ToList();
            }
            catch (Exception ex) when (ex is JiraException or HttpRequestException or TaskCanceledException) { }
            finally { gate.Release(); }
        }));
        return result;
    }

    public (ActionBrief Brief, string Provider, string Model, DateTimeOffset At)? LastBrief()
    {
        if (State.LoadBrief() is not { } b) return null;
        try
        {
            var brief = JsonSerializer.Deserialize<ActionBrief>(b.Json, BriefService.Json);
            // A brief saved by an older Crew (prose format) has no cards: treat as none.
            return brief is { Cards: not null } ? (brief, b.Provider, b.Model, b.At) : null;
        }
        catch (JsonException) { return null; }
    }

    private sealed class MissingKeyRelay : IRelay
    {
        private const string Error = "Relay key not set — open Settings → AI analysis";
        public Task<IReadOnlyList<RelayProviderModels>> ModelsAsync(CancellationToken ct) => throw new InvalidOperationException(Error);
        public Task<AskResult> AskAsync(AskRequest r, CancellationToken ct) => Task.FromResult(new AskResult(null, null, null, null, Error, 0));
    }
}
