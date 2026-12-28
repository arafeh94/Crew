using System.Diagnostics;
using Crew.Core.Git;

namespace Crew.App.Services;

/// <summary>
/// Claude's reviews run in a reviewer of their own: Crew started again with <see cref="Arg"/> and no window, so a
/// review keeps going when Crew closes. It writes its progress to LocalState\reviews; Crew follows that file, the
/// Diff tab shows it, and when no Diff tab is following, a Windows notification says it's done.
/// </summary>
public static class BackgroundReviews
{
    public const string Arg = "--review";
    public static readonly ReviewStore Store = new(Path.Combine(Paths.LocalState, "reviews"));

    /// <summary>A review moved on (a file done, finished). Raised on a background thread.</summary>
    public static event Action<ReviewProgress>? Progressed;

    private static readonly HashSet<string> Watching = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, int> Followers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The key's last review; one marked running whose reviewer is gone (killed, PC restarted) reads as stopped.</summary>
    public static ReviewProgress? Read(string key) => Live(Store.Read(key));

    private static ReviewProgress? Live(ReviewProgress? p) =>
        p is { Running: true } && !Alive(p.Pid, p.Started) ? p with { State = ReviewState.Failed, Error = "the review stopped before it finished" } : p;

    /// <summary>
    /// The reviewer with this PID is still running. After a restart Windows can give its PID to another process (even
    /// this Crew), so it must be a Crew other than this one, started no later than the review it wrote (<paramref name="started"/>).
    /// </summary>
    private static bool Alive(int pid, DateTimeOffset? started = null)
    {
        if (pid == Environment.ProcessId) return false;
        try
        {
            using var p = Process.GetProcessById(pid);
            if (p.HasExited || !p.ProcessName.StartsWith("Crew", StringComparison.OrdinalIgnoreCase)) return false;
            return started is not { } s || new DateTimeOffset(p.StartTime) <= s + TimeSpan.FromSeconds(5);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>Starts the reviewer for the job (or follows the one already running for its key). Returns an error, or null.</summary>
    public static string? Start(ReviewJob job)
    {
        if (Read(job.Key) is { Running: true } running) { Watch(job.Key, running.Pid); return null; }
        int pid;
        try
        {
            Store.Delete(job.Key); // the last review's file would read as this one finished
            var path = Store.WriteJob(job);
            var psi = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException("no Crew program path"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add(Arg);
            psi.ArgumentList.Add(path);
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("the reviewer didn't start");
            pid = p.Id;
        }
        catch (Exception ex) { return "Couldn't start the review: " + ex.Message; }
        Log.Write($"review {job.Key}: started the reviewer ({job.Files.Count} files)");
        Watch(job.Key, pid);
        return null;
    }

    /// <summary>A Diff tab shows this key's review: no Windows notification while one does.</summary>
    public static void Follow(string key)
    {
        lock (Followers) Followers[key] = Followers.GetValueOrDefault(key) + 1;
        if (Read(key) is { Running: true } p) Watch(key, p.Pid);
    }

    public static void Unfollow(string key)
    {
        lock (Followers)
            if (Followers.TryGetValue(key, out var n)) { if (n <= 1) Followers.Remove(key); else Followers[key] = n - 1; }
    }

    /// <summary>At start: follows reviews that kept running while Crew was closed.</summary>
    public static void Resume()
    {
        foreach (var p in Store.All())
            if (Live(p) is { Running: true }) Watch(p.Key, p.Pid);
    }

    private static void Watch(string key, int pid)
    {
        lock (Watching) if (!Watching.Add(key)) return;
        _ = Task.Run(() => WatchAsync(key, pid));
    }

    private static async Task WatchAsync(string key, int pid)
    {
        (ReviewState, int, int)? last = null;
        var since = DateTime.UtcNow;
        try
        {
            while (true)
            {
                await Task.Delay(1500);
                var p = Read(key);
                if (p is null)
                {
                    // The reviewer writes its first progress as soon as it starts.
                    if (Alive(pid) && DateTime.UtcNow - since < TimeSpan.FromMinutes(1)) continue;
                    p = new ReviewProgress(key, pid, DateTimeOffset.Now, ReviewState.Failed, 0, 0, 0, 0, 0, [], null, null, "the reviewer didn't start", 0);
                }
                var now = (p.State, p.Done, p.Local.Count);
                if (now != last) { last = now; Progressed?.Invoke(p); }
                if (p.Running) continue;
                bool followed;
                lock (Followers) followed = Followers.ContainsKey(key);
                // Always in the Inbox; on Windows too when no Diff tab shows the review (that tab says it itself).
                // Either opens what was reviewed: the pull request's diff in the side panel, or the issue.
                var (title, body, target) = ReviewNotice.For(p);
                if (followed) Toasts.Keep(title, body, target);
                else Toasts.ShowTarget(title, body, target);
                return;
            }
        }
        catch (Exception ex) { Log.Write($"review {key}: watching: {ex.Message}"); }
        finally { lock (Watching) Watching.Remove(key); }
    }

    /// <summary>"Claude left 3 comments on 2 files", or why it couldn't review.</summary>
    public static string Summary(ReviewProgress p)
    {
        if (p.State == ReviewState.Failed) return "Crew AI couldn't review: " + p.Error;
        static string S(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
        var text = p.Comments == 0 ? "Crew AI found nothing worth raising" : $"Crew AI left {S(p.Comments, "comment")} on {S(p.CommentedFiles, "file")}";
        if (p.Failed > 0) text += $"; {S(p.Failed, "file")} couldn't be read";
        if (p.Refused > 0) text += $"; GitHub didn't take {p.Refused}, kept in Crew";
        if (p.FilesOnly) text += "; the check across files didn't finish";
        return text;
    }

    /// <summary>The reviewer: Crew started with <see cref="Arg"/> and a job file. No window; runs the review and exits.</summary>
    public static int Run(string jobPath)
    {
        var job = ReviewStore.ReadJob(jobPath);
        if (job is null) { Log.Write("reviewer: can't read " + jobPath); return 1; }
        try
        {
            var host = AppHost.Instance; // settings, the Relay key and model health, as the app has them
            var runner = new ReviewRunner(host.Relay, (f, ct) => host.Diff.RowsAsync(f, ct), new PrComments(new ProcessGitRunner("gh")),
                host.Settings, Store, host.Health, Log.Write, new ProcessGitRunner(timeout: TimeSpan.FromMinutes(5)));
            var done = Task.Run(() => runner.RunAsync(job, Environment.ProcessId, CancellationToken.None)).GetAwaiter().GetResult();
            Log.Write($"review {job.Key}: {Summary(done)}");
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error($"review {job.Key}", ex);
            try { Store.Save(new ReviewProgress(job.Key, Environment.ProcessId, DateTimeOffset.Now, ReviewState.Failed, job.Files.Count, 0, 0, 0, 0, [], null, null, ex.Message, 0)); }
            catch (IOException) { }
            return 1;
        }
        finally
        {
            try { File.Delete(jobPath); } catch (IOException) { }
        }
    }
}
