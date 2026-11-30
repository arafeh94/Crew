using System.Text.Json;
using Crew.Core.Changes;
using Crew.Core.State;

namespace Crew.Core.Board;

/// <summary>Data JSON bound into the Widgets board adaptive card templates.</summary>
public static class WidgetData
{
    public const int SummaryMax = 40;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Build(IReadOnlyList<MemberRow> rows, IReadOnlyList<CrewEvent> recent, bool large, DateTimeOffset now)
    {
        var members = rows.Take(large ? 8 : 4).Select(r =>
        {
            var first = r.Tasks.FirstOrDefault();
            return new
            {
                name = r.Member.DisplayName,
                key = first?.Key ?? "",
                summary = first is null ? "Nothing in progress" : Truncate(first.Summary),
                stale = r.Tasks.Any(t => t.Stale),
                more = r.Tasks.Count > 1 ? $"+{r.Tasks.Count - 1}" : "",
                line = first is null ? "Nothing in progress" : $"{first.Key}  {Truncate(first.Summary)}",
            };
        }).ToList();

        var events = large
            ? recent.OrderByDescending(e => e.At).Take(3).Select(e => new { title = EventText.For(e).Title, ago = BoardView.Ago(e.At, now) }).ToList()
            : [];

        return JsonSerializer.Serialize(new
        {
            members,
            events,
            hasEvents = events.Count > 0,
            empty = members.Count == 0,
            updated = now.ToLocalTime().ToString("HH:mm"),
        }, Json);
    }

    public static string Truncate(string s) => s.Length <= SummaryMax ? s : s[..(SummaryMax - 1)].TrimEnd() + "…";
}
