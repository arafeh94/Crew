using System.Globalization;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Board;

/// <summary>An epic a view filters on: its key, and its title to show.</summary>
public sealed record ViewEpic(string Key, string Name);

/// <summary>
/// A view's filters besides type, state and people. Each one set must hold; an empty one lets everything through.
/// </summary>
public sealed record ViewFilters
{
    public const string Overdue = "overdue", Today = "today", Week = "week", NoDue = "none";

    /// <summary>Jira's priority names.</summary>
    public List<string> Priorities { get; init; } = [];

    /// <summary>One of <see cref="DueChoices"/>; null for any.</summary>
    public string? Due { get; init; }

    public List<ViewEpic> Epics { get; init; } = [];

    /// <summary>One of <see cref="UpdatedChoices"/>: "7" updated in the last 7 days, "-7" not for 7 days; null for any.</summary>
    public string? Updated { get; init; }

    public static readonly IReadOnlyList<(string Tag, string Label)> DueChoices =
        [(Overdue, "Overdue"), (Today, "Today"), (Week, "Next 7 days"), (NoDue, "No due date")];

    public static readonly IReadOnlyList<(string Tag, string Label)> UpdatedChoices =
        [("1", "Last 24 hours"), ("7", "Last 7 days"), ("30", "Last 30 days"), ("-7", "Not for 7 days"), ("-30", "Not for 30 days")];

    /// <summary>The kinds of filter, in the order they're offered and shown.</summary>
    public const string PriorityKind = "priority", DueKind = "due", EpicKind = "epic", UpdatedKind = "updated";

    public static readonly IReadOnlyList<(string Kind, string Label)> Kinds =
        [(PriorityKind, "Priority"), (DueKind, "Due date"), (EpicKind, "Epic"), (UpdatedKind, "Last update")];

    /// <summary>The filters that are set: each one's kind and what it says ("Priority: High, Highest").</summary>
    public IReadOnlyList<(string Kind, string Text)> Set()
    {
        var set = new List<(string, string)>();
        if (Priorities.Count > 0) set.Add((PriorityKind, "Priority: " + string.Join(", ", Priorities)));
        if (DueLabel is { } due) set.Add((DueKind, "Due: " + due.ToLowerInvariant()));
        if (Epics.Count > 0) set.Add((EpicKind, "Epic: " + string.Join(", ", Epics.Select(e => e.Name.Trim() is { Length: > 0 } n ? n : e.Key))));
        if (UpdatedLabel is { } updated) set.Add((UpdatedKind, "Updated: " + updated.ToLowerInvariant()));
        return set;
    }

    private string? DueLabel => DueChoices.FirstOrDefault(c => c.Tag == Due).Label;
    private string? UpdatedLabel => UpdatedChoices.FirstOrDefault(c => c.Tag == Updated).Label;

    /// <summary>These filters with one kind taken off.</summary>
    public ViewFilters Without(string kind) => kind switch
    {
        PriorityKind => this with { Priorities = [] },
        DueKind => this with { Due = null },
        EpicKind => this with { Epics = [] },
        UpdatedKind => this with { Updated = null },
        _ => this,
    };

    /// <summary>The filters as Jira conditions, each with " AND " before it; "" for none.</summary>
    public string Jql()
    {
        var all = new List<string>();
        if (Priorities.Count > 0) all.Add($"priority in ({BoardFilter.List(Priorities)})");
        all.Add(Due switch
        {
            Overdue => "due < startOfDay() AND statusCategory != Done",
            Today => "due >= startOfDay() AND due < startOfDay(\"+1d\")",
            Week => "due >= startOfDay() AND due < startOfDay(\"+7d\")",
            NoDue => "due is EMPTY",
            _ => "",
        });
        if (Epics.Count > 0) all.Add($"parent in ({BoardFilter.List(Epics.Select(e => e.Key))})");
        if (UpdatedLabel is not null) all.Add(Updated![0] == '-' ? $"updated < {Updated}d" : $"updated >= -{Updated}d");
        return string.Concat(all.Where(x => x.Length > 0).Select(x => " AND " + x));
    }

    /// <summary>The same conditions on an issue Crew holds. <paramref name="now"/> is local time: a due date is a day.</summary>
    public bool Matches(JiraIssue i, DateTimeOffset now)
    {
        if (Priorities.Count > 0 && !Priorities.Contains(i.Priority ?? "", StringComparer.OrdinalIgnoreCase)) return false;
        var today = DateOnly.FromDateTime(now.DateTime);
        var due = Due switch
        {
            Overdue => i.Due < today && !string.Equals(i.StatusCategory, "done", StringComparison.OrdinalIgnoreCase),
            Today => i.Due == today,
            Week => i.Due >= today && i.Due < today.AddDays(7),
            NoDue => i.Due is null,
            _ => true,
        };
        if (!due) return false;
        if (Epics.Count > 0 && !Epics.Any(e => e.Key.Equals(i.EpicKey, StringComparison.OrdinalIgnoreCase))) return false;
        if (UpdatedLabel is null) return true;
        var days = int.Parse(Updated!, CultureInfo.InvariantCulture);
        return days > 0 ? i.Updated >= now.AddDays(-days) : i.Updated < now.AddDays(days);
    }

    internal bool Same(ViewFilters o) =>
        HomeViews.SameSet(Priorities, o.Priorities) && Due == o.Due && Updated == o.Updated
        && HomeViews.SameSet(Epics.Select(e => e.Key), o.Epics.Select(e => e.Key));
}

/// <summary>
/// A view of Home's board, picked from its Views button and defined in Settings → Jira → Views: which types, states and
/// people it shows, its other filters, how it groups and sorts. <see cref="HomeViews.AllId"/> and
/// <see cref="HomeViews.InProgressId"/> are Crew's own: they can be changed, not deleted.
/// </summary>
public sealed record HomeView
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "";

    /// <summary>An icon's id (Glyphs.View).</summary>
    public string Icon { get; init; } = "funnel";

    /// <summary>Issue type names; empty for all.</summary>
    public List<string> Types { get; init; } = [];

    /// <summary>Exact Jira statuses; empty for all.</summary>
    public List<string> Statuses { get; init; } = [];

    /// <summary>
    /// Empty for everyone; <see cref="HomeViews.Me"/> or <see cref="HomeViews.Unassigned"/> alone; or any of the team:
    /// account ids, and <see cref="HomeViews.GroupTag"/> + a group's name.
    /// </summary>
    public List<string> People { get; init; } = [];

    public ViewFilters Filters { get; init; } = new();

    /// <summary>A <see cref="BoardGrouping"/> tag.</summary>
    public string GroupBy { get; init; } = BoardGrouping.Users;

    /// <summary>A <see cref="BoardSort"/> tag.</summary>
    public string Sort { get; init; } = BoardSort.Updated;
}

/// <summary>The views, and the board's filters (in <see cref="CrewSettings"/>) as one.</summary>
public static class HomeViews
{
    public const string AllId = "all", InProgressId = "in-progress";
    public const string Me = "me", Unassigned = "unassigned", GroupTag = "group:";

    public static bool BuiltIn(HomeView v) => v.Id is AllId or InProgressId;

    /// <summary>Crew's own two, put first when the settings don't have them yet (In Progress grouped as the board started until now).</summary>
    public static void AddBuiltIn(CrewSettings s)
    {
        if (!s.HomeViews.Any(v => v.Id == InProgressId))
            s.HomeViews.Insert(0, new HomeView { Id = InProgressId, Name = "In Progress", Icon = "in-progress", Statuses = [BoardFilter.DefaultStatus], GroupBy = BoardGrouping.Default(s) });
        if (!s.HomeViews.Any(v => v.Id == AllId))
            s.HomeViews.Insert(0, new HomeView { Id = AllId, Name = "All", Icon = "backlog", GroupBy = BoardGrouping.None });
    }

    /// <summary>The board's filters now, as a view without a name.</summary>
    public static HomeView Now(CrewSettings s) => new()
    {
        Types = [.. BoardFilter.TypesShown(s)],
        Statuses = [.. BoardFilter.StatusesShown(s)],
        People = s.BoardMineOnly ? [Me] : BoardFilter.Unassigned(s) ? [Unassigned]
            : s.BoardPeople.Count > 0 ? [.. s.BoardPeople]
            : s.BoardMember is { } m ? [m] : s.BoardGroup is { } g ? [GroupTag + g] : [],
        Filters = s.BoardFilters,
        GroupBy = BoardGrouping.Current(s),
        Sort = BoardSort.Of(s.BoardSort),
    };

    /// <summary>Puts a view's filters on the board, all of them: nothing of the filters before stays.</summary>
    public static void Show(CrewSettings s, HomeView v)
    {
        SetTypes(s, v.Types);
        SetStatuses(s, v.Statuses);
        SetPeople(s, v.People);
        s.BoardFilters = v.Filters;
        s.BoardGroupBy = BoardGrouping.Of(v.GroupBy);
        s.BoardSort = BoardSort.Of(v.Sort) is var sort && sort == BoardSort.Updated ? null : sort;
        s.BoardView = v.Id;
    }

    public static void SetTypes(CrewSettings s, IReadOnlyList<string> types)
    {
        s.BoardType = types.Count == 1 ? types[0] : null;
        s.BoardTypes = types.Count > 1 ? [.. types] : [];
    }

    /// <summary>The states to show; none for all of them.</summary>
    public static void SetStatuses(CrewSettings s, IReadOnlyList<string> statuses)
    {
        s.BoardStatus = statuses.Count switch { 0 => BoardFilter.All, 1 => statuses[0], _ => null };
        s.BoardStatuses = statuses.Count > 1 ? [.. statuses] : [];
    }

    /// <summary>Who to show (<see cref="HomeView.People"/>).</summary>
    public static void SetPeople(CrewSettings s, IReadOnlyList<string> people)
    {
        s.BoardMineOnly = people.Contains(Me);
        s.BoardUnassigned = !s.BoardMineOnly && people.Contains(Unassigned);
        var team = s.BoardMineOnly || s.BoardUnassigned ? [] : people;
        s.BoardMember = team.Count == 1 && !IsGroup(team[0]) ? team[0] : null;
        s.BoardGroup = team.Count == 1 && IsGroup(team[0]) ? team[0][GroupTag.Length..] : null;
        s.BoardPeople = team.Count > 1 ? [.. team] : [];
    }

    private static bool IsGroup(string tag) => tag.StartsWith(GroupTag, StringComparison.Ordinal);

    /// <summary>
    /// The view the board shows: the one picked while its filters are still the board's, else the first that shows the
    /// same; null when none does (the filters were changed by hand).
    /// </summary>
    public static HomeView? Shown(CrewSettings s)
    {
        var now = Now(s);
        return s.HomeViews.Where(v => Same(v, now)).OrderBy(v => v.Id == s.BoardView ? 0 : 1).FirstOrDefault();
    }

    /// <summary>Whether two views show the same (their names and icons aside).</summary>
    public static bool Same(HomeView a, HomeView b) =>
        SameSet(a.Types, b.Types) && SameSet(a.Statuses, b.Statuses) && SameSet(a.People, b.People) && a.Filters.Same(b.Filters)
        && BoardGrouping.Of(a.GroupBy) == BoardGrouping.Of(b.GroupBy) && BoardSort.Of(a.Sort) == BoardSort.Of(b.Sort);

    internal static bool SameSet(IEnumerable<string> a, IEnumerable<string> b) =>
        a.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(b);

    /// <summary>"Bug · In Progress, In Review · Dev · Priority: High · By user": a view in one line.</summary>
    /// <param name="person">A team member's name by account id; null when they're no longer in the team.</param>
    public static string Line(HomeView v, Func<string, string?> person)
    {
        var parts = new List<string>
        {
            v.Types.Count == 0 ? "All types" : string.Join(", ", v.Types),
            v.Statuses.Count == 0 ? "All states" : string.Join(", ", v.Statuses),
            PeopleLine(v.People, person),
        };
        parts.AddRange(v.Filters.Set().Select(f => f.Text));
        parts.Add(BoardGrouping.All.First(g => g.Tag == BoardGrouping.Of(v.GroupBy)).Label);
        if (BoardSort.Of(v.Sort) is var sort && sort != BoardSort.Updated) parts.Add("Sorted by " + BoardSort.All.First(x => x.Tag == sort).Label.ToLowerInvariant());
        return string.Join(" · ", parts);
    }

    /// <summary>"Everyone", "Assigned to me", "Dev, Sara": who a view shows.</summary>
    public static string PeopleLine(IReadOnlyList<string> people, Func<string, string?> person)
    {
        if (people.Contains(Me)) return "Assigned to me";
        if (people.Contains(Unassigned)) return "Unassigned";
        var names = people.Select(x => IsGroup(x) ? x[GroupTag.Length..] : person(x)).OfType<string>().ToList();
        return names.Count == 0 ? "Everyone" : string.Join(", ", names);
    }

    /// <summary>"New view", then "New view 2"…: a name no view has.</summary>
    public static string FreeName(IEnumerable<string> taken)
    {
        var used = taken.Select(n => n.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var n = 1; ; n++)
            if ((n == 1 ? "New view" : $"New view {n}") is var name && !used.Contains(name)) return name;
    }
}
