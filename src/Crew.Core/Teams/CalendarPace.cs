namespace Crew.Core.Teams;

/// <summary>
/// How often Crew reads the calendar (Outlook's reads aren't under Teams' once-a-day rule for chats, but light all the
/// same): a range on screen when its dropdown or tab opens (unless read in the last <see cref="OpenFresh"/>), then at
/// most every <see cref="Every"/> while it shows; the next few hours every <see cref="Every"/> for the header's mark and
/// the reminders. A 429 waits Outlook's Retry-After, then reads <see cref="Slow"/> times less often (doubling with each
/// 429, <see cref="SlowMax"/> at most) for <see cref="SlowFor"/>. Thread-safe: the background read and the views ask it.
/// </summary>
public sealed class CalendarPace
{
    /// <summary>A range shown is read again at most this often; the next hours are read this often.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

    /// <summary>Opening a view reads its range unless it was read this recently.</summary>
    public static readonly TimeSpan OpenFresh = TimeSpan.FromMinutes(1);

    /// <summary>The next hours the background read covers (the header's mark looks 10 minutes ahead, reminders 10 at most).</summary>
    public static readonly TimeSpan Ahead = TimeSpan.FromHours(4);

    public const int SlowMax = 8;
    public static readonly TimeSpan SlowFor = TimeSpan.FromMinutes(30);

    private readonly object _gate = new();
    private DateTimeOffset _quietUntil, _slowUntil;
    private int _slow = 1;

    /// <summary>Until when Outlook asked Crew not to read (a 429's Retry-After).</summary>
    public DateTimeOffset QuietUntil { get { lock (_gate) return _quietUntil; } }

    /// <summary>How many times less often Crew reads now (1: as usual).</summary>
    public int Slow(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (now >= _slowUntil) _slow = 1;
            return _slow;
        }
    }

    /// <summary>Crew may ask Outlook now (no Retry-After running).</summary>
    public bool MayAsk(DateTimeOffset now) => now >= QuietUntil;

    /// <summary>A read last done at <paramref name="last"/> is due again at <paramref name="now"/>, every <paramref name="every"/> (slowed after a 429).</summary>
    public bool Due(DateTimeOffset? last, DateTimeOffset now, TimeSpan every) =>
        MayAsk(now) && (last is not { } l || now - l >= every * Slow(now));

    /// <summary>A view opened on a range read at <paramref name="last"/>: read it now unless that was in the last <see cref="OpenFresh"/>.</summary>
    public bool DueOnOpen(DateTimeOffset? last, DateTimeOffset now) => Due(last, now, OpenFresh);

    /// <summary>Outlook said 429: quiet for its Retry-After (else 30 s), then slower for a while.</summary>
    public void Throttled(TimeSpan? retryAfter, DateTimeOffset now)
    {
        lock (_gate)
        {
            var wait = retryAfter is { } r && r > TimeSpan.Zero ? r : ChatClient.DefaultRetry;
            if (now + wait > _quietUntil) _quietUntil = now + wait;
            if (now >= _slowUntil) _slow = 1;
            _slow = Math.Min(_slow * 2, SlowMax);
            _slowUntil = now + SlowFor;
        }
    }

    /// <summary>Back to the usual pace (signed out, another account).</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _quietUntil = _slowUntil = default;
            _slow = 1;
        }
    }
}
