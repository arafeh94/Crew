using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>A branch compared with the base branch it came from, in one repo.</summary>
public record DiffRange(string Repo, string RepoPath, string Branch, string Ref, string BaseName, string Base);

/// <summary>A pull request's range, and its newest commit on this PC.</summary>
public record PrRange(DiffRange Range, string Head);

/// <summary>A changed file. Status: A added, M modified, D deleted, R renamed. Added/Removed are -1 for a binary file.</summary>
public record DiffFile(DiffRange Range, string Path, string? OldPath, char Status, int Added, int Removed)
{
    public bool Binary => Added < 0;
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];
    public string Folder => Path.Contains('/') ? Path[..Path.LastIndexOf('/')] : "";
}

/// <summary>
/// A file both sides changed in the same lines, so GitHub won't merge: the file as the merge would leave it, with the
/// base branch's lines at each conflict (<see cref="Ours"/>) and the branch's lines there (<see cref="Theirs"/>).
/// Everything else is the same on both sides, so a diff of the two shows only the conflicts. Spots 0: a conflict
/// with no lines to show (a file deleted on one side, renamed on both, or binary).
/// </summary>
public sealed record ConflictFile(string Path, int Spots, string Ours, string Theirs)
{
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];
    public string Folder => Path.Contains('/') ? Path[..Path.LastIndexOf('/')] : "";

    /// <summary>Each conflict: where it is on each side and the lines there when the branch left the base branch.</summary>
    public IReadOnlyList<ConflictSpot> At { get; init; } = [];

    /// <summary>The commit the branch left the base branch at (git's short hash), when git named it.</summary>
    public string? Ancestor { get; init; }

    /// <summary>
    /// What each side did at each conflict whose ancestor's lines git gave: its new lines (line numbers in
    /// <see cref="Ours"/> or <see cref="Theirs"/>) and the ancestor's lines it took out (indexes into
    /// <see cref="ConflictSpot.Before"/>).
    /// </summary>
    public IReadOnlyList<(ConflictSpot Spot, ConflictSide Ours, ConflictSide Theirs)> Changes()
    {
        var ours = Ours.Split('\n');
        var theirs = Theirs.Split('\n');
        ConflictSide Side(string[] lines, int first, int count, IReadOnlyList<string> before)
        {
            var start = Math.Clamp(first - 1, 0, lines.Length);
            var mine = lines.AsSpan(start, Math.Clamp(count, 0, lines.Length - start)).ToArray();
            var (added, removed) = ConflictSpot.Change(before, mine);
            return new ConflictSide(first, added.Select(i => start + i + 1).ToList(), removed);
        }
        return At.Where(s => s.Before is not null)
            .Select(s => (s, Side(ours, s.OursLine, s.OursCount, s.Before!), Side(theirs, s.TheirsLine, s.TheirsCount, s.Before!)))
            .ToList();
    }
}

/// <summary>One side at a conflict: where its lines start, its new ones (line numbers) and the ancestor's it took out.</summary>
public sealed record ConflictSide(int Line, IReadOnlyList<int> Added, IReadOnlyList<int> Removed);

/// <summary>
/// One conflict of a <see cref="ConflictFile"/>: where its lines are on each side (first line, 1-based, and how many,
/// in <see cref="ConflictFile.Ours"/> and <see cref="ConflictFile.Theirs"/>; a side with none has its lines where
/// they would be) and the lines there when the branch left the base branch, the common ancestor's. Without those a
/// conflict can't say which side did what: one side's extra line may be its own addition or the other's deletion.
/// <see cref="Before"/> is null when git didn't give them.
/// </summary>
public sealed record ConflictSpot(int OursLine, int OursCount, int TheirsLine, int TheirsCount, IReadOnlyList<string>? Before)
{
    /// <summary>Lines compared by content: beyond this many pairs a side counts as having replaced them all.</summary>
    private const int MaxPairs = 250_000;

    /// <summary>
    /// What one side did to the ancestor's lines: its lines that weren't there (indexes into <paramref name="after"/>)
    /// and the ancestor's lines it took out (indexes into <paramref name="before"/>). Lines are matched as in a diff
    /// (the longest run they share, in order), ignoring a trailing carriage return.
    /// </summary>
    public static (IReadOnlyList<int> Added, IReadOnlyList<int> Removed) Change(IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        int n = before.Count, m = after.Count;
        if ((long)n * m > MaxPairs) return (Enumerable.Range(0, m).ToList(), Enumerable.Range(0, n).ToList());
        static string Line(string s) => s.TrimEnd('\r');
        // common[i, j]: how many lines before[i..] and after[j..] share, in order.
        var common = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
                common[i, j] = Line(before[i]) == Line(after[j]) ? common[i + 1, j + 1] + 1 : Math.Max(common[i + 1, j], common[i, j + 1]);
        var added = new List<int>();
        var removed = new List<int>();
        int a = 0, b = 0;
        while (a < n && b < m)
        {
            if (Line(before[a]) == Line(after[b])) { a++; b++; }
            else if (common[a + 1, b] >= common[a, b + 1]) removed.Add(a++);
            else added.Add(b++);
        }
        while (a < n) removed.Add(a++);
        while (b < m) added.Add(b++);
        return (added, removed);
    }
}

public enum DiffKind { Same, Changed, Added, Removed }

/// <summary>One side-by-side line: old on the left, new on the right (null = nothing on that side).</summary>
public record DiffRow(int? OldNo, string? Old, int? NewNo, string? New, DiffKind Kind);

/// <summary>A file's rows; <see cref="Truncated"/> when the file had more than <see cref="GitDiffService.MaxRows"/> and the rest was left out.</summary>
public sealed class DiffRows : List<DiffRow>
{
    public bool Truncated { get; set; }
}

/// <summary>
/// What a branch changes, read from the lead's local repos (read-only): the files, and each file side by side.
/// Compared like a pull request: the branch against where it left the base branch (git's "base...branch").
/// </summary>
public sealed class GitDiffService(IGitRunner git)
{
    /// <summary>Above this many lines a file isn't shown side by side (it would be too slow to draw).</summary>
    public const int MaxRows = 20000;

    /// <summary>
    /// The branch (local, else origin's copy) and the base it is compared with: of <paramref name="bases"/> (else
    /// main), the one it left most recently, i.e. the fewest commits since the fork (a tie: the later in the list).
    /// Null when the branch is gone.
    /// </summary>
    public async Task<DiffRange?> RangeAsync(string repoPath, string branch, IReadOnlyList<string> bases, CancellationToken ct)
    {
        var repo = System.IO.Path.GetFileName(repoPath.TrimEnd('\\', '/'));
        var head = await FirstRefAsync(repoPath, [$"refs/heads/{branch}", $"refs/remotes/origin/{branch}"], ct);
        if (head is null) return null;
        var candidates = new List<(string Name, string Ref)>();
        foreach (var b in bases.Count > 0 ? bases : ["main", "master"])
            if (await FirstRefAsync(repoPath, [$"refs/remotes/origin/{b}", $"refs/heads/{b}"], ct) is { } r) candidates.Add((b, r));
        (string Name, string Ref, int Ahead)? best = null;
        foreach (var (name, r) in candidates)
        {
            try
            {
                var ahead = int.Parse((await git.RunAsync(repoPath, ["rev-list", "--count", $"{r}..{head}"], ct)).Trim());
                // A tie goes to the later one: bases are listed app → uat → dev, and work branches off dev.
                if (best is null || ahead <= best.Value.Ahead) best = (name, r, ahead);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
        }
        return best is { } b0 ? new DiffRange(repo, repoPath, branch, head, b0.Name, b0.Ref) : null;
    }

    /// <summary>
    /// A pull request's changes, as GitHub shows them: its head (fetched from pull/&lt;n&gt;/head into refs/crew/pr/&lt;n&gt;,
    /// so a deleted or forked branch still works) against where it left the base branch. Only fetches; never touches
    /// the working tree or a branch.
    /// </summary>
    public async Task<PrRange> PrRangeAsync(string repoPath, int number, string baseBranch, CancellationToken ct)
    {
        // Both in one fetch: nearly all of a fetch is connecting and asking what's new, and two at once share FETCH_HEAD.
        await git.RunAsync(repoPath, ["fetch", "origin", $"+pull/{number}/head:{PrRef(number)}", baseBranch], ct);
        return await PrRangeHereAsync(repoPath, number, baseBranch, ct);
    }

    /// <summary>
    /// The same without asking GitHub, when this PC already has the pull request's newest commit
    /// (<paramref name="headSha"/>): a diff opened before shows at once. Null when it doesn't.
    /// </summary>
    public async Task<PrRange?> PrRangeOnDiskAsync(string repoPath, int number, string baseBranch, string headSha, CancellationToken ct)
    {
        if (headSha.Length == 0) return null;
        try { return await PrRangeHereAsync(repoPath, number, baseBranch, ct) is { } r && r.Head == headSha ? r : null; }
        catch (InvalidOperationException) { return null; } // never fetched here
    }

    /// <summary>
    /// Whether opening a pull request must fetch, once this PC's copy (<paramref name="onDiskHead"/>, null when it has
    /// none) and GitHub's answer (<paramref name="now"/>, null when it couldn't be asked) are known: not here yet, a
    /// newer head on GitHub, or a conflict (its check needs the base as it is now). Otherwise the diff here is GitHub's:
    /// the merge-base moves only with the head.
    /// </summary>
    public static bool NeedsFetch(string? onDiskHead, PrDetails? now) =>
        onDiskHead is null || now is null || now.HeadSha.Length == 0 || now.HeadSha != onDiskHead || now.Mergeable == "CONFLICTING";

    private static string PrRef(int number) => $"refs/crew/pr/{number}";

    private async Task<PrRange> PrRangeHereAsync(string repoPath, int number, string baseBranch, CancellationToken ct)
    {
        var fork = git.RunAsync(repoPath, ["merge-base", $"refs/remotes/origin/{baseBranch}", PrRef(number)], ct);
        var head = git.RunAsync(repoPath, ["rev-parse", "--verify", PrRef(number)], ct);
        await Task.WhenAll(fork, head);
        var repo = System.IO.Path.GetFileName(repoPath.TrimEnd('\\', '/'));
        return new PrRange(new DiffRange(repo, repoPath, $"#{number}", PrRef(number), baseBranch, (await fork).Trim()), (await head).Trim());
    }

    /// <summary>
    /// The files that conflict when <paramref name="headRef"/> merges into <paramref name="baseRef"/>, worked out the
    /// way GitHub does, without touching the repo's branches or folder (git merge-tree only writes objects). Empty
    /// when it merges cleanly.
    /// </summary>
    public async Task<IReadOnlyList<ConflictFile>> ConflictsAsync(string repoPath, string baseRef, string headRef, CancellationToken ct)
    {
        string output;
        try
        {
            // zdiff3: each conflict also holds the common ancestor's lines (what was there when the branch left), with
            // the lines both sides share at its ends kept out of it, as the default style does.
            await git.RunAsync(repoPath, ["-c", "merge.conflictStyle=zdiff3", "merge-tree", "--write-tree", "--name-only", "--no-messages", baseRef, headRef], ct);
            return []; // exit 0: no conflicts
        }
        catch (GitException ex) when (ex.ExitCode == 1) { output = ex.Output; } // exit 1: the merged tree, then the conflicted files
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 2) return [];
        var tree = lines[0];
        var result = new List<ConflictFile>();
        foreach (var path in lines.Skip(1).Distinct(StringComparer.Ordinal))
        {
            string text;
            try { text = await git.RunAsync(repoPath, ["show", $"{tree}:{path}"], ct); }
            catch (InvalidOperationException) { result.Add(new ConflictFile(path, 0, "", "")); continue; } // not in the merged tree (deleted on one side)
            var split = SplitConflictsAt(text);
            result.Add(new ConflictFile(path, split.Spots.Count, split.Ours, split.Theirs) { At = split.Spots, Ancestor = split.Ancestor });
        }
        return result;
    }

    /// <summary>
    /// A file with git's conflict markers as two files: the first side's lines at each conflict, and the second side's.
    /// The common ancestor's lines (the diff3 style's "|||||||" part) are left out; <see cref="SplitConflictsAt"/> keeps them.
    /// </summary>
    public static (string Ours, string Theirs, int Spots) SplitConflicts(string text)
    {
        var s = SplitConflictsAt(text);
        return (s.Ours, s.Theirs, s.Spots.Count);
    }

    /// <summary>A file with conflict markers, split: both sides' files, each conflict, and the ancestor git named.</summary>
    public sealed record ConflictSplit(string Ours, string Theirs, IReadOnlyList<ConflictSpot> Spots, string? Ancestor);

    /// <summary>
    /// A file with git's conflict markers as two files (as <see cref="SplitConflicts"/>), and each conflict: where it
    /// is on each side and, in the diff3/zdiff3 styles, the common ancestor's lines there (null in the default style,
    /// which leaves them out). <see cref="ConflictSplit.Ancestor"/> is the label of the first "|||||||" marker.
    /// </summary>
    public static ConflictSplit SplitConflictsAt(string text)
    {
        static bool Marker(string line, char c) =>
            line.Length >= 7 && line.AsSpan(0, 7).IndexOfAnyExcept(c) < 0 && (line.Length == 7 || line[7] == ' ');
        var ours = new List<string>();
        var theirs = new List<string>();
        var spots = new List<ConflictSpot>();
        string? ancestor = null;
        List<string>? before = null;
        int oursAt = 0, theirsAt = 0;
        var state = 0; // 0 both sides, 1 the first side, 2 the ancestor, 3 the second side
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (state == 0 && Marker(line, '<')) { state = 1; (oursAt, theirsAt, before) = (ours.Count, theirs.Count, null); continue; }
            if (state == 1 && Marker(line, '|'))
            {
                state = 2;
                before = [];
                if (ancestor is null && line.Length > 8) ancestor = line[8..].Trim();
                continue;
            }
            if (state is 1 or 2 && line == "=======") { state = 3; continue; }
            if (state == 3 && Marker(line, '>'))
            {
                state = 0;
                spots.Add(new ConflictSpot(oursAt + 1, ours.Count - oursAt, theirsAt + 1, theirs.Count - theirsAt, before));
                continue;
            }
            if (state == 2) before!.Add(raw);
            if (state is 0 or 1) ours.Add(raw);
            if (state is 0 or 3) theirs.Add(raw);
        }
        return new ConflictSplit(string.Join('\n', ours), string.Join('\n', theirs), spots, string.IsNullOrEmpty(ancestor) ? null : ancestor);
    }

    private async Task<string?> FirstRefAsync(string repo, IEnumerable<string> refs, CancellationToken ct)
    {
        foreach (var r in refs)
        {
            try { await git.RunAsync(repo, ["rev-parse", "--verify", "--quiet", r], ct); return r; }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
        }
        return null;
    }

    /// <summary>The files the branch changes, in path order.</summary>
    public async Task<IReadOnlyList<DiffFile>> FilesAsync(DiffRange range, CancellationToken ct)
    {
        var span = $"{range.Base}...{range.Ref}";
        var names = git.RunAsync(range.RepoPath, ["diff", "-M", "--name-status", "-z", span], ct);
        var stats = git.RunAsync(range.RepoPath, ["diff", "-M", "--numstat", "-z", span], ct);
        await Task.WhenAll(names, stats);
        return Files(range, await names, await stats);
    }

    /// <summary>Joins `git diff --name-status -z` and `--numstat -z` output into files.</summary>
    public static IReadOnlyList<DiffFile> Files(DiffRange range, string nameStatus, string numstat)
    {
        var counts = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        var s = numstat.Split('\0');
        for (var i = 0; i < s.Length; i++)
        {
            var f = s[i].Split('\t');
            if (f.Length < 3) continue;
            var path = f[2];
            if (path.Length == 0 && i + 2 < s.Length) { path = s[i + 2]; i += 2; } // rename: "a\tr\t\0old\0new"
            counts[path] = (f[0] == "-" ? -1 : int.Parse(f[0]), f[1] == "-" ? -1 : int.Parse(f[1]));
        }
        var files = new List<DiffFile>();
        var n = nameStatus.Split('\0');
        for (var i = 0; i + 1 < n.Length; i++)
        {
            var code = n[i];
            if (code.Length == 0) continue;
            string path, old = null!;
            if (code[0] is 'R' or 'C' && i + 2 < n.Length) { old = n[i + 1]; path = n[i + 2]; i += 2; }
            else { path = n[i + 1]; i += 1; }
            var (a, r) = counts.TryGetValue(path, out var c) ? c : (0, 0);
            files.Add(new DiffFile(range, path, code[0] == 'R' ? old : null, code[0] == 'C' ? 'A' : code[0], a, r));
        }
        return files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The whole file side by side (every line, changed ones marked).</summary>
    public async Task<IReadOnlyList<DiffRow>> RowsAsync(DiffFile file, CancellationToken ct)
    {
        List<string> args = ["diff", "-M", "--no-color", "--no-ext-diff", "--unified=1000000", $"{file.Range.Base}...{file.Range.Ref}", "--"];
        if (file.OldPath is { } old) args.Add(old);
        args.Add(file.Path);
        return Rows(await git.RunAsync(file.Range.RepoPath, args, ct));
    }

    /// <summary>
    /// The base's and the branch's text of a file, from its rows (which hold every line of both, see
    /// <see cref="RowsAsync"/>): each side's lines in order, joined by "\n". A side with no lines (an added or deleted
    /// file) is empty.
    /// </summary>
    public static (string Old, string New) Sides(IReadOnlyList<DiffRow> rows)
    {
        var old = new System.Text.StringBuilder();
        var now = new System.Text.StringBuilder();
        bool anyOld = false, anyNew = false;
        foreach (var r in rows)
        {
            if (r.OldNo is not null)
            {
                if (anyOld) old.Append('\n');
                old.Append(r.Old);
                anyOld = true;
            }
            if (r.NewNo is not null)
            {
                if (anyNew) now.Append('\n');
                now.Append(r.New);
                anyNew = true;
            }
        }
        return (old.ToString(), now.ToString());
    }

    private static readonly Regex Hunk = new(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@");

    /// <summary>
    /// A unified diff → side-by-side rows. Removed and added lines between two unchanged ones are paired row by
    /// row (a changed line), the longer side's extra lines stand alone. A <see cref="DiffRows"/>, marked
    /// <see cref="DiffRows.Truncated"/> when the file was cut at <see cref="MaxRows"/>.
    /// </summary>
    public static IReadOnlyList<DiffRow> Rows(string unified)
    {
        var rows = new DiffRows();
        var removed = new List<(int No, string Text)>();
        var added = new List<(int No, string Text)>();
        int oldNo = 0, newNo = 0;
        // Lines the hunk still holds on each side (from its header): a blank unchanged line can come as an empty line
        // (git's diff.suppressBlankEmpty), and the empty piece after the diff's last newline is not a line.
        int oldLeft = 0, newLeft = 0;
        var inHunk = false;

        void Flush()
        {
            for (var i = 0; i < Math.Max(removed.Count, added.Count); i++)
            {
                var o = i < removed.Count ? removed[i] : ((int No, string Text)?)null;
                var n = i < added.Count ? added[i] : ((int No, string Text)?)null;
                var kind = o is not null && n is not null ? DiffKind.Changed : o is not null ? DiffKind.Removed : DiffKind.Added;
                rows.Add(new DiffRow(o?.No, o?.Text, n?.No, n?.Text, kind));
            }
            removed.Clear();
            added.Clear();
        }

        var lines = unified.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var raw = lines[i];
            var line = raw.EndsWith('\r') ? raw[..^1] : raw;
            if (Hunk.Match(line) is { Success: true } h)
            {
                Flush();
                oldNo = int.Parse(h.Groups[1].Value);
                oldLeft = h.Groups[2].Success ? int.Parse(h.Groups[2].Value) : 1;
                newNo = int.Parse(h.Groups[3].Value);
                newLeft = h.Groups[4].Success ? int.Parse(h.Groups[4].Value) : 1;
                inHunk = true;
                continue;
            }
            if (!inHunk) continue;
            if (line.Length == 0)
            {
                if (oldLeft <= 0 || newLeft <= 0) continue; // not inside the hunk: the end of the output
                line = " "; // a blank unchanged line, written without its leading space
            }
            switch (line[0])
            {
                case ' ':
                    Flush();
                    rows.Add(new DiffRow(oldNo++, line[1..], newNo++, line[1..], DiffKind.Same));
                    oldLeft--;
                    newLeft--;
                    break;
                case '-': removed.Add((oldNo++, line[1..])); oldLeft--; break;
                case '+': added.Add((newNo++, line[1..])); newLeft--; break;
                // '\ No newline at end of file' and anything else: skipped
            }
            if (rows.Count > MaxRows)
            {
                // Cut: say so when anything is left (more of this hunk, or another one).
                rows.Truncated = oldLeft > 0 || newLeft > 0 || lines.Skip(i + 1).Any(l => Hunk.IsMatch(l));
                break;
            }
        }
        Flush();
        return rows;
    }

    /// <summary>How many changes (runs of changed lines) the rows hold: IntelliJ's "4 differences".</summary>
    public static int Differences(IReadOnlyList<DiffRow> rows)
    {
        var n = 0;
        for (var i = 0; i < rows.Count; i++)
            if (rows[i].Kind != DiffKind.Same && (i == 0 || rows[i - 1].Kind == DiffKind.Same)) n++;
        return n;
    }
}
