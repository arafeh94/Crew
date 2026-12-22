namespace Crew.Core.Teams;

/// <summary>What a chat box suggestion is: a repo, a branch, a folder or file in it, or a task.</summary>
public enum RefKind { Repo, Branch, Folder, File, Task }

/// <summary>
/// A suggestion in the chat box: <see cref="Insert"/> goes in place of what was typed after "@" or "#";
/// <see cref="Name"/> and <see cref="Detail"/> are shown. <see cref="Continue"/>: no space after it, the next step's
/// suggestions follow (a repo, then its branches, then its files).
/// </summary>
public sealed record RefSuggestion(string Insert, string Name, string Detail, RefKind Kind, bool Continue, string? IssueType = null);

/// <summary>A place in code shared in a chat as "@repo.branch.path:line" (<see cref="Line"/> 0: the whole file).</summary>
public sealed record ChatCodeRef(string Repo, string Branch, string Path, int Line)
{
    /// <summary>How it's written in a message.</summary>
    public string Text => $"@{Repo}.{Branch}.{Path}" + (Line > 0 ? ":" + Line : "");
}

/// <summary>
/// What the chat box offers while typing "#" (tasks) and "@repo.branch.file:line" (a place in code), and finding
/// those places in a message again. Branch and file lists are passed in (null: still being read).
/// </summary>
public static class ChatRefs
{
    private const StringComparison Any = StringComparison.OrdinalIgnoreCase;

    /// <summary>
    /// "#" and what follows: tasks whose key or summary has it (a number alone matches the key's number), keys first,
    /// then summaries that start with it.
    /// </summary>
    public static IReadOnlyList<RefSuggestion> Tasks(string partial, IEnumerable<(string Key, string Summary, string? Type, string? Status)> issues, int max = 8)
    {
        var typed = partial.Trim();
        var number = typed.Length > 0 && typed.All(char.IsAsciiDigit);
        int Rank((string Key, string Summary, string? Type, string? Status) i) =>
            typed.Length == 0 ? 0
            : i.Key.StartsWith(typed, Any) ? 0
            : number && i.Key.EndsWith("-" + typed, StringComparison.Ordinal) ? 1
            : number && i.Key[(i.Key.LastIndexOf('-') + 1)..].StartsWith(typed, StringComparison.Ordinal) ? 2
            : i.Summary.StartsWith(typed, Any) ? 3
            : i.Summary.Contains(typed, Any) ? 4
            : -1;
        return issues.Select(i => (Issue: i, Rank: Rank(i))).Where(x => x.Rank >= 0).OrderBy(x => x.Rank).Take(max)
            .Select(x => new RefSuggestion(x.Issue.Key, x.Issue.Summary, x.Issue.Status ?? "", RefKind.Task, false, x.Issue.Type)).ToList();
    }

    /// <summary>
    /// "@" and what follows, as a place in code: repos named like it; after "repo." its branches; after
    /// "repo.branch." its folders and files; nothing once the path is a whole file or a ":line" is being typed.
    /// </summary>
    public static IReadOnlyList<RefSuggestion> Code(string partial, IReadOnlyList<string> repos,
        Func<string, IReadOnlyList<string>?> branchesOf, Func<string, string, IReadOnlyList<string>?> filesOf, int max = 8)
    {
        var repo = RepoOf(partial, repos);
        if (repo is null)
            return repos.Where(r => r.StartsWith(partial, Any)).OrderBy(r => r.Length).Take(max)
                .Select(r => new RefSuggestion(r + ".", r, "repo", RefKind.Repo, true)).ToList();
        var rest = partial[(repo.Length + 1)..];
        if (branchesOf(repo) is not { } branches) return [];
        var branch = BranchOf(rest, branches);
        if (branch is null)
            return branches.Where(b => b.Contains(rest, Any)).OrderBy(b => b.StartsWith(rest, Any) ? 0 : 1).ThenBy(b => b.Length).Take(max)
                .Select(b => new RefSuggestion($"{repo}.{b}.", b, "branch", RefKind.Branch, true)).ToList();
        var path = rest[(branch.Length + 1)..];
        if (path.Contains(':') || filesOf(repo, branch) is not { } files) return [];
        if (files.Contains(path, StringComparer.Ordinal)) return [];
        var at = $"{repo}.{branch}.";

        // Typed nothing yet: the top folders and files. Else folders and files with the words in them, as Ask Claude.
        if (path.Length == 0)
        {
            var top = files.Select(f => f.IndexOf('/') is var slash and > 0 ? f[..(slash + 1)] : f).Distinct(StringComparer.Ordinal)
                .OrderBy(e => e.EndsWith('/') ? 0 : 1).ThenBy(e => e, StringComparer.OrdinalIgnoreCase).Take(max);
            return top.Select(e => e.EndsWith('/')
                ? new RefSuggestion(at + e, e, "folder", RefKind.Folder, true)
                : new RefSuggestion(at + e, e, "file", RefKind.File, true)).ToList();
        }
        int Rank(string s) => s.StartsWith(path, Any) ? 0 : System.IO.Path.GetFileName(s.TrimEnd('/')).StartsWith(path, Any) ? 1 : 2;
        var folders = files.Select(f => f.LastIndexOf('/') is var slash and > 0 ? f[..(slash + 1)] : null).OfType<string>()
            .Distinct(StringComparer.Ordinal).Where(f => f.Contains(path, Any) && f != path).OrderBy(Rank).ThenBy(f => f.Length).Take(2);
        var list = folders.Select(f => new RefSuggestion(at + f, f, "folder", RefKind.Folder, true)).ToList();
        list.AddRange(files.Where(f => f.Contains(path, Any)).OrderBy(Rank).ThenBy(f => f.Length).Take(max - list.Count)
            .Select(f => new RefSuggestion(at + f, f, "file", RefKind.File, true)));
        return list;
    }

    /// <summary>
    /// What follows "@" read as a place in code: a known repo (any case), then a branch (the longest of
    /// <paramref name="branchesOf"/>'s that fits; when they aren't known, up to the next "."), then the path and an
    /// optional ":line". Null when it isn't one.
    /// </summary>
    public static ChatCodeRef? Parse(string body, IReadOnlyList<string> repos, Func<string, IReadOnlyList<string>?> branchesOf)
    {
        var repo = RepoOf(body, repos);
        if (repo is null) return null;
        var rest = body[(repo.Length + 1)..];
        var line = 0;
        var colon = rest.LastIndexOf(':');
        if (colon > 0 && int.TryParse(rest[(colon + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0)
        {
            line = n;
            rest = rest[..colon];
        }
        var branch = branchesOf(repo) is { } branches ? BranchOf(rest, branches) : null;
        if (branch is null)
        {
            var dot = rest.IndexOf('.');
            if (dot <= 0) return null;
            branch = rest[..dot];
        }
        var path = rest[(branch.Length + 1)..];
        return path.Length == 0 || path.EndsWith('/') ? null : new ChatCodeRef(repo, branch, path, line);
    }

    /// <summary>Where a message names places in code: each "@repo.branch.path(:line)" at a word's start, its end's punctuation left out.</summary>
    public static IReadOnlyList<(int Start, int Length, ChatCodeRef Ref)> Spots(string? text, IReadOnlyList<string> repos, Func<string, IReadOnlyList<string>?> branchesOf)
    {
        var spots = new List<(int, int, ChatCodeRef)>();
        if (string.IsNullOrEmpty(text) || repos.Count == 0) return spots;
        for (var at = text.IndexOf('@'); at >= 0; at = text.IndexOf('@', at + 1))
        {
            if (at > 0 && !char.IsWhiteSpace(text[at - 1]) && text[at - 1] is not '(' and not '[') continue;
            var end = at + 1;
            while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
            var body = text[(at + 1)..end].TrimEnd('.', ',', ';', '!', '?', ')', ']', ':', '"', '\'');
            if (Parse(body, repos, branchesOf) is { } code) spots.Add((at, body.Length + 1, code));
        }
        return spots;
    }

    /// <summary>The repo <paramref name="typed"/> starts with, followed by "." (the longest, any case), as the repo list spells it.</summary>
    private static string? RepoOf(string typed, IReadOnlyList<string> repos) =>
        repos.Where(r => r.Length > 0 && typed.Length > r.Length && typed[r.Length] == '.' && typed.StartsWith(r, Any))
            .OrderByDescending(r => r.Length).FirstOrDefault();

    /// <summary>The branch <paramref name="rest"/> starts with, followed by "." (the longest: "release/1.2" over "release").</summary>
    private static string? BranchOf(string rest, IReadOnlyList<string> branches) =>
        branches.Where(b => b.Length > 0 && rest.Length > b.Length && rest[b.Length] == '.' && rest.StartsWith(b, StringComparison.Ordinal))
            .OrderByDescending(b => b.Length).FirstOrDefault();
}
