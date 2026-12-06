using Crew.Core.Jira;

namespace Crew.Core.Board;

/// <summary>
/// Keeps a board that's in memory up to date by asking Jira only what changed: first the keys of the issues updated
/// since the last look, with when (one small search), then only the ones whose update time isn't the one Crew holds,
/// with the board's own query narrowed to them. One call when nothing changed, two when something did.
/// </summary>
/// <param name="jira">The client now (Settings can replace it).</param>
public sealed class BoardRefresh(Func<IJiraClient> jira, TimeProvider clock)
{
    /// <summary>Past this since the last look, the board is searched whole again (a long sleep, a lost connection).</summary>
    public static readonly TimeSpan LongestGap = TimeSpan.FromMinutes(60);

    /// <summary>Jira's search counts in minutes and its index can trail a change by seconds: each look reaches this far back.</summary>
    public const int OverlapMinutes = 2;

    private readonly Dictionary<string, DateTimeOffset> _seen = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? _last;

    /// <param name="Asked">The keys read again (empty: nothing changed).</param>
    /// <param name="Fresh">Jira's copies of those still on the board.</param>
    /// <param name="Board">The board with them in place; the issues that left are gone.</param>
    public sealed record Result(IReadOnlyList<string> Asked, IReadOnlyList<JiraIssue> Fresh, IReadOnlyList<JiraIssue> Board);

    /// <summary>The board was just searched whole: changes are counted from now.</summary>
    public void Searched(DateTimeOffset at)
    {
        _last = at;
        _seen.Clear();
    }

    /// <summary>True when the next look can't be a small one (never searched, or too long ago): search the board whole.</summary>
    public bool NeedsFullSearch => _last is not { } last || clock.GetUtcNow() - last > LongestGap;

    /// <summary>
    /// One look: what changed in <paramref name="projects"/> since the last one, then those issues read with
    /// <paramref name="boardJql"/> narrowed to them. Null when the board needs a whole search instead.
    /// </summary>
    public async Task<Result?> CheckAsync(IReadOnlyList<string> projects, string boardJql, IReadOnlyList<JiraIssue> board, CancellationToken ct)
    {
        if (NeedsFullSearch || _last is not { } last) return null;
        var now = clock.GetUtcNow();
        var minutes = (int)Math.Ceiling(Math.Max(0, (now - last).TotalMinutes)) + OverlapMinutes;
        var recent = await jira().UpdatedKeysAsync(Jql.Changes(projects, minutes), ct);
        _last = now;
        var asked = Changed(recent, board);
        if (asked.Count == 0) return new Result([], [], board);
        var fresh = await jira().SearchAsync(BoardPatch.Keys(boardJql, asked), ct);
        return new Result(asked, fresh, BoardPatch.WithMany(board, asked, fresh));
    }

    /// <summary>
    /// The keys whose update time is neither the board's copy's nor the one met at an earlier look (an issue off the
    /// board is asked about once per change, not at every look of the window).
    /// </summary>
    internal IReadOnlyList<string> Changed(IReadOnlyList<(string Key, DateTimeOffset Updated)> recent, IReadOnlyList<JiraIssue> board)
    {
        var held = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in board) held.TryAdd(i.Key, i.Updated);
        var changed = recent
            .Where(r => !(held.TryGetValue(r.Key, out var h) && h == r.Updated) && !(_seen.TryGetValue(r.Key, out var s) && s == r.Updated))
            .Select(r => r.Key).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // Remember only what the window still returns, so this stays small.
        var keep = recent.Select(r => r.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in _seen.Keys.Where(k => !keep.Contains(k)).ToList()) _seen.Remove(gone);
        foreach (var (key, updated) in recent) _seen[key] = updated;
        return changed;
    }
}
