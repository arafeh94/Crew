using System.Collections.Concurrent;
using Crew.App.Views;
using Crew.Core.Git;
using Crew.Core.Phone;
using Crew.Core.Widgets;

namespace Crew.App.Services;

/// <summary>Ask Claude's threads, the projects and their runs, and the pull requests.</summary>
internal sealed partial class PhoneWork
{
    private const int ThreadsKept = 200, ThreadsWithTurns = 30;
    private static readonly TimeSpan MergedFor = TimeSpan.FromDays(7);

    private readonly GitWorkbench _git = new(new ProcessGitRunner());
    private readonly ProcessGitRunner _gh = new("gh");
    private readonly PullRequests _prs = new(new ProcessGitRunner("gh"));

    private static string Folder(string repo) => Path.GetFileName(repo.TrimEnd('\\', '/'));

    // ---- Threads ----------------------------------------------------------------------------------------------------

    private readonly ConcurrentDictionary<string, IReadOnlyList<PhoneFile>?> _commits = [];
    private readonly ConcurrentDictionary<string, (IReadOnlyList<string> Values, long At)> _secrets = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What hides a project's secrets and this PC's paths in a text. Its .env files, also those its settings don't name, are read again after a minute.</summary>
    private async Task<Func<string?, string>> SafeAsync(string repo, string? link = null)
    {
        var values = await SecretsAsync(repo);
        foreach (var other in LinkOf(link)?.Repos.Where(r => r != repo) ?? []) values = [.. values.Union(await SecretsAsync(other))];
        return text => PhoneText.Safe(text, values, repo);
    }

    private async Task<IReadOnlyList<string>> SecretsAsync(string repo)
    {
        if (_secrets.TryGetValue(repo, out var had) && Environment.TickCount64 - had.At < 60_000) return had.Values;
        var values = await PhoneService.OnUi(() => Task.FromResult(App.GitForPhone()?.PhoneSecrets(repo) ?? []));
        values = [.. values.Union(await Task.Run(() => PhoneSecrets.Of(repo)))];
        _secrets[repo] = (values, Environment.TickCount64);
        return values;
    }

    /// <summary>The thread's repository, among Crew's projects.</summary>
    private static (string Repo, GitThread Thread)? FindThread(string id)
    {
        foreach (var repo in S.GitRepos()) if (Host.GitThreads.Get(repo, id) is { } t) return (repo, t);
        return null;
    }

    private static string? RepoOf(PhonePublisher to, string projectId) => S.GitRepos().FirstOrDefault(r => to.Ids.Opaque(r) == projectId);

    private async Task ThreadsAsync(PhonePublisher to, CancellationToken ct)
    {
        if (!S.GitUi) { to.Sync("thread", []); to.Sync("turn", []); return; }
        var repos = S.GitRepos();
        var waits = await PhoneService.OnUi(() =>
        {
            var page = App.GitForPhone();
            foreach (var r in repos) page?.ThreadsReady(r);
            return Task.FromResult(page?.PhoneWaits() ?? new Dictionary<string, string>());
        });
        var all = repos.SelectMany(r => Host.GitThreads.All(r).Where(t => !t.IsAgent && t.Turns.Count > 0).Select(t => (Repo: r, Thread: t))).OrderByDescending(x => x.Thread.Updated).Take(ThreadsKept).ToList();
        var model = GitAssist.Model(S).Id;
        var threads = new List<PhoneRecord>();
        var turns = new List<PhoneRecord>();
        foreach (var (repo, t) in all)
        {
            ct.ThrowIfCancellationRequested();
            var safe = await SafeAsync(repo, t.Link);
            threads.Add(PhoneMap.Thread(t, to.Ids.Opaque(repo), Folder(repo), model, safe, waits.GetValueOrDefault(t.Id)));
            if (threads.Count <= ThreadsWithTurns) turns.AddRange(await TurnsAsync(repo, t, to, safe, ct));
        }
        to.Sync("thread", threads);
        // The turn being written isn't in the thread yet, so it isn't "gone": also the one from before Crew was closed.
        var writing = all.Select(x => PhoneMap.WritingKey(x.Thread)).OfType<string>().ToHashSet();
        to.Sync("turn", turns, k => !writing.Contains(k));
        // One that was opened and isn't among the newest is already here as it was: it changes only by becoming one of them.
    }

    private async Task<IReadOnlyList<PhoneRecord>> TurnsAsync(string repo, GitThread t, PhonePublisher to, Func<string?, string> safe, CancellationToken ct)
    {
        var from = await FilesFromAsync(repo, t, to, safe, ct);
        return PhoneMap.Turns(t, safe, from.Commit, from.Child, i => TurnFiles(t, i, from));
    }

    /// <summary>Reads the thread's commits, so that <see cref="_commits"/> has their files.</summary>
    private async Task ReadCommitsAsync(string repo, GitThread t, PhonePublisher to, CancellationToken ct)
    {
        GitThread? Child(string id) => Host.GitThreads.Get(repo, id);
        var hashes = Commits(t.Turns.Concat(t.Turns.Where(x => x.Role == "agent").SelectMany(x => Child(x.Text)?.Turns ?? [])));
        foreach (var hash in hashes.Where(h => !_commits.ContainsKey(repo + "|" + h)).ToList())
        {
            try
            {
                _commits[repo + "|" + hash] = [.. (await _git.FilesAsync(repo, hash, ct)).Select(f => new PhoneFile(CommitRef(to, repo, hash, f), f.Path, f.Added, f.Removed, f.Status))];
            }
            catch (Exception ex) when (ex is GitException or InvalidOperationException) { _commits[repo + "|" + hash] = null; }
        }
    }

    private async Task<PhoneOutcome> OpenTurnsAsync(string id, PhonePublisher to, CancellationToken ct)
    {
        if (FindThread(id) is not { } at) return PhoneOutcome.Failed("This thread isn't on your PC any more.");
        foreach (var turn in await TurnsAsync(at.Repo, at.Thread, to, await SafeAsync(at.Repo, at.Thread.Link), ct)) to.Open(turn);
        return PhoneOutcome.Done();
    }

    private async Task LiveThreadAsync(string id, PhonePublisher to)
    {
        if (FindThread(id) is not { Thread.State: GitThreadState.Working } at) return;
        if (await PhoneService.OnUi(() => Task.FromResult(App.GitForPhone()?.PhoneLive(id))) is not { } live) return;
        var record = PhoneMap.Writing(at.Thread, live.Text, live.Steps, live.Since, DateTimeOffset.Now, await SafeAsync(at.Repo, at.Thread.Link));
        // Just picked up again, nothing heard yet: what the phone has of it stays.
        if (live.Text.Length == 0 && live.Steps.Count == 0 && to.Has("turn", record.Key)) return;
        to.Put(record);
        // It ended while this was made: its last words are in the thread, which is looked at again.
        if (Host.GitThreads.Get(at.Repo, id) is { State: not GitThreadState.Working }) PublishAgain?.Invoke(PhoneArea.Threads);
    }

    // ---- Projects ---------------------------------------------------------------------------------------------------

    private readonly Dictionary<string, (string State, DateTimeOffset At)> _runs = new(StringComparer.OrdinalIgnoreCase); // Projects' alone
    private readonly ConcurrentDictionary<string, string> _output = [];

    private async Task ProjectsAsync(PhonePublisher to, CancellationToken ct)
    {
        if (!S.GitUi) { to.Sync("project", []); return; }
        var list = new List<PhoneRecord>();
        foreach (var repo in S.GitRepos())
        {
            var (state, detail, canRun) = await PhoneService.OnUi(() =>
            {
                var (s, d) = GitPage.StateOf(repo);
                return Task.FromResult((s, d, App.GitForPhone()?.PhoneCanRun(repo) == true));
            });
            var said = state switch { RunState.Waiting or RunState.Starting or RunState.Ready => "running", RunState.Failed => "failed", _ => "stopped" };
            if (!_runs.TryGetValue(repo, out var was) || was.State != said) _runs[repo] = was = (said, DateTimeOffset.Now);
            string? branch = null;
            try { branch = await _git.CurrentAsync(repo, ct); }
            catch (Exception ex) when (ex is GitException or InvalidOperationException) { }
            list.Add(PhoneRecord.Of("project", to.Ids.Opaque(repo), ("name", Folder(repo)), ("branch", branch), ("state", said), ("since", said == "stopped" ? null : was.At),
                ("error", said == "failed" ? PhoneText.Error((await SafeAsync(repo))(detail), "It stopped with an error.") : null), ("canRun", canRun)));
        }
        to.Sync("project", list);
    }

    private async Task LiveOutputAsync(string id, PhonePublisher to)
    {
        if (RepoOf(to, id) is not { } repo || await PhoneService.OnUi(() => Task.FromResult(GitPage.PhoneOutput(repo))) is not { } text) return;
        if (to.Has("output", id) && _output.TryGetValue(repo, out var had) && had == text) return;
        _output[repo] = text;
        to.Open(PhoneMap.Output(id, text, DateTimeOffset.Now, await SafeAsync(repo)));
    }

    private async Task<PhoneOutcome> OpenOutputAsync(string id, PhonePublisher to)
    {
        if (RepoOf(to, id) is not { } repo) return PhoneOutcome.Failed("This project isn't in Crew any more.");
        if (await PhoneService.OnUi(() => Task.FromResult(GitPage.PhoneOutput(repo))) is not { } text) return PhoneOutcome.Failed("It hasn't run since Crew started.");
        to.Open(PhoneMap.Output(id, text, DateTimeOffset.Now, await SafeAsync(repo)));
        return PhoneOutcome.Done();
    }

    // ---- Pull requests ----------------------------------------------------------------------------------------------

    private readonly Dictionary<string, IReadOnlyList<PrDetails>> _lists = new(StringComparer.OrdinalIgnoreCase); // held by _listing
    private readonly SemaphoreSlim _listing = new(1, 1);
    /// <summary>The open pull requests whose checks are read, the newest: one call to GitHub each.</summary>
    private const int WithChecks = 40;
    private readonly ConcurrentDictionary<string, (string Head, IReadOnlyList<PrCheck> Checks)> _checks = [];
    private readonly ConcurrentDictionary<string, IReadOnlySet<string>> _merges = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _repoOf = new(StringComparer.OrdinalIgnoreCase); // "owner/name" → the folder
    private string? _login;

    private static bool IsGh(Exception ex) => ex is GitException or InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException;

    private async Task PullsAsync(PhonePublisher to, CancellationToken ct)
    {
        var (list, all) = await ReadPullsAsync(ct);
        foreach (var repo in list.Select(p => p.Repo).Distinct(StringComparer.OrdinalIgnoreCase)) await MergesAsync(repo, ct);
        Publish(); // at once: the checks, a call each, come after
        await Parallel.ForEachAsync(list.Where(p => IsOpen(p) && !HasChecks(p)).OrderByDescending(p => p.UpdatedAt).Take(WithChecks).ToList(),
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (pr, stop) => await ReadChecksAsync(pr, stop));
        Publish();

        void Publish()
        {
            var read = list.Select(PhoneMap.RepoOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
            to.Sync("pr", list.Select(PrRecord), all ? null : k => read.Contains(k.Split('#')[0]));
        }
    }

    /// <summary>Every project's pull requests, read from GitHub now; one that can't be read keeps its last ones (All: false).</summary>
    private async Task<(IReadOnlyList<PrDetails> List, bool All)> ReadPullsAsync(CancellationToken ct)
    {
        await _listing.WaitAsync(ct);
        try { return await ReadPullsNowAsync(ct); }
        finally { _listing.Release(); }
    }

    private async Task<(IReadOnlyList<PrDetails> List, bool All)> ReadPullsNowAsync(CancellationToken ct)
    {
        var repos = S.GitRepos();
        if (_login is null && repos.Count > 0)
            try { _login = (await _gh.RunAsync(repos[0], ["api", "user", "--jq", ".login"], ct)).Trim(); }
            catch (Exception ex) when (IsGh(ex)) { Log.Write("phone: gh: " + PhoneText.Error(ex.Message)); }
        var after = DateTimeOffset.UtcNow - MergedFor;
        var all = true;
        foreach (var gone in _lists.Keys.Except(repos, StringComparer.OrdinalIgnoreCase).ToList()) _lists.Remove(gone);
        foreach (var repo in repos)
        {
            try
            {
                var open = await _prs.ListAsync(repo, new PrFilter(), ct);
                var merged = await _prs.ListAsync(repo, new PrFilter("merged", Search: $"merged:>={after:yyyy-MM-dd}"), ct);
                _lists[repo] = [.. open, .. merged];
            }
            catch (Exception ex) when (IsGh(ex)) { all = false; } // no GitHub there, or not reached: what was read before stays
        }
        var list = _lists.Values.SelectMany(l => l).ToList();
        foreach (var pr in list) _repoOf[PhoneMap.RepoOf(pr)] = pr.Repo;
        return (list, all);
    }

    private static bool IsOpen(PrDetails pr) => pr.State.Equals("open", StringComparison.OrdinalIgnoreCase);

    /// <summary>Its newest commit's checks were read and have all ended.</summary>
    private bool HasChecks(PrDetails pr) => _checks.TryGetValue(PhoneMap.PrKey(pr), out var had) && had.Head == pr.HeadSha && had.Checks.All(c => c.State != PrCheck.Pending);

    private async Task ReadChecksAsync(PrDetails pr, CancellationToken ct)
    {
        try { _checks[PhoneMap.PrKey(pr)] = (pr.HeadSha, await PrChecks.ChecksAsync(_gh, pr.Repo, pr.Pr.Number, ct)); }
        catch (Exception ex) when (IsGh(ex)) { }
    }

    private PhoneRecord PrRecord(PrDetails pr)
    {
        var checks = IsOpen(pr) && _checks.TryGetValue(PhoneMap.PrKey(pr), out var had) && had.Head == pr.HeadSha ? had.Checks : null;
        var merges = _merges.GetValueOrDefault(pr.Repo);
        return PhoneMap.Pr(pr, checks, _login, PullRequests.Methods.Select(m => m.Id).Where(m => merges?.Contains(m) == true));
    }

    private async Task<IReadOnlySet<string>> MergesAsync(string repo, CancellationToken ct)
    {
        if (_merges.TryGetValue(repo, out var had)) return had;
        try { return _merges[repo] = await _prs.AllowedAsync(repo, ct); }
        catch (Exception ex) when (IsGh(ex)) { return new HashSet<string>(); }
    }

    /// <summary>The pull request a phone names, read from GitHub now; only of a repository that is one of Crew's projects.</summary>
    private async Task<PrDetails?> FindPrAsync(string key, CancellationToken ct)
    {
        var cut = key.LastIndexOf('#');
        var (slug, number) = (key[..cut], int.Parse(key[(cut + 1)..], System.Globalization.CultureInfo.InvariantCulture));
        if (!_repoOf.ContainsKey(slug)) await ReadPullsAsync(ct); // asked before Crew had read them
        if (!_repoOf.TryGetValue(slug, out var repo) || !S.GitRepos().Contains(repo, StringComparer.OrdinalIgnoreCase)) return null;
        return await _prs.DetailsAsync(repo, number, ct) is { } pr && PhoneMap.PrKey(pr).Equals(key, StringComparison.OrdinalIgnoreCase) ? pr : null;
    }

    private static string DiffRef(PhonePublisher to, PrDetails pr, DiffFile f) => $"d-{pr.Pr.Number}-{to.Ids.Opaque(pr.Repo)}-{to.Ids.Opaque(pr.HeadSha + "|" + f.Path)}";

    private static async Task<IReadOnlyList<DiffFile>> PrFilesAsync(PrDetails pr, CancellationToken ct)
    {
        var range = await Host.Diff.PrRangeOnDiskAsync(pr.Repo, pr.Pr.Number, pr.Pr.Base, pr.HeadSha, ct) ?? await Host.Diff.PrRangeAsync(pr.Repo, pr.Pr.Number, pr.Pr.Base, ct);
        return await Host.Diff.FilesAsync(range.Range, ct);
    }

    private async Task<PhoneOutcome> OpenPrAsync(string key, PhonePublisher to, CancellationToken ct)
    {
        if (await FindPrAsync(key, ct) is not { } pr) return PhoneOutcome.Failed("Crew can't find this pull request.");
        var body = await _gh.RunAsync(pr.Repo, ["pr", "view", pr.Pr.Number.ToString(System.Globalization.CultureInfo.InvariantCulture), "--json", "body", "--jq", ".body"], ct);
        var files = await PrFilesAsync(pr, ct);
        if (IsOpen(pr)) { await MergesAsync(pr.Repo, ct); await ReadChecksAsync(pr, ct); }
        to.Open(PrRecord(pr));
        to.Open(PhoneMap.PrText(PhoneMap.PrKey(pr), body.Trim(), files, f => DiffRef(to, pr, f), await SafeAsync(pr.Repo)));
        return PhoneOutcome.Done();
    }

    /// <summary>The commits Claude made, among these turns.</summary>
    private static IEnumerable<string> Commits(IEnumerable<ChatTurn> turns) =>
        turns.Where(x => x.Role == "change").Select(x => x.Plan is [_, _, _, { Length: > 0 } hash, ..] ? hash : null).OfType<string>().Distinct();

    private static string CommitRef(PhonePublisher to, string repo, string hash, CommitFile f) => $"g-{to.Ids.Opaque(repo)}-{to.Ids.Opaque(hash)}-{to.Ids.Opaque(hash + "|" + f.Path)}";

    /// <summary>A file of one of Claude's commits: only a commit that a thread of the project has, and a file that commit has.</summary>
    private async Task<PhoneOutcome> OpenChangeAsync(string reference, string where, string commit, PhonePublisher to, CancellationToken ct)
    {
        if (RepoOf(to, where) is not { } repo || Commits(Host.GitThreads.All(repo).SelectMany(t => t.Turns)).FirstOrDefault(h => to.Ids.Opaque(h) == commit) is not { } hash
            || (await _git.FilesAsync(repo, hash, ct)).FirstOrDefault(f => CommitRef(to, repo, hash, f) == reference) is not { } file) return PhoneOutcome.Failed("This file isn't there any more.");
        return await ShowDiffAsync(reference, repo, [file.Path, file.OldPath], file.Added < 0, async () => GitDiffService.Rows(await _git.FileDiffAsync(repo, hash, file.Path, file.OldPath, ct)), to);
    }

    private async Task<PhoneOutcome> OpenDiffAsync(string reference, PhonePublisher to, CancellationToken ct)
    {
        if (reference.Split('-') is ["g", var project, var commit, _]) return await OpenChangeAsync(reference, project, commit, to, ct);
        if (reference.Split('-') is not ["d", var n, var where, _] || !int.TryParse(n, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
            || RepoOf(to, where) is not { } repo) return PhoneOutcome.Failed("This file isn't there any more.");
        if (await _prs.DetailsAsync(repo, number, ct) is not { } pr) return PhoneOutcome.Failed("Crew can't find this pull request.");
        if ((await PrFilesAsync(pr, ct)).FirstOrDefault(f => DiffRef(to, pr, f) == reference) is not { } file) return PhoneOutcome.Failed("The pull request has changed. Open it again.");
        return await ShowDiffAsync(reference, repo, [file.Path, file.OldPath], file.Binary, () => Host.Diff.RowsAsync(file, ct), to);
    }

    /// <summary>What every diff on the phone goes through: no secrets, in no more than an item holds.</summary>
    /// <param name="paths">The file's path, and the one it had before.</param>
    private async Task<PhoneOutcome> ShowDiffAsync(string reference, string repo, IReadOnlyList<string?> paths, bool binary, Func<Task<IReadOnlyList<DiffRow>>> read, PhonePublisher to)
    {
        if (paths.Any(p => p is not null && PhoneMap.IsSecretFile(p))) return PhoneOutcome.Failed("This file may hold secrets, so it stays on your PC.");
        if (binary) return PhoneOutcome.Failed("This file has no text to show.");
        var rows = await read();
        if (rows.Any(r => (r.Old + r.New).Contains("PRIVATE KEY-----", StringComparison.Ordinal))) return PhoneOutcome.Failed("This file may hold secrets, so it stays on your PC.");
        var secrets = await SecretsAsync(repo);
        string? Hide(string? line) => line is null ? null : PhoneText.Code(line, secrets);
        return to.Open(PhoneMap.Diff(reference, Path.GetFileName(paths[0]!), [.. rows.Select(r => r with { Old = Hide(r.Old), New = Hide(r.New) })], rows is DiffRows { Truncated: true }))
            ? PhoneOutcome.Done() : PhoneOutcome.Failed("This file is too big for the phone. Look at it on your PC.");
    }

    /// <summary>A merge as Crew makes it: the branch stays, the task moves to QA. Refused when the pull request isn't at the commit the phone showed.</summary>
    private async Task<PhoneOutcome> MergeAsync(PhoneCommand.PrMerge c, CancellationToken ct)
    {
        if (await FindPrAsync(c.Key, ct) is not { } pr) return PhoneOutcome.Failed("Crew can't find this pull request.");
        if (pr.State.Equals("merged", StringComparison.OrdinalIgnoreCase)) return PhoneOutcome.Failed("It was merged already.");
        if (!pr.State.Equals("open", StringComparison.OrdinalIgnoreCase)) return PhoneOutcome.Failed("This pull request is closed.");
        if (!pr.HeadSha.Equals(c.Head, StringComparison.OrdinalIgnoreCase)) return PhoneOutcome.Failed("New commits came since you looked. Look at them before you merge.");
        if (pr.Pr.Draft) return PhoneOutcome.Failed("This pull request is still a draft.");
        if (await MergesAsync(pr.Repo, ct) is { Count: > 0 } ways && !ways.Contains(c.Way)) return PhoneOutcome.Failed("This repository doesn't allow this way to merge.");
        var said = await MergeDialog.MergeForAgentAsync(pr, c.Way, pr.HeadSha);
        if (said.StartsWith("Merged", StringComparison.Ordinal)) { PublishAgain?.Invoke(PhoneArea.Pulls); return PhoneOutcome.Done(); }
        // gh can fail after GitHub has merged (its connection went): GitHub says which.
        try
        {
            if (await _prs.DetailsAsync(pr.Repo, pr.Pr.Number, ct) is { } now && now.State.Equals("merged", StringComparison.OrdinalIgnoreCase)) { PublishAgain?.Invoke(PhoneArea.Pulls); return PhoneOutcome.Done(); }
        }
        catch (Exception ex) when (IsGh(ex)) { return PhoneOutcome.Unsure("Crew can't tell if it was merged. Look at the pull request first."); }
        return PhoneOutcome.Failed(said);
    }
}
