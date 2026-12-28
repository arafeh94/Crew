namespace Crew.Core.Git;

/// <summary>
/// Several repositories opened as one project in the Git tab (a backend, its frontend, their modules): a name and the
/// repositories' folders. The repositories stay as they are on disk and on GitHub.
/// </summary>
public sealed class LinkedProject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public List<string> Repos { get; set; } = [];

    /// <summary>Run all's order: a repository and the one it waits for (until that one is up). Not listed: it starts right away.</summary>
    public Dictionary<string, string> After { get; set; } = [];

    /// <summary>The repository <paramref name="repo"/> waits for in Run all, or null: it starts right away.</summary>
    public string? WaitsFor(string repo) => After.FirstOrDefault(a => string.Equals(a.Key, repo, StringComparison.OrdinalIgnoreCase)).Value is { } first
        ? Repos.FirstOrDefault(r => string.Equals(r, first, StringComparison.OrdinalIgnoreCase)) : null;

    /// <summary>Whether <paramref name="repo"/> can wait for <paramref name="first"/>: not itself, nor one already waiting for it.</summary>
    public bool CanWait(string repo, string first)
    {
        var at = first;
        for (var i = 0; i <= Repos.Count; i++)
        {
            if (string.Equals(at, repo, StringComparison.OrdinalIgnoreCase)) return false;
            if (WaitsFor(at) is not { } next) return true;
            at = next;
        }
        return false;
    }

    /// <summary>How a shortcut square or a picker names it, where a repository is its path.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Tag => LinkedProjects.Prefix + Id;

    /// <summary>
    /// The folder a terminal for all of them starts in: the one they're all in. Null when that says nothing (a drive,
    /// the user's own folder) or there is none.
    /// </summary>
    public string? SharedFolder(string userFolder)
    {
        static string Clean(string p) => p.Replace('/', '\\').TrimEnd('\\');
        var shared = Repos.Count == 0 ? null : Path.GetDirectoryName(Clean(Repos[0]));
        while (shared is not null && !Repos.All(r => Clean(r).StartsWith(Clean(shared) + "\\", StringComparison.OrdinalIgnoreCase))) shared = Path.GetDirectoryName(shared);
        return shared is null || Path.GetDirectoryName(shared) is null || (Clean(userFolder) + "\\").StartsWith(Clean(shared) + "\\", StringComparison.OrdinalIgnoreCase) ? null : shared;
    }

    public bool Has(string repo) => Repos.Contains(repo, StringComparer.OrdinalIgnoreCase);
}

/// <summary>The linked projects as saved, made whole.</summary>
public static class LinkedProjects
{
    public const string Prefix = "link:";
    public const int Fewest = 2;

    /// <summary>
    /// The linked projects that can be opened: only repositories still configured, each in one linked project (the
    /// first), and at least two of them. What's saved isn't changed, so a folder that comes back joins again.
    /// </summary>
    public static IReadOnlyList<LinkedProject> Open(IEnumerable<LinkedProject>? saved, IReadOnlyCollection<string> repos)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<LinkedProject>();
        foreach (var l in saved ?? [])
        {
            if (l is null || string.IsNullOrWhiteSpace(l.Id)) continue;
            var own = (l.Repos ?? []).Select(r => repos.FirstOrDefault(x => string.Equals(x, r, StringComparison.OrdinalIgnoreCase)))
                .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Where(r => !taken.Contains(r)).ToList();
            if (own.Count < Fewest) continue;
            taken.UnionWith(own);
            var link = new LinkedProject { Id = l.Id, Name = string.IsNullOrWhiteSpace(l.Name) ? "Project" : l.Name.Trim(), Repos = own };
            // One by one: a circle in an edited file loses the wait that closes it, so nothing waits forever.
            foreach (var (repo, first) in l.After ?? [])
                if (link.Has(repo) && link.Has(first) && link.WaitsFor(repo) is null && link.CanWait(repo, first)) link.After[repo] = first;
            list.Add(link);
        }
        return list;
    }

    /// <summary>A name to start from: the words the repositories' names share at their start (schools_backend, schools_web: Schools).</summary>
    public static string SuggestName(IReadOnlyList<string> repoNames)
    {
        if (repoNames.Count == 0) return "";
        static string[] Words(string n) => n.Split(['_', '-', '.', ' '], StringSplitOptions.RemoveEmptyEntries);
        var first = Words(repoNames[0]);
        var same = 0;
        while (same < first.Length && repoNames.All(n => Words(n) is { } w && same < w.Length && string.Equals(w[same], first[same], StringComparison.OrdinalIgnoreCase))) same++;
        if (repoNames.Count == 1 || same == 0) return "";
        var name = string.Join(' ', first.Take(same));
        return char.ToUpperInvariant(name[0]) + name[1..];
    }
}

/// <summary>One repository of a linked project, as last read.</summary>
public sealed record PartState(string Repo, string Current, IReadOnlyList<LocalBranch> Branches, IReadOnlyList<RemoteBranch> Remotes, int Changes, int ToPush = 0, IReadOnlyList<StashEntry>? Stashes = null, IReadOnlyList<WorkChange>? Files = null)
{
    public LocalBranch? Branch => Branches.FirstOrDefault(b => b.Name == Current);
}

/// <summary>A branch name across a linked project: which repositories have it here, and which only on origin.</summary>
/// <param name="Subject">Its newest commit's title, whichever repository that is in.</param>
public sealed record LinkedBranch(string Name, IReadOnlyList<string> Local, IReadOnlyList<string> OnOrigin, DateTimeOffset At, IReadOnlyList<(string Repo, int Ahead, int Behind)> Counts, string Subject = "")
{
    public IEnumerable<string> Repos => Local.Concat(OnOrigin);
}

/// <summary>Where a repository stands for a switch.</summary>
public enum MoveState
{
    /// <summary>Already on the branch.</summary>
    There,
    Ready,
    /// <summary>It hasn't got the branch, here or on origin: it stays where it is.</summary>
    Missing,
    /// <summary>Uncommitted changes that can come along.</summary>
    Changes,
    /// <summary>Uncommitted changes that clash with the branch: stash them, or don't switch.</summary>
    Clash,
}

/// <summary>What happens to uncommitted changes in a switch.</summary>
public enum MoveChanges { None, Bring, Stash }

/// <param name="Create">The branch is made in this repository, from <paramref name="From"/>.</param>
/// <param name="Track">The branch is only on origin here: made from it, tracking it.</param>
public sealed record PartMove(string Repo, string Current, MoveState State, bool Create = false, string From = "", RemoteBranch? Track = null);

/// <summary>What one repository did in an action over all of them.</summary>
public sealed record PartResult(string Repo, bool Ok, string Text, int Count = 0);

/// <summary>
/// Git over a linked project's repositories. A switch (or a new branch) is all or nothing: it is planned first without
/// touching anything, and when one repository fails halfway the ones that moved go back. Commits, pulls and pushes stay
/// each repository's own: one that fails is said and the others stand.
/// </summary>
public sealed class LinkedGit(IGitRunner git)
{
    private readonly GitWorkbench _bench = new(git);

    public async Task<PartState> ReadAsync(string repo, CancellationToken ct)
    {
        var current = _bench.CurrentAsync(repo, ct);
        var branches = _bench.BranchesAsync(repo, ct);
        var remotes = _bench.RemoteBranchesAsync(repo, ct);
        var changes = _bench.ChangesAsync(repo, ct);
        var push = ToPushAsync(repo, ct);
        var stashes = _bench.StashesAsync(repo, ct);
        await Task.WhenAll(current, branches, remotes, changes, push, stashes);
        return new PartState(repo, current.Result, branches.Result, remotes.Result, changes.Result.Count, push.Result, stashes.Result, changes.Result);
    }

    /// <summary>Every branch name of the repositories, each once, the latest commit first.</summary>
    public static IReadOnlyList<LinkedBranch> Branches(IReadOnlyList<PartState> parts)
    {
        var names = new Dictionary<string, (List<string> Local, List<string> Origin, List<(string, int, int)> Counts, DateTimeOffset At, string Subject)>(StringComparer.Ordinal);
        foreach (var p in parts)
        {
            foreach (var b in p.Branches)
            {
                var e = names.TryGetValue(b.Name, out var had) ? had : ([], [], [], DateTimeOffset.MinValue, "");
                e.Local.Add(p.Repo);
                if (b.Ahead > 0 || b.Behind > 0) e.Counts.Add((p.Repo, b.Ahead, b.Behind));
                names[b.Name] = b.At > e.At ? e with { At = b.At, Subject = b.Subject } : e;
            }
            var here = p.Branches.Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var r in p.Remotes.Where(r => !here.Contains(r.Branch)).DistinctBy(r => r.Branch))
            {
                var e = names.TryGetValue(r.Branch, out var had) ? had : ([], [], [], DateTimeOffset.MinValue, "");
                e.Origin.Add(p.Repo);
                names[r.Branch] = r.At > e.At ? e with { At = r.At, Subject = r.Subject } : e;
            }
        }
        return names.Select(n => new LinkedBranch(n.Key, n.Value.Local, n.Value.Origin, n.Value.At, n.Value.Counts, n.Value.Subject)).OrderByDescending(b => b.At).ToList();
    }

    /// <summary>
    /// The top bar's words for what's checked out: the one name when all are on it, else who isn't on the branch most
    /// are ("shop_web not on main"), or how many branches there are when no one branch leads.
    /// </summary>
    public static (string Text, bool Same) Describe(IReadOnlyList<PartState> parts, Func<string, string> name)
    {
        static string Of(PartState p) => p.Current.Length > 0 ? p.Current : "no branch";
        var groups = parts.GroupBy(Of).OrderByDescending(g => g.Count()).ToList();
        if (groups.Count == 0) return ("", true);
        if (groups.Count == 1) return (groups[0].Key, true);
        if (groups[0].Count() == groups[1].Count()) return ($"{groups.Count} different branches", false);
        return ($"{string.Join(", ", groups.Skip(1).SelectMany(g => g).Select(p => name(p.Repo)))} not on {groups[0].Key}", false);
    }

    /// <summary>
    /// Where each repository stands for a switch to <paramref name="name"/>; nothing is changed. A repository in
    /// <paramref name="createFrom"/> that hasn't got the branch gets it, from the branch given there.
    /// </summary>
    public async Task<IReadOnlyList<PartMove>> PlanAsync(IReadOnlyList<string> repos, string name, CancellationToken ct, IReadOnlyDictionary<string, string>? createFrom = null)
    {
        var plan = await Task.WhenAll(repos.Select(async repo =>
        {
            var current = await _bench.CurrentAsync(repo, ct);
            if (current == name) return new PartMove(repo, current, MoveState.There);
            var local = (await _bench.BranchesAsync(repo, ct)).Any(b => b.Name == name);
            RemoteBranch? track = null;
            if (!local)
            {
                var remotes = (await _bench.RemoteBranchesAsync(repo, ct)).Where(r => r.Branch == name).ToList();
                track = remotes.FirstOrDefault(r => r.Name.StartsWith("origin/", StringComparison.Ordinal)) ?? remotes.FirstOrDefault();
            }
            var from = "";
            var create = !local && track is null && createFrom?.TryGetValue(repo, out from) == true;
            if (!local && track is null && !create) return new PartMove(repo, current, MoveState.Missing);
            // A new branch from the one checked out changes no file: the changes simply stay.
            if (create && from == current || !await _bench.DirtyAsync(repo, ct)) return new PartMove(repo, current, MoveState.Ready, create, from ?? "", track);
            var target = local ? name : track is not null ? "refs/remotes/" + track.Name : from!;
            return new PartMove(repo, current, await _bench.CanBringChangesAsync(repo, target, ct) ? MoveState.Changes : MoveState.Clash, create, from ?? "", track);
        }));
        return plan;
    }

    /// <summary>
    /// Switches the planned repositories to <paramref name="name"/>. <paramref name="changes"/> says what happens to
    /// uncommitted ones (<see cref="MoveChanges.None"/> refuses when there are any). If one fails, the ones already
    /// moved go back with their changes, branches made here go, and the failure is thrown.
    /// </summary>
    public async Task<IReadOnlyList<PartMove>> SwitchAsync(IReadOnlyList<PartMove> plan, string name, MoveChanges changes, CancellationToken ct)
    {
        var moving = plan.Where(m => m.State is MoveState.Ready or MoveState.Changes or MoveState.Clash).ToList();
        if (moving.FirstOrDefault(m => m.State == MoveState.Changes && changes == MoveChanges.None || m.State == MoveState.Clash && changes != MoveChanges.Stash) is { } blocked)
            throw new InvalidOperationException($"{NameOf(blocked.Repo)} has uncommitted changes in the way.");
        var moved = new List<(PartMove Move, string Back, bool Stashed)>();
        foreach (var m in moving)
        {
            var back = m.Current.Length > 0 ? m.Current : (await git.RunAsync(m.Repo, ["rev-parse", "HEAD"], ct)).Trim();
            var stashed = false;
            try
            {
                if (m.State != MoveState.Ready && changes == MoveChanges.Stash)
                {
                    await _bench.StashAsync(m.Repo, $"Changes left on {(m.Current.Length > 0 ? m.Current : back[..7])}", ct);
                    stashed = true;
                }
                var args = new List<string> { "switch", "--quiet" };
                if (m.State != MoveState.Ready && !stashed) args.Add("--merge");
                if (m.Create) args.AddRange(["--no-track", "-c", name, m.From]);
                else if (m.Track is { } t) args.AddRange(["-c", name, "--track", t.Name]);
                else args.Add(name);
                await git.RunAsync(m.Repo, args, ct);
                moved.Add((m, back, stashed));
            }
            catch (Exception ex)
            {
                // This one first (it didn't move, but its changes may be stashed), then the others, the last moved first.
                var left = new List<string>();
                if (stashed) await TryAsync(m.Repo, left, ["stash", "pop", "--index", "--quiet"]);
                foreach (var (done, to, put) in Enumerable.Reverse(moved)) await GoBackAsync(done, name, to, put, left);
                if (ex is OperationCanceledException) throw;
                var also = left.Count == 0 ? "Nothing was switched." : "Not put back: " + string.Join(", ", left.Distinct()) + ".";
                throw new InvalidOperationException($"{NameOf(m.Repo)}: {FirstLine(ex.Message)} {also}", ex);
            }
        }
        return moving;
    }

    private async Task GoBackAsync(PartMove m, string name, string to, bool stashed, List<string> left)
    {
        var args = new List<string> { "switch", "--quiet" };
        if (m.Current.Length == 0) args.Add("--detach");
        if (!stashed && (m.State == MoveState.Changes || m.Create)) args.Add("--merge");
        args.Add(to);
        if (!await TryAsync(m.Repo, left, args)) return;
        if (stashed) await TryAsync(m.Repo, left, ["stash", "pop", "--index", "--quiet"]);
        // Made a moment ago and holding nothing of its own.
        if (m.Create || m.Track is not null) await TryAsync(m.Repo, left, ["branch", "--quiet", "-D", name]);
    }

    private async Task<bool> TryAsync(string repo, List<string> left, IReadOnlyList<string> args)
    {
        try
        {
            await git.RunAsync(repo, args, CancellationToken.None); // going back isn't cancelled
            return true;
        }
        catch (Exception)
        {
            left.Add(NameOf(repo));
            return false;
        }
    }

    /// <summary>Pulls each repository's branch. One with no upstream has nothing to pull; one that would conflict is left as it was.</summary>
    public Task<IReadOnlyList<PartResult>> PullAsync(IReadOnlyList<string> repos, CancellationToken ct) => EachAsync(repos, async repo =>
    {
        var current = await _bench.CurrentAsync(repo, ct);
        if ((await _bench.BranchesAsync(repo, ct)).FirstOrDefault(b => b.Name == current) is not { Upstream: not null, UpstreamGone: false })
            return new PartResult(repo, true, "not on origin yet");
        var n = await _bench.PullAsync(repo, ct);
        return new PartResult(repo, true, n == 0 ? "up to date" : $"pulled {n} commit{(n == 1 ? "" : "s")}", n);
    });

    /// <summary>
    /// Pushes the repositories with commits of their own to push. A branch not on origin yet, holding no commit that
    /// origin hasn't got (a new branch nobody worked on in this repository), stays on this PC.
    /// </summary>
    public Task<IReadOnlyList<PartResult>> PushAsync(IReadOnlyList<string> repos, CancellationToken ct) => EachAsync(repos, async repo =>
    {
        var n = await ToPushAsync(repo, ct);
        if (n == 0) return new PartResult(repo, true, "nothing to push");
        await _bench.PushAsync(repo, ct);
        return new PartResult(repo, true, $"pushed {n} commit{(n == 1 ? "" : "s")}", n);
    });

    /// <summary>Puts each repository's uncommitted changes aside, new files too; one with none is left alone.</summary>
    public Task<IReadOnlyList<PartResult>> StashAsync(IReadOnlyList<string> repos, CancellationToken ct) => EachAsync(repos, async repo =>
    {
        var files = await _bench.ChangesAsync(repo, ct);
        if (files.Count == 0) return new PartResult(repo, true, "no changes");
        await _bench.StashAsync(repo, StashEntry.MessageFor(files.Select(f => f.Path).ToList()), ct);
        return new PartResult(repo, true, $"stashed {files.Count} file{(files.Count == 1 ? "" : "s")}", files.Count);
    });

    /// <summary>How many of the checked-out branch's commits origin hasn't got on any branch, or on its own once it's there.</summary>
    public async Task<int> ToPushAsync(string repo, CancellationToken ct)
    {
        var current = await _bench.CurrentAsync(repo, ct);
        if (current.Length == 0) return 0;
        var b = (await _bench.BranchesAsync(repo, ct)).FirstOrDefault(x => x.Name == current);
        if (b is { Upstream: not null, UpstreamGone: false }) return b.Ahead;
        return int.TryParse((await git.RunAsync(repo, ["rev-list", "--count", "HEAD", "--not", "--remotes"], ct)).Trim(), out var n) ? n : 0;
    }

    /// <summary>One commit in each repository given, on the branch it has checked out; with <paramref name="push"/>, pushed after.</summary>
    public Task<IReadOnlyList<PartResult>> CommitAsync(IReadOnlyList<(string Repo, string Message, IReadOnlyList<WorkChange> Files)> parts, bool push, CancellationToken ct)
    {
        var by = parts.ToDictionary(p => p.Repo, StringComparer.OrdinalIgnoreCase);
        return EachAsync(parts.Select(p => p.Repo).ToList(), async repo =>
        {
            var hash = await _bench.CommitAsync(repo, by[repo].Message, by[repo].Files, ct);
            if (!push) return new PartResult(repo, true, "committed " + hash, 1);
            try { await _bench.PushAsync(repo, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return new PartResult(repo, false, $"committed {hash}, not pushed: {FirstLine(ex.Message)}", 1); }
            return new PartResult(repo, true, $"committed {hash} and pushed", 1);
        });
    }

    /// <summary>
    /// Deletes a branch in each repository, and on its remote first where an upstream is given: if the remote refuses,
    /// that repository keeps its branch.
    /// </summary>
    public Task<IReadOnlyList<PartResult>> DeleteAsync(IReadOnlyList<(string Repo, string? Upstream)> parts, string name, CancellationToken ct)
    {
        var up = parts.ToDictionary(p => p.Repo, p => p.Upstream, StringComparer.OrdinalIgnoreCase);
        return EachAsync(parts.Select(p => p.Repo).ToList(), async repo =>
        {
            if (up[repo] is { } upstream) await _bench.DeleteRemoteBranchesAsync(repo, [upstream], ct);
            await _bench.DeleteBranchesAsync(repo, [name], ct);
            return new PartResult(repo, true, up[repo] is null ? $"deleted {name}" : $"deleted {name} here and on origin", 1);
        });
    }

    private static async Task<IReadOnlyList<PartResult>> EachAsync(IReadOnlyList<string> repos, Func<string, Task<PartResult>> run) =>
        await Task.WhenAll(repos.Select(async repo =>
        {
            try { return await run(repo); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return new PartResult(repo, false, FirstLine(ex.Message)); }
        }));

    public static string NameOf(string repo) => Path.GetFileName(repo.TrimEnd('\\', '/'));

    private static string FirstLine(string message) => message.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? message;
}

/// <summary>
/// What a repository's run started with: its commit, its uncommitted files as they were, its .env files and its
/// command. Reload starts again only the ones where any of it is different now.
/// </summary>
public static class RunStamp
{
    /// <param name="extra">What else the run depends on: its command and settings.</param>
    /// <param name="watched">Files git may ignore that it reads (.env).</param>
    public static async Task<string> OfAsync(IGitRunner git, string repo, string extra, IEnumerable<string> watched, CancellationToken ct)
    {
        var head = (await git.RunAsync(repo, ["rev-parse", "HEAD"], ct)).Trim();
        var changes = await new GitWorkbench(git).ChangesAsync(repo, ct);
        var files = changes.Select(c => Path.Combine(repo, c.Path.Replace('/', Path.DirectorySeparatorChar)))
            .Concat(watched.Select(w => Path.Combine(repo, w))).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
        var text = new System.Text.StringBuilder(head).Append('\n').Append(extra);
        foreach (var f in files)
        {
            var info = new FileInfo(f);
            text.Append('\n').Append(f).Append('|').Append(info.Exists ? $"{info.LastWriteTimeUtc.Ticks}|{info.Length}" : "gone");
        }
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text.ToString())));
    }
}
