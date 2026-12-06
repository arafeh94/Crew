using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Crew.Core.Teams;

/// <summary>A person's time on the Teams time clock over a period: clocked-in time without breaks, and on how many days.</summary>
public record WorkTime(string UserId, TimeSpan Worked, int Days)
{
    public double Hours => Math.Round(Worked.TotalHours, 1);
}

/// <summary>Hours worked from Teams time cards, and matching Teams people to Jira people by name.</summary>
public static class WorkHours
{
    /// <summary>
    /// Per person, the time between clock-in and clock-out minus breaks, counting only what falls in [from, to). A card
    /// still open counts up to <paramref name="now"/>; an open break, up to the card's end.
    /// </summary>
    public static IReadOnlyList<WorkTime> Tally(IEnumerable<JsonNode> cards, DateTimeOffset from, DateTimeOffset to, DateTimeOffset now)
    {
        var worked = new Dictionary<string, TimeSpan>();
        var days = new Dictionary<string, HashSet<DateOnly>>();
        var seen = new HashSet<string>();
        foreach (var card in cards)
        {
            var user = Str(card["userId"]);
            if (user is null || !Time(card["clockInEvent"]?["dateTime"], out var start)) continue;
            if (Str(card["id"]) is { } id && !seen.Add(id)) continue; // the same card from two queries
            var end = Time(card["clockOutEvent"]?["dateTime"], out var o) ? o : now < to ? now : to;
            var span = Clip(start, end, from, to);
            foreach (var b in card["breaks"]?.AsArray() ?? [])
            {
                if (b is null || !Time(b["start"]?["dateTime"], out var bs)) continue;
                var be = Time(b["end"]?["dateTime"], out var e) ? e : end;
                span -= Clip(bs, be, from, to);
            }
            if (span <= TimeSpan.Zero) continue;
            worked[user] = worked.GetValueOrDefault(user) + span;
            (days.TryGetValue(user, out var d) ? d : days[user] = []).Add(DateOnly.FromDateTime(start.LocalDateTime));
        }
        return worked.Select(w => new WorkTime(w.Key, w.Value, days[w.Key].Count)).OrderBy(w => w.UserId).ToList();
    }

    private static TimeSpan Clip(DateTimeOffset a, DateTimeOffset b, DateTimeOffset from, DateTimeOffset to)
    {
        var s = a > from ? a : from;
        var e = b < to ? b : to;
        return e > s ? e - s : TimeSpan.Zero;
    }

    /// <summary>
    /// The Teams person with this Jira name: the same name (ignoring case, accents, dots and word order), else the same
    /// first and last word, else the only one with that first name. Null when unsure.
    /// </summary>
    public static string? Match(string jiraName, IReadOnlyList<Member> members)
    {
        var want = Words(jiraName);
        if (want.Length == 0) return null;
        string? One(Func<string[], bool> test)
        {
            var hits = members.Where(m => test(Words(m.Name))).Select(m => m.UserId).Distinct().ToList();
            return hits.Count == 1 ? hits[0] : null;
        }
        return One(w => w.SequenceEqual(want))
            ?? One(w => w.Order().SequenceEqual(want.Order()))
            ?? (want.Length > 1 ? One(w => w.Length > 1 && w[0] == want[0] && w[^1] == want[^1]) : null)
            ?? One(w => w.Length > 0 && w[0] == want[0]);
    }

    /// <summary>For the report prompt's {hours}: "86.5 hours clocked in over 12 days (Teams time clock, breaks excluded)".</summary>
    public static string Describe(WorkTime? work, bool available) =>
        !available ? "unknown (no Teams time clock data)"
        : work is null ? "none: no time clocked in on Teams this month"
        : $"{work.Hours.ToString("0.#", CultureInfo.InvariantCulture)} hours clocked in over {work.Days} day{(work.Days == 1 ? "" : "s")} (Teams time clock, breaks excluded)";

    /// <summary>A name's words, lower case, without accents; any other character splits ("aya.shahal" → aya, shahal).</summary>
    internal static string[] Words(string name)
    {
        var plain = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) plain.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        return plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    private static bool Time(JsonNode? n, out DateTimeOffset t) { t = default; return Str(n) is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out t); }
}
