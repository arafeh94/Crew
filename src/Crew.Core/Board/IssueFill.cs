using System.Text.RegularExpressions;
using Crew.Core.Jira;

namespace Crew.Core.Board;

/// <summary>
/// Issue keys Crew shows a card for (a chat's issue cards) but hasn't read: each read once a session, when its card
/// comes into view. Keys asked for within <see cref="Gather"/> of each other share one search, <see cref="Batch"/> keys
/// at most (<c>key in (…)</c>, only the fields a card shows: <see cref="IJiraClient.SearchCardsAsync"/>); keys Crew has
/// by then (<c>known</c>) aren't asked. What Jira returns goes to <c>found</c> (the app publishes it through the
/// <see cref="IssueHub"/>, which keeps the cards fresh after: nothing here polls) and is kept (<see cref="Held"/>) for
/// cards built later. Keys Jira doesn't return (gone, moved, not permitted) go to <c>missing</c> and stay missing. A
/// search that fails (no network, Jira down, a 429) gives its keys back: asked again when a card comes into view after
/// <see cref="RetryAfter"/>.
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
    private Task? _run;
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

    /// <summary>The search under way (or a finished one): for tests, and for whoever waits on it.</summary>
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
        Task? delay = null;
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
            // Made here, not in the search: a test's clock moving on at once still finds the timer.
            delay = _gather > TimeSpan.Zero ? Task.Delay(_gather, _clock) : Task.CompletedTask;
        }
        var run = RunAsync(delay);
        lock (_gate)
            if (_running) _run = run; // unless it already ran to the end
    }

    private async Task RunAsync(Task delay)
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
                foreach (var some in ask.Chunk(Batch)) await ReadAsync(some).ConfigureAwait(false);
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
    }

    private async Task ReadAsync(IReadOnlyList<string> keys)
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
                if (rest.Count > 0) await ReadAsync(rest).ConfigureAwait(false);
            }
            else if (keys.Count > 1)
            {
                var half = keys.Count / 2;
                await ReadAsync(keys.Take(half).ToList()).ConfigureAwait(false);
                await ReadAsync(keys.Skip(half).ToList()).ConfigureAwait(false);
            }
            else Missing(keys);
            return;
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                foreach (var k in keys) _asked.Remove(k);
                _quietUntil = _clock.GetUtcNow() + RetryAfter;
            }
            _log?.Invoke($"issue cards: couldn't read {keys.Count} issue(s), asked again later: {ex.Message}");
            return;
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
    }

    private void Missing(IReadOnlyList<string> keys)
    {
        lock (_gate) foreach (var k in keys) _gone.Add(k);
        _missing(keys);
    }
}
