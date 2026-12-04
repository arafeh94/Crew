namespace Crew.Core.Teams;

/// <summary>
/// The user's time worked today on the Teams clock, kept current between reads of Teams: the last total known (from
/// Teams, or rolled forward here at each clock click), plus the time since then while clocked in and not on a break.
/// A new day starts from zero. Thread-safe: Teams is read on a timer, clicks come from the UI.
/// </summary>
public sealed class DayTotal
{
    private readonly object _lock = new();
    private readonly TimeZoneInfo? _zone;
    private TimeSpan _worked;
    private DateTimeOffset _at = DateTimeOffset.MinValue;

    /// <param name="zone">
    /// Where the day starts: midnight in this zone, with the offset that held at midnight (on a daylight-saving change
    /// day it differs from the current one). Null: midnight in the offset of the time passed in.
    /// </param>
    public DayTotal(TimeZoneInfo? zone = null) => _zone = zone;

    private DateTimeOffset Midnight(DateTimeOffset now)
    {
        if (_zone is null) return now - now.TimeOfDay;
        var date = TimeZoneInfo.ConvertTime(now, _zone).Date;
        return new DateTimeOffset(date, _zone.GetUtcOffset(date));
    }

    /// <summary>Teams' own total for today (every card, breaks left out), as of <paramref name="at"/>.</summary>
    public void Set(TimeSpan worked, DateTimeOffset at)
    {
        lock (_lock) (_worked, _at) = (worked, at);
    }

    /// <summary>Worked today at <paramref name="now"/>, with this open card (null: clocked out).</summary>
    public TimeSpan At(TimeCard? card, DateTimeOffset now)
    {
        lock (_lock)
        {
            var midnight = Midnight(now);
            var worked = _at >= midnight ? _worked : TimeSpan.Zero;
            var from = _at > midnight ? _at : midnight;
            if (card is { OnBreak: false })
            {
                var since = card.ClockedInAt > from ? card.ClockedInAt : from;
                if (now > since) worked += now - since;
            }
            return worked;
        }
    }

    /// <summary>
    /// Call just before the card changes (clock in, out, a break starting or ending): banks the time worked so far
    /// under the card that was true until now.
    /// </summary>
    public void Roll(TimeCard? card, DateTimeOffset now)
    {
        lock (_lock) (_worked, _at) = (At(card, now), now);
    }
}
