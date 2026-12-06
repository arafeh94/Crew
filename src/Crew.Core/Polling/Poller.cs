using Crew.Core.Board;
using Crew.Core.Changes;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.State;

namespace Crew.Core.Polling;

public class Poller(IJiraClient jira, StateStore state, Func<CrewSettings> settings, TimeProvider clock)
{
    public const int MaxWindowMinutes = 10080; // 7 days
    public const int OverlapMinutes = 2;

    /// <summary>
    /// Unseen histories older than the cursor minus this margin are ignored (they predate the window,
    /// e.g. old history on an issue that just changed). Generous because it compares Jira's clock to
    /// the PC's; the seen table is what guarantees exactly-once.
    /// </summary>
    public static readonly TimeSpan CreatedMargin = TimeSpan.FromMinutes(10);

    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<PollResult> PollAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return await PollCoreAsync(ct); }
        finally { _gate.Release(); }
    }

    private async Task<PollResult> PollCoreAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var s = settings();
        var cursor = state.GetCursor();
        try
        {
            // Searches can succeed anonymously with a bad token (empty results); /myself can't.
            await jira.MyselfAsync(ct);

            if (cursor is null) return await BaselineAsync(s, now, notice: null, ct);

            var gap = now - cursor.Value;
            if (gap.TotalMinutes > MaxWindowMinutes)
            {
                var notice = CrewEvent.Notice(
                    $"Crew was off for more than 7 days; changes before {cursor.Value.ToLocalTime():yyyy-MM-dd} were not checked", now);
                return await BaselineAsync(s, now, notice, ct);
            }

            var minutes = (int)Math.Ceiling(Math.Max(0, gap.TotalMinutes)) + OverlapMinutes;
            var changed = await jira.SearchAsync(Jql.Changes(s.ProjectKeys, minutes), ct);
            var events = new List<CrewEvent>();
            var newHistoryIds = new List<string>();
            var since = cursor.Value - CreatedMargin;
            // Each changed issue's history and comments, read a few issues at a time (one by one took seconds),
            // then gone through in order as before.
            var read = await ReadAllAsync(changed, ct);
            foreach (var (issue, history, comments) in read)
            {
                foreach (var h in history)
                {
                    if (h.Created < since || state.IsSeen(h.Id)) continue;
                    newHistoryIds.Add(h.Id);
                    events.AddRange(ChangeDetector.Detect(issue, h, s));
                }
                // Comments don't appear in the changelog: read separately (above).
                for (var i = 0; i < comments.Count; i++)
                {
                    var c = comments[i];
                    var id = "comment:" + c.Id;
                    if (c.Created < since || state.IsSeen(id)) continue;
                    newHistoryIds.Add(id);
                    if (ChangeDetector.Comment(issue, c, comments.Take(i), s) is { } e) events.Add(e);
                }
            }
            var board = await BoardAfterAsync(s, changed, now, ct);

            events.Sort((a, b) => a.At.CompareTo(b.At));
            state.AddEvents(events);
            state.MarkSeen(newHistoryIds);
            state.SaveBoard(board);
            state.SetCursor(now);

            var toToast = events.Where(e => ChangeDetector.ShouldToast(e, s)).ToList();
            return new PollResult(true, null, false, events, toToast, toToast.Count > PollResult.BatchThreshold, board, now);
        }
        catch (JiraException ex)
        {
            return PollResult.Failed(ex.Message, ex.IsAuth, state.LoadBoard(), now);
        }
        catch (HttpRequestException ex)
        {
            return PollResult.Failed("Can't reach Jira: " + ex.Message, false, state.LoadBoard(), now);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return PollResult.Failed("Jira timed out", false, state.LoadBoard(), now);
        }
    }

    /// <summary>How many issues are read from Jira at the same time during a poll.</summary>
    public const int ParallelReads = 6;

    private async Task<List<(JiraIssue Issue, IReadOnlyList<ChangeHistory> History, IReadOnlyList<JiraComment> Comments)>> ReadAllAsync(
        IReadOnlyList<JiraIssue> issues, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim(ParallelReads);
        var reads = issues.Select(async issue =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var history = jira.ChangelogAsync(issue.Key, ct);
                var comments = jira.CommentsAsync(issue.Key, ct);
                return (issue, await history, await comments);
            }
            finally { gate.Release(); }
        }).ToList();
        return [.. await Task.WhenAll(reads)];
    }

    private async Task<PollResult> BaselineAsync(CrewSettings s, DateTimeOffset now, CrewEvent? notice, CancellationToken ct)
    {
        var changed = await jira.SearchAsync(Jql.Changes(s.ProjectKeys, MaxWindowMinutes), ct);
        var ids = new List<string>();
        foreach (var issue in changed)
            ids.AddRange((await jira.ChangelogAsync(issue.Key, ct)).Select(h => h.Id));
        var board = await FullBoardAsync(s, now, ct);

        var events = notice is null ? new List<CrewEvent>() : [notice];
        state.AddEvents(events);
        state.MarkSeen(ids);
        state.SaveBoard(board);
        state.SetCursor(now);
        return new PollResult(true, null, false, events, [], false, board, now);
    }

    /// <summary>
    /// One issue changed from Crew: read just it with the board's query narrowed to its key, and put it on the saved
    /// board, update it there, or take it off. The next poll still picks up its events (the feed); nothing else is read.
    /// </summary>
    public async Task<IReadOnlyList<JiraIssue>> RefreshIssueAsync(string key, CancellationToken ct)
    {
        var s = settings();
        var fresh = s.Team.Count == 0 || !s.InProgressStatuses.Any(x => !string.IsNullOrWhiteSpace(x))
            ? null
            : (await jira.SearchAsync(BoardPatch.OneIssue(Jql.Board(s.ProjectKeys, s.Team.Select(m => m.AccountId), s.InProgressStatuses), key), ct))
                .FirstOrDefault();
        var board = BoardPatch.With(state.LoadBoard(), key, fresh);
        state.SaveBoard(board);
        return board;
    }

    /// <summary>A whole search of the in-progress board at least this often (catches what the changes can't show: a deleted issue).</summary>
    public static readonly TimeSpan FullBoardEvery = TimeSpan.FromMinutes(15);

    private DateTimeOffset? _fullBoardAt;
    private string? _fullBoardFor;

    /// <summary>
    /// The in-progress board after this poll. The issues that changed were read anyway (full copies): each joins, takes
    /// its place or leaves the saved board by the board's rule, with no search of the board. The board is searched
    /// whole only the first time, after the team, projects or statuses change, and every <see cref="FullBoardEvery"/>.
    /// </summary>
    private async Task<IReadOnlyList<JiraIssue>> BoardAfterAsync(CrewSettings s, IReadOnlyList<JiraIssue> changed, DateTimeOffset now, CancellationToken ct)
    {
        if (_fullBoardFor != BoardFor(s) || _fullBoardAt is not { } at || now - at >= FullBoardEvery) return await FullBoardAsync(s, now, ct);
        if (s.Team.Count == 0 || !s.InProgressStatuses.Any(x => !string.IsNullOrWhiteSpace(x))) return [];
        return BoardPatch.WithChanged(state.LoadBoard(), changed, s.Team.Select(m => m.AccountId).ToHashSet(), s.InProgressStatuses);
    }

    private async Task<IReadOnlyList<JiraIssue>> FullBoardAsync(CrewSettings s, DateTimeOffset now, CancellationToken ct)
    {
        var board = await BoardAsync(s, ct);
        _fullBoardAt = now;
        _fullBoardFor = BoardFor(s);
        return board;
    }

    /// <summary>What the board's query depends on: a change to any of it searches the board whole again.</summary>
    private static string BoardFor(CrewSettings s) =>
        string.Join("|", string.Join(",", s.ProjectKeys), string.Join(",", s.Team.Select(m => m.AccountId)), string.Join(",", s.InProgressStatuses));

    // No team or no "in progress" statuses: no board (an empty "status in ()" is invalid JQL and failed every poll).
    private async Task<IReadOnlyList<JiraIssue>> BoardAsync(CrewSettings s, CancellationToken ct) =>
        s.Team.Count == 0 || !s.InProgressStatuses.Any(x => !string.IsNullOrWhiteSpace(x))
            ? []
            : await jira.SearchAsync(Jql.Board(s.ProjectKeys, s.Team.Select(m => m.AccountId), s.InProgressStatuses), ct);
}
