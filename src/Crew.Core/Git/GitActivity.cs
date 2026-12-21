using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>A commit whose message names the issue. In = the target branches (e.g. dev) it already reached.</summary>
public record GitCommit(string Repo, string Hash, string Subject, string Author, DateTimeOffset At, IReadOnlyList<string>? In = null)
{
    public IReadOnlyList<string> Targets => In ?? [];
    public bool Merged => Targets.Count > 0;
}

/// <summary>
/// A branch whose name contains the issue key. MergedInto = the target branches (Settings → Projects → base
/// branches, e.g. app, uat, dev) that already have its changes, by merge, squash or rebase.
/// </summary>
/// <param name="Tags">Tags (releases) that already contain the work, oldest first.</param>
/// <param name="Author">
/// Who started it, as near as git can tell (it doesn't record who made a branch): the author of its first commit the
/// base branches don't have; for a branch merged with a merge commit (its commits are in the base now), the author of
/// the oldest commit naming the issue. Null with no commit of its own yet.
/// </param>
/// <param name="Pr">The branch's latest pull request, when Jira's Development panel told (<see cref="GitFacts.From"/>).</param>
public record GitBranch(string Repo, string Name, DateTimeOffset LastCommit, IReadOnlyList<string>? MergedInto = null, IReadOnlyList<string>? Tags = null,
    string? Author = null, GitPr? Pr = null)
{
    public IReadOnlyList<string> Into => MergedInto ?? [];
    public IReadOnlyList<string> TagList => Tags ?? [];
    public bool Merged => Into.Count > 0;

    /// <summary>"merged into dev", "pull request #12 open into dev", "pull request #12 declined", "not merged".</summary>
    public string State => Merged ? "merged into " + string.Join(", ", Into)
        : Pr is { Declined: true } declined ? $"pull request {declined.Ref}declined"
        : Pr is { } open ? $"pull request {open.Ref}open into {open.Target}"
        : "not merged";
}

/// <summary>A pull request as Jira's Development panel shows it. State: OPEN, MERGED or DECLINED.</summary>
public record GitPr(string Title, string State, string Target, string Url, int? Number)
{
    public bool Declined => State.Equals("DECLINED", StringComparison.OrdinalIgnoreCase);

    /// <summary>"#12 " (with its space), or "" when the number isn't known.</summary>
    public string Ref => Number is { } n ? $"#{n} " : "";
}

/// <summary>What the code says about one issue: the lead's local git repos, or (none of them knowing it) Jira's Development panel.</summary>
/// <param name="From">Null: the local repos. <see cref="Jira"/>: Jira's Development panel (its GitHub, Bitbucket or GitLab
/// link), read when the local repos have nothing on the issue; those branches may not exist here (no Diff on them).</param>
public record GitFacts(string IssueKey, IReadOnlyList<GitBranch> Branches, IReadOnlyList<GitCommit> Commits, IReadOnlyList<string> Errors, string? From = null)
{
    public const string Jira = "Jira";

    public bool FromJira => From == Jira;

    public bool Any => Branches.Count > 0 || Commits.Count > 0;

    /// <summary>Lines for an AI prompt: plain facts, newest first. Empty string when git knows nothing.</summary>
    public string ForPrompt(DateTimeOffset now)
    {
        if (!Any) return "";
        var inv = CultureInfo.InvariantCulture;
        string Ago(DateTimeOffset t) => (now - t).TotalDays.ToString("0.#", inv) + "d ago";
        var sb = new StringBuilder();
        foreach (var b in Branches.OrderByDescending(b => b.LastCommit))
            sb.AppendLine($"- branch {b.Name} ({b.Repo}): last commit {Ago(b.LastCommit)}, {(b.Merged ? "MERGED into " + string.Join(", ", b.Into) : b.Pr is not null ? "not merged yet, " + b.State : "not merged yet")}{(b.TagList.Count > 0 ? ", released in tag " + string.Join(", ", b.TagList) : "")}");
        // Jira doesn't say where a commit got to: only the local repos do.
        foreach (var c in Commits.OrderByDescending(c => c.At).Take(8))
            sb.AppendLine($"- commit {c.Hash[..Math.Min(8, c.Hash.Length)]} ({c.Repo}) {Ago(c.At)} by {c.Author}: \"{c.Subject}\"{(FromJira ? "" : " — " + (c.Merged ? "in " + string.Join(", ", c.Targets) : "not merged yet"))}");
        if (FromJira) sb.AppendLine("(from Jira's Development panel: its GitHub/Bitbucket link, not a local clone)");
        return sb.ToString();
    }

    /// <summary>Where the work got: "Merged into dev", "Partly merged into dev · 1 open branch", "On 2 branches, not merged yet".</summary>
    public string Headline()
    {
        if (!Any) return "";
        static string Join(IEnumerable<string> names) => string.Join(", ", names.Distinct(StringComparer.OrdinalIgnoreCase));
        var open = Branches.Count(b => !b.Merged);
        var into = Branches.SelectMany(b => b.Into).Concat(Commits.SelectMany(c => c.Targets)).ToList();
        if (into.Count == 0)
            return open > 0 ? $"On {open} branch{(open == 1 ? "" : "es")}, not merged yet" : "Commits, not merged yet";
        return open == 0 ? $"Merged into {Join(into)}" : $"Partly merged into {Join(into)} · {open} open branch{(open == 1 ? "" : "es")}";
    }

    /// <summary>Everything found is merged somewhere (the green headline).</summary>
    public bool AllMerged => Any && Branches.All(b => b.Merged) && (Branches.Count > 0 || Commits.Any(c => c.Merged));
}

/// <summary>Runs git. Swappable for tests.</summary>
public interface IGitRunner
{
    /// <summary>Runs git in <paramref name="repo"/>; returns stdout, or throws with stderr on failure.</summary>
    Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct);

    /// <summary>The same, with extra environment variables (fakes may ignore them).</summary>
    Task<string> RunAsync(string repo, IReadOnlyList<string> args, IReadOnlyDictionary<string, string>? env, CancellationToken ct) =>
        RunAsync(repo, args, ct);

    /// <summary>
    /// The same, handing each line git prints on stderr to <paramref name="progress"/> as it comes ("Receiving
    /// objects:  45% (…)"; fakes may ignore it).
    /// </summary>
    Task<string> RunWithProgressAsync(string repo, IReadOnlyList<string> args, Action<string> progress, CancellationToken ct) =>
        RunAsync(repo, args, ct);
}

/// <summary>Runs at most <paramref name="most"/> commands at once (each is a process; gh also calls GitHub).</summary>
public sealed class LimitedRunner(IGitRunner inner, int most) : IGitRunner
{
    private readonly SemaphoreSlim _gate = new(most, most);

    public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct) => RunAsync(repo, args, null, ct);

    public async Task<string> RunAsync(string repo, IReadOnlyList<string> args, IReadOnlyDictionary<string, string>? env, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return await inner.RunAsync(repo, args, env, ct); }
        finally { _gate.Release(); }
    }

    public async Task<string> RunWithProgressAsync(string repo, IReadOnlyList<string> args, Action<string> progress, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return await inner.RunWithProgressAsync(repo, args, progress, ct); }
        finally { _gate.Release(); }
    }
}

/// <summary>
/// A repo tool that exited with an error: its message (stderr), and its exit code and output, for the commands whose
/// exit code is an answer (merge-tree exits 1 when the branches conflict, and lists the files on its output).
/// </summary>
public sealed class GitException(string message, int exitCode, string output) : InvalidOperationException(message)
{
    public int ExitCode { get; } = exitCode;
    public string Output { get; } = output;
}

/// <summary>Runs git (or another repo tool such as the GitHub CLI "gh", run inside the repo folder).</summary>
public sealed class ProcessGitRunner(string program = "git", TimeSpan? timeout = null) : IGitRunner
{
    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(60);

    public Task<string> RunAsync(string repo, IReadOnlyList<string> args, CancellationToken ct) => RunAsync(repo, args, null, ct);

    public Task<string> RunAsync(string repo, IReadOnlyList<string> args, IReadOnlyDictionary<string, string>? env, CancellationToken ct) =>
        RunCoreAsync(repo, args, env, null, ct);

    public Task<string> RunWithProgressAsync(string repo, IReadOnlyList<string> args, Action<string> progress, CancellationToken ct) =>
        RunCoreAsync(repo, args, null, progress, ct);

    private async Task<string> RunCoreAsync(string repo, IReadOnlyList<string> args, IReadOnlyDictionary<string, string>? env, Action<string>? progress,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo(program)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        if (program == "git") { psi.ArgumentList.Add("-C"); psi.ArgumentList.Add(repo); }
        else psi.WorkingDirectory = repo;
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0"; // never wait for a password
        psi.Environment["GH_PROMPT_DISABLED"] = "1";
        foreach (var (name, value) in env ?? new Dictionary<string, string>()) psi.Environment[name] = value;
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(program + " did not start");
        // Background helpers, often dozens in a row: below normal, so they never take the CPU from what's on screen.
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { } // already exited
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_timeout);
        var stdout = p.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = progress is null ? p.StandardError.ReadToEndAsync(timeout.Token) : ReadLinesAsync(p.StandardError, progress, timeout.Token);
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            // Our own time limit, not the caller cancelling: a failure callers report, not a silent cancel.
            if (!ct.IsCancellationRequested) throw new TimeoutException(TimedOut(program, args, _timeout));
            throw;
        }
        if (p.ExitCode != 0)
        {
            var error = (await stderr).Trim();
            if (progress is not null) error = GitProgress.WithoutProgress(error);
            throw new GitException(error is { Length: > 0 } e ? e : $"{program} exited with {p.ExitCode}", p.ExitCode, await stdout);
        }
        return await stdout;
    }

    /// <summary>Reads stderr whole, handing each line to <paramref name="line"/> as it ends (git redraws progress with \r).</summary>
    private static async Task<string> ReadLinesAsync(StreamReader reader, Action<string> line, CancellationToken ct)
    {
        var all = new StringBuilder();
        var current = new StringBuilder();
        var buffer = new char[512];
        void End()
        {
            if (current.Length == 0) return;
            try { line(current.ToString()); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { } // a listener's slip never fails the command
            current.Clear();
        }
        int n;
        while ((n = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
            for (var i = 0; i < n; i++)
            {
                var c = buffer[i];
                all.Append(c);
                if (c is '\r' or '\n') End();
                else current.Append(c);
            }
        End();
        return all.ToString();
    }

    /// <summary>"git timed out after 60 s: fetch origin --prune" (the first few arguments only).</summary>
    public static string TimedOut(string program, IReadOnlyList<string> args, TimeSpan after)
    {
        var shown = string.Join(" ", args.Take(4));
        if (shown.Length > 80) shown = shown[..80] + "…";
        else if (args.Count > 4) shown += " …";
        return $"{program} timed out after {Math.Round(after.TotalSeconds, 1).ToString(System.Globalization.CultureInfo.InvariantCulture)} s: {shown}";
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
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> _main = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _fetchLock = new(1, 1);

    /// <summary>The most git commands reading facts at once (each is a process; most of their time is starting up).</summary>
    public const int Parallel = 8;
    private readonly SemaphoreSlim _gate = new(Parallel, Parallel);

    /// <summary>
    /// Reads someone is waiting on (an issue tab opening) have their own lane, so they don't queue behind the
    /// board's poll reading every issue (creating an issue starts one: the new issue's tab waited seconds for it).
    /// </summary>
    public const int UrgentParallel = 4;
    private readonly SemaphoreSlim _urgentGate = new(UrgentParallel, UrgentParallel);
    private static readonly AsyncLocal<bool> Urgent = new();

    /// <summary>One read-only git command, at most <see cref="Parallel"/> at a time (or <see cref="UrgentParallel"/> urgent ones).</summary>
    private async Task<string> Run(string repo, IReadOnlyList<string> args, CancellationToken ct, IReadOnlyDictionary<string, string>? env = null)
    {
        var gate = Urgent.Value ? _urgentGate : _gate;
        await gate.WaitAsync(ct);
        try { return env is null ? await git.RunAsync(repo, args, ct) : await git.RunAsync(repo, args, env, ct); }
        finally { gate.Release(); }
    }

    /// <summary>
    /// Where the "already merged?" check writes its throwaway objects (a squash commit, a trial merge's trees): a
    /// folder of Crew's own in Temp, with the repo's objects read through it as an alternate. The lead's repos get
    /// nothing written (Crew only ever fetches there). Null when git can't say where the repo keeps its objects.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>?> ScratchAsync(string repo, CancellationToken ct)
    {
        var objects = await _objectDirs.GetOrAdd(repo, async r =>
        {
            try
            {
                var common = (await Run(r, ["rev-parse", "--path-format=absolute", "--git-common-dir"], CancellationToken.None)).Trim();
                return common.Length == 0 ? null : Path.GetFullPath(Path.Combine(common, "objects"));
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { return null; }
        }).WaitAsync(ct);
        if (objects is null || !Directory.Exists(objects)) return null;
        var dir = Path.Combine(ScratchRoot, _scratchId, Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(objects.ToUpperInvariant())))[..12]);
        Directory.CreateDirectory(dir); // again each time: a cleanup may have taken it
        return new Dictionary<string, string> { ["GIT_OBJECT_DIRECTORY"] = dir, ["GIT_ALTERNATE_OBJECT_DIRECTORIES"] = objects };
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task<string?>> _objectDirs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Crew's scratch objects, one folder per run: %TEMP%\crew-git-scratch.</summary>
    public static string ScratchRoot => Path.Combine(Path.GetTempPath(), "crew-git-scratch");
    private readonly string _scratchId = $"{Environment.ProcessId}-{Guid.NewGuid():N}"[..20];

    /// <summary>Deletes scratch folders left by earlier runs (untouched for a day). Best effort.</summary>
    public static void CleanScratch()
    {
        try
        {
            if (!Directory.Exists(ScratchRoot)) return;
            foreach (var d in Directory.EnumerateDirectories(ScratchRoot))
                if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(d) > TimeSpan.FromDays(1))
                    try { Directory.Delete(d, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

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

    /// <summary>
    /// Makes <paramref name="folder"/> a git repo, on the user's click (Settings → Projects' Init Git): git init (on the
    /// branch their git config names), then an empty first commit, so the branch exists and the Git tab can show it (a
    /// repo with no commit has no branch to read). The folder's files stay as they were, untracked: nothing is added.
    /// A folder that already is a repo is left alone.
    /// </summary>
    public async Task InitAsync(string folder, CancellationToken ct)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("folder not found");
        if (Directory.Exists(Path.Combine(folder, ".git")) || File.Exists(Path.Combine(folder, ".git"))) return;
        await git.RunAsync(folder, ["init", "-q"], ct);
        _main.TryRemove(folder, out _); // a "no main branch" read before the init doesn't hold now
        await git.RunAsync(folder, ["commit", "-q", "--allow-empty", "-m", "Initial commit"], ct);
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

    /// <summary>Fetches one repo now, whenever it was last fetched (after a merge, so the Git card sees it).</summary>
    public async Task FetchNowAsync(string repo, CancellationToken ct)
    {
        await _fetchLock.WaitAsync(ct);
        try
        {
            _fetched[repo] = DateTimeOffset.UtcNow;
            await git.RunAsync(repo, ["fetch", "--all", "--prune", "--quiet"], ct);
        }
        finally { _fetchLock.Release(); }
    }

    /// <summary>
    /// Fetches one repo unless it was within <paramref name="age"/>. True when its remote branches aren't as
    /// <paramref name="known"/> any more (<see cref="RemoteStateAsync"/>, taken with what the caller read): only then is
    /// there anything to read again.
    /// </summary>
    public async Task<bool> FetchIfOlderAsync(string repo, TimeSpan age, string known, CancellationToken ct)
    {
        await _fetchLock.WaitAsync(ct);
        try
        {
            if (!_fetched.TryGetValue(repo, out var at) || DateTimeOffset.UtcNow - at >= age)
            {
                _fetched[repo] = DateTimeOffset.UtcNow;
                await git.RunAsync(repo, ["fetch", "--all", "--prune", "--quiet"], ct);
            }
        }
        finally { _fetchLock.Release(); }
        return await RemoteStateAsync(repo, ct) != known;
    }

    /// <summary>Every remote branch with the commit it's at: the same text means a fetch changed none.</summary>
    public Task<string> RemoteStateAsync(string repo, CancellationToken ct) =>
        git.RunAsync(repo, ["for-each-ref", "refs/remotes", "--format=%(objectname) %(refname)"], ct);

    /// <param name="bases">
    /// The branches work is merged into (Settings → Projects → base branches, e.g. app, uat, dev): "merged" means
    /// merged into one of these. Without any, the repo's main branch.
    /// </param>
    /// <param name="urgent">Someone is waiting on it (an issue tab opening): read in the urgent lane.</param>
    public async Task<GitFacts> FactsAsync(IReadOnlyList<string> repos, string issueKey, CancellationToken ct, IReadOnlyList<string>? bases = null,
        bool urgent = false)
    {
        Urgent.Value = urgent; // flows to the reads started below (and only to them)
        // Each repo, and inside it each base branch and each branch, is read at the same time (Run caps how many git
        // commands run at once); the results keep the repos' order, as before.
        var key = issueKey.Trim().ToUpperInvariant();
        var each = await Task.WhenAll(repos.Select(repo => RepoFactsAsync(repo, key, bases ?? [], ct)));
        return new GitFacts(key, each.SelectMany(r => r.Branches).ToList(), each.SelectMany(r => r.Commits).ToList(), each.SelectMany(r => r.Errors).ToList());
    }

    /// <summary>
    /// Git facts for many issues at once, read in one pass per repo (about 2 + 2 per base branch git commands, whatever
    /// the number of issues): the branches and commits of the last <paramref name="days"/> days that name each key, and
    /// which base branches have them. Reading facts issue by issue ran ~2,000 git commands for 48 issues and kept AI
    /// suggested actions waiting close to a minute. Lighter than <see cref="FactsAsync"/>: no tags, no squash-merge
    /// check, no branch starter, and only recent work.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, GitFacts>> RecentFactsAsync(IReadOnlyList<string> repos, IReadOnlyList<string> bases,
        IEnumerable<string> issueKeys, int days, DateTimeOffset now, CancellationToken ct)
    {
        var keys = issueKeys.Select(k => k.Trim().ToUpperInvariant()).Where(k => k.Length > 0).Distinct().ToList();
        var each = await Task.WhenAll(repos.Select(repo => RepoRecentAsync(repo, bases, keys, days, now, ct)));
        return keys.ToDictionary(k => k, k => new GitFacts(k,
            each.SelectMany(r => r.Branches.Where(b => b.Key == k).Select(b => b.Branch)).ToList(),
            each.SelectMany(r => r.Commits.Where(c => c.Key == k).Select(c => c.Commit)).ToList(),
            each.SelectMany(r => r.Errors).ToList()), StringComparer.OrdinalIgnoreCase);
    }

    private sealed record RepoRecent(List<(string Key, GitBranch Branch)> Branches, List<(string Key, GitCommit Commit)> Commits, List<string> Errors);

    private async Task<RepoRecent> RepoRecentAsync(string repo, IReadOnlyList<string> bases, IReadOnlyList<string> keys, int days, DateTimeOffset now,
        CancellationToken ct)
    {
        var result = new RepoRecent([], [], []);
        if (keys.Count == 0) return result;
        try
        {
            var name = Path.GetFileName(repo.TrimEnd('\\', '/'));
            var since = $"--since={now.AddDays(-days).UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}";
            var refsTask = Run(repo, ["for-each-ref", $"--format=%(refname){Sep}%(refname:short){Sep}%(committerdate:iso-strict)", "refs/heads", "refs/remotes"], ct);
            var logTask = Run(repo, ["log", "--all", since, $"--format=%H{Sep}%an{Sep}%aI{Sep}%s"], ct);
            var refs = (await refsTask).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r').Split(Sep))
                .Where(f => f.Length >= 3 && !f[0].EndsWith("/HEAD", StringComparison.Ordinal)).ToList();
            var full = refs.Select(f => f[0]).ToHashSet(StringComparer.Ordinal);
            // Each base branch (the remote's copy, else the local one): the branches merged into it and its recent commits.
            var targets = await Task.WhenAll(bases
                .Select(b => (Name: b, Ref: new[] { $"refs/remotes/origin/{b}", $"refs/heads/{b}" }.FirstOrDefault(full.Contains)))
                .Where(t => t.Ref is not null)
                .Select(async t =>
                {
                    var merged = Run(repo, ["for-each-ref", "--merged", t.Ref!, "--format=%(refname)", "refs/heads", "refs/remotes"], ct);
                    var commits = Run(repo, ["log", t.Ref!, since, "--format=%H"], ct);
                    static HashSet<string> Lines(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
                    return (t.Name, Ref: t.Ref!, Branches: Lines(await merged), Commits: Lines(await commits));
                }));
            var keyRx = keys.ToDictionary(k => k, k => new Regex(@"(^|[^A-Za-z0-9])" + Regex.Escape(k) + @"([^0-9]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
            string? KeyIn(string text) => keys.FirstOrDefault(k => text.Contains(k, StringComparison.OrdinalIgnoreCase) && keyRx[k].IsMatch(text));

            // Commits naming a key, newest first, with the base branches that have them.
            var named = targets.ToDictionary(t => t.Name, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            foreach (var line in (await logTask).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var f = line.TrimEnd('\r').Split(Sep);
                if (f.Length < 4 || KeyIn(f[3]) is not { } key) continue;
                var into = targets.Where(t => t.Commits.Contains(f[0])).Select(t => t.Name).ToList();
                foreach (var t in into) named[t].Add(key);
                result.Commits.Add((key, new GitCommit(name, f[0], f[3], f[1], DateTimeOffset.Parse(f[2], CultureInfo.InvariantCulture), into)));
            }
            // Branches named after a key, updated in the window; a remote copy of a local branch counts once.
            // A branch whose tip is in a base counts as merged there only when the base also has a commit naming the
            // key (as in FactsAsync): every merge leaves one, while a branch just made from dev, with nothing of its
            // own yet, has its tip in dev too and read as "merged into dev" (AI suggested actions proposed In Review).
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var from = now.AddDays(-days);
            foreach (var f in refs.OrderBy(f => f[0].StartsWith("refs/heads/", StringComparison.Ordinal) ? 0 : 1))
            {
                if (targets.Any(t => t.Ref == f[0]) || KeyIn(f[1]) is not { } key) continue;
                if (!DateTimeOffset.TryParse(f[2], CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) || at < from) continue;
                var bare = f[0].StartsWith("refs/remotes/", StringComparison.Ordinal) ? string.Join('/', f[1].Split('/').Skip(1)) : f[1];
                if (targets.Any(t => t.Ref.EndsWith("/" + bare, StringComparison.OrdinalIgnoreCase)) || !seen.Add(bare)) continue;
                result.Branches.Add((key, new GitBranch(name, bare, at,
                    targets.Where(t => t.Branches.Contains(f[0]) && named[t.Name].Contains(key)).Select(t => t.Name).ToList())));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { result.Errors.Add($"{repo}: {ex.Message}"); }
        return result;
    }

    private sealed record RepoFacts(List<GitBranch> Branches, List<GitCommit> Commits, List<string> Errors);

    /// <summary>
    /// Each issue's last read per repo, with the state of the repo's branches and tags it was read at (and the base
    /// branches asked about). A read whose state is the same returns it: the issue tab reads again and again, and the
    /// board's poll reads every issue, while branches only move on a fetch or a commit.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Repo, string Key), (string State, RepoFacts Facts)> _facts = new();

    private async Task<RepoFacts> RepoFactsAsync(string repo, string key, IReadOnlyList<string> bases, CancellationToken ct)
    {
        var branches = new List<GitBranch>();
        var commits = new List<GitCommit>();
        try
        {
            var name = Path.GetFileName(repo.TrimEnd('\\', '/'));
            var grep = Regex.Escape(key) + "([^0-9]|$)";
            static HashSet<string> Lines(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();

            // Every branch and tag with its commit: one command (~50 ms). Everything below follows from them, so when none
            // moved since this issue was last read here, that read stands and the ~15-30 commands below don't run.
            var refsText = await Run(repo, ["for-each-ref", $"--format=%(refname){Sep}%(refname:short){Sep}%(committerdate:iso-strict){Sep}%(objectname)", "refs/heads", "refs/remotes", "refs/tags"], ct);
            var state = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(Sep, bases) + "\n" + refsText)));
            var cacheKey = (repo.ToUpperInvariant(), key);
            if (_facts.TryGetValue(cacheKey, out var known) && known.State == state) return known.Facts;
            var sure = true; // no "already merged?" check failed: the result can be kept

            // The commits naming the key (any branch).
            var logTask = Run(repo, ["log", "--all", "-i", "-E", "--grep=" + grep, "-n", "30", $"--format=%H{Sep}%an{Sep}%aI{Sep}%s"], ct);
            // Every branch's commit, by full ref name: which base branches exist, and the cache key of "already merged?".
            var refLines = refsText.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r').Split(Sep))
                .Where(f => f.Length >= 3 && !f[0].StartsWith("refs/tags/", StringComparison.Ordinal)).ToList();
            var shaOf = refLines.Where(f => f.Length >= 4).GroupBy(f => f[0]).ToDictionary(g => g.Key, g => g.First()[3], StringComparer.Ordinal);
            string Sha(string fullRef) => shaOf.TryGetValue(fullRef, out var sha) ? sha : "";

            // The targets: each base branch (the remote's copy, else local), or main when none are set; in order.
            async Task<(string Name, string Ref, HashSet<string> Branches, HashSet<string> Commits)> Target(string label, string target)
            {
                var merged = Run(repo, ["for-each-ref", "--merged", target, "--format=%(refname)", "refs/heads", "refs/remotes"], ct);
                var hits = Run(repo, ["log", target, "-i", "-E", "--grep=" + grep, "-n", "200", "--format=%H"], ct);
                return (label, target, Lines(await merged), Lines(await hits));
            }
            async Task<(string, string, HashSet<string>, HashSet<string>)?> Base(string b)
            {
                // Read from the branch list above instead of a git rev-parse per candidate.
                foreach (var candidate in new[] { $"refs/remotes/origin/{b}", $"refs/heads/{b}" })
                    if (shaOf.ContainsKey(candidate)) return await Target(b, candidate);
                return null;
            }
            var targets = new List<(string Name, string Ref, HashSet<string> Branches, HashSet<string> Commits)>();
            if (bases.Count > 0)
                foreach (var hit in await Task.WhenAll(bases.Select(Base)))
                    if (hit is { } f) targets.Add(f);
            if (bases.Count == 0 && await MainAsync(repo, ct) is { } main)
                targets.Add(await Target(main.Split('/')[^1], main));

            // Commits mentioning the key (any branch), and which targets have them.
            foreach (var line in (await logTask).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var f = line.TrimEnd('\r').Split(Sep);
                if (f.Length < 4) continue;
                commits.Add(new GitCommit(name, f[0], f[3], f[1], DateTimeOffset.Parse(f[2], CultureInfo.InvariantCulture),
                    targets.Where(t => t.Commits.Contains(f[0])).Select(t => t.Name).ToList()));
            }

            // Tags holding the key's merged commits (a squash merge's commit names the key too), oldest first.
            async Task<List<string>> TagsContaining(string rev)
            {
                try { return (await Run(repo, ["tag", "--contains", rev, "--sort=creatordate"], ct)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(); }
                catch (Exception ex) when (ex is not OperationCanceledException) { return []; }
            }
            var commitTags = new List<string>();
            foreach (var tags in await Task.WhenAll(commits.Where(c => c.Merged).Take(5).Select(c => TagsContaining(c.Hash))))
                foreach (var tag in tags)
                    if (!commitTags.Contains(tag)) commitTags.Add(tag);

            // Branches named after the key, local and remote (a remote copy of a local branch counts once).
            var keyRx = new Regex(@"(^|[^A-Za-z0-9])" + Regex.Escape(key) + @"([^0-9]|$)", RegexOptions.IgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var found = new List<(string Full, string Bare, DateTimeOffset At)>();
            foreach (var line in refLines.OrderBy(f => f[0].StartsWith("refs/heads/") ? 0 : 1))
            {
                var (full, shortName) = (line[0], line[1]);
                if (full.EndsWith("/HEAD") || !keyRx.IsMatch(shortName)) continue;
                var bare = full.StartsWith("refs/remotes/") ? string.Join('/', shortName.Split('/').Skip(1)) : shortName;
                if (!seen.Add(bare)) continue;
                if (targets.Any(t => t.Ref.EndsWith("/" + bare, StringComparison.OrdinalIgnoreCase))) continue; // dev itself
                found.Add((full, bare, DateTimeOffset.TryParse(line[2], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t0) ? t0 : DateTimeOffset.MinValue));
            }
            // Squash and rebase merges (GitHub's "Squash and merge") leave the branch's commits out of the target's
            // history, so a target that already has the same changes counts too (git cherry). Every branch, and every
            // target of it, is checked at the same time.
            // A branch whose tip is in the target counts only when the target also names the key: every merge leaves
            // such a commit (a pull request's or git's merge message names the branch; a fast-forward brings the
            // branch's own commits). A branch just made from dev, with nothing of its own yet, has its tip in dev too
            // and showed "merged into dev" with an empty diff.
            async Task<GitBranch> Branch((string Full, string Bare, DateTimeOffset At) b)
            {
                var into = Task.WhenAll(targets.Select(async target =>
                {
                    if (target.Branches.Contains(b.Full) && target.Commits.Count > 0) return true;
                    var (same, ok) = await SameChangesCachedAsync(repo, target.Ref, Sha(target.Ref), b.Full, Sha(b.Full), ct);
                    if (!ok) sure = false;
                    return same;
                }));
                var tags = TagsContaining(b.Full);
                var author = Starter(b.Full);
                var hit = await into;
                return new GitBranch(name, b.Bare, b.At, targets.Where((_, i) => hit[i]).Select(t => t.Name).ToList(), (await tags).Concat(commitTags).Distinct().ToList(),
                    await author ?? (hit.Any(h => h) ? commits.LastOrDefault()?.Author : null)); // git log: newest first, a parent after its children
            }
            // Who started a branch: the author of its oldest commit the targets don't have (null when it has none,
            // or with no target to measure from).
            async Task<string?> Starter(string full)
            {
                if (targets.Count == 0) return null;
                try
                {
                    var authors = (await Run(repo, ["log", "--format=%an", full, "--not", .. targets.Select(t => t.Ref)], ct))
                        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    return authors.Length > 0 ? authors[^1] : null;
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { return null; }
            }
            branches.AddRange(await Task.WhenAll(found.Select(Branch)));
            var facts = new RepoFacts(branches, commits, []);
            if (sure) _facts[cacheKey] = (state, facts);
            return facts;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return new RepoFacts([], [], [$"{repo}: {ex.Message}"]); }
    }

    /// <summary>
    /// True when every commit the branch adds over <paramref name="target"/> already has an equivalent change there
    /// (same patch), i.e. it was squash- or rebase-merged. False for a branch with nothing of its own.
    /// </summary>
    /// <summary>
    /// <see cref="SameChangesAsync"/> remembered by the two commits: commits never change, so the answer for the same
    /// pair never does either. It ran up to six git commands per branch and base on every read of the issue.
    /// Only clean answers are kept (none where a git command failed). A yes is also kept by the target's name: a branch
    /// merged into dev stays merged however far dev moves on, so it isn't checked again until the branch itself moves
    /// (dev moves all the time, and the check ran again on every read of an issue merged long ago).
    /// </summary>
    /// <returns>Same: the target has the branch's changes. Sure: no git command failed on the way.</returns>
    private async Task<(bool Same, bool Sure)> SameChangesCachedAsync(string repo, string target, string targetSha, string branch, string branchSha, CancellationToken ct)
    {
        var repoKey = repo.ToUpperInvariant();
        if (branchSha.Length > 0 && _mergedInto.ContainsKey((repoKey, target, branchSha))) return (true, true);
        if (targetSha.Length == 0 || branchSha.Length == 0) return await SameChangesAsync(repo, target, branch, ct);
        var key = (repoKey, targetSha, branchSha);
        if (_sameChanges.TryGetValue(key, out var known)) return (known, true);
        var (same, sure) = await SameChangesAsync(repo, target, branch, ct);
        if (sure) _sameChanges[key] = same;
        if (sure && same) _mergedInto[(repoKey, target, branchSha)] = true;
        return (same, sure);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Repo, string Target, string Branch), bool> _sameChanges = new();
    /// <summary>Branches (by commit) known merged into a target (by ref name, e.g. refs/remotes/origin/dev).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Repo, string TargetRef, string BranchSha), bool> _mergedInto = new();

    /// <returns>Same: the target has the branch's changes. Sure: no git command failed on the way.</returns>
    private async Task<(bool Same, bool Sure)> SameChangesAsync(string repo, string target, string branch, CancellationToken ct)
    {
        var sure = true;
        try
        {
            var lines = (await Run(repo, ["cherry", target, branch], ct)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lines.Length == 0) return (false, true);
            if (lines.All(l => l.StartsWith('-'))) return (true, true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return (false, false); }
        // The checks below make objects (a squash commit, a trial merge's trees): they go to Crew's scratch folder,
        // never into the repo. Without one, they're skipped, and the answer isn't kept.
        if (await ScratchAsync(repo, ct) is not { } scratch) return (false, false);
        // A squash of several commits (often with merges from the target in between) matches none of them one by one.
        // So compare the branch as one squash: its whole change over the merge base, as a commit object that no ref
        // points at, checked with git cherry against the target's commits since that base. This still finds the squash
        // after the target changed the same lines later, unlike the merge-tree check below.
        try
        {
            var mergeBase = (await Run(repo, ["merge-base", target, branch], ct)).Trim();
            if (mergeBase.Length > 0)
            {
                // Its own name and email: commit-tree fails without one, on a PC (or build machine) where git has none
                // set, and the check then never counted as sure. The object is scratch, nobody sees who made it.
                var squash = (await Run(repo, ["-c", "user.name=Crew", "-c", "user.email=crew@localhost", "commit-tree", branch + "^{tree}", "-p", mergeBase,
                    "-m", "crew squash check"], ct, scratch)).Trim();
                var verdict = (await Run(repo, ["cherry", target, squash], ct, scratch)).Trim();
                if (verdict.StartsWith('-')) return (true, true);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { sure = false; }
        // Else: merging the branch into the target would change nothing, so the target already has its changes.
        try
        {
            var merged = (await Run(repo, ["merge-tree", "--write-tree", target, branch], ct, scratch)).Split('\n')[0].Trim();
            var tree = (await Run(repo, ["rev-parse", target + "^{tree}"], ct)).Trim();
            return (merged.Length > 0 && merged == tree, sure);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return (false, false); } // conflicts, or an old git
    }

    /// <summary>The main branch to compare against: origin's HEAD, else origin/main, origin/master, main, master.</summary>
    private async Task<string?> MainAsync(string repo, CancellationToken ct)
    {
        if (_main.TryGetValue(repo, out var cached)) return cached;
        string? found = null;
        try
        {
            var head = (await Run(repo, ["symbolic-ref", "--quiet", "refs/remotes/origin/HEAD"], ct)).Trim();
            if (head.Length > 0) found = head;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { }
        foreach (var candidate in new[] { "refs/remotes/origin/main", "refs/remotes/origin/master", "refs/heads/main", "refs/heads/master" })
        {
            if (found is not null) break;
            try { await Run(repo, ["rev-parse", "--verify", "--quiet", candidate], ct); found = candidate; }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
        }
        _main[repo] = found;
        return found;
    }
}
