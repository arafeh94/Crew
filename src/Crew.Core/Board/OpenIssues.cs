using Crew.Core.Issues;
using Crew.Core.Jira;

namespace Crew.Core.Board;

/// <summary>
/// The projects' open issues, kept once for every list that offers them: the epic picker, the links' issue search, New
/// issue's @epic and similar issues, the role counts. A change made in Crew is in it at once (<see cref="Add"/>,
/// <see cref="Apply"/>); <see cref="CheckAsync"/> brings the rest when a list opens: it asks Jira for the open issues'
/// keys and update times, drops the ones that are gone (done, deleted, moved away) and reads only the new and changed.
/// </summary>
public sealed class OpenIssues(Func<IJiraClient> jira, Func<IReadOnlyList<string>> projects, TimeProvider clock)
{
    /// <summary>The most issues kept, the most recently updated first.</summary>
    public const int Max = 1000;

    /// <summary>Lists opened one after the other share a check this fresh.</summary>
    public static readonly TimeSpan CheckedFor = TimeSpan.FromSeconds(3);

    /// <summary>Jira's search can trail a change by seconds: for this long, one made here wins over a copy from before it.</summary>
    public static readonly TimeSpan LocalFor = TimeSpan.FromSeconds(60);

    private const int KeysPerRead = 100;

    private readonly object _gate = new();
    private string _for = "";
    private IReadOnlyList<JiraIssue>? _list;
    private Task<IReadOnlyList<JiraIssue>>? _loading, _checking;
    private DateTimeOffset _checkedAt = DateTimeOffset.MinValue;

    /// <summary>Changes made here lately: the issue as it is now (null: no longer open) and the update time Jira had before it.</summary>
    private readonly Dictionary<string, (DateTimeOffset At, JiraIssue? Now, DateTimeOffset Before)> _local = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The list changed (any thread). Not raised by a check that found nothing.</summary>
    public event Action? Changed;

    /// <summary>The list as kept, or null when it isn't read yet (or the projects changed since).</summary>
    public IReadOnlyList<JiraIssue>? Kept
    {
        get { lock (_gate) return _list is not null && _for == Projects() ? _list : null; }
    }

    private string Projects() => string.Join(",", projects());

    private static string Jql(IReadOnlyList<string> projects) =>
        $"project in ({string.Join(", ", projects.Select(k => '"' + k + '"'))}) AND statusCategory != Done ORDER BY updated DESC";

    /// <summary>The list: the kept one at once, or the first read (shared by everyone who asks meanwhile).</summary>
    public Task<IReadOnlyList<JiraIssue>> ListAsync()
    {
        lock (_gate)
        {
            var keys = projects().ToList();
            var now = string.Join(",", keys);
            if (_list is { } kept && _for == now) return Task.FromResult(kept);
            if (_loading is not null && _for == now) return _loading;
            if (keys.Count == 0) return Task.FromResult<IReadOnlyList<JiraIssue>>([]);
            _for = now;
            _list = null;
            return _loading = Task.Run(() => LoadAsync(keys, now));
        }
    }

    private async Task<IReadOnlyList<JiraIssue>> LoadAsync(IReadOnlyList<string> keys, string forProjects)
    {
        try
        {
            var read = await jira().SearchAsync(Jql(keys), CancellationToken.None, Max);
            lock (_gate)
            {
                if (_for != forProjects) return read; // the projects changed meanwhile: not the list any more
                _list = WithLocal(read);
                _checkedAt = clock.GetUtcNow();
                read = _list;
            }
            Changed?.Invoke();
            return read;
        }
        finally { lock (_gate) if (_for == forProjects) _loading = null; }
    }

    /// <summary>
    /// The list as Jira has it now; the very same one when nothing changed. One small search, and one more for the
    /// issues that are new or changed. Lists that open together share it.
    /// </summary>
    public Task<IReadOnlyList<JiraIssue>> CheckAsync()
    {
        if (Kept is not { } kept) return ListAsync();
        lock (_gate)
        {
            if (_checking is { } running) return running;
            if (clock.GetUtcNow() - _checkedAt < CheckedFor) return Task.FromResult(_list ?? kept);
            var (keys, forProjects) = (projects().ToList(), _for);
            return _checking = Task.Run(() => ReadChangesAsync(keys, forProjects, kept));
        }
    }

    private async Task<IReadOnlyList<JiraIssue>> ReadChangesAsync(IReadOnlyList<string> keys, string forProjects, IReadOnlyList<JiraIssue> kept)
    {
        try
        {
            var jql = Jql(keys);
            var open = await jira().UpdatedKeysAsync(jql, CancellationToken.None);
            var held = kept.ToDictionary(i => i.Key, i => i.Updated, StringComparer.OrdinalIgnoreCase);
            var ask = open.Where(o => !(held.TryGetValue(o.Key, out var at) && at == o.Updated)).Select(o => o.Key).ToList();
            var fresh = new Dictionary<string, JiraIssue>(StringComparer.OrdinalIgnoreCase);
            foreach (var some in ask.Chunk(KeysPerRead))
                foreach (var i in await jira().SearchAsync(BoardPatch.Keys(jql, some), CancellationToken.None)) fresh[i.Key] = i;

            IReadOnlyList<JiraIssue> result;
            bool changed;
            lock (_gate)
            {
                if (_for != forProjects || _list is not { } before) return _list ?? kept; // read again or dropped meanwhile
                var now = before.ToDictionary(i => i.Key, StringComparer.OrdinalIgnoreCase);
                var asked = ask.ToHashSet(StringComparer.OrdinalIgnoreCase);
                // Jira's order (newest change first). An issue asked about and not returned was closed or deleted just now.
                var list = open.Select(o => fresh.GetValueOrDefault(o.Key) ?? (asked.Contains(o.Key) ? null : now.GetValueOrDefault(o.Key)))
                    .OfType<JiraIssue>().ToList();
                // Cut short at the limit, what it leaves out isn't known to be gone.
                if (open.Count >= Max) list.AddRange(before.Where(b => open.All(o => !o.Key.Equals(b.Key, StringComparison.OrdinalIgnoreCase))));
                result = WithLocal(list);
                changed = !result.SequenceEqual(before, ReferenceEqualityComparer.Instance);
                if (changed) _list = result;
                else result = before;
                _checkedAt = clock.GetUtcNow();
            }
            if (changed) Changed?.Invoke();
            return result;
        }
        finally { lock (_gate) _checking = null; }
    }

    /// <summary>Jira's list with the changes made here lately that it may not have yet. Called inside the lock.</summary>
    private IReadOnlyList<JiraIssue> WithLocal(IReadOnlyList<JiraIssue> read)
    {
        var since = clock.GetUtcNow() - LocalFor;
        foreach (var old in _local.Where(l => l.Value.At < since).Select(l => l.Key).ToList()) _local.Remove(old);
        if (_local.Count == 0) return read;
        var list = read.ToList();
        foreach (var (key, (_, now, before)) in _local)
        {
            if (!Ours(key)) continue; // the projects changed since
            var at = list.FindIndex(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (at >= 0 && list[at].Updated > before && !ReferenceEquals(list[at], now)) continue; // Jira's copy is from after it
            if (now is null) { if (at >= 0) list.RemoveAt(at); }
            else if (at >= 0) list[at] = now;
            else list.Insert(0, now);
        }
        return list;
    }

    private bool Ours(string key) => projects().Contains(key[..Math.Max(0, key.LastIndexOf('-'))], StringComparer.OrdinalIgnoreCase);

    /// <summary>An issue just created in Crew: in every list at once, before Jira's search knows it.</summary>
    public void Add(JiraIssue created)
    {
        if (!Ours(created.Key)) return;
        lock (_gate)
        {
            _local[created.Key] = (clock.GetUtcNow(), created, DateTimeOffset.MinValue);
            if (_list is null) return; // a first read takes it from _local
            _list = [created, .. _list.Where(i => !i.Key.Equals(created.Key, StringComparison.OrdinalIgnoreCase))];
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// A change to an issue, made here or read from Jira (<see cref="IssueHub"/>): its kept copy takes it, and leaves
    /// when the issue is done. The copy keeps its own update time, so the next check still reads the issue whole
    /// (a patch doesn't carry everything: its type, its roles).
    /// </summary>
    public void Apply(IssuePatch patch) => Change(patch.Key,
        i => "done".Equals(patch.StatusCategory, StringComparison.OrdinalIgnoreCase) ? null : (patch with { Updated = null }).ApplyTo(i));

    /// <summary>A people field changed in Crew: the kept copy follows, so the roles dropdown's counts do too.</summary>
    public void SetRole(string key, string fieldId, string? accountId, string? displayName) =>
        Change(key, i => RoleCounts.With(i, fieldId, accountId, displayName));

    private void Change(string key, Func<JiraIssue, JiraIssue?> change)
    {
        lock (_gate)
        {
            if (_list?.FirstOrDefault(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) is not { } held) return;
            var now = change(held);
            if (now == held) return;
            _local[held.Key] = (clock.GetUtcNow(), now, _local.TryGetValue(held.Key, out var l) && l.Before == DateTimeOffset.MinValue ? l.Before : held.Updated);
            _list = BoardPatch.With(_list, held.Key, now);
        }
        Changed?.Invoke();
    }

    /// <summary>Drops the list: read whole again on next use (Home's refresh, a people field the kept copies don't hold).</summary>
    public void Forget()
    {
        lock (_gate) { _list = null; _for = ""; _loading = null; }
    }
}
