using System.Globalization;

namespace Crew.Core.Git;

/// <summary>A local branch: its upstream and how far apart they are, its last commit, where it's checked out.</summary>
/// <param name="Worktree">The folder it's checked out in ("" when it isn't checked out anywhere).</param>
public sealed record LocalBranch(string Name, string? Upstream, int Ahead, int Behind, bool UpstreamGone, string Subject, DateTimeOffset At,
    bool Current, string Worktree);

/// <summary>A commit for the history list and graph.</summary>
/// <param name="ByClaude">Claude wrote it with the author (its Co-Authored-By line says so).</param>
public sealed record LogCommit(string Hash, IReadOnlyList<string> Parents, string Author, DateTimeOffset At, string Subject, bool ByClaude = false)
{
    public string Short => Hash.Length > 7 ? Hash[..7] : Hash;
}

/// <summary>A file a commit changed (status: M, A, D, R…).</summary>
public sealed record CommitFile(string Path, string? OldPath, string Status, int Added, int Removed);

/// <summary>A branch on a remote: "origin/feature/x" (<paramref name="Name"/>), "feature/x" (<paramref name="Branch"/>), its last commit.</summary>
public sealed record RemoteBranch(string Name, string Branch, string Subject, string Author, DateTimeOffset At);

/// <summary>A stash: stash@{0}, its message, when it was made.</summary>
public sealed record StashEntry(string Ref, string Message, DateTimeOffset At)
{
    /// <summary>
    /// The stash as people read it: the branch it was made on and its title, without git's wording ("On dev: Fix
    /// login" → dev, "Fix login"; "WIP on dev: 1a2b3c4 Add tests" → dev, "Add tests"). A message git didn't word: as is.
    /// </summary>
    public (string Branch, string Title) Face()
    {
        var m = System.Text.RegularExpressions.Regex.Match(Message, @"^(?:On (?<b>[^:]+): (?<t>.*)|(?:WIP|index) on (?<b>[^:]+): (?:[0-9a-f]{7,40} )?(?<t>.*))$");
        if (!m.Success) return ("", Message);
        var title = m.Groups["t"].Value.Trim();
        return (m.Groups["b"].Value, title.Length > 0 ? title : Message);
    }

    /// <summary>
    /// The message Crew stashes with: the files put aside ("main.py", "main.py, models.py", "main.py, models.py and 3
    /// more"), so the list says what each stash holds.
    /// </summary>
    public static string MessageFor(IReadOnlyList<string> paths)
    {
        var names = paths.Select(p => p[(p.LastIndexOf('/') + 1)..]).Distinct().ToList();
        return names.Count switch
        {
            0 => "Uncommitted changes",
            <= 2 => string.Join(", ", names),
            _ => $"{names[0]}, {names[1]} and {names.Count - 2} more",
        };
    }
}

public enum PullOutcome { Pulled, UpToDate, Skipped }

/// <summary>What Pull all did to one branch: <paramref name="Commits"/> new commits, or why it was skipped.</summary>
public sealed record BranchPull(string Branch, PullOutcome Outcome, int Commits = 0, string? Reason = null);

/// <summary>A git action that stopped on a conflict and was undone, so nothing changed.</summary>
public sealed class GitConflictException(string message) : InvalidOperationException(message);

/// <summary>
/// The Git tab's git: reads branches, history, commits and stashes, and runs the actions the user clicks there
/// (pull, Pull all, stash, cherry-pick, revert, merge, push). An action that stops on a conflict is undone
/// (merge/cherry-pick/revert --abort) and reported, so a click never leaves the repo half-merged.
/// </summary>
public sealed class GitWorkbench(IGitRunner git)
{
    private const char Sep = '\u001f';

    /// <summary>The branch checked out here ("" when detached).</summary>
    public async Task<string> CurrentAsync(string repo, CancellationToken ct) =>
        (await git.RunAsync(repo, ["branch", "--show-current"], ct)).Trim();

    /// <summary>
    /// The folder's files as the Files tab lists them (<see cref="RepoFiles.Parse"/>): tracked ones and new ones git
    /// doesn't ignore, each with its status. Reads only.
    /// </summary>
    public async Task<IReadOnlyList<RepoFile>> FilesOnDiskAsync(string repo, CancellationToken ct) => (await FolderAsync(repo, ct)).Files;

    /// <summary>
    /// The Files tab's listing: <see cref="FilesOnDiskAsync"/>'s files and the folders with nothing listed in them (a
    /// new empty folder), and apart from them what git ignores (<see cref="RepoFiles.Ignored"/>: .env, a whole .venv/ as
    /// one folder). What Windows hides (the Hidden attribute) isn't listed, as in Explorer. Reads only.
    /// </summary>
    public async Task<RepoFolder> FolderAsync(string repo, CancellationToken ct)
    {
        var listed = git.RunAsync(repo, ["ls-files", "-z", "--cached", "--others", "--exclude-standard"], ct);
        var status = git.RunAsync(repo, ["status", "--porcelain=v1", "-z", "--untracked-files=all"], ct);
        var dirs = git.RunAsync(repo, ["ls-files", "-z", "--others", "--exclude-standard", "--directory"], ct);
        var ignoredList = git.RunAsync(repo, ["ls-files", "-z", "--others", "--ignored", "--exclude-standard", "--directory"], ct);
        var files = RepoFiles.Parse(await listed, await status);
        IEnumerable<string> Inside(string dir)
        {
            try
            {
                return Directory.GetDirectories(RepoFileOps.Full(repo, dir))
                    .Where(d => !Path.GetFileName(d).Equals(".git", StringComparison.OrdinalIgnoreCase))
                    .Select(d => dir + "/" + Path.GetFileName(d));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
        }
        var ignored = RepoFiles.Ignored(await ignoredList);
        var all = new RepoFolder(files, RepoFiles.EmptyFolders(await dirs, files, Inside), ignored.Files, ignored.Folders);
        return RepoFiles.WithoutHidden(all, rel => RepoFiles.IdeHidden(rel) || RepoFiles.HiddenOnDisk(repo, rel));
    }

    /// <summary>The uncommitted changes (<see cref="RepoFiles.Changes"/>), new files and deleted ones too. Reads only.</summary>
    public async Task<IReadOnlyList<WorkChange>> ChangesAsync(string repo, CancellationToken ct) =>
        RepoFiles.Changes(await git.RunAsync(repo, ["status", "--porcelain=v1", "-z", "--untracked-files=all"], ct));

    /// <summary>
    /// Commits the changes, as they are in the folder, on the checked-out branch: all of them, or only
    /// <paramref name="only"/> (the others stay uncommitted, staged or not as they were). <paramref name="message"/>'s
    /// first line is the summary. Refused while a file is in conflict. Returns the new commit's short hash.
    /// </summary>
    public async Task<string> CommitAsync(string repo, string message, IReadOnlyList<WorkChange>? only, CancellationToken ct)
    {
        var (summary, body) = SplitMessage(message);
        if (summary.Length == 0) throw new InvalidOperationException("Write a summary for the commit.");
        var changes = await ChangesAsync(repo, ct);
        if (changes.Any(c => c.Status == "C")) throw new InvalidOperationException("Resolve the conflicts first: a file is still in conflict.");
        var picked = only is null ? changes : changes.Where(c => only.Any(o => o.Path == c.Path)).ToList();
        if (picked.Count == 0) throw new InvalidOperationException("Nothing to commit: no file has changes.");
        List<string> args = ["commit", "--quiet", "-m", summary];
        if (body.Length > 0) args.AddRange(["-m", body]);
        if (picked.Count == changes.Count)
        {
            await git.RunAsync(repo, ["add", "-A"], ct);
            await git.RunAsync(repo, args, ct);
        }
        else
        {
            // The picked paths, from a file (a long list is past what a command line holds): staged, then committed alone.
            var list = Path.Combine(Path.GetTempPath(), "crew-commit-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                await File.WriteAllTextAsync(list, string.Join('\0', picked.Select(c => c.Path)), ct);
                await git.RunAsync(repo, ["add", "-A", "--pathspec-from-file=" + list, "--pathspec-file-nul"], ct);
                var paths = picked.Select(c => c.Path).Concat(picked.Where(c => c.From is not null).Select(c => c.From!));
                await File.WriteAllTextAsync(list, string.Join('\0', paths), ct);
                await git.RunAsync(repo, [.. args, "--pathspec-from-file=" + list, "--pathspec-file-nul"], ct);
            }
            finally { try { File.Delete(list); } catch (IOException) { } }
        }
        return (await git.RunAsync(repo, ["rev-parse", "--short", "HEAD"], ct)).Trim();
    }

    /// <summary>A commit message's summary (its first line) and the rest, each trimmed.</summary>
    public static (string Summary, string Body) SplitMessage(string message)
    {
        var text = message.Replace("\r\n", "\n").Trim();
        var cut = text.IndexOf('\n');
        return cut < 0 ? (text, "") : (text[..cut].Trim(), text[(cut + 1)..].Trim());
    }

    /// <summary>
    /// Search in files (git grep), under <paramref name="folder"/> when given. No match is an empty result; a regular
    /// expression goes to git as Perl's, or as extended when this git has no Perl ones.
    /// </summary>
    public async Task<SearchResult> SearchAsync(string repo, string query, SearchOptions options, string? folder, CancellationToken ct, IReadOnlyCollection<string>? exclude = null)
    {
        if (query.Length == 0) return new([], false);
        try { return RepoSearch.Parse(await git.RunAsync(repo, RepoSearch.Args(query, options, folder, exclude: exclude), ct)); }
        catch (GitException ex) when (ex.ExitCode == 1) { return new([], false); } // no match
        catch (GitException ex) when (options.Regex && ex.Message.Contains("perl", StringComparison.OrdinalIgnoreCase))
        {
            try { return RepoSearch.Parse(await git.RunAsync(repo, RepoSearch.Args(query, options, folder, perl: false, exclude), ct)); }
            catch (GitException again) when (again.ExitCode == 1) { return new([], false); }
        }
    }

    /// <summary>The repo's classes and functions (<see cref="RepoSymbols"/>), from the folder as it is. Reads only.</summary>
    public async Task<IReadOnlyList<RepoSymbol>> SymbolsAsync(string repo, CancellationToken ct)
    {
        try { return RepoSymbols.Parse(RepoSearch.Parse(await git.RunAsync(repo, RepoSymbols.Args(), ct), RepoSymbols.MaxSymbols).Hits); }
        catch (GitException ex) when (ex.ExitCode == 1) { return []; } // no definition anywhere
    }

    /// <summary>
    /// Who last changed each line of the file (as it is in the folder), for the editor's F10; a file git doesn't know
    /// yet has no commits to show (<see cref="Blame.None"/>).
    /// </summary>
    public async Task<Blame> BlameAsync(string repo, string path, CancellationToken ct)
    {
        try { return GitBlame.Parse(await git.RunAsync(repo, GitBlame.Args(path), ct)); }
        catch (GitException e) when (e.Message.Contains("no such path", StringComparison.OrdinalIgnoreCase)) { return Blame.None; }
    }

    /// <summary>A file as a commit has it (<paramref name="rev"/>: a hash, HEAD …), or null when it has none.</summary>
    public async Task<string?> AtAsync(string repo, string rev, string path, CancellationToken ct)
    {
        try { return await git.RunAsync(repo, ["show", rev + ":" + path], ct); }
        catch (GitException) { return null; }
    }

    /// <summary>A file as the last commit has it, or null when it has none (a new file, or no commit yet).</summary>
    public async Task<string?> AtHeadAsync(string repo, string path, CancellationToken ct)
    {
        try { return await git.RunAsync(repo, ["show", "HEAD:" + path], ct); }
        catch (GitException) { return null; }
    }

    /// <summary>The name my commits carry in this repo ("" when none is set).</summary>
    public async Task<string> UserAsync(string repo, CancellationToken ct)
    {
        try { return (await git.RunAsync(repo, ["config", "user.name"], ct)).Trim(); }
        catch (GitException) { return ""; }
    }

    /// <summary>Uncommitted changes to tracked files; with <paramref name="newFiles"/>, files git doesn't know yet count too.</summary>
    public async Task<bool> DirtyAsync(string repo, CancellationToken ct, bool newFiles = false) =>
        (await git.RunAsync(repo, ["status", "--porcelain", newFiles ? "--untracked-files=normal" : "--untracked-files=no"], ct)).Trim().Length > 0;

    /// <summary>Every local branch, the current one first, then the most recently changed.</summary>
    public async Task<IReadOnlyList<LocalBranch>> BranchesAsync(string repo, CancellationToken ct)
    {
        var format = string.Join("%1f", "%(refname:short)", "%(upstream:short)", "%(upstream:track,nobracket)", "%(subject)",
            "%(committerdate:iso-strict)", "%(HEAD)", "%(worktreepath)");
        var output = await git.RunAsync(repo, ["for-each-ref", "refs/heads", "--sort=-committerdate", "--format=" + format], ct);
        return ParseBranches(output).OrderByDescending(b => b.Current).ToList();
    }

    public static IReadOnlyList<LocalBranch> ParseBranches(string output)
    {
        var list = new List<LocalBranch>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.TrimEnd('\r').Split(Sep);
            if (f.Length < 7) continue;
            var (ahead, behind, gone) = Track(f[2]);
            list.Add(new LocalBranch(f[0], f[1].Length > 0 ? f[1] : null, ahead, behind, gone, f[3], Date(f[4]), f[5] == "*", f[6]));
        }
        return list;
    }

    /// <summary>"ahead 3, behind 1" / "behind 2" / "gone" / "".</summary>
    public static (int Ahead, int Behind, bool Gone) Track(string track)
    {
        if (track.Trim() == "gone") return (0, 0, true);
        int ahead = 0, behind = 0;
        foreach (var part in track.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var bits = part.Split(' ');
            if (bits.Length != 2 || !int.TryParse(bits[1], out var n)) continue;
            if (bits[0] == "ahead") ahead = n;
            else if (bits[0] == "behind") behind = n;
        }
        return (ahead, behind, false);
    }

    /// <summary>The newest commits reachable from <paramref name="refs"/> (all branches with "--all"), newest first, parents before children's ancestors.</summary>
    public async Task<IReadOnlyList<LogCommit>> LogAsync(string repo, IReadOnlyList<string> refs, int max, CancellationToken ct)
    {
        var args = new List<string> { "log", "--topo-order", "-n", max.ToString(CultureInfo.InvariantCulture), "--format=%H%x1f%P%x1f%an%x1f%aI%x1f%s%x1f%(trailers:key=Co-Authored-By,valueonly,separator=%x2C)" };
        args.AddRange(refs);
        args.Add("--");
        return ParseLog(await git.RunAsync(repo, args, ct));
    }

    /// <summary>
    /// The branch's commits no remote has (only on this PC), among its newest <paramref name="max"/>: what git log
    /// shows that git rev-list --not --remotes keeps. A repo without remotes: all of them.
    /// </summary>
    public async Task<IReadOnlySet<string>> LocalOnlyAsync(string repo, string branch, int max, CancellationToken ct) =>
        (await git.RunAsync(repo, LocalOnlyArgs(branch, max), ct))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> LocalOnlyArgs(string branch, int max) =>
        ["rev-list", "-n", max.ToString(CultureInfo.InvariantCulture), "refs/heads/" + branch, "--not", "--remotes", "--"];

    public static IReadOnlyList<LogCommit> ParseLog(string output)
    {
        var list = new List<LogCommit>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.TrimEnd('\r').Split(Sep);
            if (f.Length < 5) continue;
            list.Add(new LogCommit(f[0], f[1].Split(' ', StringSplitOptions.RemoveEmptyEntries), f[2], Date(f[3]), f[4],
                f.Length > 5 && f[5].Contains("claude", StringComparison.OrdinalIgnoreCase)));
        }
        return list;
    }

    // A commit never changes, so what git said of one holds: clicking back to it asks nothing.
    private readonly RecentAnswers<IReadOnlyList<CommitFile>> _files = new(200);
    private readonly RecentAnswers<string> _diffs = new(30);
    /// <summary>A longer diff isn't kept (a generated file's can be many MB).</summary>
    private const int LongestKept = 1_000_000;

    /// <summary>The files a commit (its full hash) changed against its first parent (everything, for the first commit).</summary>
    public async Task<IReadOnlyList<CommitFile>> FilesAsync(string repo, string commit, CancellationToken ct)
    {
        var key = $"{repo}|{commit}";
        if (_files.Get(key) is { } kept) return kept;
        var files = ParseFiles(await git.RunAsync(repo,
            ["diff-tree", "--no-commit-id", "-r", "-M", "--root", "-m", "--first-parent", "--raw", "--numstat", "-z", commit], ct));
        _files.Keep(key, files);
        return files;
    }

    /// <summary>
    /// Reads git's --raw --numstat -z: first every file's ":modes shas status", path (two for a rename: old, new), then
    /// every file's "added deleted path" (a rename's two paths follow on their own). A binary file counts 0 lines.
    /// </summary>
    public static IReadOnlyList<CommitFile> ParseFiles(string output)
    {
        var f = output.Split('\0');
        var files = new List<CommitFile>();
        var counts = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        for (var i = 0; i + 1 < f.Length; i++)
        {
            if (f[i].StartsWith(':'))
            {
                var status = f[i][(f[i].LastIndexOf(' ') + 1)..][..1];
                if (status is "R" or "C" && i + 2 < f.Length) { files.Add(new CommitFile(f[i + 2], f[i + 1], status, 0, 0)); i += 2; }
                else { files.Add(new CommitFile(f[i + 1], null, status, 0, 0)); i++; }
                continue;
            }
            var n = f[i].Split('\t', 3);
            if (n.Length < 3) continue;
            var path = n[2];
            if (path.Length == 0 && i + 2 < f.Length) { path = f[i + 2]; i += 2; }
            counts[path] = (int.TryParse(n[0], out var a) ? a : 0, int.TryParse(n[1], out var d) ? d : 0);
        }
        return files.Select(x => counts.TryGetValue(x.Path, out var c) ? x with { Added = c.Item1, Removed = c.Item2 } : x).ToList();
    }

    /// <summary>One file's change in a commit (its full hash), whole-file context (for the diff view).</summary>
    public async Task<string> FileDiffAsync(string repo, string commit, string path, string? oldPath, CancellationToken ct)
    {
        var key = $"{repo}|{commit}|{path}";
        if (_diffs.Get(key) is { } kept) return kept;
        var paths = oldPath is null ? new[] { path } : [oldPath, path];
        var diff = await git.RunAsync(repo, ["diff-tree", "-p", "-M", "--root", "-m", "--first-parent", "--unified=1000000", "--no-commit-id", commit, "--", .. paths], ct);
        if (diff.Length <= LongestKept) _diffs.Keep(key, diff);
        return diff;
    }

    /// <summary>
    /// Resolve (spec 6): the operation that conflicted, started again in a new worktree on <paramref name="tempBranch"/>
    /// from the branch's tip (the user's checkout isn't touched), its conflicts left there with the ancestor's lines
    /// (zdiff3, as the pull requests' conflicts). The conflicted files; none when it went through this time (committed there).
    /// </summary>
    public async Task<IReadOnlyList<string>> StartResolveAsync(string repo, ResolveOp op, string folder, string tempBranch, CancellationToken ct)
    {
        // A pull merges the upstream as it is now: its commit, since the worktree's branch has no upstream of its own.
        if (op.Kind == ResolveOp.Pull) op = op with { Ref = await Rev(repo, op.Branch + "@{u}", ct) };
        await git.RunAsync(repo, ["worktree", "add", "--quiet", "-b", tempBranch, folder, op.Branch], ct);
        try
        {
            await git.RunAsync(folder, ["-c", "merge.conflictStyle=zdiff3", "-c", "core.editor=true", .. op.Args], ct);
            return [];
        }
        catch (GitException)
        {
            var files = await ConflictedAsync(folder, ct);
            if (files.Count == 0) throw;
            return files;
        }
    }

    /// <summary>A resolve's worktree as it is (before Claude works there), to keep out of the commit anything else it changes.</summary>
    public async Task<ResolveSnapshot> SnapshotAsync(string folder, CancellationToken ct) =>
        new(await Rev(folder, "HEAD", ct), await IndexAsync(folder, ct));

    private async Task<Dictionary<string, string>> IndexAsync(string folder, CancellationToken ct)
    {
        var index = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in (await git.RunAsync(folder, ["ls-files", "-s", "-z"], ct)).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = entry.IndexOf('\t');
            if (tab < 0) continue;
            var path = entry[(tab + 1)..];
            index[path] = index.TryGetValue(path, out var had) ? had + " " + entry[..tab] : entry[..tab]; // a conflict's stages, together
        }
        return index;
    }

    /// <summary>The files with conflicts in a checkout (a resolve's worktree).</summary>
    public async Task<IReadOnlyList<string>> ConflictedAsync(string folder, CancellationToken ct) =>
        (await git.RunAsync(folder, ["diff", "--name-only", "--diff-filter=U", "-z"], ct)).Split('\0', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Every conflict decided: the files written as decided and marked resolved, then the operation's commit (the merge
    /// commit, or the picked or reverted one). What else Claude staged is put back as it was in <paramref name="before"/>
    /// and named in Strays: only the decisions go in. Refused when Claude committed on its own.
    /// </summary>
    public async Task<(string Hash, IReadOnlyList<string> Strays)> FinishResolveAsync(string folder, ResolveSnapshot before,
        IReadOnlyList<(string Path, string Text)> files, CancellationToken ct)
    {
        if (await Rev(folder, "HEAD", ct) != before.Head)
            throw new GitConflictException("Claude made a commit of its own in the resolve: discard it and resolve again.");
        var mine = files.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        var strays = new List<string>();
        foreach (var (path, entry) in await IndexAsync(folder, ct))
        {
            if (mine.Contains(path) || before.Index.TryGetValue(path, out var was) && was == entry) continue;
            strays.Add(path);
            if (before.Index.TryGetValue(path, out was) && was.Split(' ') is [var mode, var hash, "0"])
                await git.RunAsync(folder, ["update-index", "--cacheinfo", $"{mode},{hash},{path}"], ct);
            else await git.RunAsync(folder, ["rm", "--cached", "-q", "--", path], ct);
        }
        foreach (var (path, text) in files)
            await File.WriteAllTextAsync(Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar)), text, new System.Text.UTF8Encoding(false), ct);
        await git.RunAsync(folder, ["add", "--", .. mine], ct);
        await git.RunAsync(folder, ["-c", "core.editor=true", "commit", "--no-edit"], ct);
        return (await Rev(folder, "HEAD", ct), strays);
    }

    /// <summary>
    /// The resolved operation's commit onto its branch as it is: when the branch got other commits meanwhile, nothing moves
    /// (a merge commit can't be replayed over them) and it says so.
    /// </summary>
    public async Task<string> LandResolvedAsync(string repo, string folder, string branch, CancellationToken ct)
    {
        var tip = await Rev(repo, "refs/heads/" + branch, ct);
        var head = await Rev(folder, "HEAD", ct);
        if ((await git.RunAsync(folder, ["merge-base", head, tip], ct)).Trim() != tip)
            throw new GitConflictException($"{branch} got other commits meanwhile: discard this and resolve again from where it is now.");
        await MoveAsync(repo, branch, tip, head, ct);
        return head;
    }

    /// <summary>A commit's whole message: its subject and body (Why this change?).</summary>
    public async Task<string> MessageAsync(string repo, string commit, CancellationToken ct) =>
        (await git.RunAsync(repo, ["log", "-1", "--format=%B", commit, "--"], ct)).TrimEnd();

    /// <summary>How many hunks a commit has (its changes with no lines around them, as the review draws them), for its card.</summary>
    public async Task<int> HunkCountAsync(string repo, string commit, CancellationToken ct) =>
        (await git.RunAsync(repo, ["diff-tree", "-p", "-M", "--root", "-m", "--first-parent", "--unified=0", "--no-commit-id", commit], ct))
            .Split('\n').Count(l => l.StartsWith("@@ ", StringComparison.Ordinal));

    public async Task<IReadOnlyList<StashEntry>> StashesAsync(string repo, CancellationToken ct)
    {
        var output = await git.RunAsync(repo, ["stash", "list", "--format=%gd%x1f%gs%x1f%cI"], ct);
        var list = new List<StashEntry>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.TrimEnd('\r').Split(Sep);
            if (f.Length >= 3) list.Add(new StashEntry(f[0], f[1], Date(f[2])));
        }
        return list;
    }

    /// <summary>Stashes the uncommitted changes (untracked files too).</summary>
    /// <summary>
    /// Whether the uncommitted changes can come along to <paramref name="branch"/> without a clash: they are made into
    /// a commit object (<c>stash create</c>: no stash, nothing touched) and merged onto the branch in git's objects
    /// only (<c>merge-tree</c>). Nothing in the repo changes.
    /// </summary>
    public async Task<bool> CanBringChangesAsync(string repo, string branch, CancellationToken ct)
    {
        var changes = (await git.RunAsync(repo, ["stash", "create"], ct)).Trim();
        if (changes.Length == 0) return true; // no tracked file changed
        try
        {
            await git.RunAsync(repo, ["merge-tree", "--write-tree", "--merge-base=HEAD", branch.StartsWith("refs/", StringComparison.Ordinal) ? branch : "refs/heads/" + branch, changes], ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return false; }
    }

    /// <summary>Switches to <paramref name="branch"/> taking the uncommitted changes along (after <see cref="CanBringChangesAsync"/> said yes).</summary>
    public Task SwitchBringingAsync(string repo, string branch, CancellationToken ct) =>
        git.RunAsync(repo, ["switch", "--merge", "--quiet", branch], ct);

    /// <summary>
    /// Puts the uncommitted changes (new files too) aside as a stash named after the branch they were on, then
    /// switches. If the switch fails the changes are put back, so nothing is lost.
    /// </summary>
    public async Task StashAndSwitchAsync(string repo, string from, string branch, CancellationToken ct)
    {
        await StashAsync(repo, $"Changes left on {from}", ct);
        try { await git.RunAsync(repo, ["switch", "--quiet", branch], ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await git.RunAsync(repo, ["stash", "pop", "--index", "--quiet"], ct);
            throw;
        }
    }

    public async Task StashAsync(string repo, string? message, CancellationToken ct)
    {
        var args = new List<string> { "stash", "push", "--include-untracked" };
        if (message is { Length: > 0 }) { args.Add("-m"); args.Add(message); }
        await git.RunAsync(repo, args, ct);
    }

    public Task ApplyStashAsync(string repo, string stash, CancellationToken ct) => StashActionAsync(repo, "apply", stash, ct);
    public Task PopStashAsync(string repo, string stash, CancellationToken ct) => StashActionAsync(repo, "pop", stash, ct);
    public async Task DropStashAsync(string repo, string stash, CancellationToken ct) => await git.RunAsync(repo, ["stash", "drop", stash], ct);

    private async Task StashActionAsync(string repo, string action, string stash, CancellationToken ct)
    {
        try { await git.RunAsync(repo, ["stash", action, stash], ct); }
        catch (GitException ex) when (ex.Message.Contains("conflict", StringComparison.OrdinalIgnoreCase) || ex.Output.Contains("CONFLICT", StringComparison.Ordinal))
        {
            // The stash stays (git keeps it on a conflict); the files show the conflict to resolve.
            throw new GitConflictException($"{stash} conflicts with your files: resolve the marked files, the stash is kept.");
        }
    }

    /// <summary>Pulls the checked-out branch from its upstream; a conflict is undone and reported.</summary>
    public async Task<int> PullAsync(string repo, CancellationToken ct, IProgress<GitProgress>? progress = null)
    {
        var branch = await CurrentAsync(repo, ct);
        if (branch.Length == 0) throw new InvalidOperationException("No branch is checked out.");
        var b = (await BranchesAsync(repo, ct)).FirstOrDefault(x => x.Name == branch);
        if (b?.Upstream is null) throw new InvalidOperationException($"{branch} has no upstream branch to pull from.");
        if (b.UpstreamGone) throw new InvalidOperationException($"{b.Upstream} is gone from the remote.");
        await FetchAsync(repo, b.Upstream, ct, progress);
        b = (await BranchesAsync(repo, ct)).First(x => x.Name == branch);
        if (b.Behind == 0) return 0;
        progress?.Report(new GitProgress($"Updating {branch}", 0.95));
        await MergeOrUndoAsync(repo, ["merge", "--no-edit", b.Ahead == 0 ? "--ff-only" : "--no-ff", "@{u}"], $"Pulling {branch} would conflict");
        return b.Behind;
    }

    /// <summary>
    /// Brings every local branch up to date with its upstream. A branch that's only behind fast-forwards; one that
    /// went both ways gets a merge commit, made without touching any working copy (merge-tree), or for the
    /// checked-out branch with a normal merge. A branch that would conflict, has uncommitted changes, or is checked
    /// out in another worktree is skipped and left exactly as it was. With <paramref name="only"/> (the branch menu's
    /// Update), just those branches, each the same way.
    /// </summary>
    public async Task<IReadOnlyList<BranchPull>> PullAllAsync(string repo, CancellationToken ct, IReadOnlyCollection<string>? only = null)
    {
        await git.RunAsync(repo, ["fetch", "--all", "--prune", "--quiet"], ct);
        var here = Norm(await git.RunAsync(repo, ["rev-parse", "--show-toplevel"], ct));
        var results = new List<BranchPull>();
        var branches = await BranchesAsync(repo, ct);
        var moved = await FastForwardAsync(repo, branches.Where(b => (only is null || only.Contains(b.Name))
            && b is { Upstream: not null, UpstreamGone: false, Behind: > 0, Ahead: 0, Worktree.Length: 0 }).ToList(), ct);
        foreach (var b in branches)
        {
            if (only is not null && !only.Contains(b.Name)) continue;
            if (b.Upstream is null) continue; // nothing to pull from
            if (b.UpstreamGone) { results.Add(new(b.Name, PullOutcome.Skipped, Reason: "its remote branch is gone")); continue; }
            if (b.Behind == 0) { results.Add(new(b.Name, PullOutcome.UpToDate)); continue; }
            try
            {
                if (b.Worktree.Length > 0 && Norm(b.Worktree) != here)
                    results.Add(new(b.Name, PullOutcome.Skipped, Reason: "it's checked out in another worktree"));
                else if (b.Worktree.Length > 0)
                {
                    if (await DirtyAsync(repo, ct)) { results.Add(new(b.Name, PullOutcome.Skipped, Reason: "it has uncommitted changes")); continue; }
                    await MergeOrUndoAsync(repo, ["merge", "--no-edit", b.Ahead == 0 ? "--ff-only" : "--no-ff", "@{u}"], "conflict");
                    results.Add(new(b.Name, PullOutcome.Pulled, b.Behind));
                }
                else if (b.Ahead == 0)
                {
                    if (!moved)
                    {
                        var old = await Rev(repo, "refs/heads/" + b.Name, ct);
                        await git.RunAsync(repo, ["update-ref", "-m", "crew: pull all", "refs/heads/" + b.Name, await Rev(repo, b.Upstream, ct), old], ct);
                    }
                    results.Add(new(b.Name, PullOutcome.Pulled, b.Behind));
                }
                else if (await MergeInPlaceAsync(repo, b, ct))
                    results.Add(new(b.Name, PullOutcome.Pulled, b.Behind));
                else
                    results.Add(new(b.Name, PullOutcome.Skipped, Reason: "it would conflict"));
            }
            catch (GitConflictException) { results.Add(new(b.Name, PullOutcome.Skipped, Reason: "it would conflict")); }
            catch (GitException ex) { results.Add(new(b.Name, PullOutcome.Skipped, Reason: ex.Message.Split('\n')[0].Trim())); }
        }
        return results;
    }

    /// <summary>
    /// Moves branches that are only behind to their upstreams, all in one command: a fetch from the repo itself, which
    /// moves a branch only forward and never one that's checked out. False when git refused any (then each is done by
    /// itself, and says why).
    /// </summary>
    private async Task<bool> FastForwardAsync(string repo, IReadOnlyList<LocalBranch> behind, CancellationToken ct)
    {
        if (behind.Count == 0) return true;
        try
        {
            await git.RunAsync(repo, ["fetch", ".", "--quiet", "--no-tags", "--no-prune", "--no-write-fetch-head", "--no-auto-maintenance", "--no-recurse-submodules",
                .. behind.Select(b => $"refs/remotes/{b.Upstream}:refs/heads/{b.Name}")],
                new Dictionary<string, string> { ["GIT_REFLOG_ACTION"] = "crew: pull all" }, ct);
            return true;
        }
        catch (GitException) { return false; }
    }

    /// <summary>Merges the upstream into a branch that isn't checked out, in git's objects only; false on a conflict.</summary>
    private async Task<bool> MergeInPlaceAsync(string repo, LocalBranch b, CancellationToken ct)
    {
        string tree;
        try { tree = (await git.RunAsync(repo, ["merge-tree", "--write-tree", "--no-messages", "refs/heads/" + b.Name, b.Upstream!], ct)).Split('\n')[0].Trim(); }
        catch (GitException ex) when (ex.ExitCode == 1) { return false; }
        var old = await Rev(repo, "refs/heads/" + b.Name, ct);
        var upstream = await Rev(repo, b.Upstream!, ct);
        var commit = (await git.RunAsync(repo, ["commit-tree", tree, "-p", old, "-p", upstream, "-m", $"Merge branch '{b.Upstream}' into {b.Name}"], ct)).Trim();
        await git.RunAsync(repo, ["update-ref", "-m", "crew: pull all", "refs/heads/" + b.Name, commit, old], ct);
        return true;
    }

    /// <summary>Cherry-picks a commit onto the checked-out branch; a conflict is undone and reported.</summary>
    public async Task CherryPickAsync(string repo, LogCommit commit, CancellationToken ct)
    {
        await NeedCleanAsync(repo, "cherry-pick", ct);
        var args = new List<string> { "cherry-pick" };
        if (commit.Parents.Count > 1) args.AddRange(["-m", "1"]);
        args.Add(commit.Hash);
        await MergeOrUndoAsync(repo, args, $"Cherry-picking {commit.Short} would conflict", "cherry-pick");
    }

    /// <summary>Reverts a commit on the checked-out branch (a new commit); a conflict is undone and reported.</summary>
    public async Task RevertAsync(string repo, LogCommit commit, CancellationToken ct)
    {
        await NeedCleanAsync(repo, "revert", ct);
        var args = new List<string> { "revert", "--no-edit" };
        if (commit.Parents.Count > 1) args.AddRange(["-m", "1"]);
        args.Add(commit.Hash);
        await MergeOrUndoAsync(repo, args, $"Reverting {commit.Short} would conflict", "revert");
    }

    /// <summary>Merges a branch into the checked-out one; a conflict is undone and reported.</summary>
    public async Task MergeAsync(string repo, string branch, CancellationToken ct)
    {
        await NeedCleanAsync(repo, "merge", ct);
        await MergeOrUndoAsync(repo, ["merge", "--no-edit", branch], $"Merging {branch} would conflict");
    }

    /// <summary>Pushes the checked-out branch, setting its upstream on the first push.</summary>
    public async Task PushAsync(string repo, CancellationToken ct)
    {
        var branch = await CurrentAsync(repo, ct);
        if (branch.Length == 0) throw new InvalidOperationException("No branch is checked out.");
        var b = (await BranchesAsync(repo, ct)).FirstOrDefault(x => x.Name == branch);
        if (b?.Upstream is null || b.UpstreamGone)
            await git.RunAsync(repo, ["push", "--set-upstream", await RemoteAsync(repo, ct), "HEAD:refs/heads/" + branch], ct);
        else
            await git.RunAsync(repo, ["push"], ct);
    }

    /// <summary>Pushes a branch (checked out or not) to the remote, setting its upstream; for Create PR.</summary>
    public async Task PushBranchAsync(string repo, string branch, CancellationToken ct) =>
        await git.RunAsync(repo, ["push", "--set-upstream", await RemoteAsync(repo, ct), $"refs/heads/{branch}:refs/heads/{branch}"], ct);

    /// <summary>Creates a branch from <paramref name="from"/> and switches to it (uncommitted changes come along).</summary>
    public async Task CreateBranchAsync(string repo, string name, string from, CancellationToken ct) =>
        await git.RunAsync(repo, ["switch", "--quiet", "-c", name, from], ct);

    /// <summary>Every branch on the remotes (as of the last fetch), newest first; origin/HEAD left out.</summary>
    public async Task<IReadOnlyList<RemoteBranch>> RemoteBranchesAsync(string repo, CancellationToken ct)
    {
        var format = string.Join("%1f", "%(refname:short)", "%(symref)", "%(subject)", "%(authorname)", "%(committerdate:iso-strict)");
        return ParseRemoteBranches(await git.RunAsync(repo, ["for-each-ref", "refs/remotes", "--sort=-committerdate", "--format=" + format], ct));
    }

    public static IReadOnlyList<RemoteBranch> ParseRemoteBranches(string output)
    {
        var list = new List<RemoteBranch>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.TrimEnd('\r').Split(Sep);
            if (f.Length < 5 || f[1].Length > 0) continue; // origin/HEAD points at another branch
            var slash = f[0].IndexOf('/');
            if (slash <= 0 || slash == f[0].Length - 1) continue; // "origin": the short name of origin/HEAD
            list.Add(new RemoteBranch(f[0], f[0][(slash + 1)..], f[2], f[3], Date(f[4])));
        }
        return list;
    }

    /// <summary>Makes a local branch from a remote one ("origin/x" → x, tracking it), without switching to it.</summary>
    public async Task TrackAsync(string repo, RemoteBranch remote, CancellationToken ct) =>
        await git.RunAsync(repo, ["branch", "--quiet", "--track", remote.Branch, remote.Name], ct);

    /// <summary>
    /// The commits on <paramref name="branch"/> that no other branch holds, local or remote: what deleting it loses.
    /// With <paramref name="upstream"/> ("origin/x", deleted too), its copy on the remote doesn't count either.
    /// </summary>
    public Task<int> LostCommitsAsync(string repo, string branch, string? upstream, CancellationToken ct) =>
        LostCommitsAsync(repo, [branch], upstream is null ? [] : [upstream], ct);

    /// <summary>
    /// The commits on any of <paramref name="branches"/> that no other branch holds, counted once, in one git call:
    /// what deleting them all loses (a commit only they share counts). Their <paramref name="upstreams"/>, deleted
    /// too, don't hold anything either.
    /// </summary>
    public async Task<int> LostCommitsAsync(string repo, IReadOnlyList<string> branches, IReadOnlyList<string> upstreams, CancellationToken ct)
    {
        if (branches.Count == 0) return 0;
        List<string> args = ["rev-list", "--count", .. branches.Select(b => "refs/heads/" + b), "--not"];
        args.AddRange(branches.Select(b => "--exclude=" + b));
        args.Add("--branches");
        args.AddRange(upstreams.Select(u => "--exclude=" + u));
        args.Add("--remotes");
        return int.TryParse((await git.RunAsync(repo, args, ct)).Trim(), out var n) ? n : 0;
    }

    /// <summary>Deletes a local branch, merged or not (the dialog has said what would be lost).</summary>
    public Task DeleteBranchAsync(string repo, string branch, CancellationToken ct) => DeleteBranchesAsync(repo, [branch], ct);

    /// <summary>Deletes local branches, merged or not, in one git call.</summary>
    public async Task DeleteBranchesAsync(string repo, IReadOnlyList<string> branches, CancellationToken ct)
    {
        if (branches.Count > 0) await git.RunAsync(repo, ["branch", "--quiet", "-D", .. branches], ct);
    }

    /// <summary>Deletes a branch on its remote: "origin/feature/x" → push origin --delete feature/x.</summary>
    public Task DeleteRemoteBranchAsync(string repo, string upstream, CancellationToken ct) => DeleteRemoteBranchesAsync(repo, [upstream], ct);

    /// <summary>Deletes branches on their remotes: one push per remote ("origin/a", "origin/b" → push origin --delete a b).</summary>
    public async Task DeleteRemoteBranchesAsync(string repo, IReadOnlyList<string> upstreams, CancellationToken ct)
    {
        foreach (var remote in upstreams.Select(SplitUpstream).GroupBy(x => x.Remote))
            await git.RunAsync(repo, ["push", "--quiet", remote.Key, "--delete", .. remote.Select(x => x.Branch)], ct);
    }

    /// <summary>"origin/feature/x" → ("origin", "feature/x").</summary>
    public static (string Remote, string Branch) SplitUpstream(string upstream)
    {
        var slash = upstream.IndexOf('/');
        if (slash <= 0 || slash == upstream.Length - 1) throw new ArgumentException($"Not a remote branch: {upstream}", nameof(upstream));
        return (upstream[..slash], upstream[(slash + 1)..]);
    }

    /// <summary>The remote's default branch (origin's HEAD), else main or master when there is one; null when none.</summary>
    public async Task<string?> DefaultBranchAsync(string repo, CancellationToken ct)
    {
        try
        {
            var head = (await git.RunAsync(repo, ["symbolic-ref", "--quiet", "--short", "refs/remotes/origin/HEAD"], ct)).Trim();
            if (head.StartsWith("origin/")) return head["origin/".Length..];
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* no origin/HEAD */ }
        var local = (await git.RunAsync(repo, ["for-each-ref", "--format=%(refname:short)", "refs/heads/main", "refs/heads/master"], ct))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return local.Contains("main") ? "main" : local.Contains("master") ? "master" : null;
    }

    /// <summary>The branches switched to lately, the latest first (from HEAD's reflog), at most <paramref name="max"/>.</summary>
    /// <summary>Each branch switched to lately (the reflog's last 1000 entries), the newest first, repeats kept: <see cref="QuickSwitch.Rank"/>.</summary>
    public async Task<IReadOnlyList<string>> BranchUsesAsync(string repo, CancellationToken ct)
    {
        try { return QuickSwitch.BranchUses(await git.RunAsync(repo, ["reflog", "show", "--format=%gs", "-n", "1000", "HEAD"], ct)); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return []; }
    }

    public async Task<IReadOnlyList<string>> RecentAsync(string repo, int max, CancellationToken ct)
    {
        try { return ParseRecent(await git.RunAsync(repo, ["reflog", "show", "--format=%gs", "-n", "300", "HEAD"], ct), max); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return []; }
    }

    /// <summary>The reflog's "checkout: moving from a to b" lines: b, then a, latest first, each once; commits skipped.</summary>
    public static IReadOnlyList<string> ParseRecent(string reflog, int max)
    {
        const string Marker = "checkout: moving from ";
        var list = new List<string>();
        foreach (var raw in reflog.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith(Marker)) continue;
            var rest = line[Marker.Length..];
            var to = rest.LastIndexOf(" to ", StringComparison.Ordinal);
            if (to < 0) continue;
            foreach (var name in new[] { rest[(to + 4)..], rest[..to] })
            {
                if (name.Length == 0 || list.Contains(name) || IsHash(name)) continue;
                list.Add(name);
                if (list.Count == max) return list;
            }
        }
        return list;
    }

    private static bool IsHash(string s) => s.Length >= 7 && s.All(Uri.IsHexDigit);

    /// <summary>
    /// A new worktree in <paramref name="folder"/> on a new branch made from <paramref name="from"/> (the repo's own
    /// checkout stays as it is). Returns the commit it starts at: what's changed is counted from there.
    /// </summary>
    public async Task<string> AddWorktreeAsync(string repo, string folder, string branch, string from, CancellationToken ct)
    {
        await git.RunAsync(repo, ["worktree", "add", "--quiet", "-b", branch, folder, from], ct);
        return (await git.RunAsync(folder, ["rev-parse", "HEAD"], ct)).Trim();
    }

    /// <summary>
    /// What's changed in a worktree since <paramref name="start"/>, new files too (staged there to be counted), and
    /// commits made in it as well (an agent that committed anyway).
    /// </summary>
    public async Task<IReadOnlyList<CommitFile>> WorktreeChangesAsync(string folder, string start, CancellationToken ct)
    {
        await git.RunAsync(folder, ["add", "-A"], ct);
        return ParseFiles(await git.RunAsync(folder, ["diff", "--cached", "-M", "--raw", "--numstat", "-z", start], ct));
    }

    /// <summary>
    /// Everything changed in the worktree since <paramref name="start"/> as one commit, the agent's own commits folded
    /// in, with <paramref name="trailer"/> (who wrote it) at its end. It's on the worktree's branch only, until
    /// <see cref="LandAsync"/>.
    /// </summary>
    /// <returns>The commit made.</returns>
    public async Task<string> CommitWorktreeAsync(string folder, string start, string message, string trailer, CancellationToken ct)
    {
        await git.RunAsync(folder, ["add", "-A"], ct);
        await git.RunAsync(folder, ["reset", "--quiet", "--soft", start], ct);
        await git.RunAsync(folder, ["commit", "--quiet", "-m", message, "-m", trailer], ct);
        return (await git.RunAsync(folder, ["rev-parse", "HEAD"], ct)).Trim();
    }

    /// <summary>
    /// Puts the worktree's commit on <paramref name="branch"/> and returns it: the branch moves forward to it, after it's
    /// replayed on what the branch got meanwhile. Nothing moves when that clashes, or when a file it changes has
    /// uncommitted changes where the branch is checked out; the worktree keeps the commit.
    /// </summary>
    public async Task<string> LandAsync(string repo, string folder, string branch, CancellationToken ct)
    {
        var tip = await Rev(repo, "refs/heads/" + branch, ct);
        if ((await git.RunAsync(folder, ["merge-base", "HEAD", tip], ct)).Trim() != tip)
        {
            try { await git.RunAsync(folder, ["rebase", "--quiet", tip], CancellationToken.None); }
            catch (GitException)
            {
                try { await git.RunAsync(folder, ["rebase", "--abort"], CancellationToken.None); } catch (GitException) { }
                throw new GitConflictException($"{branch} got other commits meanwhile, and they clash with this one.");
            }
        }
        var commit = await Rev(folder, "HEAD", ct);
        await MoveAsync(repo, branch, tip, commit, ct);
        return commit;
    }

    /// <summary>
    /// Moves a branch forward to <paramref name="to"/>, with its files where it's checked out. Uncommitted changes stay:
    /// when one is in a file that would change, nothing moves.
    /// </summary>
    private async Task MoveAsync(string repo, string branch, string from, string to, CancellationToken ct)
    {
        var at = (await BranchesAsync(repo, ct)).FirstOrDefault(b => b.Name == branch)?.Worktree ?? "";
        if (at.Length == 0)
        {
            await git.RunAsync(repo, ["update-ref", "-m", "crew: Ask Claude", "refs/heads/" + branch, to, from], ct);
            return;
        }
        try { await git.RunAsync(at, ["merge", "--ff-only", "--quiet", to], CancellationToken.None); }
        catch (GitException ex) when (ex.Message.Contains("would be overwritten", StringComparison.Ordinal))
        {
            var files = ex.Message.Split('\n').Where(l => l.StartsWith('\t')).Select(l => l.Trim()).ToList();
            var what = files.Count == 0 ? "a file this changes" : files.Count == 1 ? files[0] : $"{files[0]} and {files.Count - 1} more";
            throw new InvalidOperationException($"You have uncommitted changes in {what}. Commit or stash them first.");
        }
    }

    /// <summary>
    /// Takes a commit back with a new one on <paramref name="branch"/>, made in git's objects, so the branch needn't be
    /// checked out nor clean. Later commits on the same lines: a conflict, and nothing changes.
    /// </summary>
    public async Task UndoAsync(string repo, string branch, LogCommit commit, CancellationToken ct)
    {
        var tip = await Rev(repo, "refs/heads/" + branch, ct);
        string tree;
        try { tree = (await git.RunAsync(repo, ["merge-tree", "--write-tree", "--no-messages", "--merge-base=" + commit.Hash, tip, commit.Hash + "^1"], ct)).Split('\n')[0].Trim(); }
        catch (GitException ex) when (ex.ExitCode == 1) { throw new GitConflictException($"Later commits changed the same lines as {commit.Short}; nothing changed."); }
        await CommitTreeAsync(repo, branch, tip, tree, $"Revert \"{commit.Subject}\"", $"This reverts commit {commit.Hash}.", "It's undone already.", ct);
    }

    /// <summary>
    /// Back to here (spec 8): every commit in <paramref name="later"/> (newest first: the changes made after
    /// <paramref name="to"/>) taken back with one new commit on <paramref name="branch"/>, made in git's objects like
    /// <see cref="UndoAsync"/>: commits of others in between stay, and nothing is rewritten. Returns the new commit.
    /// Later commits on the same lines: a conflict, and nothing changes.
    /// </summary>
    public async Task<string> BackToAsync(string repo, string branch, LogCommit to, IReadOnlyList<LogCommit> later, CancellationToken ct)
    {
        var tip = await Rev(repo, "refs/heads/" + branch, ct);
        var at = tip;
        foreach (var c in later)
        {
            string tree;
            try { tree = (await git.RunAsync(repo, ["merge-tree", "--write-tree", "--no-messages", "--merge-base=" + c.Hash, at, c.Hash + "^1"], ct)).Split('\n')[0].Trim(); }
            catch (GitException ex) when (ex.ExitCode == 1) { throw new GitConflictException($"Later commits changed the same lines as {c.Short}; nothing changed."); }
            at = (await git.RunAsync(repo, ["commit-tree", tree, "-p", at, "-m", "Back to: step"], ct)).Trim(); // a step only: no ref points at it
        }
        var body = $"This reverts {later.Count} commit{(later.Count == 1 ? "" : "s")} made after {to.Hash}:\n" + string.Join("\n", later.Select(c => $"{c.Hash} {c.Subject}"));
        return await CommitTreeAsync(repo, branch, tip, await TreeAsync(repo, at, ct), $"Back to \"{to.Subject}\"", body, "They're undone already.", ct);
    }

    /// <summary>Brings every file back to how it was at a commit, with a new commit on <paramref name="branch"/>: the later ones stay in the history.</summary>
    public async Task RestoreAsync(string repo, string branch, LogCommit commit, CancellationToken ct)
    {
        var tip = await Rev(repo, "refs/heads/" + branch, ct);
        await CommitTreeAsync(repo, branch, tip, await TreeAsync(repo, commit.Hash, ct), $"Restore \"{commit.Subject}\"", $"The files are as they were at {commit.Hash}.",
            "The files are already as they were then.", ct);
    }

    /// <summary>
    /// Takes some hunks of <paramref name="commit"/> back with a new commit on <paramref name="branch"/>, the rest of it
    /// kept. Made in git's objects like <see cref="UndoAsync"/>: the commit's files with those hunks put back are merged
    /// onto the branch's tip, so later commits stay, and the commit itself is never rewritten (a pushed branch stays safe).
    /// Returns the new commit. Later commits on the same lines: a conflict, and nothing changes.
    /// </summary>
    public async Task<string> DropHunksAsync(string repo, string branch, LogCommit commit, IReadOnlyList<FileDrop> files, CancellationToken ct)
    {
        var count = files.Sum(f => f.Hunks.Count);
        if (count == 0) throw new InvalidOperationException("No hunk is marked to drop.");
        var tip = await Rev(repo, "refs/heads/" + branch, ct);
        var parent = commit.Parents.Count > 0 ? commit.Parents[0] : null;
        var index = Path.Combine(Path.GetTempPath(), "crew-drop-" + Guid.NewGuid().ToString("N")[..8]);
        var blob = index + ".blob";
        var env = new Dictionary<string, string> { ["GIT_INDEX_FILE"] = index };
        try
        {
            await git.RunAsync(repo, ["read-tree", commit.Hash], env, ct);
            foreach (var f in files.Where(f => f.Hunks.Count > 0))
            {
                var (after, bom, mode) = await BlobAsync(repo, commit.Hash, f.Path, ct);
                var (before, oldBom, oldMode) = parent is null ? ("", false, (string?)null) : await BlobAsync(repo, parent, f.OldPath ?? f.Path, ct);
                var text = HunkDrop.Apply(before, after, f.Hunks);
                if (text.Length == 0 && oldMode is null) // a file the change added, all of it dropped: it goes
                {
                    await git.RunAsync(repo, ["update-index", "--force-remove", "--", f.Path], env, ct);
                    continue;
                }
                await File.WriteAllBytesAsync(blob, [.. (bom || (mode is null && oldBom) ? new byte[] { 0xEF, 0xBB, 0xBF } : []), .. System.Text.Encoding.UTF8.GetBytes(text)], ct);
                var hash = (await git.RunAsync(repo, ["hash-object", "-w", "--no-filters", blob], ct)).Trim();
                await git.RunAsync(repo, ["update-index", "--add", "--cacheinfo", $"{mode ?? oldMode ?? "100644"},{hash},{f.Path}"], env, ct);
            }
            var kept = (await git.RunAsync(repo, ["write-tree"], env, ct)).Trim();
            var partial = (await git.RunAsync(repo, ["commit-tree", kept, "-p", commit.Hash, "-m", "crew: hunks dropped"], ct)).Trim();
            string tree;
            try { tree = (await git.RunAsync(repo, ["merge-tree", "--write-tree", "--no-messages", "--merge-base=" + commit.Hash, tip, partial], ct)).Split('\n')[0].Trim(); }
            catch (GitException ex) when (ex.ExitCode == 1) { throw new GitConflictException($"Later commits changed the same lines as those hunks of {commit.Short}; nothing changed."); }
            var where = string.Join(", ", files.Where(f => f.Hunks.Count > 0).Select(f => $"{f.Path} ({string.Join(", ", f.Hunks.Select(h => h.Lines))})"));
            return await CommitTreeAsync(repo, branch, tip, tree, HunkDrop.Subject(count, commit.Subject), $"Takes back part of commit {commit.Hash}: {where}.",
                "Those lines are already as they were.", ct);
        }
        finally
        {
            foreach (var temp in new[] { index, blob }) try { File.Delete(temp); } catch (IOException) { }
        }
    }

    /// <summary>A file at a commit: its text, whether it starts with a UTF-8 byte order mark, and its mode (null: not there).</summary>
    private async Task<(string Text, bool Bom, string? Mode)> BlobAsync(string repo, string commit, string path, CancellationToken ct)
    {
        var entry = (await git.RunAsync(repo, ["ls-tree", commit, "--", path], ct)).Trim();
        if (entry.Length == 0) return ("", false, null);
        var mode = entry[..entry.IndexOf(' ')];
        var text = await git.RunAsync(repo, ["cat-file", "blob", $"{commit}:{path}"], ct);
        // The reader takes a byte order mark off; the blob's size says it was there.
        var size = long.Parse((await git.RunAsync(repo, ["cat-file", "-s", $"{commit}:{path}"], ct)).Trim(), CultureInfo.InvariantCulture);
        return (text, size == System.Text.Encoding.UTF8.GetByteCount(text) + 3, mode);
    }

    private async Task<string> TreeAsync(string repo, string commit, CancellationToken ct) =>
        (await git.RunAsync(repo, ["rev-parse", "--verify", commit + "^{tree}"], ct)).Trim();

    private async Task<string> CommitTreeAsync(string repo, string branch, string tip, string tree, string subject, string body, string same, CancellationToken ct)
    {
        if (tree == await TreeAsync(repo, tip, ct)) throw new InvalidOperationException(same);
        var commit = (await git.RunAsync(repo, ["commit-tree", tree, "-p", tip, "-m", subject, "-m", body], ct)).Trim();
        await MoveAsync(repo, branch, tip, commit, ct);
        return commit;
    }

    /// <summary>Throws the worktree away with its changes, and its branch when <paramref name="branch"/> is given.</summary>
    public async Task DiscardWorktreeAsync(string repo, string folder, string? branch, CancellationToken ct)
    {
        if (Directory.Exists(folder)) await git.RunAsync(repo, ["worktree", "remove", "--force", folder], ct);
        else await git.RunAsync(repo, ["worktree", "prune"], ct);
        if (branch is not null) await git.RunAsync(repo, ["branch", "-D", branch], ct);
    }

    /// <summary>Fetches the remote of an upstream ("origin/main" → origin).</summary>
    public async Task FetchAsync(string repo, string upstream, CancellationToken ct, IProgress<GitProgress>? progress = null)
    {
        var remote = upstream.Contains('/') ? upstream[..upstream.IndexOf('/')] : await RemoteAsync(repo, ct);
        if (progress is null) await git.RunAsync(repo, ["fetch", remote, "--prune", "--quiet"], ct);
        else
            await git.RunWithProgressAsync(repo, ["fetch", remote, "--prune", "--progress"], line =>
            {
                if (GitProgress.OfFetch(line) is { } step) progress.Report(step);
            }, ct);
    }

    private async Task<string> RemoteAsync(string repo, CancellationToken ct)
    {
        var remotes = (await git.RunAsync(repo, ["remote"], ct)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return remotes.Contains("origin") ? "origin" : remotes.FirstOrDefault() ?? throw new InvalidOperationException("This repo has no remote.");
    }

    private async Task NeedCleanAsync(string repo, string what, CancellationToken ct)
    {
        if (await DirtyAsync(repo, ct)) throw new InvalidOperationException($"Commit or stash your changes before a {what}.");
    }

    /// <summary>Runs a merge-like command; on failure it's aborted (back to where it was) and reported as a conflict.</summary>
    private async Task MergeOrUndoAsync(string repo, IReadOnlyList<string> args, string conflict, string abort = "merge")
    {
        try { await git.RunAsync(repo, args, CancellationToken.None); } // not cancelled half-way: a merge stops whole
        catch (GitException ex)
        {
            var conflicted = ex.Output.Contains("CONFLICT", StringComparison.Ordinal) || ex.Message.Contains("conflict", StringComparison.OrdinalIgnoreCase);
            if (!conflicted) throw;
            try { await git.RunAsync(repo, [abort, "--abort"], CancellationToken.None); } catch (GitException) { }
            throw new GitConflictException(conflict + "; nothing changed.");
        }
    }

    private async Task<string> Rev(string repo, string rev, CancellationToken ct) =>
        (await git.RunAsync(repo, ["rev-parse", "--verify", rev + "^{commit}"], ct)).Trim();

    private static string Norm(string path) => path.Trim().Replace('\\', '/').TrimEnd('/').ToLowerInvariant();

    private static DateTimeOffset Date(string s) =>
        DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : DateTimeOffset.MinValue;
}
