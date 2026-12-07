using System.Globalization;
using Crew.Core.Board;
using Crew.Core.State;

namespace Crew.Core.Activity;

/// <summary>The Activity header's tabs: every event, or status changes only.</summary>
public enum ActivityTab { All, Status }

/// <summary>
/// One row of the Activity feed. Several comments or replies in a row by the same person on the same issue fold into
/// one item: <see cref="Latest"/> is the newest, <see cref="Count"/> how many it stands for.
/// </summary>
/// <param name="Key">Stable id for the row's element, unique in the feed: the oldest event of the fold, so a new reply
/// that folds in keeps the same key and only that row's "+N" changes ("|Kind" added when one Jira change holds several).</param>
public sealed record ActivityItem(string Key, CrewEvent Latest, int Count)
{
    public bool IsStatus => Latest.Kind is EventKind.Started or EventKind.StatusChanged;
    public bool IsMessage => Latest.Kind is EventKind.Commented or EventKind.Replied;

    /// <summary>"PROJ-1127" becomes "1127".</summary>
    public string IssueNumber => Latest.IssueKey[(Latest.IssueKey.LastIndexOf('-') + 1)..];

    /// <summary>The Jira comment id of the newest message ("comment:10234" gives "10234"), for opening it.</summary>
    public string? CommentId => IsMessage && Latest.HistoryId.StartsWith("comment:", StringComparison.Ordinal)
        ? Latest.HistoryId["comment:".Length..]
        : null;

    /// <summary>The newest message's text as a short quote, or null when it has none (an image-only comment).</summary>
    public string? Quote => IsMessage ? ActivityFeed.Quote(Latest.To) : null;

    /// <summary>The verb before the pills: "Replied", "Commented", "Assigned", "Unassigned", "Started".</summary>
    public string Verb => Latest.Kind switch
    {
        EventKind.Replied => "Replied",
        EventKind.Commented => "Commented",
        EventKind.Assigned => "Assigned",
        EventKind.Unassigned => "Unassigned",
        EventKind.Started => "Started",
        _ => "",
    };
}

/// <summary>A day heading ("Today", "Yesterday", "Mon 2 Dec") and its rows, newest first.</summary>
public sealed record ActivityDay(string Label, DateOnly Date, IReadOnlyList<ActivityItem> Items);

/// <summary>Turns the stored events into the Activity feed's rows and day groups. No UI: MainWindow draws the result.</summary>
public static class ActivityFeed
{
    /// <summary>Rows shown at first and added by each "More".</summary>
    public const int PageSize = 20;

    /// <summary>Characters of a message kept in its quote pill.</summary>
    public const int QuoteLength = 17;

    /// <summary>
    /// Folds runs of messages (same kind, issue, person and author, next to each other) into one item.
    /// <paramref name="newestFirst"/> is the order <c>StateStore.RecentEvents</c> returns.
    /// </summary>
    public static IReadOnlyList<ActivityItem> Fold(IEnumerable<CrewEvent> newestFirst)
    {
        var items = new List<ActivityItem>();
        foreach (var e in newestFirst)
        {
            if (items.Count > 0 && SameRun(items[^1].Latest, e))
            {
                var last = items[^1];
                items[^1] = last with { Key = e.HistoryId, Count = last.Count + 1 }; // e is older: it becomes the key
                continue;
            }
            items.Add(new ActivityItem(e.HistoryId, e, 1));
        }
        // One Jira change can hold several events (a reassignment is "Unassigned" and "Assigned" under one history
        // id). Each row needs its own key: two rows sharing one kept element showed one of them as a blank gap.
        var used = new HashSet<string>();
        for (var i = 0; i < items.Count; i++)
        {
            var key = items[i].Key;
            if (used.Add(key)) continue;
            var unique = $"{key}|{items[i].Latest.Kind}";
            for (var n = 2; !used.Add(unique); n++) unique = $"{key}|{items[i].Latest.Kind}|{n}";
            items[i] = items[i] with { Key = unique };
        }
        return items;
    }

    private static bool SameRun(CrewEvent newer, CrewEvent older) =>
        newer.Kind is EventKind.Commented or EventKind.Replied
        && older.Kind == newer.Kind
        && older.IssueKey == newer.IssueKey
        && older.Member.AccountId == newer.Member.AccountId
        && older.Actor?.AccountId == newer.Actor?.AccountId;

    /// <summary>Whether a row shows under a tab. Crew's own notices show under All only.</summary>
    public static bool Shows(ActivityItem item, ActivityTab tab) => tab == ActivityTab.All || item.IsStatus;

    /// <summary>Groups rows (newest first) under day headings in <paramref name="zone"/>.</summary>
    public static IReadOnlyList<ActivityDay> ByDay(IEnumerable<ActivityItem> items, DateTimeOffset now, TimeZoneInfo zone)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).Date);
        return items
            .GroupBy(i => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(i.Latest.At, zone).Date))
            .Select(g => new ActivityDay(DayLabel(g.Key, today), g.Key, g.ToList()))
            .ToList();
    }

    public static string DayLabel(DateOnly day, DateOnly today) =>
        day == today ? "Today"
        : day == today.AddDays(-1) ? "Yesterday"
        : day.ToString("ddd d MMM", CultureInfo.InvariantCulture);

    /// <summary>The time on the right of a row: "now", "5m", "2h", "1d" (no "ago": the column says it).</summary>
    public static string Time(DateTimeOffset at, DateTimeOffset now) =>
        now - at < TimeSpan.FromMinutes(1) ? "now" : BoardView.FormatDuration(now - at);

    /// <summary>A message as a one-line quote: whitespace collapsed, cut at <see cref="QuoteLength"/> with "…".</summary>
    public static string? Quote(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var one = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var cut = one.Length > QuoteLength ? one[..QuoteLength].TrimEnd() + "…" : one;
        return "“" + cut + "”";
    }

    /// <summary>What follows the verb of a folded message row: "+3" after a quote, or "2×" when there is no quote.</summary>
    public static string? FoldLabel(ActivityItem item) =>
        item.Count <= 1 ? null
        : item.Quote is null ? item.Count.ToString(CultureInfo.InvariantCulture) + "×"
        : "+" + (item.Count - 1).ToString(CultureInfo.InvariantCulture);
}
