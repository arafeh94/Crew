using Crew.Core.Jira;

namespace Crew.Core.Board;

/// <summary>A Watch or Unwatch made in Crew: the issue as it was then, whether it's now watched, and when.</summary>
public sealed record WatchEdit(JiraIssue Issue, bool On, DateTimeOffset At);

/// <summary>
/// The issues the user watches in Jira, for Home's Watching card. Unlike a pinned issue, a watched one also stays in its
/// usual card (its person, status or epic), so each person's card still shows all their work.
/// </summary>
public static class BoardWatches
{
    /// <summary>The watched issues the card lists. Jira watches for the user what they create or comment on, so these run to hundreds.</summary>
    public const string Jql = "watcher = currentUser() AND statusCategory != Done ORDER BY updated DESC";

    /// <summary>The done ones, read as keys only: they aren't listed, but their row's menu says Unwatch.</summary>
    public const string DoneJql = "watcher = currentUser() AND statusCategory = Done ORDER BY updated DESC";

    public const int Max = 1000;

    /// <summary>How long a Watch or Unwatch made here wins over Jira's search, whose index lags a moment behind it.</summary>
    public static readonly TimeSpan EditHolds = TimeSpan.FromMinutes(2);

    /// <summary>Jira's list with the watches just made here added and those just dropped left out.</summary>
    public static IReadOnlyList<JiraIssue> With(IReadOnlyList<JiraIssue> jira, IEnumerable<WatchEdit> edits, DateTimeOffset now)
    {
        var list = jira.ToList();
        foreach (var e in edits.Where(e => now - e.At < EditHolds))
        {
            var at = list.FindIndex(i => i.Key.Equals(e.Issue.Key, StringComparison.OrdinalIgnoreCase));
            if (e.On && at < 0) list.Insert(0, e.Issue);
            else if (!e.On && at >= 0) list.RemoveAt(at);
        }
        return list;
    }

    /// <summary>
    /// Whether an issue left Jira's open list without an Unwatch made here: it was finished, or unwatched in Jira, and
    /// only the done list tells which.
    /// </summary>
    public static bool Left(IEnumerable<JiraIssue> before, IEnumerable<JiraIssue> now, IReadOnlyDictionary<string, WatchEdit> edits)
    {
        var still = now.Select(i => i.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return before.Any(i => !still.Contains(i.Key) && !(edits.TryGetValue(i.Key, out var e) && !e.On));
    }

    /// <summary>The ones the Watching card lists: not done, and not of a retired type.</summary>
    public static IReadOnlyList<JiraIssue> Open(IReadOnlyList<JiraIssue> watched) =>
        BoardFilter.Live(watched).Where(i => !IsDone(i)).ToList();

    public static bool IsDone(JiraIssue i) => string.Equals(i.StatusCategory, "done", StringComparison.OrdinalIgnoreCase);
}
