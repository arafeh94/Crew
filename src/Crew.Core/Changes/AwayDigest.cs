namespace Crew.Core.Changes;

/// <summary>
/// While nobody is at the PC, notifications add up into one instead of one Windows notification each: Windows queues
/// those and, on your return, shows them one after another for minutes. An away period runs from the last key press
/// or mouse move on the PC; the first notification after you're back starts showing them one by one again.
/// </summary>
public sealed class AwayDigest
{
    /// <summary>No input for this long counts as away.</summary>
    public static readonly TimeSpan AwayAfter = TimeSpan.FromMinutes(15);

    /// <summary>The idle start is worked out again each time (now minus idle): this much drift is the same period.</summary>
    private static readonly TimeSpan SamePeriod = TimeSpan.FromMinutes(1);

    /// <summary>The newest titles shown in the summary's body.</summary>
    public const int Latest = 3;

    private readonly object _gate = new();
    private readonly List<string> _titles = [];
    private DateTimeOffset? _since;
    private int _count;

    /// <summary>
    /// Counts a notification while away. Returns the summary to show in its place, or null when someone is at the PC
    /// (show it as usual).
    /// </summary>
    /// <param name="count">How many notifications it stands for: a batch ("7 team updates") counts 7.</param>
    /// <param name="idle">Time since the last input on the PC.</param>
    public (string Title, string Body)? Add(string title, int count, TimeSpan idle, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (idle < AwayAfter)
            {
                Reset(null);
                return null;
            }
            var since = now - idle;
            if (_since is not { } started || (since - started).Duration() > SamePeriod) Reset(since);
            _count += Math.Max(1, count);
            _titles.Add(title);
            return Text();
        }
    }

    private void Reset(DateTimeOffset? since)
    {
        _since = since;
        _count = 0;
        _titles.Clear();
    }

    private (string Title, string Body) Text()
    {
        var title = $"{_count} notification{(_count == 1 ? "" : "s")} while you were away";
        var body = string.Join("\n", Enumerable.Reverse(_titles).Take(Latest));
        return (title, body);
    }
}
