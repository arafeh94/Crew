namespace Crew.Core.Teams;

/// <summary>What a range of the calendar is: one day, a week (Monday first), or the next few hours (the header's mark).</summary>
public enum CalendarSpan { Day, Week, Upcoming }

/// <summary>
/// A stretch of the calendar to read (Graph's calendarView between <see cref="Start"/> and <see cref="End"/>): a day or
/// a week from the user's own local midnights, whatever the clock change does that day (a 23- or 25-hour day, a
/// midnight that doesn't exist), or the next few hours from now. <see cref="First"/> is the first day it shows.
/// </summary>
public sealed record CalendarRange(DateTimeOffset Start, DateTimeOffset End, CalendarSpan Span, DateOnly First)
{
    /// <summary>Days in a week view, and the week's first day.</summary>
    public const int WeekDays = 7;
    public const DayOfWeek WeekStart = DayOfWeek.Monday;

    /// <summary>The range's key: the same stretch, the same key (the service's copy of a read, the views' "this one").</summary>
    public string Key => $"{Span}:{Start.UtcTicks}:{End.UtcTicks}";

    /// <summary>The days it shows, in order (the next few hours: none).</summary>
    public IReadOnlyList<DateOnly> Days => Span switch
    {
        CalendarSpan.Day => [First],
        CalendarSpan.Week => Enumerable.Range(0, WeekDays).Select(First.AddDays).ToList(),
        _ => [],
    };

    /// <summary>An event that is (partly) in it: calendarView's own rule, so a meeting going on at the start counts.</summary>
    public bool Overlaps(CalendarEvent e) => e.Start < End && e.End > Start || e.Start == e.End && e.Start >= Start && e.Start < End;

    /// <summary>One day, local midnight to local midnight.</summary>
    public static CalendarRange Day(DateOnly day, TimeZoneInfo zone) =>
        new(Midnight(day, zone), Midnight(day.AddDays(1), zone), CalendarSpan.Day, day);

    /// <summary>The week (Monday first) that holds <paramref name="day"/>.</summary>
    public static CalendarRange Week(DateOnly day, TimeZoneInfo zone)
    {
        var first = WeekOf(day);
        return new(Midnight(first, zone), Midnight(first.AddDays(WeekDays), zone), CalendarSpan.Week, first);
    }

    /// <summary>From <paramref name="now"/> (to the minute) for <paramref name="hours"/>: the header's mark and the reminders.</summary>
    public static CalendarRange Upcoming(DateTimeOffset now, TimeSpan hours, TimeZoneInfo zone)
    {
        var from = new DateTimeOffset(now.Ticks - now.Ticks % TimeSpan.TicksPerMinute, now.Offset);
        return new(from, from + hours, CalendarSpan.Upcoming, Today(now, zone));
    }

    /// <summary>The Monday of <paramref name="day"/>'s week.</summary>
    public static DateOnly WeekOf(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek - (int)WeekStart + 7) % 7));

    /// <summary>The user's date at <paramref name="now"/>.</summary>
    public static DateOnly Today(DateTimeOffset now, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);

    /// <summary>
    /// A day's local midnight as an instant. Where the clock jumps forward at midnight (no 00:00 that day), the first
    /// moment that exists; where it falls back across midnight, the first of the two.
    /// </summary>
    public static DateTimeOffset Midnight(DateOnly day, TimeZoneInfo zone) => Local(day.ToDateTime(TimeOnly.MinValue), zone);

    /// <summary>A wall-clock time in <paramref name="zone"/> as an instant (a time the clock skipped: moved past the gap).</summary>
    public static DateTimeOffset Local(DateTime wall, TimeZoneInfo zone)
    {
        wall = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        var guard = 0;
        while (zone.IsInvalidTime(wall) && guard++ < 8) wall = wall.AddMinutes(30);
        var offset = zone.IsAmbiguousTime(wall) ? zone.GetAmbiguousTimeOffsets(wall).Max() : zone.GetUtcOffset(wall);
        return new DateTimeOffset(wall, offset);
    }
}
