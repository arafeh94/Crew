using System.Text.Json;
using System.Text.Json.Nodes;
using Crew.Core.Board;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Phone;

/// <summary>The board's views and what it can be filtered by, for the phone, and the search a phone's own filters need. The PC's board is never touched.</summary>
public static class PhoneBoard
{
    /// <summary>The most issues one search brings, as the board's own.</summary>
    public const int Most = 300;
    private const int MostEpics = 500;

    /// <param name="types">The projects' issue types; <paramref name="held"/>: the issues the phone has without asking.</param>
    public static PhoneRecord Record(CrewSettings s, IEnumerable<JiraStatus> statuses, IEnumerable<string> types, IEnumerable<string> priorities, IReadOnlyCollection<JiraIssue> held) => PhoneRecord.Of("board", "board",
        ("views", s.HomeViews.Select(v => (JsonNode)Of(v))), ("view", HomeViews.Shown(s)?.Id), ("team", s.Team.Select(m => m.AccountId)),
        ("groups", TeamGroups.Names(s.Team).Select(g => (JsonNode)PhoneRecord.Object(("name", g), ("people", TeamGroups.Members(s.Team, g).Select(m => m.AccountId))))),
        ("here", s.InProgressStatuses),
        ("statuses", BoardFilter.Ordered(statuses).Select(x => (JsonNode)PhoneRecord.Object(("name", x.Name), ("kind", PhoneMap.StatusKind(x.Name, x.Category)), ("category", x.Category?.ToLowerInvariant()), ("stage", Stage(x.Name, x.Category))))),
        ("statusFilters", s.CustomStatusFilters.Where(f => f.Statuses.Count > 0).Select(f => (JsonNode)PhoneRecord.Object(("name", f.Name), ("statuses", f.Statuses)))),
        ("types", types.Where(t => !JiraClient.Retired(t))), ("priorities", priorities),
        ("epics", held.Where(i => i.EpicKey is not null).Select(i => new ViewEpic(i.EpicKey!, i.EpicSummary ?? "")).Concat(s.HomeViews.SelectMany(v => v.Filters.Epics))
            .DistinctBy(e => e.Key, StringComparer.OrdinalIgnoreCase).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).Take(MostEpics).Select(Epic)));

    internal static JsonNode Stage(string status, string? category) => JsonValue.Create(Workflow.Stage(status, category));

    private static JsonNode Epic(ViewEpic e) => PhoneRecord.Object(("key", e.Key), ("name", e.Name));

    private static JsonObject Of(HomeView v) => PhoneRecord.Object(("id", v.Id), ("name", v.Name), ("types", v.Types), ("statuses", v.Statuses), ("people", v.People),
        ("filters", PhoneRecord.Object(("priorities", v.Filters.Priorities), ("due", v.Filters.Due), ("epics", v.Filters.Epics.Select(Epic)), ("updated", v.Filters.Updated))),
        ("groupBy", BoardGrouping.Of(v.GroupBy)), ("sort", BoardSort.Of(v.Sort)));

    /// <summary>The settings with a phone's filters on the board: a copy, so the board on this PC stays as it is.</summary>
    public static CrewSettings With(CrewSettings s, HomeView view)
    {
        var copy = JsonSerializer.Deserialize<CrewSettings>(JsonSerializer.Serialize(s, SettingsStore.Json), SettingsStore.Json)!;
        // An empty list of people is the team, as on the board; so is one that names nobody of it.
        var people = view.People.Where(p => p is HomeViews.Me or HomeViews.Unassigned || p.StartsWith(HomeViews.GroupTag, StringComparison.Ordinal) || s.Team.Any(m => m.AccountId == p)).ToList();
        HomeViews.Show(copy, view with { People = people });
        return copy;
    }

    /// <summary>What the search brought, without what it only brought because Jira's index is behind.</summary>
    public static (IReadOnlyList<JiraIssue> Issues, PhoneRecord Found) Found(string key, IReadOnlyList<JiraIssue> read, CrewSettings with, DateTimeOffset now)
    {
        var issues = BoardFilter.ByView(BoardFilter.StillMatching(BoardFilter.Live(read), with), with, now).OrderByDescending(i => i.Updated).ToList();
        return (issues, PhoneRecord.Of("boardFound", key, ("keys", issues.Select(i => i.Key)), ("more", read.Count >= Most), ("at", now)));
    }
}
