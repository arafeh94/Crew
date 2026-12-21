using System.Text.RegularExpressions;
using Crew.Core.Jira;

namespace Crew.Core.Board;

/// <summary>
/// Issue keys Crew shows a card for (a chat's issue cards) but hasn't read: each read once a session, when its card
/// comes into view. Keys asked for within <see cref="Gather"/> of each other share one search, <see cref="Batch"/> keys
/// at most (<c>key in (…)</c>, only the fields a card shows: <see cref="IJiraClient.SearchCardsAsync"/>); keys Crew has
/// by then (<c>known</c>) aren't asked. What Jira returns goes to <c>found</c> (the app publishes it through the
/// <see cref="IssueHub"/>, which keeps the cards fresh after: nothing here polls) and is kept (<see cref="Held"/>) for
/// cards built later. Keys Jira doesn't return (gone, moved, not permitted) go to <c>missing</c> and stay missing, as
/// do words that aren't keys (never searched). A search that fails (no network, Jira down, a 429, or a refusal that
/// isn't about a key) stops the run: its keys and those still waiting go back, asked again when a card comes into view
/// after <see cref="RetryAfter"/>.
/// </summary>
public sealed class IssueFill
{
    /// <summary>The most keys in one search.</summary>
    public const int Batch = 50;

    /// <summary>Cards that come into view together (a chat opening, a scroll) share a search within this.</summary>
    public static readonly TimeSpan Gather = TimeSpan.FromMilliseconds(300);

    /// <summary>After a failed search, keys are asked again no sooner than this.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

    private readonly Func<IJiraClient> _jira;
    private readonly Func<string, bool> _known;
    private readonly Action<JiraIssue> _found;
    private readonly Action<IReadOnlyList<string>> _missing;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _gather;
    private readonly Action<string>? _log;

    private readonly object _gate = new();
    private readonly HashSet<string> _asked = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _gone = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, JiraIssue> _held = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _queue = [];
    private Task? _run; // the run under way: set in the lock that starts it, cleared in the one that ends it
    private bool _running;
    private DateTimeOffset _quietUntil = DateTimeOffset.MinValue;

    /// <param name="known">Crew has the issue already (another list read it): not asked.</param>
    /// <param name="found">An issue read (on the search's thread).</param>
    /// <param name="missing">Keys Jira didn't return (on the search's thread).</param>
    /// <param name="gather">How long keys gather before a search (<see cref="Gather"/>).</param>
    public IssueFill(Func<IJiraClient> jira, Func<string, bool> known, Action<JiraIssue> found, Action<IReadOnlyList<string>> missing,
        TimeProvider clock, TimeSpan? gather = null, Action<string>? log = null)
    {
        _jira = jira;
        _known = known;
        _found = found;
        _missing = missing;
        _clock = clock;
        _gather = gather ?? Gather;
        _log = log;
    }

    /// <summary>The run under way (searches and all), done when it ends; done at once when none is: for tests, and for whoever waits on it.</summary>
    public Task Idle
    {
        get { lock (_gate) return _run ?? Task.CompletedTask; }
    }

    /// <summary>The issue as this read it (with every patch since), or null.</summary>
    public JiraIssue? Held(string key)
    {
        lock (_gate) return _held.GetValueOrDefault(key.Trim());
    }

    /// <summary>Jira didn't return it: the card stays key-only.</summary>
    public bool IsMissing(string key)
    {
        lock (_gate) return _gone.Contains(key.Trim());
    }

    /// <summary>A change to an issue (the IssueHub): the copy kept here takes it.</summary>
    public void Apply(IssuePatch patch)
    {
        lock (_gate)
            if (_held.TryGetValue(patch.Key, out var held)) _held[held.Key] = patch.ApplyTo(held);
    }

    /// <summary>Cards for these keys came into view: each key not asked yet this session is read soon.</summary>
    public void Want(IEnumerable<string> keys)
    {
        Task delay;
        TaskCompletionSource done;
        lock (_gate)
        {
            if (_clock.GetUtcNow() < _quietUntil) return; // after a failure: a later look asks again
            foreach (var raw in keys)
            {
                var key = raw.Trim().ToUpperInvariant();
                if (key.Length > 0 && _asked.Add(key)) _queue.Add(key);
            }
            if (_queue.Count == 0 || _running) return; // a search under way takes the queue when it's done
            _running = true;
            // The run is known here, in the lock that starts it: no other Want can start one, or see none, in between.
            done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _run = done.Task;
            // Made here, not in the search: a test's clock moving on at once still finds the timer.
            delay = _gather > TimeSpan.Zero ? Task.Delay(_gather, _clock) : Task.CompletedTask;
        }
        _ = RunAsync(delay, done);
    }

    private async Task RunAsync(Task delay, TaskCompletionSource done)
    {
        try
        {
            await delay.ConfigureAwait(false);
            while (true)
            {
                List<string> keys;
                lock (_gate)
                {
                    if (_queue.Count == 0)
                    {
                        _running = false;
                        _run = null;
                        return;
                    }
                    keys = [.. _queue];
                    _queue.Clear();
                }
                var ask = keys.Where(k => !_known(k)).ToList();
                // Not a key (key in () would be the whole search's error): never an issue, so missing without a search.
                var words = ask.Where(k => !BoardPins.IsKey(k)).ToList();
                if (words.Count > 0) Missing(words);
                var chunks = ask.Where(BoardPins.IsKey).Chunk(Batch).ToList();
                for (var i = 0; i < chunks.Count; i++)
                {
                    var unread = await ReadAsync(chunks[i]).ConfigureAwait(false);
                    if (unread.Count == 0) continue;
                    // Jira failed or asked to slow down: no more searches now. What wasn't read goes back.
                    GiveBack([.. unread, .. chunks.Skip(i + 1).SelectMany(c => c)]);
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _running = false;
                _run = null;
            }
            _log?.Invoke("issue cards: " + ex.Message);
        }
        finally { done.TrySetResult(); }
    }

    /// <summary>
    /// After a failed search: these keys and those waiting are asked again when a card comes into view, no sooner
    /// than <see cref="RetryAfter"/>; the run ends.
    /// </summary>
    private void GiveBack(IReadOnlyList<string> keys)
    {
        int count;
        lock (_gate)
        {
            foreach (var k in keys) _asked.Remove(k);
            foreach (var k in _queue) _asked.Remove(k);
            count = keys.Count + _queue.Count;
            _queue.Clear();
            _quietUntil = _clock.GetUtcNow() + RetryAfter;
            _running = false;
            _run = null;
        }
        _log?.Invoke($"issue cards: {count} issue(s) not read, asked again after {RetryAfter.TotalMinutes:0} min");
    }

    /// <summary>Reads the keys' cards. The keys not read when a search failed (the run stops there); none when all were settled.</summary>
    private async Task<IReadOnlyList<string>> ReadAsync(IReadOnlyList<string> keys)
    {
        IReadOnlyList<JiraIssue> read;
        try
        {
            read = await _jira().SearchCardsAsync(BoardPins.Jql(keys), CancellationToken.None).ConfigureAwait(false);
        }
        catch (JiraException ex) when (ex.Status == 400)
        {
            // One key Jira doesn't know (deleted, moved, not permitted) fails the whole search. The keys its message
            // names are missing and the rest asked again; when it names none, each half on its own, down to one key.
            var named = keys.Where(k => Regex.IsMatch(ex.Message, $@"(?<![A-Za-z0-9_-]){Regex.Escape(k)}(?![0-9])", RegexOptions.IgnoreCase)).ToList();
            if (named.Count > 0)
            {
                Missing(named);
                var rest = keys.Where(k => !named.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList();
                return rest.Count > 0 ? await ReadAsync(rest).ConfigureAwait(false) : [];
            }
            if (keys.Count > 1)
            {
                var half = keys.Count / 2;
                var first = await ReadAsync(keys.Take(half).ToList()).ConfigureAwait(false);
                if (first.Count > 0) return [.. first, .. keys.Skip(half)]; // stopped: the other half isn't asked either
                return await ReadAsync(keys.Skip(half).ToList()).ConfigureAwait(false);
            }
            // One key, and the refusal still names none: it isn't about the key (the query, the site). A failed read,
            // not a missing issue: the halving stops here and the keys are asked again later.
            _log?.Invoke($"issue cards: Jira refused a search without naming a key: {ex.Message}");
            return keys;
        }
        catch (Exception ex)
        {
            _log?.Invoke($"issue cards: couldn't read {keys.Count} issue(s): {ex.Message}");
            return keys;
        }
        var got = new List<JiraIssue>();
        lock (_gate)
            foreach (var i in read)
                if (keys.Contains(i.Key, StringComparer.OrdinalIgnoreCase))
                {
                    _held[i.Key] = i;
                    got.Add(i);
                }
        foreach (var i in got) _found(i);
        var gone = keys.Where(k => got.All(i => !i.Key.Equals(k, StringComparison.OrdinalIgnoreCase))).ToList();
        if (gone.Count > 0) Missing(gone);
        _log?.Invoke($"issue cards: read {got.Count} of {keys.Count} issue(s)");
        return [];
    }

    private void Missing(IReadOnlyList<string> keys)
    {
        lock (_gate) foreach (var k in keys) _gone.Add(k);
        _missing(keys);
    }
}
