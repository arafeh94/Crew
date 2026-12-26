namespace Crew.Core.Git;

/// <summary>A repository's history over all its branches: its commits newest first, where each branch ends, which commits are only on this PC, the name its commits carry.</summary>
public sealed record RepoHistory(string Repo, IReadOnlyList<LogCommit> Commits, IReadOnlyDictionary<string, string> Branches, IReadOnlySet<string> LocalOnly, string User);

/// <summary>A lane at one height of the picture.</summary>
/// <param name="Part">Whose colour it has: the repository's place in the list.</param>
public readonly record struct OpenLane(int Lane, int Part);

/// <summary>A commit's row in the history of several repositories.</summary>
/// <param name="Part">The repository's place in the list.</param>
/// <param name="Lines">Its own repository's lines through the row, <paramref name="Others"/> the other repositories' lanes passing by.</param>
/// <param name="Before">Every lane open over the row (a day's heading there carries them on).</param>
public sealed record AllRow(int Part, LogCommit Commit, string Branch, bool Pushed, int Lane, IReadOnlyList<GraphLine> Lines, IReadOnlyList<OpenLane> Others, IReadOnlyList<OpenLane> Before);

/// <summary>
/// One history for several repositories: their commits together, newest first, each repository's graph in lanes of
/// its own beside the others'.
/// </summary>
public static class AllCommits
{
    public static async Task<RepoHistory> ReadAsync(IGitRunner git, string repo, int max, CancellationToken ct)
    {
        var n = max.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var log = git.RunAsync(repo, ["log", "--date-order", "-n", n, "--format=%H%x1f%P%x1f%an%x1f%aI%x1f%s%x1f%(trailers:key=Co-Authored-By,valueonly,separator=%x2C)", "--branches", "--remotes=origin", "--"], ct);
        var refs = git.RunAsync(repo, ["for-each-ref", "--format=%(refname)%1f%(objectname)", "refs/heads", "refs/remotes/origin"], ct);
        var local = git.RunAsync(repo, ["rev-list", "-n", n, "--branches", "--not", "--remotes", "--"], ct);
        var user = new GitWorkbench(git).UserAsync(repo, ct);
        await Task.WhenAll(log, refs, local, user);
        return new RepoHistory(repo, GitWorkbench.ParseLog(log.Result), Tips(refs.Result),
            local.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal), user.Result);
    }

    /// <summary>Each branch and the commit it ends on: this PC's, and origin's under the same name where there's no other.</summary>
    public static Dictionary<string, string> Tips(string refs)
    {
        const string here = "refs/heads/", origin = "refs/remotes/origin/";
        var tips = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in refs.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r').Split('\x1f')).Where(f => f.Length == 2).OrderBy(f => f[0].StartsWith(origin, StringComparison.Ordinal)))
        {
            var name = f[0].StartsWith(here, StringComparison.Ordinal) ? f[0][here.Length..] : f[0].StartsWith(origin, StringComparison.Ordinal) ? f[0][origin.Length..] : "";
            if (name.Length == 0 || name == "HEAD") continue;
            // Origin's side ahead of this PC's branch: its commits are the branch's too.
            if (!tips.TryAdd(name, f[1])) tips[name + "\n"] = f[1];
        }
        return tips;
    }

    /// <summary>
    /// The branch each commit was made on, as far as git can still tell: a shared branch keeps its own line, then
    /// every other branch what's left of its line, then what merges brought in goes to the branch they're in.
    /// </summary>
    public static IReadOnlyDictionary<string, string> BranchOf(IReadOnlyList<LogCommit> commits, IReadOnlyDictionary<string, string> tips, IReadOnlyList<string> shared)
    {
        var by = commits.ToDictionary(c => c.Hash, StringComparer.Ordinal);
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        int Rank(string name) => shared.ToList().IndexOf(name) is var i && i >= 0 ? i : shared.Count;
        var order = tips.Select(t => (Name: t.Key.TrimEnd('\n'), Tip: t.Value)).Where(t => by.ContainsKey(t.Tip))
            .OrderBy(t => Rank(t.Name)).ThenBy(t => by[t.Tip].At).ToList(); // the older branch had the commits first
        foreach (var (name, tip) in order)
            for (var at = tip; by.TryGetValue(at, out var c) && found.TryAdd(at, name) && c.Parents.Count > 0;) at = c.Parents[0];
        foreach (var (name, tip) in order)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var todo = new Stack<string>([tip]);
            while (todo.TryPop(out var at))
            {
                if (!seen.Add(at) || !by.TryGetValue(at, out var c)) continue;
                found.TryAdd(at, name);
                foreach (var parent in c.Parents) todo.Push(parent);
            }
        }
        return found;
    }

    /// <summary>The repositories' commits in one list with their graph, at most <paramref name="max"/>.</summary>
    /// <param name="shared">Branches everyone works from, the first one first.</param>
    /// <param name="lanesEach">How many lanes a repository gets at most; branches beyond share the last.</param>
    public static (IReadOnlyList<AllRow> Rows, int Lanes) Lay(IReadOnlyList<RepoHistory> repos, IReadOnlyList<string> shared, int max, int lanesEach = 5)
    {
        var graphs = repos.Select(r => CommitGraph.Lay(r.Commits)).ToList();
        var branches = repos.Select(r => BranchOf(r.Commits, r.Branches, shared)).ToList();
        // Which commits show: the newest of the repositories' next ones each time, so each keeps its own order.
        var next = new int[repos.Count];
        var picked = new List<(int Part, GraphRow Row)>();
        while (picked.Count < max)
        {
            var part = -1;
            for (var i = 0; i < repos.Count; i++)
                if (next[i] < graphs[i].Count && (part < 0 || graphs[i][next[i]].Commit.At > graphs[part][next[part]].Commit.At)) part = i;
            if (part < 0) break;
            picked.Add((part, graphs[part][next[part]++]));
        }
        // The lanes, side by side, as wide as what shows of each.
        var width = new int[repos.Count];
        foreach (var (part, row) in picked) width[part] = Math.Max(width[part], Math.Min(row.Lanes, lanesEach));
        var start = new int[repos.Count];
        for (var i = 1; i < start.Length; i++) start[i] = start[i - 1] + width[i - 1];
        var open = repos.Select(_ => (IReadOnlyList<int>)[]).ToList();
        var rows = new List<AllRow>();
        foreach (var (part, row) in picked)
        {
            int At(int lane) => start[part] + Math.Min(lane, lanesEach - 1);
            var before = open.SelectMany((lanes, i) => lanes.Select(l => new OpenLane(l, i))).ToList();
            rows.Add(new AllRow(part, row.Commit, branches[part].GetValueOrDefault(row.Commit.Hash, ""), !repos[part].LocalOnly.Contains(row.Commit.Hash), At(row.Lane),
                row.Lines.Select(l => l with { FromLane = At(l.FromLane), ToLane = At(l.ToLane), Color = part }).Distinct().ToList(),
                before.Where(l => l.Part != part).ToList(), before));
            open[part] = row.Lines.Where(l => l.ToY == GraphY.Bottom).Select(l => At(l.ToLane)).Distinct().Order().ToList();
        }
        return (rows, Math.Max(1, width.Sum()));
    }
}
