using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Settings;

namespace Crew.Core.Git;

/// <summary>
/// What the background reviewer is asked to do: written by the Diff tab, read by Crew started as a reviewer
/// (no window), which keeps going after Crew closes.
/// </summary>
/// <param name="Key">The Diff tab's key: an issue key, or "repo#123" for a pull request.</param>
/// <param name="Task">What the change is for (the Jira task or the pull request's text), or null.</param>
/// <param name="Prs">Each repo folder's open pull request: comments there are posted on it, the rest stay in Crew.</param>
/// <param name="Title">The issue's or pull request's title, for the notification when it's done.</param>
public sealed record ReviewJob(string Key, string? Task, IReadOnlyList<DiffFile> Files, IReadOnlyDictionary<string, int> Prs, string? Title = null);

/// <summary>A comment kept in Crew (no pull request, or GitHub refused it), with the repo folder it belongs to.</summary>
public sealed record LocalComment(string RepoPath, ReviewComment Comment);

public enum ReviewState { Running, Done, Failed }

/// <summary>Where a review is, written by the reviewer after each file and read by the Diff tab.</summary>
public sealed record ReviewProgress(string Key, int Pid, DateTimeOffset Started, ReviewState State, int Total, int Done, int Failed,
    int Comments, int CommentedFiles, IReadOnlyList<LocalComment> Local, string? Verdict, DateTimeOffset? VerdictAt, string? Error, int Refused)
{
    /// <summary>From the job: what was reviewed (an issue's or pull request's title).</summary>
    public string? Title { get; init; }

    /// <summary>From the job: the pull requests reviewed, repo folder → number (a notification's click opens the first).</summary>
    public IReadOnlyDictionary<string, int>? Prs { get; init; }

    /// <summary>The look at the whole change didn't finish: only the files were read, one by one.</summary>
    public bool FilesOnly { get; init; }

    public bool Running => State == ReviewState.Running;
}

/// <summary>The reviews folder: one job and one progress file per Diff key.</summary>
public sealed class ReviewStore(string folder)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public string Folder => folder;

    /// <summary>A file-name-safe form of the key ("repo#12" → "repo_12").</summary>
    public static string Name(string key) =>
        string.Concat(key.Select(c => char.IsLetterOrDigit(c) || c is '-' or '.' ? c : '_')).ToUpperInvariant();

    public string JobPath(string key) => Path.Combine(folder, Name(key) + ".job.json");
    private string ProgressPath(string key) => Path.Combine(folder, Name(key) + ".json");

    public string WriteJob(ReviewJob job)
    {
        var path = JobPath(job.Key);
        Write(path, JsonSerializer.Serialize(job, Json));
        return path;
    }

    public static ReviewJob? ReadJob(string path)
    {
        try { return JsonSerializer.Deserialize<ReviewJob>(File.ReadAllText(path), Json); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public void Save(ReviewProgress p) => Write(ProgressPath(p.Key), JsonSerializer.Serialize(p, Json));

    /// <summary>The key's last review, or null (none, or unreadable).</summary>
    public ReviewProgress? Read(string key)
    {
        try
        {
            var path = ProgressPath(key);
            return File.Exists(path) ? JsonSerializer.Deserialize<ReviewProgress>(File.ReadAllText(path), Json) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public void Delete(string key)
    {
        var path = ProgressPath(key);
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>Every review on file (the last one of each key).</summary>
    public IReadOnlyList<ReviewProgress> All()
    {
        if (!Directory.Exists(folder)) return [];
        var all = new List<ReviewProgress>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.json").Where(p => !p.EndsWith(".job.json", StringComparison.OrdinalIgnoreCase)))
            try { if (JsonSerializer.Deserialize<ReviewProgress>(File.ReadAllText(path), Json) is { } p) all.Add(p); }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return all;
    }

    // Written whole, then moved over the old one: a reader never sees half a file.
    private void Write(string path, string text)
    {
        Directory.CreateDirectory(folder);
        var tmp = path + "." + Environment.ProcessId + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>
/// Runs a review: each file to Claude through Relay (several at once), then each repo's whole change; the comments posted on the repo's pull request
/// (one thread each, skipping a line where Claude already has an open one), the rest kept in Crew, then the verdict
/// posted on each pull request. Progress is saved after every file.
/// </summary>
/// <param name="git">Writes each repo's code at the reviewed branch for Claude to check its comments in
/// (<see cref="ReviewCode"/>); null: Claude sees only the file it reviews.</param>
public sealed class ReviewRunner(IRelay relay, Func<DiffFile, CancellationToken, Task<IReadOnlyList<DiffRow>>> rows, PrComments gh,
    CrewSettings settings, ReviewStore store, IModelHealth? health = null, Action<string>? log = null, IGitRunner? git = null)
{
    /// <summary>Files read by Claude at the same time.</summary>
    public const int Parallel = 4;

    public async Task<ReviewProgress> RunAsync(ReviewJob job, int pid, CancellationToken ct)
    {
        var gate = new object();
        var p = new ReviewProgress(job.Key, pid, DateTimeOffset.Now, ReviewState.Running, job.Files.Count, 0, 0, 0, 0, [], null, null, null, 0)
            { Title = job.Title, Prs = job.Prs };
        void Update(Func<ReviewProgress, ReviewProgress> change)
        {
            lock (gate)
            {
                p = change(p);
                try { store.Save(p); } catch (IOException ex) { Log("progress: " + ex.Message); }
            }
        }
        Update(x => x);

        // Each pull request's head commit (comments are pinned to it) and Claude's open threads (not posted twice).
        var heads = new Dictionary<string, (int Number, string Head)>(StringComparer.OrdinalIgnoreCase);
        var open = new HashSet<(string Repo, string Path, int Line)>();
        foreach (var (repo, number) in job.Prs)
            try
            {
                heads[repo] = (number, await gh.HeadAsync(repo, number, ct));
                foreach (var t in await gh.ThreadsAsync(repo, number, ct))
                    if (t.ByClaude && !t.Resolved) open.Add((repo.ToUpperInvariant(), t.Path, t.Line));
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log($"#{number}: {ex.Message}"); } // its comments stay in Crew

        // The code at each reviewed branch, once per repo, for Claude to read before it comments; removed at the end.
        var codeRoot = Path.Combine(store.Folder, "code", ReviewStore.Name(job.Key));
        var code = new Dictionary<(string Repo, string Ref), string?>();
        if (git is not null)
            foreach (var (range, i) in job.Files.Select(f => f.Range).DistinctBy(r => (r.RepoPath, r.Ref)).Select((r, i) => (r, i)))
                code[(range.RepoPath, range.Ref)] = await ReviewCode.SnapshotAsync(git, range, Path.Combine(codeRoot, i.ToString()), ct, log);

        // Its comments on the repo's pull request, else in Crew.
        async Task<(List<LocalComment> Local, int Refused)> PostAsync(string repo, IReadOnlyList<ReviewComment> found)
        {
            var local = new List<LocalComment>();
            var refused = 0;
            foreach (var c in found)
            {
                if (open.Contains((repo.ToUpperInvariant(), c.Path, c.Line))) continue;
                if (!heads.TryGetValue(repo, out var pr)) { local.Add(new(repo, c)); continue; }
                try { await gh.PostAsync(repo, pr.Number, pr.Head, c, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    refused++;
                    local.Add(new(repo, c));
                    Log($"post on #{pr.Number} {c.Path}:{c.Line}: {ex.Message}");
                }
            }
            return (local, refused);
        }
        try
        {
            var said = new List<ReviewComment>();
            string? lastError = null;
            using var slots = new SemaphoreSlim(Parallel);
            await Task.WhenAll(job.Files.Select(async f =>
            {
                await slots.WaitAsync(ct);
                var failed = false;
                var local = new List<LocalComment>();
                var refused = 0;
                IReadOnlyList<ReviewComment> comments = [];
                try
                {
                    var (found, error) = await DiffReview.ReviewFileAsync(relay, job.Key, job.Task, f, await rows(f, ct), settings, ct, health,
                        code.GetValueOrDefault((f.Range.RepoPath, f.Range.Ref)));
                    if (error is not null) { failed = true; lastError = error; Log($"{f.Path}: {error}"); }
                    comments = found;
                    (local, refused) = await PostAsync(f.Range.RepoPath, found);
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { failed = true; lastError = ex.Message; Log($"{f.Path}: {ex.Message}"); }
                finally
                {
                    slots.Release();
                    lock (gate) said.AddRange(comments);
                    Update(x => x with
                    {
                        Done = x.Done + 1,
                        Failed = x.Failed + (failed ? 1 : 0),
                        Comments = x.Comments + comments.Count,
                        CommentedFiles = x.CommentedFiles + (comments.Count > 0 ? 1 : 0),
                        Local = [.. x.Local, .. local],
                        Refused = x.Refused + refused,
                    });
                }
            }));

            if (p.Failed == job.Files.Count && job.Files.Count > 0)
            {
                Update(x => x with { State = ReviewState.Failed, Error = lastError ?? "no file could be read" });
                return p;
            }

            // What only shows across files. One file with no project to look in has nothing more to show.
            foreach (var change in job.Files.GroupBy(f => (f.Range.RepoPath, f.Range.Ref)))
            {
                var folder = code.GetValueOrDefault(change.Key);
                if (folder is null && change.Count() < 2) continue;
                try
                {
                    var files = new List<(DiffFile, IReadOnlyList<DiffRow>)>();
                    foreach (var f in change) files.Add((f, await rows(f, ct)));
                    var before = said.Where(c => c.Repo == change.First().Range.Repo).ToList();
                    var (found, error) = await DiffReview.ReviewWholeAsync(relay, job.Key, job.Task, files, before, settings, ct, health, folder);
                    if (error is not null) throw new InvalidOperationException(error);
                    var (local, refused) = await PostAsync(change.Key.RepoPath, found);
                    var newFiles = found.Select(c => c.Path).Distinct().Count(path => before.All(c => c.Path != path));
                    said.AddRange(found);
                    Update(x => x with
                    {
                        Comments = x.Comments + found.Count,
                        CommentedFiles = x.CommentedFiles + newFiles,
                        Local = [.. x.Local, .. local],
                        Refused = x.Refused + refused,
                    });
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log($"the whole change of {change.First().Range.Repo}: {ex.Message}");
                    Update(x => x with { FilesOnly = true });
                }
            }
            var verdict = await DiffReview.VerdictAsync(relay, job.Key, said, job.Files.Count - p.Failed, settings, ct, health);
            foreach (var (repo, pr) in heads)
                try { await gh.PostVerdictAsync(repo, pr.Number, verdict, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { Log($"verdict on #{pr.Number}: {ex.Message}"); }
            Update(x => x with { State = ReviewState.Done, Verdict = verdict, VerdictAt = DateTimeOffset.Now });
            return p;
        }
        finally { ReviewCode.Remove(codeRoot); }
    }

    private void Log(string message) => log?.Invoke($"review: {message}");
}
