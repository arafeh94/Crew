using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>
/// Creates a work branch for an issue: from the remote's copy of a base branch (e.g. origin/dev), pushed with
/// tracking. Creating it never touches the working copy; <see cref="SwitchAsync"/> (the user's OK in Create git
/// branch) switches to it only when there is no uncommitted work, so that work is always safe.
/// </summary>
public sealed partial class GitBranches(IGitRunner git)
{
    /// <summary>
    /// "feature/INSTRUCT-900-add-summary" (fix/ for bugs): the key right after the prefix, so Jira's Development
    /// panel links it, then the summary's first words, cut at a word so the part after the prefix fits
    /// <paramref name="maxLength"/>.
    /// </summary>
    public static string Name(string issueKey, string summary, string? issueType = null, int maxLength = 25) =>
        Prefix(issueType) + Short(issueKey, summary, maxLength);

    /// <summary>"fix/" for bugs, "feature/" for everything else (tasks, stories, epics, sub-tasks).</summary>
    public static string Prefix(string? issueType) =>
        issueType?.Contains("bug", StringComparison.OrdinalIgnoreCase) == true ? "fix/" : "feature/";

    private static string Short(string issueKey, string summary, int maxLength)
    {
        var key = issueKey.Trim().ToUpperInvariant();
        var ascii = new StringBuilder();
        foreach (var c in summary.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) ascii.Append(c);
        var slug = NotWord().Replace(ascii.ToString().ToLowerInvariant(), "-").Trim('-');
        var name = slug.Length == 0 ? key : key + "-" + slug;
        if (name.Length > maxLength)
        {
            name = name[..maxLength];
            var cut = name.LastIndexOf('-');
            if (cut > key.Length) name = name[..cut];
        }
        return name.TrimEnd('-');
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotWord();

    /// <summary>The remote to use: "origin", else the first one. Null when the repo has none.</summary>
    public async Task<string?> RemoteAsync(string repo, CancellationToken ct)
    {
        var remotes = (await git.RunAsync(repo, ["remote"], ct)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return remotes.Contains("origin") ? "origin" : remotes.FirstOrDefault();
    }

    /// <summary>
    /// Which of the wanted base branches exist on the remote, in the wanted order. <paramref name="fetch"/>: fetch the
    /// remote first (seconds on a big remote); false: as last fetched, at once, for a picker that shows them right away
    /// and fetches (<see cref="FetchAsync"/>) behind them.
    /// </summary>
    public async Task<(string? Remote, IReadOnlyList<(string Name, bool Exists)> Bases)> BasesAsync(string repo, IReadOnlyList<string> wanted, CancellationToken ct, bool fetch = true)
    {
        var remote = await RemoteAsync(repo, ct);
        if (remote is null) return (null, wanted.Select(w => (w, false)).ToList());
        if (fetch) await FetchAsync(repo, remote, ct);
        var refs = (await git.RunAsync(repo, ["for-each-ref", "--format=%(refname:short)", $"refs/remotes/{remote}"], ct))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.Ordinal);
        return (remote, wanted.Select(w => (w, refs.Contains($"{remote}/{w}"))).ToList());
    }

    /// <summary>
    /// Fetches the remote (pruning what's gone there). False when it couldn't (offline, no access): what's local
    /// stays. After a true, <see cref="CreateAsync"/> needn't fetch its base again (fetchBase: false).
    /// </summary>
    public async Task<bool> FetchAsync(string repo, string remote, CancellationToken ct)
    {
        try { await git.RunAsync(repo, ["fetch", remote, "--prune", "--quiet"], ct); return true; }
        catch (Exception ex) when (ex is not OperationCanceledException) { return false; }
    }

    /// <summary>
    /// The repo's base branches, for Settings → base branches: the remote's default branch and the usual environment
    /// names (app, main, uat, staging, qa, dev…) that had a commit in the last 30 days, so an abandoned main or
    /// staging drops out. Fetches the remote first. Ordered as <see cref="PickBases"/> does.
    /// </summary>
    public async Task<IReadOnlyList<string>> DetectBasesAsync(string repo, CancellationToken ct, DateTimeOffset? now = null)
    {
        var remote = await RemoteAsync(repo, ct);
        if (remote is null) return [];
        try { await git.RunAsync(repo, ["fetch", remote, "--prune", "--quiet"], ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* offline: what is local */ }
        string? defaultBranch = null;
        try
        {
            var head = (await git.RunAsync(repo, ["symbolic-ref", "--short", $"refs/remotes/{remote}/HEAD"], ct)).Trim();
            if (head.StartsWith(remote + "/")) defaultBranch = head[(remote.Length + 1)..];
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { }
        // Every branch with its last commit date, in one call.
        var branches = new List<(string, DateTimeOffset)>();
        foreach (var line in (await git.RunAsync(repo, ["for-each-ref", "--format=%(refname:short)|%(committerdate:iso-strict)", $"refs/remotes/{remote}"], ct))
                     .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var bar = line.LastIndexOf('|');
            if (bar < 0 || !line.StartsWith(remote + "/") || !DateTimeOffset.TryParse(line[(bar + 1)..], CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) continue;
            branches.Add((line[(remote.Length + 1)..bar], at));
        }
        return PickBases(branches, defaultBranch, now ?? DateTimeOffset.Now);
    }

    private static readonly string[][] Tiers =
    [
        ["main", "master", "app", "prod", "production", "release", "live"],
        ["uat", "staging", "stage", "preprod", "pre-prod", "demo"],
        ["qa", "test", "testing"],
        ["dev", "develop", "development", "integration"],
    ];

    private static int Tier(string name)
    {
        for (var i = 0; i < Tiers.Length; i++)
            if (Tiers[i].Contains(name, StringComparer.OrdinalIgnoreCase)) return i;
        return -1;
    }

    /// <summary>
    /// The default branch and known environment branches with a commit in the last 30 days, production-like first
    /// (what a new branch starts from by default), then staging / UAT, QA, development. Nothing active: the default
    /// branch alone.
    /// </summary>
    public static IReadOnlyList<string> PickBases(IEnumerable<(string Name, DateTimeOffset LastCommit)> branches, string? defaultBranch, DateTimeOffset now)
    {
        var list = branches.ToList();
        var picked = list
            .Where(b => (b.Name == defaultBranch || Tier(b.Name) >= 0) && b.LastCommit >= now.AddDays(-30))
            .OrderBy(b => Tier(b.Name) < 0 ? 0 : Tier(b.Name))
            .ThenByDescending(b => b.LastCommit)
            .Select(b => b.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (picked.Count == 0 && defaultBranch is not null && list.Any(b => b.Name == defaultBranch)) picked.Add(defaultBranch);
        return picked;
    }

    /// <summary>True when the branch is already here, locally or on the remote (as last fetched).</summary>
    public async Task<bool> ExistsAsync(string repo, string? remote, string name, CancellationToken ct)
    {
        if ((await git.RunAsync(repo, ["branch", "--list", name], ct)).Trim().Length > 0) return true;
        return remote is not null && (await git.RunAsync(repo, ["branch", "-r", "--list", $"{remote}/{name}"], ct)).Trim().Length > 0;
    }

    /// <summary>
    /// Creates <paramref name="name"/> from remote/<paramref name="baseBranch"/> and pushes it with tracking.
    /// If the push fails the local branch is removed again, so nothing is half done. Throws with git's message.
    /// <paramref name="fetchBase"/>: fetch the base first; false when the remote was just fetched (<see cref="FetchAsync"/>).
    /// </summary>
    public async Task CreateAsync(string repo, string remote, string name, string baseBranch, CancellationToken ct, bool fetchBase = true)
    {
        await CreateLocalAsync(repo, remote, name, baseBranch, ct, fetchBase);
        try
        {
            await PushAsync(repo, remote, name, ct);
        }
        // A push that timed out may still have reached the remote: keep the local branch then (it can be pushed again).
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is not TimeoutException)
        {
            try { await git.RunAsync(repo, ["branch", "-D", name], CancellationToken.None); } catch (Exception) { }
            throw;
        }
    }

    /// <summary>
    /// The local half of <see cref="CreateAsync"/>: checks the name, refuses one that exists, and makes the branch from
    /// remote/<paramref name="baseBranch"/> (fetched first unless <paramref name="fetchBase"/> is false). No network
    /// when the remote was just fetched, so it takes a moment; push it with <see cref="PushAsync"/>.
    /// </summary>
    public async Task CreateLocalAsync(string repo, string remote, string name, string baseBranch, CancellationToken ct, bool fetchBase = true)
    {
        await git.RunAsync(repo, ["check-ref-format", "--branch", name], ct);
        var local = (await git.RunAsync(repo, ["branch", "--list", name], ct)).Trim();
        if (local.Length > 0) throw new InvalidOperationException($"A branch named {name} already exists in this project.");
        if (fetchBase) await git.RunAsync(repo, ["fetch", remote, baseBranch, "--quiet"], ct);
        await git.RunAsync(repo, ["branch", "--no-track", name, $"{remote}/{baseBranch}"], ct);
    }

    /// <summary>Pushes a new branch and tracks it there. Throws with git's message.</summary>
    public Task PushAsync(string repo, string remote, string name, CancellationToken ct) =>
        git.RunAsync(repo, ["push", "--set-upstream", remote, $"{name}:{name}"], ct);

    /// <summary>
    /// Switches the working copy to <paramref name="name"/>. Returns null when it did, or why it didn't: changed or
    /// staged files stay where they are (they'd be carried onto the new branch, or block it), so it leaves them be.
    /// </summary>
    public async Task<string?> SwitchAsync(string repo, string name, CancellationToken ct)
    {
        if ((await git.RunAsync(repo, ["status", "--porcelain", "--untracked-files=no"], ct)).Trim().Length > 0)
            return "you have uncommitted changes";
        try { await git.RunAsync(repo, ["switch", "--quiet", name], ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return ex.Message.Trim(); }
        return null;
    }
}
