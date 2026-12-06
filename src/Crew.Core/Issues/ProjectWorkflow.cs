using System.Text.Json;
using Crew.Core.Jira;

namespace Crew.Core.Issues;

/// <summary>A status in a project's workflow: its name and Jira's category key (new, indeterminate, done).</summary>
public record WorkflowStatus(string Name, string Category);

/// <summary>
/// A move in a project's workflow. <see cref="Type"/> is Jira's: INITIAL (create), GLOBAL (from any status) or
/// DIRECTED (from the statuses in <see cref="From"/>). Statuses are by name, as everywhere else in Crew.
/// </summary>
public record WorkflowMove(string Id, string Name, string Type, IReadOnlyList<string> From, string To);

/// <summary>
/// A project's whole workflow, read from Jira's workflow search (Jira admins only) and kept in settings. Gives the
/// main path (the way a task normally goes) and the moves from any status. Nothing here knows any status by name.
/// </summary>
public record ProjectWorkflow(IReadOnlyList<WorkflowStatus> Statuses, IReadOnlyList<WorkflowMove> Moves, DateTimeOffset ReadAt)
{
    /// <summary>The request that reads every team-managed workflow with its moves.</summary>
    public const string SearchPath = "/rest/api/3/workflows/search?expand=values.transitions&scope=PROJECT&maxResults=200";

    private static int Rank(string? category) => category?.ToLowerInvariant() switch { "new" => 0, "done" => 2, _ => 1 };

    private WorkflowStatus? Status(string name) =>
        Statuses.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>A status's category key, null when the workflow doesn't have it.</summary>
    public string? CategoryOf(string name) => Status(name)?.Category;

    /// <summary>
    /// The way a task normally goes: from the create move's status, each step the first move from that status (in the
    /// workflow's order) to a status not on the path yet. Where a status has no such move and isn't done (a workflow
    /// where every move is "from any status"), the next is the nearest category up among those moves.
    /// </summary>
    public IReadOnlyList<string> MainPath()
    {
        var start = Moves.FirstOrDefault(m => m.Type == "INITIAL")?.To
            ?? Statuses.OrderBy(s => Rank(s.Category)).FirstOrDefault()?.Name;
        if (start is null) return [];
        var path = new List<string> { start };
        bool On(string s) => path.Any(p => p.Equals(s, StringComparison.OrdinalIgnoreCase));
        var cur = start;
        while (true)
        {
            var next = Moves.FirstOrDefault(m => m.Type == "DIRECTED" && !On(m.To)
                && m.From.Any(f => f.Equals(cur, StringComparison.OrdinalIgnoreCase)))?.To;
            if (next is null && Rank(CategoryOf(cur)) < 2)
            {
                var here = Rank(CategoryOf(cur));
                next = Moves.Where(m => m.Type == "GLOBAL" && !On(m.To) && Rank(CategoryOf(m.To)) >= here)
                    .OrderBy(m => Rank(CategoryOf(m.To))).FirstOrDefault()?.To;
            }
            if (next is null) return path;
            path.Add(next);
            cur = next;
        }
    }

    /// <summary>Every status: the main path first, then the rest in the workflow's order.</summary>
    public IReadOnlyList<string> StatusNames()
    {
        var path = MainPath();
        return path.Concat(Statuses.Select(s => s.Name).Where(n => !path.Contains(n, StringComparer.OrdinalIgnoreCase))).ToList();
    }

    /// <summary>The moves a task in <paramref name="status"/> can make, as Jira's transitions answer would list them.</summary>
    public IReadOnlyList<Transition> MovesFrom(string status) => Moves
        .Where(m => m.Type != "INITIAL" && !m.To.Equals(status, StringComparison.OrdinalIgnoreCase)
            && (m.Type == "GLOBAL" || m.From.Any(f => f.Equals(status, StringComparison.OrdinalIgnoreCase))))
        .Select(m => new Transition(m.Id, m.Name, m.To, CategoryOf(m.To), m.Type == "GLOBAL"))
        .ToList();

    /// <summary>Jira's status category (TODO, IN_PROGRESS, DONE) as the category key the rest of Jira uses.</summary>
    private static string CategoryKey(string? c) => c?.ToUpperInvariant() switch
    {
        "TODO" or "NEW" => "new",
        "DONE" => "done",
        _ => "indeterminate",
    };

    /// <summary>
    /// Reads the project's workflow out of the workflow search answer: the one scoped to <paramref name="projectId"/>
    /// that has the most of <paramref name="projectStatuses"/> (a project can keep an old one for a single work type),
    /// then the most moves. Null when none is the project's.
    /// </summary>
    public static ProjectWorkflow? Parse(JsonElement root, string projectId, IEnumerable<string>? projectStatuses, DateTimeOffset now)
    {
        var names = new Dictionary<string, (string Name, string Category)>();
        if (root.TryGetProperty("statuses", out var all) && all.ValueKind == JsonValueKind.Array)
            foreach (var s in all.EnumerateArray())
                if (Str(s, "statusReference") is { } r && Str(s, "name") is { } n)
                    names[r] = (n, CategoryKey(Str(s, "statusCategory")));
        if (!root.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array) return null;
        var wanted = new HashSet<string>(projectStatuses ?? [], StringComparer.OrdinalIgnoreCase);
        ProjectWorkflow? best = null;
        var bestScore = (-1, -1);
        foreach (var w in values.EnumerateArray())
        {
            var scopeProject = w.TryGetProperty("scope", out var sc) && sc.TryGetProperty("project", out var p) ? Str(p, "id") : null;
            if (scopeProject != projectId) continue;
            var statuses = new List<WorkflowStatus>();
            if (w.TryGetProperty("statuses", out var ws) && ws.ValueKind == JsonValueKind.Array)
                foreach (var s in ws.EnumerateArray())
                    if (Str(s, "statusReference") is { } r && names.TryGetValue(r, out var st))
                        statuses.Add(new WorkflowStatus(st.Name, st.Category));
            var moves = new List<WorkflowMove>();
            if (w.TryGetProperty("transitions", out var ts) && ts.ValueKind == JsonValueKind.Array)
                foreach (var t in ts.EnumerateArray())
                {
                    if (Str(t, "toStatusReference") is not { } to || !names.TryGetValue(to, out var target)) continue;
                    var from = new List<string>();
                    if (t.TryGetProperty("links", out var links) && links.ValueKind == JsonValueKind.Array)
                        foreach (var l in links.EnumerateArray())
                            if (Str(l, "fromStatusReference") is { } f && names.TryGetValue(f, out var source))
                                from.Add(source.Name);
                    moves.Add(new WorkflowMove(Str(t, "id") ?? "", Str(t, "name") ?? "", (Str(t, "type") ?? "DIRECTED").ToUpperInvariant(), from, target.Name));
                }
            var score = (statuses.Count(s => wanted.Contains(s.Name)), moves.Count);
            if (best is null || score.CompareTo(bestScore) > 0) { best = new ProjectWorkflow(statuses, moves, now); bestScore = score; }
        }
        return best;
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null }
            : null;
}
