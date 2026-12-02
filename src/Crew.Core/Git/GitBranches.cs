using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>
/// Creates a work branch for an issue: from the remote's copy of a base branch (e.g. origin/dev), pushed with
/// tracking. The working copy is never switched or changed, so uncommitted work is safe.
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

    /// <summary>Which of the wanted base branches exist on the remote (after fetching it), in the wanted order.</summary>
    public async Task<(string? Remote, IReadOnlyList<(string Name, bool Exists)> Bases)> BasesAsync(string repo, IReadOnlyList<string> wanted, CancellationToken ct)
    {
        var remote = await RemoteAsync(repo, ct);
        if (remote is null) return (null, wanted.Select(w => (w, false)).ToList());
        try { await git.RunAsync(repo, ["fetch", remote, "--prune", "--quiet"], ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* offline: use what is local */ }
        var refs = (await git.RunAsync(repo, ["for-each-ref", "--format=%(refname:short)", $"refs/remotes/{remote}"], ct))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.Ordinal);
        return (remote, wanted.Select(w => (w, refs.Contains($"{remote}/{w}"))).ToList());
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
    /// </summary>
    public async Task CreateAsync(string repo, string remote, string name, string baseBranch, CancellationToken ct)
    {
        await git.RunAsync(repo, ["check-ref-format", "--branch", name], ct);
        var local = (await git.RunAsync(repo, ["branch", "--list", name], ct)).Trim();
        if (local.Length > 0) throw new InvalidOperationException($"A branch named {name} already exists in this project.");
        await git.RunAsync(repo, ["fetch", remote, baseBranch, "--quiet"], ct);
        await git.RunAsync(repo, ["branch", "--no-track", name, $"{remote}/{baseBranch}"], ct);
        try
        {
            await git.RunAsync(repo, ["push", "--set-upstream", remote, $"{name}:{name}"], ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            try { await git.RunAsync(repo, ["branch", "-D", name], CancellationToken.None); } catch (Exception) { }
            throw;
        }
    }
}
