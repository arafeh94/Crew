using Crew.Core.Jira;

namespace Crew.Core.Issues;

/// <summary>
/// The order of the status menu (the issue's Status tile and the board's ⏩), the same everywhere. Never by status or
/// move names: by the project's main path when Crew has its workflow, else by Jira's own flags (from any status, the
/// status category) and how far along each status is.
/// <list type="number">
/// <item>Forward: the next step first.</item>
/// <item>Back: to an earlier step, the nearest first.</item>
/// <item>Side moves: the rest that don't finish the task (e.g. a pause).</item>
/// <item>Finishing moves that aren't the next step (e.g. a cancel), last.</item>
/// </list>
/// A user's own order (Settings → Jira → Status menu order) goes over that, and "Back to where it was" goes first.
/// </summary>
public static class MoveOrder
{
    private static bool IsDone(string? category) => string.Equals(category, "done", StringComparison.OrdinalIgnoreCase);

    /// <summary>The moves from <paramref name="current"/> in the default order; the current status isn't among them.</summary>
    public static IReadOnlyList<Transition> Default(string current, IReadOnlyList<Transition> moves, ProjectWorkflow? workflow = null)
    {
        var list = moves.Where(m => !m.ToStatus.Equals(current, StringComparison.OrdinalIgnoreCase))
            .Select((m, order) => (m, order)).ToList();
        var path = workflow?.MainPath() ?? [];
        if (path.Count > 1)
        {
            int Index(string s) => path.ToList().FindIndex(p => p.Equals(s, StringComparison.OrdinalIgnoreCase));
            var now = Index(current);
            return list.OrderBy(x =>
            {
                var i = Index(x.m.ToStatus);
                var category = x.m.ToCategory ?? workflow!.CategoryOf(x.m.ToStatus);
                return i >= 0 && i > now ? (0, i, x.order)
                    : i >= 0 ? (1, now - i, x.order)
                    : IsDone(category) ? (3, 0, x.order) : (2, 0, x.order);
            }).Select(x => x.m).ToList();
        }
        // No workflow: Jira's flags. Where every move is "from any status" (a simple workflow) the flag says nothing.
        var allGlobal = list.Count > 0 && list.All(x => x.m.IsGlobal);
        var stage = Workflow.Stage(current, null);
        return list.OrderBy(x =>
        {
            var along = !x.m.IsGlobal || allGlobal;
            var to = Workflow.Stage(x.m.ToStatus, x.m.ToCategory);
            return along && to > stage ? (0, to, x.order)
                : along && !IsDone(x.m.ToCategory) ? (1, stage - to, x.order)
                : IsDone(x.m.ToCategory) ? (3, 0d, x.order) : (2, 0d, x.order);
        }).Select(x => x.m).ToList();
    }

    /// <summary>
    /// <paramref name="ordered"/> in the user's <paramref name="saved"/> order (move IDs): the saved ones first, then
    /// moves the saved list doesn't have (added to the workflow later) in their order. IDs no longer there are dropped.
    /// </summary>
    public static IReadOnlyList<Transition> Apply(IReadOnlyList<Transition> ordered, IReadOnlyList<string>? saved)
    {
        if (saved is not { Count: > 0 }) return ordered;
        var first = saved.Select(id => ordered.FirstOrDefault(m => m.Id == id)).OfType<Transition>().Distinct().ToList();
        return [.. first, .. ordered.Where(m => !first.Contains(m))];
    }

    /// <summary>
    /// The status a task was in before <paramref name="current"/>: the newest status change into it in the issue's
    /// history (oldest first, as Jira answers). Null when there's none.
    /// </summary>
    public static string? PreviousStatus(string current, IReadOnlyList<ChangeHistory> history) =>
        history.OrderByDescending(h => h.Created)
            .SelectMany(h => h.Items.Where(i => i.Field.Equals("status", StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(i => string.Equals(i.ToText, current, StringComparison.OrdinalIgnoreCase))?.FromText is { Length: > 0 } from
            ? from : null;

    /// <summary>The move from the task's status back to <paramref name="previous"/>; null when no move goes there.</summary>
    public static Transition? BackTo(string current, IReadOnlyList<Transition> moves, string? previous) =>
        string.IsNullOrWhiteSpace(previous) || previous.Equals(current, StringComparison.OrdinalIgnoreCase) ? null
            : moves.FirstOrDefault(m => m.ToStatus.Equals(previous.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The moves in the menu's sections, a move in the section of the status it goes to (<paramref name="sectionOf"/>,
    /// <see cref="Settings.StatusMenus.MyStatusSection"/>): those with no section first (no heading), then each section
    /// in the order of its first move. Moves keep their order inside a section.
    /// </summary>
    public static IReadOnlyList<(string Section, IReadOnlyList<Transition> Moves)> Grouped(IReadOnlyList<Transition> ordered,
        Func<string, string?>? sectionOf)
    {
        string Of(Transition m) => sectionOf?.Invoke(m.ToStatus)?.Trim() ?? "";
        return ordered.GroupBy(Of, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key.Length == 0 ? 0 : 1)
            .Select(g => (Of(g.First()), (IReadOnlyList<Transition>)g.ToList()))
            .Where(g => g.Item2.Count > 0)
            .ToList();
    }

    /// <summary>
    /// The whole menu: "Back to" (when the user turned it on for this status and a move goes back), then every other
    /// move in the user's order, else the default.
    /// </summary>
    public static (Transition? Back, IReadOnlyList<Transition> Others) Menu(string current, IReadOnlyList<Transition> moves,
        ProjectWorkflow? workflow, Settings.StatusMenuPrefs? prefs, string? previous)
    {
        var list = Apply(Default(current, moves, workflow), prefs?.Order);
        var back = prefs?.BackFirst == true ? BackTo(current, list, previous) : null;
        return (back, back is null ? list : list.Where(m => m.Id != back.Id).ToList());
    }
}
