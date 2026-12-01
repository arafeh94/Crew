using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>A commit whose message names the issue. OnMain = reachable from the repo's main branch (merged).</summary>
public record GitCommit(string Repo, string Hash, string Subject, string Author, DateTimeOffset At, bool OnMain);

/// <summary>A branch whose name contains the issue key. Merged = fully contained in the main branch.</summary>
public record GitBranch(string Repo, string Name, DateTimeOffset LastCommit, bool Merged);

/// <summary>What the lead's local git repos say about one issue.</summary>
public record GitFacts(string IssueKey, IReadOnlyList<GitBranch> Branches, IReadOnlyList<GitCommit> Commits, IReadOnlyList<string> Errors)
{
    public bool Any => Branches.Count > 0 || Commits.Count > 0;

    /// <summary>Lines for an AI prompt: plain facts, newest first. Empty string when git knows nothing.</summary>
    public string ForPrompt(DateTimeOffset now)
    {
        if (!Any) return "";
        var inv = CultureInfo.InvariantCulture;
        string Ago(DateTimeOffset t) => (now - t).TotalDays.ToString("0.#", inv) + "d ago";
        var sb = new StringBuilder();
        foreach (var b in Branches.OrderByDescending(b => b.LastCommit))
            sb.AppendLine($"- branch {b.Name} ({b.Repo}): last commit {Ago(b.LastCommit)}, {(b.Merged ? "MERGED into main" : "not merged into main")}");
        foreach (var c in Commits.OrderByDescending(c => c.At).Take(8))
            sb.AppendLine($"- commit {c.Hash[..Math.Min(8, c.Hash.Length)]} ({c.Repo}) {Ago(c.At)} by {c.Author}: \"{c.Subject}\" — {(c.OnMain ? "on main" : "not on main yet")}");
        return sb.ToString();
    }

    /// <summary>A short headline: merged, in progress on a branch, or nothing.</summary>
    public string Headline()
    {
        if (!Any) return "";
        var merged = Commits.Any(c => c.OnMain) || Branches.Any(b => b.Merged);
        var open = Branches.Count(b => !b.Merged);
        return merged && open == 0 ? "Merged into main"
            : merged ? $"Partly merged · {open} open branch{(open == 1 ? "" : "es")}"
            : open > 0 ? $"On {open} branch{(open == 1 ? "" : "es")}, not merged yet"
            : "Commits, not merged yet";
    }
}

/// <summary>Runs git. Swappable for tests.</summary>
public interface IGitRunner
{
    /// <summary>Runs git in <paramref name="repo"/>; returns stdout, or throws with stderr on failure.</summary>
    Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct);
}

public sealed class ProcessGitRunner : IGitRunner
{
    public async Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(repo);
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0"; // never wait for a password
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("git did not start");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var stdout = p.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = p.StandardError.ReadToEndAsync(timeout.Token);
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
        if (p.ExitCode != 0) throw new InvalidOperationException((await stderr).Trim() is { Length: > 0 } e ? e : $"git exited with {p.ExitCode}");
        return await stdout;
    }
}

/// <summary>
/// Reads the lead's local repos (read-only, plus an occasional `git fetch` that only updates remote branches):
/// branches named after an issue, commits that mention it, and whether they reached the main branch.
/// </summary>
public sealed class GitService(IGitRunner git)
{
    private const char Sep = '\u001f';
    public static readonly TimeSpan FetchEvery = TimeSpan.FromMinutes(15);
    private readonly Dictionary<string, DateTimeOffset> _fetched = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _main = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _fetchLock = new(1, 1);

    /// <summary>Is the folder a git repo? Returns the error text when not.</summary>
    public async Task<string?> CheckAsync(string repo, CancellationToken ct)
    {
        if (!Directory.Exists(repo)) return "folder not found";
        try
        {
            await git.RunAsync(repo, ["rev-parse", "--git-dir"], ct);
            return await MainAsync(repo, ct) is null ? "no main/master branch found" : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return ex.Message; }
    }

    /// <summary>Fetches each repo at most every <see cref="FetchEvery"/> (remote branches only; never touches the working copy).</summary>
    public async Task FetchAsync(IEnumerable<string> repos, DateTimeOffset now, CancellationToken ct)
    {
        await _fetchLock.WaitAsync(ct);
        try
        {
            foreach (var repo in repos)
            {
                if (_fetched.TryGetValue(repo, out var at) && now - at < FetchEvery) continue;
                _fetched[repo] = now; // also on failure, so an offline remote isn't retried every call
                try { await git.RunAsync(repo, ["fetch", "--all", "--prune", "--quiet"], ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { /* offline: use what is local */ }
            }
        }
        finally { _fetchLock.Release(); }
    }

    public async Task<GitFacts> FactsAsync(IReadOnlyList<string> repos, string issueKey, CancellationToken ct)
    {
        var key = issueKey.Trim().ToUpperInvariant();
        var branches = new List<GitBranch>();
        var commits = new List<GitCommit>();
        var errors = new List<string>();
        foreach (var repo in repos)
        {
            try
            {
                var name = Path.GetFileName(repo.TrimEnd('\\', '/'));
                var main = await MainAsync(repo, ct);
                // Commits mentioning the key (any branch), and which of them are on main.
                var grep = Regex.Escape(key) + "([^0-9]|$)";
                var log = await git.RunAsync(repo, ["log", "--all", "-i", "-E", "--grep=" + grep, "-n", "30", $"--format=%H{Sep}%an{Sep}%aI{Sep}%s"], ct);
                var onMain = main is null ? [] : (await git.RunAsync(repo, ["log", main, "-i", "-E", "--grep=" + grep, "-n", "200", "--format=%H"], ct))
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
                foreach (var line in log.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var f = line.TrimEnd('\r').Split(Sep);
                    if (f.Length < 4) continue;
                    commits.Add(new GitCommit(name, f[0], f[3], f[1], DateTimeOffset.Parse(f[2], CultureInfo.InvariantCulture), onMain.Contains(f[0])));
                }
                // Branches named after the key, local and remote (a remote copy of a local branch counts once).
                var refs = await git.RunAsync(repo, ["for-each-ref", $"--format=%(refname){Sep}%(refname:short){Sep}%(committerdate:iso-strict)", "refs/heads", "refs/remotes"], ct);
                var merged = main is null ? [] : (await git.RunAsync(repo, ["for-each-ref", "--merged", main, "--format=%(refname)", "refs/heads", "refs/remotes"], ct))
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
                var keyRx = new Regex(@"(^|[^A-Za-z0-9])" + Regex.Escape(key) + @"([^0-9]|$)", RegexOptions.IgnoreCase);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in refs.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                             .Select(l => l.TrimEnd('\r').Split(Sep)).Where(f => f.Length >= 3)
                             .OrderBy(f => f[0].StartsWith("refs/heads/") ? 0 : 1))
                {
                    var (full, shortName) = (line[0], line[1]);
                    if (full.EndsWith("/HEAD") || !keyRx.IsMatch(shortName)) continue;
                    var bare = full.StartsWith("refs/remotes/") ? string.Join('/', shortName.Split('/').Skip(1)) : shortName;
                    if (!seen.Add(bare)) continue;
                    var at = DateTimeOffset.TryParse(line[2], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : DateTimeOffset.MinValue;
                    branches.Add(new GitBranch(name, bare, at, merged.Contains(full)));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { errors.Add($"{repo}: {ex.Message}"); }
        }
        return new GitFacts(key, branches, commits, errors);
    }

    /// <summary>The main branch to compare against: origin's HEAD, else origin/main, origin/master, main, master.</summary>
    private async Task<string?> MainAsync(string repo, CancellationToken ct)
    {
        if (_main.TryGetValue(repo, out var cached)) return cached;
        string? found = null;
        try
        {
            var head = (await git.RunAsync(repo, ["symbolic-ref", "--quiet", "refs/remotes/origin/HEAD"], ct)).Trim();
            if (head.Length > 0) found = head;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { }
        foreach (var candidate in new[] { "refs/remotes/origin/main", "refs/remotes/origin/master", "refs/heads/main", "refs/heads/master" })
        {
            if (found is not null) break;
            try { await git.RunAsync(repo, ["rev-parse", "--verify", "--quiet", candidate], ct); found = candidate; }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
        }
        _main[repo] = found;
        return found;
    }
}
