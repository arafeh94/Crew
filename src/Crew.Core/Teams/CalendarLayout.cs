namespace Crew.Core.Teams;

/// <summary>
/// An event's block on one day of the time grid: its id (and the day: a meeting across midnight has a block on each
/// day), where it starts and ends in minutes from that day's midnight on the wall clock (cut to the day), and its column
/// among the events it overlaps (<see cref="Column"/> of <see cref="Columns"/>, side by side).
/// </summary>
public sealed record DayBlock(CalendarEvent Event, DateOnly Day, double From, double To, int Column, int Columns)
{
    /// <summary>The block's key in the grid: the occurrence and the day.</summary>
    public string Key => $"{Event.Id}|{Day.DayNumber}";
}

/// <summary>
/// The tab's time grid: which events show on a day, as all-day items or as blocks placed by their time, and how
/// overlapping blocks share the day's width (the usual calendar layout: each group of overlapping meetings split into
/// as many columns as it needs at most, each meeting in the first column free when it starts).
/// </summary>
public static class CalendarLayout
{
    public const double DayMinutes = 24 * 60;

    /// <summary>A block is drawn at least this many minutes tall, so a 5-minute meeting has room for its name: its overlaps count that.</summary>
    public const double MinMinutes = 20;

    /// <summary>The all-day events on <paramref name="day"/> (a multi-day one on each of its days).</summary>
    public static IReadOnlyList<CalendarEvent> AllDay(IEnumerable<CalendarEvent> events, DateOnly day, TimeZoneInfo zone)
    {
        var start = CalendarRange.Midnight(day, zone);
        var end = CalendarRange.Midnight(day.AddDays(1), zone);
        return CalendarAgenda.Ordered(events.Where(e => e.IsAllDay && e.Start < end && e.End > start));
    }

    /// <summary>
    /// The timed events' blocks on <paramref name="day"/>, in minutes of the day's wall clock, cut to the day, with
    /// their columns. Events that only touch the day's midnight (one ending at 00:00) aren't on it.
    /// </summary>
    public static IReadOnlyList<DayBlock> Blocks(IEnumerable<CalendarEvent> events, DateOnly day, TimeZoneInfo zone)
    {
        var dayStart = CalendarRange.Midnight(day, zone);
        var dayEnd = CalendarRange.Midnight(day.AddDays(1), zone);
        var parts = new List<(CalendarEvent E, double From, double To)>();
        foreach (var e in events)
        {
            if (e.IsAllDay) continue;
            var onDay = e.Start < dayEnd && e.End > dayStart || e.Start == e.End && e.Start >= dayStart && e.Start < dayEnd;
            if (!onDay) continue;
            var from = e.Start <= dayStart ? 0 : Minutes(e.Start, day, zone);
            var to = e.End >= dayEnd ? DayMinutes : Minutes(e.End, day, zone);
            if (to < from) to = from;
            parts.Add((e, from, to));
        }
        var placed = Columns(parts.Select(p => (Key: p.E.Id, p.From, p.To)).ToList());
        return parts
            .Select(p => new DayBlock(p.E, day, p.From, p.To, placed[p.E.Id].Column, placed[p.E.Id].Columns))
            .OrderBy(b => b.From).ThenBy(b => b.Column).ToList();
    }

    /// <summary>
    /// Side-by-side columns for items on one day (minutes): items that overlap (each at least <see cref="MinMinutes"/>
    /// long here) go into groups; in a group each item takes the first column free at its start, and the group's items
    /// all share its column count. Items that only touch (one ends when the next starts) don't overlap.
    /// </summary>
    public static Dictionary<string, (int Column, int Columns)> Columns(IReadOnlyList<(string Key, double From, double To)> items)
    {
        var result = new Dictionary<string, (int, int)>();
        var ordered = items.OrderBy(i => i.From).ThenByDescending(i => i.To).ThenBy(i => i.Key, StringComparer.Ordinal).ToList();
        var group = new List<(string Key, int Column)>();
        var ends = new List<double>(); // each column's last end in the group
        var groupEnd = double.MinValue;
        void Close()
        {
            foreach (var (key, column) in group) result[key] = (column, ends.Count);
            group.Clear();
            ends.Clear();
        }
        foreach (var (key, from, to) in ordered)
        {
            var end = Math.Max(to, from + MinMinutes);
            if (group.Count > 0 && from >= groupEnd)
            {
                Close();
                groupEnd = double.MinValue;
            }
            var column = ends.FindIndex(e => e <= from);
            if (column < 0)
            {
                ends.Add(end);
                column = ends.Count - 1;
            }
            else ends[column] = end;
            group.Add((key, column));
            groupEnd = Math.Max(groupEnd, end);
        }
        Close();
        return result;
    }

    /// <summary>Minutes from <paramref name="day"/>'s midnight on the wall clock in <paramref name="zone"/> (a 25-hour day's last hour past 1440 is cut by the caller).</summary>
    public static double Minutes(DateTimeOffset t, DateOnly day, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(t, zone).DateTime;
        var minutes = (local - day.ToDateTime(TimeOnly.MinValue)).TotalMinutes;
        return Math.Clamp(minutes, 0, DayMinutes);
    }
}
