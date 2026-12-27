namespace Crew.Core.Phone;

/// <summary>
/// Who looks: the phones that said so in the last 90 seconds (they say it every 60), and what each has on its screen.
/// A `phone` record that waited while this PC was off doesn't count.
/// </summary>
public sealed class PhonePresence(TimeProvider time)
{
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(90), Old = TimeSpan.FromMinutes(5);
    private readonly Dictionary<string, (DateTimeOffset Heard, string? Type, string? Key)> _phones = [];
    private readonly object _gate = new();

    /// <summary>A phone wrote its record. True when it is there now (not a record from earlier).</summary>
    public bool Heard(PhoneRecord phone)
    {
        var now = time.GetUtcNow();
        if (phone.Number("seenAt") is { } at && Math.Abs(now.ToUnixTimeMilliseconds() - (double)at) > Old.TotalMilliseconds) return false;
        var looking = phone.Data["looking"] is System.Text.Json.Nodes.JsonObject l ? new PhoneRecord("looking", "looking", l) : null;
        lock (_gate) _phones[phone.Key] = (now, looking?.Text("t"), looking?.Text("k"));
        return true;
    }

    public bool Anyone { get { lock (_gate) return Now().Any(); } }

    /// <summary>What the phones have on their screens now, each once.</summary>
    public IReadOnlyList<(string Type, string Key)> Looking
    {
        get { lock (_gate) return [.. Now().Where(p => p.Type is { Length: > 0 } && p.Key is { Length: > 0 }).Select(p => (p.Type!, p.Key!)).Distinct()]; }
    }

    private IEnumerable<(DateTimeOffset Heard, string? Type, string? Key)> Now()
    {
        var since = time.GetUtcNow() - Fresh;
        return _phones.Values.Where(p => p.Heard >= since);
    }
}
