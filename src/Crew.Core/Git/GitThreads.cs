using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Crew.Core.Widgets;

namespace Crew.Core.Git;

/// <summary>Where a thread is: Claude working on it, answered and waiting for you, done, or ended badly.</summary>
public static class GitThreadState
{
    public const string Working = "working", Waiting = "waiting", Done = "done", Failed = "failed", Stopped = "stopped";
}

/// <summary>
/// One conversation with Ask Claude in a repo: its turns, the branch it's about, and where it stands. An agent Claude
/// started for part of the work is a thread too, with <see cref="ParentId"/> (the thread that started it) and
/// <see cref="Task"/> (what it was asked).
/// </summary>
/// <param name="Status">One short line for the list: what it's doing now, or how it ended ("Running the tests", "Answered").</param>
/// <param name="Next">Follow-ups Claude offered after its last answer, each a click away.</param>
/// <param name="IssueKey">The Jira issue the thread works on (an issue's Start plan): its steps run to a pull request.</param>
/// <param name="PrNumber">The pull request made from the thread's branch, once there is one.</param>
/// <param name="Session">The model's session behind the last answer, which the next question carries on.</param>
/// <param name="Job">Its question that runs now, when Relay goes on with it after Crew closes.</param>
/// <param name="Marks">What was done outside the turns (<see cref="IssueFlow.PlanPosted"/>, <see cref="IssueFlow.Reported"/>).</param>
/// <param name="Link">The linked project the thread is about, all its repositories (kept with its first one's threads); null: the repo's own.</param>
public sealed partial record GitThread(string Id, string Title, string Branch, DateTimeOffset Created, DateTimeOffset Updated,
    string State, string? Status, IReadOnlyList<ChatTurn> Turns, string? ParentId = null, string? Task = null,
    IReadOnlyList<string>? Next = null, string? IssueKey = null, int? PrNumber = null, IReadOnlyList<string>? Marks = null,
    GitSession? Session = null, string? Link = null, GitJob? Job = null)
{
    public bool IsAgent => ParentId is not null;
    public bool IsWorking => State == GitThreadState.Working;

    public bool Marked(string mark) => Marks?.Contains(mark) == true;

    /// <summary>The thread with <paramref name="mark"/> added (once).</summary>
    public GitThread Mark(string mark) => Marked(mark) ? this : this with { Marks = [.. Marks ?? [], mark] };

    /// <summary>
    /// A new thread's title: the first line of what was asked, short, its spaces folded. Lines end at \r too: pasted
    /// terminal output ends its lines with a lone \r, and its whole text became the title. A setting (KEY=value) is
    /// never shown (the first line of words is, else its name), nor the name and password in an address.
    /// </summary>
    public static string TitleOf(string request)
    {
        var lines = Ai.AgentAttachments.Words(request).Split(['\r', '\n'])
            .Select(l => Login().Replace(System.Text.RegularExpressions.Regex.Replace(l, @"\s+", " ").Trim(), "://")).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0) return "Images";
        var line = lines.FirstOrDefault(l => !Setting().IsMatch(l) && !l.StartsWith("```", StringComparison.Ordinal))
            ?? (lines.Select(l => Setting().Match(l)).FirstOrDefault(m => m.Success)?.Groups[1].Value ?? "Pasted text");
        return line.Length <= 60 ? line : line[..59].TrimEnd() + "…";
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?:#\s*)?(?:export\s+)?([A-Za-z_][A-Za-z0-9_.]*)\s*=\s*\S")]
    private static partial System.Text.RegularExpressions.Regex Setting();

    [System.Text.RegularExpressions.GeneratedRegex(@"://[^\s/@]*:[^\s/]*@")]
    private static partial System.Text.RegularExpressions.Regex Login();

    /// <summary>A fresh thread, empty, about <paramref name="branch"/>.</summary>
    public static GitThread New(string branch, DateTimeOffset now, string? parentId = null, string? task = null, string? title = null) =>
        new(Guid.NewGuid().ToString("N")[..12], title ?? "New thread", branch, now, now, GitThreadState.Done, null, [], parentId, task);
}

/// <summary>
/// Ask Claude's threads, one file a repo (git-threads\&lt;repo&gt;-&lt;hash&gt;.json), newest first. Kept in memory after the
/// first read; every change writes the repo's file again (a temp file then a move, so a crash leaves the old one).
/// </summary>
public sealed class GitThreadStore(string folder)
{
    /// <summary>The most threads kept a repo: past it, the oldest that aren't working go (an agent with its parent).</summary>
    public const int Keep = 80;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private readonly Dictionary<string, List<GitThread>> _repos = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public string Folder => folder;

    /// <summary>A repo's threads changed. Raised while they are held: only take note of it, on any thread.</summary>
    public event Action<string>? Changed;

    /// <summary>The repo's file: its folder name, and a hash of its path so two repos of one name don't share it.</summary>
    public string PathOf(string repo)
    {
        var full = repo.TrimEnd('\\', '/');
        var name = string.Concat(System.IO.Path.GetFileName(full).Select(c => char.IsLetterOrDigit(c) || c is '-' or '.' ? c : '_'));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full.ToLowerInvariant())))[..10];
        return System.IO.Path.Combine(folder, $"{name}-{hash}.json");
    }

    /// <summary>The repo's threads, newest change first.</summary>
    public IReadOnlyList<GitThread> All(string repo)
    {
        lock (_gate) return [.. Load(repo).OrderByDescending(t => t.Updated)];
    }

    /// <summary>
    /// The thread working on <paramref name="issueKey"/>, out of all <paramref name="repos"/>: the one changed last (an
    /// agent's never, it belongs to its thread). Null when no thread is about the issue.
    /// </summary>
    public (string Repo, GitThread Thread)? ForIssue(IEnumerable<string> repos, string issueKey)
    {
        (string Repo, GitThread Thread)? best = null;
        foreach (var repo in repos)
            foreach (var t in All(repo))
                if (!t.IsAgent && string.Equals(t.IssueKey, issueKey.Trim(), StringComparison.OrdinalIgnoreCase) && (best is null || t.Updated > best.Value.Thread.Updated))
                    best = (repo, t);
        return best;
    }

    public GitThread? Get(string repo, string id)
    {
        lock (_gate) return Load(repo).FirstOrDefault(t => t.Id == id);
    }

    /// <summary>Adds the thread, or replaces the one with its id; then saves the repo's file.</summary>
    public void Put(string repo, GitThread thread)
    {
        lock (_gate)
        {
            var list = Load(repo);
            var at = list.FindIndex(t => t.Id == thread.Id);
            if (at >= 0) list[at] = thread;
            else list.Add(thread);
            Trim(list);
            Save(repo, list);
        }
    }

    /// <summary>Changes the thread with this id (nothing when there's none) and saves; returns the new one.</summary>
    public GitThread? Change(string repo, string id, Func<GitThread, GitThread> change)
    {
        lock (_gate)
        {
            var list = Load(repo);
            var at = list.FindIndex(t => t.Id == id);
            if (at < 0) return null;
            list[at] = change(list[at]);
            Save(repo, list);
            return list[at];
        }
    }

    /// <summary>Deletes the thread and the agents it started.</summary>
    public void Delete(string repo, string id)
    {
        lock (_gate)
        {
            var list = Load(repo);
            if (list.RemoveAll(t => t.Id == id || t.ParentId == id) > 0) Save(repo, list);
        }
    }

    /// <summary>
    /// A linked project's threads are kept with its first repository's: those left with another of <paramref name="repos"/>
    /// (which was first before) move to <paramref name="home"/>, their agents with them. One that works stays until it's done.
    /// </summary>
    public IReadOnlyList<GitThread> Gather(string link, IEnumerable<string> repos, string home)
    {
        var moved = new List<GitThread>();
        lock (_gate)
        {
            var to = Load(home);
            foreach (var repo in repos.Where(r => !r.Equals(home, StringComparison.OrdinalIgnoreCase)))
            {
                var from = Load(repo);
                var go = from.Where(t => !t.IsAgent && t.Link == link && !t.IsWorking && !from.Any(c => c.ParentId == t.Id && c.IsWorking)).Select(t => t.Id).ToHashSet();
                if (go.Count == 0) continue;
                var its = from.Where(t => go.Contains(t.ParentId ?? t.Id)).ToList();
                to.AddRange(its.Where(t => to.All(x => x.Id != t.Id)));
                Trim(to);
                Save(home, to); // there first: a crash in between leaves them twice, not nowhere
                from.RemoveAll(its.Contains);
                Save(repo, from);
                moved.AddRange(its);
            }
        }
        return moved;
    }

    /// <summary>
    /// Threads left working when Crew closed: nothing runs them now, so they say they stopped. Run once when a repo's
    /// threads are first shown. Those Relay went on with (<see cref="GitThread.Job"/>) are given back, to pick up.
    /// </summary>
    public IReadOnlyList<GitThread> Interrupted(string repo)
    {
        var goOn = new List<GitThread>();
        lock (_gate)
        {
            var list = Load(repo);
            var any = false;
            for (var i = 0; i < list.Count; i++)
            {
                if (!list[i].IsWorking) continue;
                if (list[i].Job is not null && list[i].Turns is [.., { Role: ChatTurn.User }]) { goOn.Add(list[i]); continue; }
                list[i] = list[i] with { State = GitThreadState.Stopped, Status = "Stopped: Crew was closed", Job = null };
                any = true;
            }
            if (any) Save(repo, list);
        }
        return goOn;
    }

    private static void Trim(List<GitThread> list)
    {
        var tops = list.Where(t => !t.IsAgent).ToList();
        if (tops.Count <= Keep) return;
        foreach (var old in tops.Where(t => !t.IsWorking).OrderBy(t => t.Updated).Take(tops.Count - Keep).ToList())
            list.RemoveAll(t => t.Id == old.Id || t.ParentId == old.Id);
    }

    private List<GitThread> Load(string repo)
    {
        if (_repos.TryGetValue(repo, out var kept)) return kept;
        var list = new List<GitThread>();
        try
        {
            var path = PathOf(repo);
            if (File.Exists(path)) list = JsonSerializer.Deserialize<List<GitThread>>(File.ReadAllText(path), Json)?.Where(t => t is not null)
                .Select(t => t with { Title = TitleShown(t.Title) }).ToList() ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return _repos[repo] = list;
    }

    /// <summary>A title saved before settings and passwords were kept out of it.</summary>
    private static string TitleShown(string? title) => string.IsNullOrWhiteSpace(title) ? "New thread" : GitThread.TitleOf(title);

    private void Save(string repo, List<GitThread> list)
    {
        Changed?.Invoke(repo);
        try
        {
            Directory.CreateDirectory(folder);
            var path = PathOf(repo);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(list, Json));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
