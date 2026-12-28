using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Board;
using Crew.Core.Signals;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Polling;
using Crew.Core.Settings;
using Crew.Core.State;

namespace Crew.App.Services;

/// <summary>Owns Crew's services. One per process.</summary>
public sealed class AppHost : Crew.Core.Api.ICrewMcpHost
{
    /// <summary>Set by the app to its poll loop, so API refreshes toast like the tray's Refresh now.</summary>
    public Func<Task>? RefreshHook { get; set; }

    public event Action? SettingsReloaded;

    public async Task<PollResult?> RefreshAsync(CancellationToken ct)
    {
        if (RefreshHook is { } hook) await hook();
        else await PollAsync(ct);
        return Last;
    }

    public static AppHost Instance { get; } = new();

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly HttpClient _jeffHttp = new() { Timeout = Timeout.InfiniteTimeSpan }; // each Jeff call sets its own limit
    private IRelay _relay = new MissingKeyRelay();

    private static ISecretStore NewSecrets()
    {
#if CREW_TEST
        if (JointTest.Secrets() is { } keys) return keys;
#endif
        return new VaultSecretStore();
    }

    private AppHost()
    {
        SettingsStore = new SettingsStore(Paths.Settings);
        Settings = SettingsStore.Load();
        State = StateStore.OpenFile(Paths.Db);
        Secrets = NewSecrets();
        RelayTargets.Attempt = m => Log.Write("ai: " + m);
        AiLog.Current = new AiLog(System.IO.Path.Combine(Paths.LocalState, "ai-log"), keepDays: Settings.AiLogDays); // every AI call, for the AI log page
        ReloadSettings();
        MoveRuns();
        MoveCommandsBack();
        Decisions = new DecisionHub(this);
        AutoAssigner = new AutoAssigner(this);
        Issues.Changed += SaveJiraCopy;
        OpenIssues = new OpenIssues(() => Jira, () => Settings.ProjectKeys, TimeProvider.System);
        Issues.Changed += OpenIssues.Apply;
        Issues.Changed += p => { if (p.SetsAssignee) KeepRole(p.Key, AssignmentFields.Assignee, p.Assignee?.AccountId, p.Assignee?.DisplayName); };
    }

    /// <summary>
    /// Once: the commands Settings → Commands marked ▶ (before ▶ was each project's own) into the projects' settings
    /// (<see cref="Crew.Core.Projects.ProjectRuns.MoveRuns"/>), the marks out of Settings.
    /// </summary>
    private void MoveRuns()
    {
        try
        {
            if (!Settings.ProjectCommands.Any(c => c.Run)) return;
            var repos = Settings.GitRepos();
            var (moved, _) = Crew.Core.Projects.ProjectRuns.MoveRuns(Settings.ProjectCommands, repos, r => Runs.For(r).Project);
            foreach (var repo in moved) Runs.Save(repo);
            SaveProjectEdits(s => Crew.Core.Projects.ProjectRuns.MoveRuns(s.ProjectCommands, [], _ => new()));
            Log.Write($"settings: moved ▶ into {moved.Count} project(s)' settings");
        }
        catch (Exception ex) { Log.Error("settings: moving ▶ into the projects", ex); }
    }

    /// <summary>
    /// Once: commands kept in projects' own settings back into Settings → Projects → Commands
    /// (<see cref="Crew.Core.Projects.ProjectRuns.MoveCommandsBack"/>), Settings saved first, then the projects emptied.
    /// </summary>
    private void MoveCommandsBack()
    {
        try
        {
            var repos = Settings.ProjectPaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
            if (!repos.Any(r => Runs.For(r).Project.Commands.Count > 0)) return;
            var list = Settings.ProjectCommands.ToList();
            var changed = Crew.Core.Projects.ProjectRuns.MoveCommandsBack(list, repos, r => Runs.For(r).Project);
            var added = list.Count - Settings.ProjectCommands.Count;
            SaveProjectEdits(s => s.ProjectCommands = list.Select(c => c.In(c.Project)).ToList());
            var failed = changed.Count(r => !Runs.Save(r));
            Log.Write($"settings: moved {added} command(s) back into Settings from {changed.Count} project(s)" + (failed > 0 ? $"; {failed} project(s)' settings couldn't be written" : ""));
        }
        catch (Exception ex) { Log.Error("settings: moving the commands back into Settings", ex); }
    }

    /// <summary>The decision provider on the broadcast: decision rules and their log.</summary>
    public DecisionHub Decisions { get; }

    /// <summary>Jeff, Crew's decision model, called directly (set up when its API key is saved in Settings).</summary>
    public JeffClient Jeff { get; private set; } = new(new HttpClient(), null);

    /// <summary>The team's key-value store: the key and address typed in Settings, else the ones the team shares
    /// through Jira (<see cref="SyncKvKeyAsync"/>). Without a key it's not <see cref="Crew.Core.Kv.KvClient.Configured"/>
    /// and sends nothing.</summary>
    public Crew.Core.Kv.KvClient Kv { get; private set; } = null!;
    private readonly HttpClient _kvHttp = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly HttpClient _kvListen = new() { Timeout = Timeout.InfiniteTimeSpan };
    /// <summary>Asks Jira with no login: whether a project is public, before a key is shared there.</summary>
    private readonly HttpClient _jiraAnonymous = new() { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>The store's key and address in use (typed, else shared through Jira, else the built-in address).</summary>
    public (string? Key, string Url) KvInUse =>
        Crew.Core.Kv.KvKeyShare.InUse(Secrets.Get(SecretNames.Kv), Settings.KvUrl, Secrets.Get(SecretNames.KvShared), TeamsClock.DefaultKvUrl);

    /// <summary>A client for the store at <paramref name="url"/> with <paramref name="key"/>.</summary>
    public Crew.Core.Kv.KvClient KvClientFor(string? key, string url) =>
        new(_kvHttp, new Crew.Core.Kv.KvKey(key), url) { Listening = _kvListen };

    public void ReloadKv()
    {
        var (key, url) = KvInUse;
        Kv = KvClientFor(key, url);
    }

    /// <summary>Raised (on a background thread) when the store's key or address changed.</summary>
    public event Action? KvChanged;

    /// <summary>
    /// The store's key and address the team shares in your Jira projects (<see cref="Crew.Core.Kv.KvKeyShare"/>): kept
    /// when new, dropped when Jira says none of them shares one with you any more, left as they are when Jira couldn't
    /// be asked. A key typed in Settings is never touched. Never logs the key.
    /// </summary>
    public async Task SyncKvKeyAsync()
    {
        if (!IsConfigured) return;
        try
        {
            var read = await Crew.Core.Kv.KvKeyShare.ReadAsync(Jira, Settings.ProjectKeys, CancellationToken.None);
            if (read.Outcome is not (Crew.Core.Kv.KvShareOutcome.Ok or Crew.Core.Kv.KvShareOutcome.None))
            {
                Log.Write("kv: couldn't read the team's key from Jira: " + read.Detail);
                return;
            }
            if (!RememberShared(read)) return;
            Log.Write(read.Outcome == Crew.Core.Kv.KvShareOutcome.Ok
                ? $"kv: the team's key from Jira project {read.Project}"
                : "kv: no project shares a key with you any more: removed it");
        }
        catch (Exception ex) { Log.Write("kv: " + ex.Message); }
    }

    /// <summary>Keeps (Ok) or drops (None) the shared key and address; true when that changed them.</summary>
    private bool RememberShared(Crew.Core.Kv.KvShareResult r)
    {
        var was = Secrets.Get(SecretNames.KvShared);
        var now = r.Outcome == Crew.Core.Kv.KvShareOutcome.Ok ? Crew.Core.Kv.KvKeyShare.Remember(r.Key!, r.Url) : null;
        if (now == was) return false;
        if (now is null) Secrets.Remove(SecretNames.KvShared);
        else Secrets.Set(SecretNames.KvShared, now);
        ReloadKv();
        KvChanged?.Invoke();
        return true;
    }

    /// <summary>
    /// Shares <paramref name="key"/> (and <paramref name="url"/>, if any) with the team through your first Jira project;
    /// this Crew then uses it too.
    /// </summary>
    public async Task<Crew.Core.Kv.KvShareResult> ShareKvKeyAsync(string key, string? url)
    {
        if (Settings.ProjectKeys.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) is not { } project)
            return new(Crew.Core.Kv.KvShareOutcome.None);
        var result = await Crew.Core.Kv.KvKeyShare.ShareAsync(Jira, _jiraAnonymous, Settings.JiraBaseUrl, project, key, url, CancellationToken.None);
        Log.Write($"kv: share on {project}: {result.Outcome}");
        if (result.Outcome == Crew.Core.Kv.KvShareOutcome.Ok) RememberShared(result);
        return result;
    }

    /// <summary>A new key, shared with the team through Jira; the store's admin still has to register it
    /// (<see cref="Crew.Core.Kv.KvKeyShare.AdminCommand"/>) before the store takes it.</summary>
    public Task<Crew.Core.Kv.KvShareResult> CreateKvKeyAsync(string? url) => ShareKvKeyAsync(Crew.Core.Kv.KvKeyShare.NewKey(), url);

    /// <summary>Auto assign: the decision provider picks who should take an issue (every assignee picker's Auto).</summary>
    public AutoAssigner AutoAssigner { get; }

    public SettingsStore SettingsStore { get; }
    public CrewSettings Settings { get; private set; }
    public StateStore State { get; }
    public ISecretStore Secrets { get; }

    /// <summary>
    /// Run configurations and database connections, per repo (the Git tab's Run): LocalState\run-configs.json, the
    /// passwords in the credential locker.
    /// </summary>
    public Crew.Core.Runs.RunConfigStore Runs => _runs ??= new(System.IO.Path.Combine(Paths.LocalState, "run-configs.json"), Secrets);
    private Crew.Core.Runs.RunConfigStore? _runs;
    public IJiraClient Jira { get; private set; } = null!;
    public Poller Poller { get; private set; } = null!;
    public IRelay Relay => _relay;

    /// <summary>Agent tasks (widget building), or null while the Relay key isn't set.</summary>
    public IRelayTasks? RelayTasks => _relay as IRelayTasks;
    public BriefService Briefs { get; private set; } = null!;
    public ModelHealth Health { get; private set; } = null!;

    /// <summary>Raised when a model error notification is added or dismissed.</summary>
    public event Action? NotificationsChanged;

    public IReadOnlyList<StateStore.Notification> Notifications() => State.OpenNotifications();

    public void Dismiss(long id) { State.DismissNotification(id); NotificationsChanged?.Invoke(); }

    public void DismissAll() { State.DismissAllNotifications(); NotificationsChanged?.Invoke(); }

    /// <summary>Lets Crew use a locked or disabled model again.</summary>
    public void ReEnableModel(string modelId)
    {
        State.ClearModelState(modelId);
        NotificationsChanged?.Invoke();
    }
    public QuickIssueService QuickIssues { get; private set; } = null!;
    public CommentService Comments { get; private set; } = null!;
    public DescriptionService Descriptions { get; private set; } = null!;

    /// <summary>Saves the issue's description (Crew markup with [image: name] tokens).</summary>
    public Task SaveDescriptionAsync(string issueKey, string text, IReadOnlyCollection<string> attachments, IReadOnlyList<UploadFile> newImages, CancellationToken ct) =>
        Descriptions.SaveAsync(issueKey.ToUpperInvariant(), text, Settings.Team, attachments, newImages, ct);
    public AssignmentService Assignments { get; private set; } = null!;
    public InsightService Insights { get; private set; } = null!;

    /// <summary>Reads the lead's local repos (Settings → Git repositories) for branches and commits naming an issue.</summary>
    public Crew.Core.Git.GitService Git { get; } = new(new Crew.Core.Git.ProcessGitRunner());
    public Crew.Core.Git.GitDiffService Diff { get; } = new(new Crew.Core.Git.ProcessGitRunner());

    /// <summary>
    /// What each of the issue's branches changes (against the base it left), one entry per branch found in a
    /// repo. Off the UI thread. Branches that are gone or can't be compared are left out.
    /// </summary>
    public Task<IReadOnlyList<(Crew.Core.Git.DiffRange Range, IReadOnlyList<Crew.Core.Git.DiffFile> Files)>> DiffAsync(
        IEnumerable<Crew.Core.Git.GitBranch> branches, CancellationToken ct, string? baseBranch = null) => Task.Run(async () =>
    {
        var repos = Settings.GitRepos();
        var read = await Task.WhenAll(branches.Select(async b =>
        {
            (Crew.Core.Git.DiffRange, IReadOnlyList<Crew.Core.Git.DiffFile>)? none = null;
            var path = repos.FirstOrDefault(r => Path.GetFileName(r.TrimEnd('\\', '/')).Equals(b.Repo, StringComparison.OrdinalIgnoreCase));
            if (path is null) return none;
            try
            {
                if (await Diff.RangeAsync(path, b.Name, baseBranch is null ? Settings.BaseBranches : [baseBranch], ct) is not { } range) return none;
                return (range, await Diff.FilesAsync(range, ct));
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write($"diff: {b.Repo}/{b.Name}: {ex.Message}"); return none; }
        }));
        return (IReadOnlyList<(Crew.Core.Git.DiffRange, IReadOnlyList<Crew.Core.Git.DiffFile>)>)read.Where(r => r is not null).Select(r => r!.Value).ToList();
    }, ct);

    /// <summary>The issue, its history and transitions, plus what git says about it when repos are set.</summary>
    /// <param name="issueFirst">
    /// Called with the issue itself as soon as Jira returns it, before its history, moves and git facts (which load
    /// at the same time), so a page can show the description and comments without waiting for the slowest part.
    /// </param>
    /// <param name="issueFirst">Told the issue as soon as Jira gives it, before its history, moves and git.</param>
    /// <param name="gitFirst">Told the issue's git as soon as it's read, when Jira's history and moves are still coming
    /// (they can take seconds; git alone shouldn't wait on them).</param>
    public async Task<IssueContext> LoadIssueAsync(string issueKey, CancellationToken ct, Action<IssueDetail>? issueFirst = null,
        Action<Crew.Core.Git.GitFacts>? gitFirst = null)
    {
        var key = issueKey.Trim().ToUpperInvariant();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var took = new long[4]; // ms: the issue, its history, its moves, its git
        Task Timed(Task t, int part) => t.ContinueWith(_ => took[part] = watch.ElapsedMilliseconds, TaskScheduler.Default);
        var issue = Jira.GetIssueAsync(key, ct);
        var history = Jira.ChangelogAsync(key, ct);
        var transitions = Jira.TransitionsAsync(key, ct);
        var git = CodeFactsAsync(key, issue, ct); // local git (never waiting on the network, nor on the poll), else Jira's Development panel
        var timed = Task.WhenAll(Timed(issue, 0), Timed(history, 1), Timed(transitions, 2), Timed(git, 3));
        if (issueFirst is not null) issueFirst(await issue);
        if (gitFirst is not null)
        {
            var jira = Task.WhenAll(history, transitions);
            if (await Task.WhenAny(git, jira) == git && !jira.IsCompleted && git.IsCompletedSuccessfully && git.Result?.TryGetValue(key, out var first) == true)
                gitFirst(first);
        }
        await Task.WhenAll(issue, history, transitions, git);
        await timed;
        // Which part a slow issue waited on: Jira's history or moves, or git.
        if (watch.ElapsedMilliseconds > 2000)
            Log.Write($"timing: issue {key} read in {watch.ElapsedMilliseconds} ms (issue {took[0]}, history {took[1]}, moves {took[2]}, git {took[3]})");
        var ctx = new IssueContext(issue.Result, history.Result, transitions.Result);
        RememberMoves(key, issue.Result.Status, transitions.Result);
        if (git.Result is { } facts && facts.TryGetValue(key, out var g)) ctx = ctx with { Git = g };
        lock (_issueCache)
        {
            _issueCache[key] = (ctx, DateTimeOffset.UtcNow);
            if (_issueCache.Count > IssueCacheMax)
                foreach (var old in _issueCache.OrderBy(e => e.Value.At).Take(_issueCache.Count - IssueCacheMax).Select(e => e.Key).ToList())
                    _issueCache.Remove(old);
        }
        return ctx;
    }

    // The moves Jira allows, remembered per issue+status and per project+status (issues of a project share a
    // workflow), so the board's move picker opens at once instead of waiting on Jira each time.
    private readonly Dictionary<string, IReadOnlyList<Crew.Core.Jira.Transition>> _moveCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _moveWarming = new(StringComparer.OrdinalIgnoreCase);

    private static string ProjectOf(string key) => key.Split('-')[0];

    private void RememberMoves(string key, string status, IReadOnlyList<Crew.Core.Jira.Transition> moves)
    {
        lock (_moveCache)
        {
            _moveCache[key + "|" + status] = moves;
            _moveCache[ProjectOf(key) + "|" + status] = moves;
        }
    }

    /// <summary>The moves last seen for this issue in this status, else for another issue of its project in it.</summary>
    public IReadOnlyList<Crew.Core.Jira.Transition>? KnownMoves(string key, string status)
    {
        lock (_moveCache)
            return _moveCache.TryGetValue(key + "|" + status, out var m) ? m
                : _moveCache.TryGetValue(ProjectOf(key) + "|" + status, out var p) ? p : null;
    }

    /// <summary>Asks Jira for the issue's moves now (and remembers them).</summary>
    public async Task<IReadOnlyList<Crew.Core.Jira.Transition>> MovesAsync(string key, string status, CancellationToken ct)
    {
        var moves = await Jira.TransitionsAsync(key, ct);
        RememberMoves(key, status, moves);
        return moves;
    }

    /// <summary>Reads the moves for a project+status in the background once, so the first pick is quick too.</summary>
    public void WarmMoves(string key, string status)
    {
        var slot = ProjectOf(key) + "|" + status;
        lock (_moveCache)
            if (_moveCache.ContainsKey(slot) || !_moveWarming.Add(slot)) return;
        _ = Task.Run(async () =>
        {
            try { await MovesAsync(key, status, CancellationToken.None); }
            catch { lock (_moveCache) _moveWarming.Remove(slot); } // try again next time
        });
    }

    private readonly Dictionary<string, (IssueContext Ctx, DateTimeOffset At)> _issueCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// How long a loaded issue is shown again at once. It's only a first paint: a fresh copy always loads behind
    /// it and replaces it if anything changed, so a long time costs nothing in accuracy.
    /// </summary>
    public static readonly TimeSpan IssueCacheFor = TimeSpan.FromHours(3);

    /// <summary>The most issues remembered (the least recently loaded go first).</summary>
    private const int IssueCacheMax = 200;

    /// <summary>The issue as last loaded, if that was less than <see cref="IssueCacheFor"/> ago.</summary>
    public IssueContext? CachedIssue(string issueKey)
    {
        lock (_issueCache)
            return _issueCache.TryGetValue(issueKey.Trim(), out var c) && DateTimeOffset.UtcNow - c.At < IssueCacheFor ? c.Ctx : null;
    }

    /// <summary>
    /// Each issue's last git facts (from opening it, or from the board's poll, which reads them for every board
    /// issue): shown at once when the issue opens, while the fresh ones load.
    /// </summary>
    private readonly Dictionary<string, Crew.Core.Git.GitFacts> _knownGit = new(StringComparer.OrdinalIgnoreCase);

    public Crew.Core.Git.GitFacts? KnownGit(string issueKey)
    {
        lock (_knownGit) return _knownGit.TryGetValue(issueKey.Trim(), out var g) ? g : null;
    }

    /// <summary>
    /// What the code says about one issue, from one place: the local repos first; when they have nothing on it (none set
    /// up, git missing, no branch or commit naming it here), Jira's Development panel (its GitHub, Bitbucket or GitLab
    /// link). Jira is asked as soon as the issue itself is read, never behind its history, and only when the issue's
    /// Development field says there is something (or isn't known yet).
    /// </summary>
    private async Task<IReadOnlyDictionary<string, Crew.Core.Git.GitFacts>?> CodeFactsAsync(string key, Task<IssueDetail> issue, CancellationToken ct)
    {
        var local = await GitFactsAsync([key], ct, fetch: false, urgent: true);
        if (local?.GetValueOrDefault(key) is { Any: true }) return local;
        IssueDetail read;
        try { read = await issue; }
        catch { return local; } // the issue's own read reports it
        if (read.Id is not { } id || read.Dev is { Any: false }) return local;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var info = await Jira.DevInfoAsync(id, read.Dev, ct);
            Log.Write($"timing: jira development info for {key} in {watch.ElapsedMilliseconds} ms ({info?.PullRequests.Count ?? 0} pull requests, {info?.Branches.Count ?? 0} branches, {info?.Commits.Count ?? 0} commits)");
            if (info is not { Any: true }) return local;
            var facts = Crew.Core.Jira.DevStatus.Facts(key, info);
            lock (_knownGit) _knownGit[key] = facts;
            return new Dictionary<string, Crew.Core.Git.GitFacts>(StringComparer.OrdinalIgnoreCase) { [key] = facts };
        }
        catch (Exception ex) when (ex is JiraException or HttpRequestException or JsonException)
        {
            Log.Write($"jira development info for {key}: {ex.Message}");
            return local;
        }
    }

    /// <summary>Finds Jira's Development field once (in the background), so each issue read says what Jira's GitHub link knows.</summary>
    private void FindDevField()
    {
        if (string.IsNullOrWhiteSpace(Settings.JiraBaseUrl)) return;
        var jira = Jira;
        _ = Task.Run(async () =>
        {
            try { await jira.FindDevFieldAsync(CancellationToken.None); }
            catch (Exception ex) { Log.Write("jira: development field: " + ex.Message); }
        });
    }

    /// <summary>Git facts per issue key, or null when no repos are set. Fetches first (at most every 15 minutes).</summary>
    /// <param name="fetch">Wait for the fetch; otherwise use what is local and fetch in the background for next time.</param>
    /// <param name="urgent">An issue tab is waiting: read in the urgent lane, not behind the board's poll.</param>
    public async Task<IReadOnlyDictionary<string, Crew.Core.Git.GitFacts>?> GitFactsAsync(IEnumerable<string> issueKeys, CancellationToken ct, bool fetch = true,
        bool urgent = false)
    {
        var keys = issueKeys.Select(k => k.Trim().ToUpperInvariant()).Distinct().ToList();
        if (keys.Count != 1 || fetch) return await ReadGitFactsAsync(keys, ct, fetch, urgent);
        // One issue, already being read (a page and its side panel, a pinned tab, a reload after an action, all within
        // seconds): share that read instead of starting another few dozen git processes. Shared, so it ignores any one
        // caller's cancel; each caller still stops waiting on its own.
        var read = _gitReads.GetOrAdd(keys[0], key =>
        {
            var task = ReadGitFactsAsync([key], CancellationToken.None, fetch: false, urgent);
            _ = task.ContinueWith(_ => _gitReads.TryRemove(new KeyValuePair<string, Task<IReadOnlyDictionary<string, Crew.Core.Git.GitFacts>?>>(key, task)),
                TaskScheduler.Default);
            return task;
        });
        try { return await read.WaitAsync(ct); }
        finally
        {
            // A read that finished before it was stored (no repos: at once) mustn't stay and answer later calls.
            if (read.IsCompleted) _gitReads.TryRemove(new KeyValuePair<string, Task<IReadOnlyDictionary<string, Crew.Core.Git.GitFacts>?>>(keys[0], read));
        }
    }

    /// <summary>Single-issue git reads in progress, by issue key.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task<IReadOnlyDictionary<string, Crew.Core.Git.GitFacts>?>> _gitReads =
        new(StringComparer.OrdinalIgnoreCase);

    private async Task<IReadOnlyDictionary<string, Crew.Core.Git.GitFacts>?> ReadGitFactsAsync(IReadOnlyList<string> keys, CancellationToken ct, bool fetch, bool urgent)
    {
        var repos = Settings.GitRepos();
        if (repos.Count == 0) return null;
        return await Task.Run(async () =>
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            if (fetch) await Git.FetchAsync(repos, DateTimeOffset.UtcNow, ct);
            else _ = Git.FetchAsync(repos, DateTimeOffset.UtcNow, CancellationToken.None);
            // Every issue at once (GitService caps how many git commands run together).
            var all = await Task.WhenAll(keys.Select(key => Git.FactsAsync(repos, key, ct, Settings.BaseBranches, urgent)));
            var result = new Dictionary<string, Crew.Core.Git.GitFacts>(StringComparer.OrdinalIgnoreCase);
            foreach (var facts in all)
            {
                foreach (var e in facts.Errors) Log.Write("git: " + e);
                result[facts.IssueKey] = facts;
                // Not over what Jira said when the local repos have nothing: an issue opening shows that at once.
                lock (_knownGit)
                    if (facts.Any || !(_knownGit.TryGetValue(facts.IssueKey, out var known) && known.FromJira)) _knownGit[facts.IssueKey] = facts;
            }
            Log.Write($"timing: git facts for {result.Count} issue(s) in {watch.ElapsedMilliseconds} ms");
            return (IReadOnlyDictionary<string, Crew.Core.Git.GitFacts>)result;
        }, ct);
    }

    /// <summary>
    /// AI summary and actions for the issue. Reuses the saved answer when nothing about the issue changed
    /// (same fingerprint), unless <paramref name="force"/>.
    /// </summary>
    public async Task<IssueInsight> AnalyzeIssueAsync(IssueContext ctx, CancellationToken ct, bool force = false)
    {
        var now = DateTimeOffset.UtcNow;
        var cacheKey = "insight:" + ctx.Issue.Key;
        var fingerprint = Fingerprint.Issue(ctx, Settings, now);
        if (!force && State.GetCached(cacheKey, fingerprint) is { } hit)
        {
            try
            {
                if (JsonSerializer.Deserialize<IssueInsight>(hit.Json, BriefService.Json) is { } saved)
                    return InsightService.WithReviewRule(saved with { Cached = true, At = hit.At }, ctx); // git may have moved since
            }
            catch (JsonException) { /* fall through and ask again */ }
        }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var fresh = await Task.Run(() => Insights.AnalyzeAsync(ctx, Settings, now, ct), ct) with { At = now };
        Log.Write($"timing: AI insight {ctx.Issue.Key} in {watch.Elapsed.TotalSeconds:0.0} s by {fresh.DraftedBy ?? "none"}{(fresh.Unavailable is { } u ? " · " + u : "")}");
        if (fresh.Unavailable is null) State.SetCached(cacheKey, fingerprint, JsonSerializer.Serialize(fresh, BriefService.Json), now);
        return InsightService.WithReviewRule(fresh, ctx); // merged into dev: Move to In Review first, AI or not
    }

    /// <summary>"More detail" for an issue; cached like the short summary (same fingerprint), unless forced.</summary>
    public async Task<ExtendedInsight> ExplainIssueAsync(IssueContext ctx, CancellationToken ct, bool force = false)
    {
        var now = DateTimeOffset.UtcNow;
        var cacheKey = "insight-long:" + ctx.Issue.Key;
        var fingerprint = Fingerprint.Issue(ctx, Settings, now);
        if (!force && State.GetCached(cacheKey, fingerprint) is { } hit)
        {
            try
            {
                if (JsonSerializer.Deserialize<ExtendedInsight>(hit.Json, BriefService.Json) is { } saved)
                    return saved with { Cached = true, At = hit.At };
            }
            catch (JsonException) { }
        }
        var fresh = await Task.Run(() => Insights.ExplainAsync(ctx, Settings, now, ct), ct) with { At = now };
        if (fresh.Unavailable is null) State.SetCached(cacheKey, fingerprint, JsonSerializer.Serialize(fresh, BriefService.Json), now);
        return fresh;
    }

    public void OpenIssue(string issueKey) => App.RunOnUi(() => App.OpenIssue(issueKey));

    // Crew's agent tools (CrewMcp): what only the app can do.
    private static readonly Crew.Core.Git.PullRequests Prs = new(new Crew.Core.Git.ProcessGitRunner("gh"));

    private static string Folder(string path) => Path.GetFileName(path.TrimEnd('\\', '/'));

    /// <summary>A project's folder from its path or its folder name, or null.</summary>
    private string? RepoPath(string repo) => Settings.GitRepos().FirstOrDefault(r =>
        string.Equals(r.TrimEnd('\\', '/'), repo.Trim().TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
        || string.Equals(Folder(r), repo.Trim(), StringComparison.OrdinalIgnoreCase));

    private string NoProject(string repo) => $"No project {repo}. Projects: {string.Join(", ", Settings.GitRepos().Select(Folder))}.";

    public async Task<string?> OpenDiffAsync(string issueKey, string? terminal, CancellationToken ct)
    {
        var repos = Settings.GitRepos();
        if (repos.Count == 0) return "No projects are set in Crew (Settings → Projects).";
        var facts = await Task.Run(() => Git.FactsAsync(repos, issueKey, ct, Settings.BaseBranches, urgent: true), ct);
        if (facts.Branches.Count == 0) return $"{issueKey} has no branches in the projects Crew knows.";
        App.RunOnUi(() => { if (terminal is null) App.OpenDiffInPanel(issueKey, facts.Branches); else App.OpenDiff(issueKey, facts.Branches, terminal); });
        return null;
    }

    /// <summary>One pull request of a project folder, from GitHub (a Diff tab reopened at start); null when there's none.</summary>
    public Task<Crew.Core.Git.PrDetails?> PullRequestAsync(string repoPath, int number, CancellationToken ct) =>
        Task.Run(() => Prs.DetailsAsync(repoPath, number, ct), ct);

    public async Task<string?> OpenPrDiffAsync(string repo, int number, string? terminal, CancellationToken ct)
    {
        if (RepoPath(repo) is not { } path) return NoProject(repo);
        if (await Task.Run(() => Prs.DetailsAsync(path, number, ct), ct) is not { } pr) return $"{Folder(path)} has no pull request #{number}.";
        App.RunOnUi(() => { if (terminal is null) App.OpenPrInPanel(pr.Repo, pr.Pr.Number); else App.OpenPrDiff(pr, terminal); });
        return null;
    }

    public async Task<string?> OpenCompareAsync(string repo, string branch, string? baseBranch, string? terminal, CancellationToken ct)
    {
        if (RepoPath(repo) is not { } path) return NoProject(repo);
        var range = await Task.Run(() => Diff.RangeAsync(path, branch, baseBranch is null ? Settings.BaseBranches : [baseBranch], ct), ct);
        if (range is null) return baseBranch is null ? $"{Folder(path)} has no branch {branch}." : $"{Folder(path)} has no branch {branch}, or no {baseBranch} to compare it with.";
        App.RunOnUi(() => { if (terminal is null) App.OpenCompareInPanel(Folder(path), branch, range.BaseName); else App.OpenCompare(Folder(path), branch, range.BaseName, terminal); });
        return null;
    }

    public Task<Crew.Core.Api.CrewTab> CurrentTabAsync(CancellationToken ct) => App.CurrentTabAsync(ct);

    public IReadOnlyList<Crew.Core.Terminal.TerminalInfo> Terminals()
    {
        var projects = Settings.ProjectPaths.ToList();
        return Services.Terminals.All.Select(t => new Crew.Core.Terminal.TerminalInfo(t.Id, t.Title, t.Running, t.ExitCode,
            Crew.Core.Terminal.TerminalOutput.ProjectOf(t.Folder, projects))).ToList();
    }

    public string? TerminalTail(string id, int chars) => Services.Terminals.Find(id)?.Tail(chars);

    public async Task<(string? Where, Crew.Core.Sql.SqlSchemaInfo? Schema, string? Error)> DatabaseAsync(string project, string? file, CancellationToken ct)
    {
        if (RepoPath(project) is not { } path) return (null, null, NoProject(project));
        // The run configurations belong to the UI thread; the database itself is read on another.
        var found = new TaskCompletionSource<(string? Where, Task<Crew.Core.Sql.SqlSchemaInfo?> Read)>(TaskCreationOptions.RunContinuationsAsynchronously);
        App.RunOnUi(() =>
        {
            try
            {
                var rel = (file ?? "").Trim().Replace('\\', '/');
                found.TrySetResult((Views.GitPage.DatabaseOf(Runs, path, rel), Views.GitPage.SchemaOf(Runs, path, rel)));
            }
            catch (Exception ex) { found.TrySetException(ex); }
        });
        var (where, read) = await found.Task.WaitAsync(ct);
        if (where is null) return (null, null, $"{Folder(path)} has no SQL run configuration in Crew: the developer sets one on a .sql file in the Git tab.");
        return await read.WaitAsync(ct) is { } schema ? (where, schema, null) : (where, null, where + "\nCrew couldn't read its tables: is the database running?");
    }

    public Task<Crew.Core.Browser.BrowserReply> BrowserAsync(Crew.Core.Browser.BrowserCall call, CancellationToken ct) => App.BrowserAsync(call, ct);

    public bool OpenTab(string name)
    {
        var page = name.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
        if (page is not ("inbox" or "pull_requests" or "git" or "reports" or "settings" or "browser")) return false;
        App.RunOnUi(() => App.OpenPage(page));
        return true;
    }

    public async Task<object> PullRequestsAsync(string? repo, string state, CancellationToken ct)
    {
        IReadOnlyList<string> repos = string.IsNullOrWhiteSpace(repo) ? Settings.GitRepos()
            : RepoPath(repo) is { } one ? [one] : throw new InvalidOperationException(NoProject(repo));
        var filter = new Crew.Core.Git.PrFilter(State: string.IsNullOrWhiteSpace(state) ? "open" : state.Trim().ToLowerInvariant());
        var each = await Task.WhenAll(repos.Select(async r =>
        {
            try { return (r, Prs: await Prs.ListAsync(r, filter, ct), Error: (string?)null); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return (r, Prs: (IReadOnlyList<Crew.Core.Git.PrDetails>)[], Error: ex.Message); }
        }));
        return each.Select(e => new
        {
            project = Folder(e.r),
            error = e.Error,
            pullRequests = e.Prs.Select(p => new
            {
                number = p.Pr.Number, title = p.Pr.Title, head = p.Pr.Head, @base = p.Pr.Base, url = p.Pr.Url, author = p.Pr.Author,
                draft = p.Pr.Draft, state = p.State, issue = Crew.Core.Git.PullRequests.IssueKeyOf(p.Pr), reviewDecision = p.ReviewDecision,
                mergeable = p.Mergeable, reviewers = p.Reviewers.Select(v => new { v.Login, state = v.State.ToString() }), p.UpdatedAt,
            }),
        }).ToList();
    }

    public IReadOnlyList<Crew.Core.Handlers.FileHandler> InstalledHandlers => FileHandlerHost.Installed;

    public async Task<string> MergePrAsync(string repo, int number, string method, CancellationToken ct)
    {
        method = method.Trim().ToLowerInvariant();
        if (Crew.Core.Git.PullRequests.Methods.All(m => m.Id != method)) return "method must be merge, squash or rebase.";
        if (RepoPath(repo) is not { } path) return NoProject(repo);
        if (await Task.Run(() => Prs.DetailsAsync(path, number, ct), ct) is not { } pr) return $"{Folder(path)} has no pull request #{number}.";
        return await Views.MergeDialog.MergeForAgentAsync(pr, method);
    }

    public async Task<object> ProjectRunAsync(Crew.Core.Projects.ProjectRunCall call, CancellationToken ct)
    {
        var action = call.Action.Trim().ToLowerInvariant();
        if (action is not ("get" or "set")) return "action must be get or set.";
        var projects = Settings.ProjectPaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        var want = call.Repo.Trim().TrimEnd('\\', '/');
        var repo = projects.FirstOrDefault(p => string.Equals(p.Trim().TrimEnd('\\', '/'), want, StringComparison.OrdinalIgnoreCase))
            ?? projects.FirstOrDefault(p => string.Equals(Folder(p), want, StringComparison.OrdinalIgnoreCase));
        if (repo is null) return $"No project {call.Repo}. Projects: {string.Join(", ", projects.Select(Folder))}.";

        // The store is the UI's: read and write it there; what the project's files offer is read off it.
        var ui = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnUi(Func<object> f) => App.RunOnUi(() => { try { ui.TrySetResult(f()); } catch (Exception ex) { ui.TrySetException(ex); } });
        var before = new TaskCompletionSource<Crew.Core.Projects.ProjectSettings>(TaskCreationOptions.RunContinuationsAsynchronously);
        App.RunOnUi(() => before.TrySetResult(Runs.For(repo).Project.Copy()));
        var settings = await before.Task.WaitAsync(ct);
        var found = await Task.Run(() =>
        {
            static string? Read(string f) { try { return File.Exists(f) ? File.ReadAllText(f) : null; } catch (IOException) { return null; } }
            var info = Crew.Core.Projects.ProjectDetector.Detect(repo);
            var manager = Crew.Core.Projects.ProjectRuns.Manager(repo, settings, File.Exists, Read(Path.Combine(repo, "package.json")));
            var run = Crew.Core.Projects.ProjectRuns.GuessRun(repo, info, Read, manager,
                info.Is(Crew.Core.Projects.ProjectKinds.DotNet) ? Crew.Core.Projects.ProjectRuns.DotNetProjects(repo) : null);
            return new Crew.Core.Projects.ProjectRunCall.Found(run, Crew.Core.Projects.ProjectRuns.GuessTest(repo, info, Read, manager));
        }, ct);
        OnUi(() =>
        {
            var s = Runs.For(repo).Project;
            if (action == "set")
            {
                if (Crew.Core.Projects.ProjectRunCall.Apply(s, call, CommandRunner.Programs.Select(p => p.Id).ToList()) is { } error) return error;
                if (!Runs.Save(repo)) return $"{Folder(repo)}'s settings couldn't be written.";
                Log.Write($"project_run: an agent set {Folder(repo)}'s run settings");
            }
            return Crew.Core.Projects.ProjectRunCall.Describe(repo, s, found);
        });
        return await ui.Task.WaitAsync(ct);
    }

    public async Task<(IssueContext Context, IssueInsight Insight)> InsightAsync(string issueKey, CancellationToken ct, bool force = false)
    {
        var ctx = await LoadIssueAsync(issueKey, ct);
        return (ctx, await AnalyzeIssueAsync(ctx, ct, force));
    }

    public Task<Transition> TransitionAsync(string issueKey, string transitionOrStatus, CancellationToken ct) =>
        TransitionAsync(issueKey, transitionOrStatus, ct, null);

    /// <param name="known">The moves the caller already read from Jira (a picker's list): saves asking Jira again.</param>
    public async Task<Transition> TransitionAsync(string issueKey, string transitionOrStatus, CancellationToken ct, IReadOnlyList<Transition>? known)
    {
        var key = issueKey.ToUpperInvariant();
        var t = known is not null ? InsightService.FindTransition(transitionOrStatus, known) : null;
        var moved = false;
        if (t is not null)
        {
            try { await Jira.TransitionAsync(key, t.Id, ct); moved = true; }
            catch (JiraException) { /* the list was out of date (the issue moved since): ask Jira below */ }
        }
        if (!moved || t is null)
        {
            var available = await Jira.TransitionsAsync(key, ct);
            t = InsightService.FindTransition(transitionOrStatus, available)
                ?? throw new JiraException(400, $"{key} can't move to \"{transitionOrStatus}\" from its current status. It can move to: {string.Join(", ", available.Select(x => x.ToStatus).Distinct())}.");
            await Jira.TransitionAsync(key, t.Id, ct);
        }
        State.RecordAction(key, "moved", t.ToStatus, Settings.IssueUrl(key), DateTimeOffset.UtcNow);
        ActionTaken?.Invoke();
        Changed(key, t.ToStatus, $"moved to {t.ToStatus}");
        Edited(new IssuePatch(key) { Status = t.ToStatus, StatusCategory = t.ToCategory, StatusChanged = DateTimeOffset.UtcNow });
        return t;
    }

    public async Task UnassignAsync(string issueKey, CancellationToken ct)
    {
        var key = issueKey.ToUpperInvariant();
        await Jira.AssignAsync(key, null, ct);
        State.RecordAction(key, "unassigned", "", Settings.IssueUrl(key), DateTimeOffset.UtcNow);
        ActionTaken?.Invoke();
        Changed(key, what: "unassigned");
        Edited(IssuePatch.Assigned(key, null));
    }

    private (DateTimeOffset At, IReadOnlyList<Crew.Core.Board.TeamCount> Rows)? _counts;

    /// <summary>Per-person counts for widget mode (one Jira search, reused for a minute).</summary>
    public async Task<IReadOnlyList<Crew.Core.Board.TeamCount>> TeamCountsAsync(CancellationToken ct)
    {
        if (_counts is { } c && DateTimeOffset.UtcNow - c.At < TimeSpan.FromMinutes(1)) return c.Rows;
        if (Settings.Team.Count == 0) return [];
        var issues = await Jira.SearchAsync(Jql.TeamWork(Settings.ProjectKeys, Settings.Team.Select(m => m.AccountId), Crew.Core.Board.TeamCounts.DoneDays), ct);
        var rows = Crew.Core.Board.TeamCounts.Build(issues, Settings, DateTimeOffset.UtcNow);
        _counts = (DateTimeOffset.UtcNow, rows);
        return rows;
    }

    private (DateTimeOffset At, IReadOnlyList<JiraIssue> Issues, IReadOnlyList<JiraIssue>? Of)? _unassigned;

    private IReadOnlyList<JiraStatus>? _statuses;
    private string? _statusesFor;

    /// <summary>The statuses the projects' workflows use, in workflow order (read once per set of projects, again after Home's refresh).</summary>
    public async Task<IReadOnlyList<JiraStatus>> StatusesAsync(CancellationToken ct)
    {
        var projects = string.Join(",", Settings.ProjectKeys);
        if (_statuses is not null && _statusesFor == projects) return _statuses;
        var all = new List<JiraStatus>();
        foreach (var p in Settings.ProjectKeys) all.AddRange(await Jira.StatusesAsync(p, ct));
        _statuses = Crew.Core.Board.BoardFilter.Ordered(all);
        _statusesFor = projects;
        return _statuses;
    }

    /// <summary>Unassigned To Do issues, shared by every picker for 2 minutes, or until an assignment or a change in <see cref="OpenIssues"/>.</summary>
    public async Task<IReadOnlyList<JiraIssue>> UnassignedAsync(CancellationToken ct)
    {
        var open = OpenIssues.Kept;
        if (_unassigned is { } u && ReferenceEquals(u.Of, open) && DateTimeOffset.UtcNow - u.At < TimeSpan.FromMinutes(2)) return u.Issues;
        var list = await Assignments.CandidatesAsync(Settings, ct);
        _unassigned = (DateTimeOffset.UtcNow, list, open);
        return list;
    }

    // The local API assigns and creates without a tier or date.
    Task Crew.Core.Api.ICrewApiHost.AssignAsync(string issueKey, TeamMember member, CancellationToken ct) => AssignAsync(issueKey, member, ct);
    Task<CreatedIssue> Crew.Core.Api.ICrewApiHost.CreateIssueAsync(IssueDraft draft, CancellationToken ct) => CreateIssueAsync(draft, ct);

    /// <summary>Watches the issue in Jira as the user, or stops watching it.</summary>
    public async Task WatchAsync(string issueKey, bool on, CancellationToken ct)
    {
        var jira = Jira;
        await jira.WatchAsync(issueKey, (await jira.MyselfAsync(ct)).AccountId, on, ct);
    }

    public async Task AssignAsync(string issueKey, TeamMember member, CancellationToken ct, Crew.Core.Issues.TaskPlan? plan = null)
    {
        await Assignments.AssignAsync(issueKey, member, ct, plan);
        _unassigned = null;
        var key = issueKey.ToUpperInvariant();
        var now = DateTimeOffset.UtcNow;
        State.RecordAction(Crew.Core.State.ActionTaken.TargetOf(null, member.DisplayName), "assigned", key, Settings.IssueUrl(key), now);
        State.RecordAction(key, "assigned", member.DisplayName, Settings.IssueUrl(key), now);
        ActionTaken?.Invoke();
        Changed(key, what: $"assigned to {PeopleNames.Of(member)}");
        Edited(IssuePatch.Assigned(key, new JiraUser(member.AccountId, member.DisplayName)));
    }

    private IReadOnlyList<string>? _priorities;

    /// <summary>The site's priorities (read once, again after Home's refresh).</summary>
    public async Task<IReadOnlyList<string>> PrioritiesAsync(CancellationToken ct) =>
        _priorities ??= await Jira.PrioritiesAsync(ct);

    /// <summary>Changes an issue's priority (urgency).</summary>
    public async Task SetPriorityAsync(string issueKey, string priority, CancellationToken ct)
    {
        await Jira.UpdateFieldsAsync(issueKey, new Dictionary<string, object?> { ["priority"] = new { name = priority } }, ct);
        var key = issueKey.ToUpperInvariant();
        State.RecordAction(key, "priority", priority, Settings.IssueUrl(key), DateTimeOffset.UtcNow);
        Changed(issueKey, what: $"priority set to {priority}");
        Edited(new IssuePatch(key) { Priority = priority });
    }

    /// <summary>Changes an issue's type (Task, Bug, Epic…). Jira refuses one whose workflow lacks the issue's status.</summary>
    public async Task SetTypeAsync(string issueKey, string type, CancellationToken ct)
    {
        await Jira.UpdateFieldsAsync(issueKey, new Dictionary<string, object?> { ["issuetype"] = new { name = type } }, ct);
        var key = issueKey.ToUpperInvariant();
        State.RecordAction(key, "type", type, Settings.IssueUrl(key), DateTimeOffset.UtcNow);
        Changed(issueKey, what: $"type set to {type}");
        Edited(new IssuePatch(key) { Type = type });
    }

    /// <summary>Sets an issue's due date (Jira's Due date), or clears it with null.</summary>
    public async Task SetDueAsync(string issueKey, DateOnly? due, CancellationToken ct)
    {
        await Jira.UpdateFieldsAsync(issueKey, new Dictionary<string, object?>
        {
            [Crew.Core.Issues.TaskPlan.DueField] = due?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        }, ct);
        var key = issueKey.ToUpperInvariant();
        Changed(issueKey, what: due is { } d ? $"due {Deadline.Long(d)}" : "due date cleared");
        Edited(IssuePatch.DueOn(key, due));
    }

    private IReadOnlyDictionary<string, string>? _roleNames;

    /// <summary>The people fields' names by id ("QA"), once <see cref="MyDeadlinesAsync"/> has read them.</summary>
    public IReadOnlyDictionary<string, string> RoleNames => _roleNames ?? new Dictionary<string, string>();

    /// <summary>
    /// Home's Your deadlines: the projects' open tasks the user holds a role on (assignee, reporter, QA, Lead…), nearest
    /// due date first. One search; the people fields' names come from the first project's create screen, read once.
    /// </summary>
    public async Task<IReadOnlyList<MyDeadline>> MyDeadlinesAsync(CancellationToken ct)
    {
        if (Settings.MyAccountId is not { } me || Settings.ProjectKeys.Count == 0) return [];
        var issues = await Jira.SearchAsync(MyDeadlines.Jql(Settings.ProjectKeys, Jira.PeopleFields), ct, 200);
        if (_roleNames is null)
        {
            try
            {
                var fields = await Jira.AssignmentFieldsAsync(Settings.ProjectKeys[0], "Task", ct);
                _roleNames = fields.GroupBy(f => f.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Name, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) { Log.Write("deadlines: couldn't read the role names: " + ex.Message); _roleNames = new Dictionary<string, string>(); }
        }
        var settings = Settings;
        return MyDeadlines.Of(issues, me, _roleNames, settings.InDonePhase);
    }

    /// <summary>The AI's title, description and estimate for a New issue note (its @tokens already taken out).</summary>
    public Task<DraftedText> DraftTextAsync(string note, string type, CancellationToken ct) =>
        QuickIssues.DraftTextAsync(note, type, Settings, ct);

    /// <summary>An @claude note's draft: the text, plus the projects and branches the AI picked (or why not).</summary>
    public Task<(DraftedText Text, Crew.Core.Issues.ClaudePicks? Picks, string? Error)> WatcherDraftAsync(string note, string type, CancellationToken ct) =>
        QuickIssues.WatcherDraftAsync(note, type, Settings, ct);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<string>> _types = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The first project's issue types that aren't subtasks (Task, Bug, Story, Epic…); read once, again after Home's refresh.</summary>
    public async Task<IReadOnlyList<string>> IssueTypeNamesAsync(CancellationToken ct)
    {
        var project = Settings.ProjectKeys.FirstOrDefault();
        return project is null ? ["Task", "Bug"] : await IssueTypeNamesAsync(project, ct);
    }

    /// <summary>The types an issue of this project can have, subtasks left out. Read once per project, again after Home's refresh.</summary>
    public async Task<IReadOnlyList<string>> IssueTypeNamesAsync(string project, CancellationToken ct)
    {
        if (_types.TryGetValue(project, out var kept)) return kept;
        var types = await Jira.IssueTypesAsync(project, ct);
        return _types[project] = types.Where(t => !t.Subtask).Select(t => t.Name).ToList();
    }

    private IReadOnlyList<string>? _boardTypes;

    /// <summary>Every issue type of the projects, subtasks too, once each: what the board or a view can filter on. Read once, again after Home's refresh.</summary>
    public async Task<IReadOnlyList<string>> BoardTypesAsync(CancellationToken ct)
    {
        if (_boardTypes is { } kept) return kept;
        var all = new List<string>();
        foreach (var project in Settings.ProjectKeys.ToList()) all.AddRange((await Jira.IssueTypesAsync(project, ct)).Select(t => t.Name));
        return _boardTypes = all.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Jira's own text search (summary, description, comments) in the projects, newest first; for New issue's similar issues.</summary>
    public Task<IReadOnlyList<JiraIssue>> TextSearchAsync(string text, CancellationToken ct, int max = 10)
    {
        var keys = string.Join(", ", Settings.ProjectKeys.Select(k => '"' + k + '"'));
        var q = text.Replace("\\", " ").Replace("\"", " ").Trim();
        return Jira.SearchAsync($"project in ({keys}) AND text ~ \"{q}\" ORDER BY updated DESC", ct, max);
    }

    /// <summary>The issue's sub-tasks (an epic's children too): Jira's "parent = KEY", oldest first.</summary>
    public Task<IReadOnlyList<JiraIssue>> SubtasksAsync(string issueKey, CancellationToken ct) =>
        Jira.SearchAsync($"parent = \"{issueKey.ToUpperInvariant()}\" ORDER BY created ASC", ct, 100);

    /// <summary>
    /// Issues by key (the ones a description's links block names, for their live status). Each is read on its own:
    /// one key that no longer exists fails a "key in (...)" search for all of them. Missing ones are left out.
    /// </summary>
    public async Task<IReadOnlyList<JiraIssue>> IssuesAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var found = await Task.WhenAll(keys.Distinct(StringComparer.OrdinalIgnoreCase).Take(20).Select(async k =>
        {
            try { return (await Jira.SearchAsync($"key = \"{k.ToUpperInvariant()}\"", ct, 1)).FirstOrDefault(); }
            catch (JiraException) { return null; }
        }));
        return found.OfType<JiraIssue>().ToList();
    }

    /// <summary>A sub-task under <paramref name="parentKey"/>, with the project's sub-task type.</summary>
    public async Task<CreatedIssue> CreateSubtaskAsync(string parentKey, string summary, CancellationToken ct)
    {
        var key = parentKey.ToUpperInvariant();
        var project = key[..Math.Max(0, key.LastIndexOf('-'))];
        var types = await Jira.IssueTypesAsync(project, ct);
        var sub = types.FirstOrDefault(t => t.Subtask) ?? throw new JiraException(400, $"{project} has no sub-task issue type.");
        var created = await Jira.CreateIssueAsync(new NewIssue(project, sub.Id, summary, "", null, ParentKey: key), ct);
        Changed(key, reread: true);
        OpenIssues.Add(new JiraIssue(created.Key, summary, "To Do", null, null, DateTimeOffset.UtcNow, null, 0, 0, StatusCategory: "new", Type: sub.Name));
        IssueCreated?.Invoke(created);
        return created;
    }

    /// <summary>
    /// The projects' open issues, one list for every dialog that offers them (epics, links, New issue's @epic and
    /// similar issues, role counts). What Crew creates or changes is in it at once; a list that opens shows it and runs
    /// <see cref="OpenIssues.CheckAsync"/>, which brings what changed elsewhere, deleted issues included.
    /// </summary>
    public OpenIssues OpenIssues { get; }

    private static string PeopleFieldsFile => System.IO.Path.Combine(Paths.LocalState, "people-fields.txt");

    private static IEnumerable<string> SavedPeopleFields()
    {
        try { return File.Exists(PeopleFieldsFile) ? File.ReadAllLines(PeopleFieldsFile).Select(l => l.Trim()).Where(l => l.Length > 0).ToList() : []; }
        catch (IOException) { return []; }
    }

    /// <summary>
    /// How many open issues each person already holds in <paramref name="field"/> (by account id), leaving out
    /// <paramref name="exceptKey"/>: the roles dropdown's numbers. Counted from the projects' open issues Crew keeps
    /// (<see cref="OpenIssues"/>), so it costs no Jira call once they're read. A role field seen for the first
    /// time is added to every search from then on (and kept for next time); the kept issues, read without it, are
    /// read again once in the background, and the numbers show when that's done.
    /// </summary>
    public Task<IReadOnlyDictionary<string, int>> RoleCountsAsync(AssignmentField field, string? exceptKey)
    {
        if (field.Id != AssignmentFields.Assignee && !Jira.PeopleFields.Contains(field.Id, StringComparer.OrdinalIgnoreCase))
        {
            Jira.KnowPeopleFields([field.Id]);
            try { File.WriteAllLines(PeopleFieldsFile, Jira.PeopleFields.Order(StringComparer.Ordinal)); }
            catch (IOException ex) { Log.Write("couldn't save the role fields: " + ex.Message); }
            Log.Write($"role counts: searches now read {field.Name} ({field.Id})");
        }
        // Kept issues read before the field was known: read them again (once; everyone who asks shares the read).
        if (OpenIssues.Kept is { Count: > 0 } p && !p.Any(i => RoleCounts.Knows(i, field.Id))) OpenIssues.Forget();
        var open = OpenIssues.ListAsync();
        return open.IsCompletedSuccessfully
            ? Task.FromResult(RoleCounts.Of(open.Result, field.Id, exceptKey))
            : open.ContinueWith(t => RoleCounts.Of(t.Result, field.Id, exceptKey), TaskContinuationOptions.OnlyOnRanToCompletion);
    }

    /// <summary>A role change Jira accepted, made here: the kept open issue follows, so the dropdown's numbers do too.</summary>
    public void KeepRole(string issueKey, string fieldId, string? accountId, string? displayName = null) =>
        OpenIssues.SetRole(issueKey, fieldId, accountId, displayName);

    /// <summary>
    /// Drops the lists read from Jira once and kept (statuses, priorities, the issues a task can belong to): Home's
    /// refresh button reads them again on next use.
    /// </summary>
    public void ForgetLists()
    {
        _statuses = null;
        _priorities = null;
        OpenIssues.Forget();
        _types.Clear();
        _boardTypes = null;
    }

    /// <summary>Sets the issue another one belongs to (Jira's parent), or removes it with null.</summary>
    /// <param name="parentSummary">The epic's title when the caller knows it, so every view shows it without asking Jira.</param>
    public async Task SetParentAsync(string issueKey, string? parentKey, CancellationToken ct, string? parentSummary = null)
    {
        await Jira.UpdateFieldsAsync(issueKey, new Dictionary<string, object?> { ["parent"] = parentKey is null ? null : new { key = parentKey } }, ct);
        Changed(issueKey, what: parentKey is null ? "epic removed" : $"epic set to {parentKey}");
        parentSummary ??= parentKey is null ? null : OpenIssues.Kept?.FirstOrDefault(p => p.Key.Equals(parentKey, StringComparison.OrdinalIgnoreCase))?.Summary;
        Edited(IssuePatch.Epic(issueKey, parentKey?.ToUpperInvariant(), parentSummary));
    }

    /// <summary>Renames an issue: its summary, the title shown everywhere.</summary>
    public async Task SetSummaryAsync(string issueKey, string summary, CancellationToken ct)
    {
        await Jira.UpdateFieldsAsync(issueKey, new Dictionary<string, object?> { ["summary"] = summary }, ct);
        Changed(issueKey, what: $"title changed to \"{summary}\"");
        Edited(new IssuePatch(issueKey) { Summary = summary });
    }

    public Task<PostedComment> PostCommentAsync(string issueKey, string text, CancellationToken ct) =>
        PostCommentAsync(issueKey, text, ct, null);

    public async Task<PostedComment> PostCommentAsync(string issueKey, string text, CancellationToken ct, IReadOnlyList<UploadFile>? images,
        IReadOnlyList<TeamMember>? alsoMention = null)
    {
        text = Crew.Core.Issues.CommentService.ExpandDiscord(text, Settings.DiscordChannels);
        text = Crew.Core.Issues.CommentService.ExpandBranches(text, Settings.BaseBranches);
        var team = alsoMention is { Count: > 0 }
            ? Settings.Team.Concat(alsoMention.Where(m => Settings.Team.All(t => t.AccountId != m.AccountId))).ToList()
            : Settings.Team;
        var posted = await Comments.PostAsync(issueKey, text, team, ct, images);
        State.RecordAction(posted.IssueKey, "comment", text.Trim(), posted.Url, DateTimeOffset.UtcNow);
        ActionTaken?.Invoke();
        Changed(posted.IssueKey);
        CrewBus.Publish(new CrewSignal(SignalKinds.CommentPosted, $"I commented on {posted.IssueKey}", text.Trim(), posted.IssueKey, ByMe: true, DateTimeOffset.UtcNow));
        return posted;
    }

    /// <summary>
    /// Saves a posted comment's new text (as when posting: @names, Discord channels and branches expanded; its pictures
    /// and files, among <paramref name="attachments"/>, kept). The issue's views read it again.
    /// </summary>
    private Task<IReadOnlyList<LinkType>>? _linkTypes;

    /// <summary>The Jira site's link types, read once (again after a failed read).</summary>
    public Task<IReadOnlyList<LinkType>> LinkTypesAsync(CancellationToken ct)
    {
        if (_linkTypes is { IsFaulted: false, IsCanceled: false } kept) return kept;
        return _linkTypes = Jira.LinkTypesAsync(ct);
    }

    /// <summary>The relation used last (its <see cref="LinkRelation.Tag"/>), listed first next time.</summary>
    public string? LastLinkRelation { get; private set; }

    /// <summary>Which side Jira gives a link's outward words, learnt from the first link made (WorkLinks.MakeAsync).</summary>
    private bool _linkSidesTurned;

    /// <summary>
    /// Links <paramref name="issueKey"/> to <paramref name="otherKey"/> as <paramref name="relation"/> reads from it, and
    /// returns the issue's links as Jira has them now (<paramref name="known"/>: its link ids before).
    /// </summary>
    public async Task<IReadOnlyList<WorkLink>> LinkAsync(string issueKey, LinkRelation relation, string otherKey, IReadOnlyCollection<string> known, CancellationToken ct)
    {
        var (links, turned) = await WorkLinks.MakeAsync(Jira, relation, issueKey.ToUpperInvariant(), otherKey.ToUpperInvariant(), known, _linkSidesTurned, ct);
        if (turned != _linkSidesTurned) Log.Write($"links: Jira reads a link's sides the other way round; turned from now on ({turned})");
        _linkSidesTurned = turned;
        LastLinkRelation = relation.Tag;
        Log.Write($"links: {issueKey} {relation.Label} {otherKey}");
        Changed(issueKey.ToUpperInvariant());
        return links;
    }

    /// <summary>Removes a link (by Jira's link id) from <paramref name="issueKey"/>.</summary>
    public async Task UnlinkAsync(string issueKey, string linkId, CancellationToken ct)
    {
        await Jira.UnlinkAsync(linkId, ct);
        Log.Write($"links: {issueKey} unlinked {linkId}");
        Changed(issueKey.ToUpperInvariant());
    }

    public async Task EditCommentAsync(string issueKey, string commentId, string text, IReadOnlyCollection<string> attachments, CancellationToken ct)
    {
        text = Crew.Core.Issues.CommentService.ExpandDiscord(text, Settings.DiscordChannels);
        text = Crew.Core.Issues.CommentService.ExpandBranches(text, Settings.BaseBranches);
        await Comments.EditAsync(issueKey, commentId, text, Settings.Team, attachments, ct);
        Changed(issueKey.ToUpperInvariant());
    }

    /// <summary>
    /// The image viewer's AI button: Vision AI (Settings → Models, then Relay's default) sees the marked picture once,
    /// without tools, and answers with a short list of edits (<see cref="ImageEdits"/>), which Crew draws on the clean
    /// picture. Returns the new picture's path and the model's short note on what it changed and suggests, or an error.
    /// </summary>
    /// <param name="cleanPng">The picture without the marks: the edits are drawn on it.</param>
    /// <param name="markedPng">The same picture with the marks, as the person sees it.</param>
    /// <param name="marks">The marks in <paramref name="cleanPng"/>'s pixels, so the model gets their exact places.</param>
    public async Task<(string? Path, string? Note, string? Error)> EditImageAsync(string cleanPng, string markedPng, IReadOnlyList<ImageMark> marks, CancellationToken ct)
    {
        using var aiLabel = Crew.Core.Ai.AiLog.As("Image edit");
        var folder = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(markedPng)!, "ai-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        // The model sees a copy no larger than it would shrink it to, so its pixels are the ones it answers in.
        var (w, h) = await ImageEditor.SizeAsync(cleanPng);
        var scale = ImageEdits.SendScale(w, h);
        int sw = Math.Max(1, (int)Math.Round(w * scale)), sh = Math.Max(1, (int)Math.Round(h * scale));
        var sent = System.IO.Path.Combine(folder, "sent.png");
        await ImageEditor.ResizeAsync(markedPng, sw, sh, sent);
        var prompt = ImageEdits.Prompt(sw, sh, marks, (double)sw / w);
        var (ok, error) = await Task.Run(() => RelayTargets.AskFirstAsync(Relay, prompt, ImageEdits.Schema, Settings, ImageEdits.Parser(sw, sh), ct, Health,
            job: Crew.Core.Ai.AiJob.Vision, shape: (_, r) => r with { Attachments = [sent] }), ct);
        if (ok is not { } done) return (null, null, error ?? "The AI suggested no change");
        var output = System.IO.Path.Combine(folder, "result.png");
        await ImageEditor.ApplyAsync(cleanPng, done.Parsed.Edits.Select(e => e.Scaled((double)w / sw)).ToList(), output);
        Log.Write($"image edit: {done.Parsed.Edits.Count} edits from {done.Result.Provider}/{done.Result.Model}, {done.Result.TokensIn} tokens in, {done.Result.TokensOut} out");
        return (output, done.Parsed.Note, null);
    }

    /// <summary>The comment box's AI button: writes a comment for the issue, or improves <paramref name="draft"/>.</summary>
    public async Task<Crew.Core.Issues.WrittenComment> WriteCommentAsync(string issueKey, string draft, CancellationToken ct)
    {
        var issue = await Jira.GetIssueAsync(issueKey, ct);
        return await Task.Run(() => Crew.Core.Issues.CommentWriter.WriteAsync(Relay, issue, draft, Settings, ct, Health), ct);
    }

    /// <summary>The description editor's AI button: improves <paramref name="draft"/>, or writes one when it is empty.</summary>
    public async Task<Crew.Core.Issues.WrittenComment> WriteDescriptionAsync(string issueKey, string draft, CancellationToken ct)
    {
        var issue = await Jira.GetIssueAsync(issueKey, ct);
        return await Task.Run(() => Crew.Core.Issues.DescriptionWriter.WriteAsync(Relay, issue, draft, Settings, ct, Health), ct);
    }

    /// <summary>Custom status filters from the lead's description, using only the projects' real statuses.</summary>
    public async Task<(List<Crew.Core.Settings.StatusFilter>? Filters, string? Error)> WriteStatusFiltersAsync(string description, CancellationToken ct)
    {
        var statuses = await StatusesAsync(ct);
        return await Task.Run(() => Crew.Core.Board.StatusFilterWriter.WriteAsync(Relay, description, statuses, Settings, ct, Health), ct);
    }

    /// <summary>
    /// Saves the Inbox rules on their own, at once (each change in Settings → Notifications), without the rest of
    /// Settings' Save; the Inbox sorts its notifications again.
    /// </summary>
    public void SaveInboxRules(List<Crew.Core.Settings.InboxRule> rules)
    {
        Settings.InboxRules = rules;
        var onDisk = SettingsStore.Load();
        onDisk.InboxRules = rules;
        SettingsStore.Save(onDisk);
        RulesChanged?.Invoke();
    }

    /// <summary>Auto resolve's "Don't show this again": saved at once, on its own.</summary>
    public void HideAutoResolveIntro()
    {
        Settings.AutoResolveIntroHidden = true;
        var onDisk = SettingsStore.Load();
        onDisk.AutoResolveIntroHidden = true;
        SettingsStore.Save(onDisk);
    }

    /// <summary>
    /// The Git tab's delete dialog, saved at once on its own: the origin box as it was left, and with Don't ask again
    /// the choice from now on (<paramref name="setting"/>; null leaves it as it is).
    /// </summary>
    public void SaveGitDelete(string? setting, bool remote)
    {
        void Apply(Crew.Core.Settings.CrewSettings s)
        {
            s.GitDeleteRemoteLast = remote;
            if (setting is not null) s.GitDeleteRemote = setting;
        }
        Apply(Settings);
        var onDisk = SettingsStore.Load();
        Apply(onDisk);
        SettingsStore.Save(onDisk);
    }

    /// <summary>
    /// A repo's Project settings tab changed what Settings keeps for it (its ▶ command, its colour): saved at once on
    /// its own, here and on disk, the rest of the settings as they are.
    /// </summary>
    public void SaveProjectEdits(Action<Crew.Core.Settings.CrewSettings> apply)
    {
        apply(Settings);
        var onDisk = SettingsStore.Load();
        apply(onDisk);
        SettingsStore.Save(onDisk);
    }

    /// <summary>Ask Claude's mode (the Git tab): Read only or Auto, saved at once on its own.</summary>
    public void SaveGitAskReadOnly(bool readOnly)
    {
        Settings.GitAskReadOnly = readOnly;
        var onDisk = SettingsStore.Load();
        onDisk.GitAskReadOnly = readOnly;
        SettingsStore.Save(onDisk);
    }

    /// <summary>How many agents Ask Claude may have at once, and whether every question uses them; saved at once on their own.</summary>
    public void SaveGitAskAgents(int most, bool always) => SaveProjectEdits(s => (s.GitAskAgents, s.GitAskAgentsAlways) = (most, always));

    /// <summary>Ask Claude's agents (names, roles, models), and the roles the user defined; saved at once on their own.</summary>
    public void SaveGitAskTeam(IReadOnlyList<Crew.Core.Git.AgentMember> team) => SaveProjectEdits(s => s.GitAskTeam = [.. team]);
    public void SaveAgentRoles(IReadOnlyList<Crew.Core.Git.AgentRole> roles) => SaveProjectEdits(s => s.AgentRoles = [.. roles]);

    /// <summary>The Git tab's repository shortcuts, saved at once on their own.</summary>
    public void SaveGitShortcuts(IReadOnlyList<string> slots)
    {
        Settings.GitShortcuts = [.. slots];
        var onDisk = SettingsStore.Load();
        onDisk.GitShortcuts = [.. slots];
        SettingsStore.Save(onDisk);
    }

    /// <summary>The Git tab's linked projects, saved at once on their own.</summary>
    public void SaveLinkedProjects(IReadOnlyList<Crew.Core.Git.LinkedProject> links)
    {
        Settings.LinkedProjects = [.. links];
        var onDisk = SettingsStore.Load();
        onDisk.LinkedProjects = [.. links];
        SettingsStore.Save(onDisk);
    }

    /// <summary>The Git tab's branch menu Pin / Unpin, saved at once on its own (<see cref="Crew.Core.Git.BranchPins"/>).</summary>
    public void SaveBranchPins(string repo, IReadOnlyList<string> names, bool pin)
    {
        Crew.Core.Git.BranchPins.Set(Settings, repo, names, pin);
        var onDisk = SettingsStore.Load();
        Crew.Core.Git.BranchPins.Set(onDisk, repo, names, pin);
        SettingsStore.Save(onDisk);
    }

    /// <summary>The Inbox rules were saved on their own (<see cref="SaveInboxRules"/>).</summary>
    public event Action? RulesChanged;

    /// <summary>Settings → Notifications' lightning button: the lead's words → Inbox rules, with the Inbox's notifications as examples.</summary>
    public Task<(List<Crew.Core.Settings.InboxRule>? Rules, string? Error)> WriteInboxRulesAsync(string description, CancellationToken ct)
    {
        var samples = State.Toasts(200).Select(t => (t.Title, t.Body)).ToList();
        var me = Settings.Me()?.DisplayName ?? Settings.MyDisplayName;
        return Task.Run(() => Crew.Core.Changes.InboxRuleWriter.WriteAsync(Relay, description, samples, me, Settings, ct, Health), ct);
    }

    /// <summary>Settings → Jeff → Decision setup: the lead's words → a decision function's context fields, through the AI chain.</summary>
    public Task<(Dictionary<string, string>? Context, string? Error)> WriteDecisionContextAsync(string text, Crew.Core.Ai.DecisionFunction f, CancellationToken ct) =>
        Task.Run(() => Crew.Core.Ai.DecisionSetup.WriteContextAsync(Relay, text, f, Settings, ct, Health), ct);

    /// <summary>The board's AI search: a question → a Jira search within the lead's projects → its issues (up to 100).</summary>
    public async Task<(string? Jql, string? Explanation, IReadOnlyList<JiraIssue>? Issues, string? Error)> AiSearchAsync(string question, CancellationToken ct)
    {
        IReadOnlyList<JiraStatus> statuses;
        try { statuses = await StatusesAsync(ct); }
        catch (Exception) { statuses = []; } // the AI can still write a query without them
        var (query, error) = await Task.Run(() => Crew.Core.Board.JqlWriter.WriteAsync(Relay, question, statuses, Settings, DateTimeOffset.Now, ct, Health), ct);
        if (query is null) return (null, null, null, error);
        try
        {
            var issues = await Jira.SearchAsync(query.Jql, ct, Crew.Core.Board.JqlWriter.MaxResults);
            return (query.Jql, query.Explanation, issues, null);
        }
        catch (JiraException ex) { return (query.Jql, query.Explanation, null, "Jira didn't accept the AI's search: " + ex.Message); }
    }

    // ---- Monthly reports (Reports tab) ----

    private Crew.Core.Reports.ReportStore? _reports;

    /// <summary>Cached month reports, next to the settings file (reports\yyyy-MM.json).</summary>
    public Crew.Core.Reports.ReportStore Reports =>
        _reports ??= new(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(SettingsStore.Path))!, "reports"));

    /// <summary>The reports being made right now, by month id; the Reports tab shows their progress.</summary>
    public Dictionary<string, string> ReportProgress { get; } = [];

    /// <summary>Raised (on a background thread) when a report's progress changes or it finishes.</summary>
    public event Action<string>? ReportChanged;

    /// <summary>
    /// Makes a month's report: the team's issues that reached Done that month (with descriptions), what each person
    /// has in review now, then one AI call per person to score their tasks. Scores the lead set in an earlier version
    /// of this month are kept. Saved to the cache.
    /// </summary>
    public async Task<Crew.Core.Reports.MonthReport> GenerateReportAsync(int year, int month, CancellationToken ct)
    {
        using var aiLabel = Crew.Core.Ai.AiLog.As("Month report");
        var id = Crew.Core.Reports.MonthReport.Key(year, month);
        void Progress(string text)
        {
            if (ct.IsCancellationRequested) return; // stopped: don't show it running again
            lock (ReportProgress) ReportProgress[id] = text;
            ReportChanged?.Invoke(id);
        }
        try
        {
            var s = Settings;
            if (Crew.Core.Reports.MonthReports.Problem(s.ReportPrompt) is { } missing) throw new InvalidOperationException(missing);
            if (s.Team.Count == 0) throw new InvalidOperationException("No team yet: Settings → Jira → Team → Load team.");
            Progress("Reading the month's finished work from Jira…");
            var tasks = await Jira.SearchDetailedAsync(Crew.Core.Reports.MonthReports.Jql(s.ProjectKeys, s.Team.Select(m => m.AccountId), year, month), ct);

            // What sits in review or QA right now, per person (not scored: shown beside the totals).
            var open = await Jira.SearchAsync(
                $"project in ({string.Join(",", s.ProjectKeys.Select(k => $"\"{k}\""))}) AND assignee in ({string.Join(",", s.Team.Select(m => $"\"{m.AccountId}\""))}) AND statusCategory = \"In Progress\"", ct);
            var inReview = open.Where(i => i.Assignee is not null && Crew.Core.Issues.Workflow.Stage(i.Status, i.StatusCategory) is >= 3 and < 9)
                .GroupBy(i => i.Assignee!.AccountId).ToDictionary(g => g.Key, g => g.Count());

            var now = DateTimeOffset.Now;
            var partial = year == now.Year && month == now.Month;
            var previous = Reports.Load(year, month);
            var title = new DateTime(year, month, 1).ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
            var byPerson = tasks.Where(t => t.Issue.Assignee is not null).GroupBy(t => t.Issue.Assignee!.AccountId).ToDictionary(g => g.Key, g => g.ToList());
            var people = s.Team.Where(m => byPerson.ContainsKey(m.AccountId) || inReview.ContainsKey(m.AccountId)).OrderBy(m => m.DisplayName).ToList();
            var members = new List<Crew.Core.Reports.MemberReport>();
            // People already scored by an earlier run of this month that was cut short (Crew quit, PC restarted)
            // or failed later on: their scores are read from the run file instead of asking the AI again.
            var run = Reports.LoadRun(year, month) is { } kept && kept.StartedAt > DateTimeOffset.Now.AddDays(-7)
                ? kept with { Running = true } : new Crew.Core.Reports.ReportRun(year, month, DateTimeOffset.Now, [], null);
            Reports.SaveRun(run);
            string? model = run.Model;
            string? lastError = null;
            // Hours on the Teams time clock (Settings → Microsoft), for {hours} and the report. Optional: without Teams
            // the prompt says the hours are unknown.
            Dictionary<string, Crew.Core.Teams.WorkTime>? hours = null;
            try
            {
                Progress("Reading the month's hours from Teams…");
                hours = await TeamsClock.Instance.MonthWorkAsync(year, month, people.Select(p => (p.AccountId, p.DisplayName)), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write("report hours: Teams didn't answer: " + ex.Message); }
            double? HoursOf(string id) => hours?.TryGetValue(id, out var w) == true ? w.Hours : null;
            string HoursText(string id) =>
                hours is null ? Crew.Core.Teams.WorkHours.Describe(null, false)
                : !hours.TryGetValue(id, out var w) ? "unknown (not found on the Teams team)"
                : Crew.Core.Teams.WorkHours.Describe(w.Worked > TimeSpan.Zero ? w : null, true);
            for (var n = 0; n < people.Count; n++)
            {
                var m = people[n];
                var mine = byPerson.TryGetValue(m.AccountId, out var list) ? list : [];
                if (run.Done.FirstOrDefault(x => x.AccountId == m.AccountId) is { } scored
                    && scored.Items.SelectMany(i => i.Keys).Order().SequenceEqual(mine.Select(t => t.Issue.Key).Order())
                    && scored.Items.Any(i => i.Score is not null))
                {
                    members.Add(scored with { InReview = inReview.GetValueOrDefault(m.AccountId), Hours = HoursOf(m.AccountId) }); // same tasks: kept
                    continue;
                }
                List<Crew.Core.Reports.ScoredItem> items = [];
                string? note = null;
                if (mine.Count > 0)
                {
                    var scoring = $"Scoring {m.DisplayName} ({n + 1}/{people.Count}, {mine.Count} task{(mine.Count == 1 ? "" : "s")})";
                    Progress(scoring + "…");
                    var prompt = Crew.Core.Reports.MonthReports.Prompt(s.ReportPrompt, m.DisplayName, title, mine, s.ReportAnchors, HoursText(m.AccountId));
                    var (ok, error) = await Task.Run(() => RelayTargets.AskFirstAsync<Crew.Core.Reports.MonthReports.Scored>(
                        Relay, prompt, null, s, // no schema: the answer format is in the lead's prompt
                        Crew.Core.Reports.MonthReports.TryParse, ct, Health,
                        trying: model => Progress($"{scoring} · {model}…"), job: Crew.Core.Ai.AiJob.Report), ct);
                    items = Crew.Core.Reports.MonthReports.Check(ok?.Parsed.Items ?? [], mine);
                    note = ok?.Parsed.Note ?? (error is null ? null : "The AI couldn't score this month: " + error);
                    if (ok is null) lastError = error;
                    if (ok is { } r && model is null) model = $"{r.Result.Provider}/{r.Result.Model}";
                    // Keep scores the lead set before (same tasks).
                    if (previous?.Members.FirstOrDefault(x => x.AccountId == m.AccountId) is { } before)
                        items = items.Select(it => before.Items.FirstOrDefault(b => b.Lead && b.Keys.SequenceEqual(it.Keys)) is { } led
                            ? it with { Score = led.Score, Lead = true, Estimated = false } : it).ToList();
                }
                var member = new Crew.Core.Reports.MemberReport(m.AccountId, m.DisplayName, items, inReview.GetValueOrDefault(m.AccountId), note, HoursOf(m.AccountId));
                members.Add(member);
                if (ct.IsCancellationRequested) break; // stopped: the run file goes, see StopReport
                if (items.Any(i => i.Score is not null))
                {
                    run = run with { Done = [.. run.Done.Where(x => x.AccountId != m.AccountId), member], Model = model };
                    Reports.SaveRun(run);
                }
            }
            // Nothing scored at all (every model failed): say why and keep the month unmade, rather than cache an empty report.
            if (members.Any(x => x.Items.Count > 0) && members.All(x => x.Items.All(i => i.Score is null)))
                throw new InvalidOperationException("No AI model could score the work, so nothing was saved. " + (lastError ?? "Check Settings → Relay."));
            var report = new Crew.Core.Reports.MonthReport(year, month, now, partial, tasks.Count, members, [], model);
            report = report with { Notes = Crew.Core.Reports.MonthReports.Notes(tasks, report, now) };
            ct.ThrowIfCancellationRequested(); // stopped while the last answer came in: save nothing
            Reports.Save(report);
            Reports.DeleteRun(year, month);
            return report;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Failed: keep what was scored for the next try, but don't restart it by itself.
            if (Reports.LoadRun(year, month) is { } r) Reports.SaveRun(r with { Running = false });
            throw;
        }
        finally
        {
            lock (ReportProgress) ReportProgress.Remove(id);
            ReportChanged?.Invoke(id);
        }
    }

    private readonly Dictionary<string, (CancellationTokenSource Cts, Task Done)> _reportRuns = [];

    /// <summary>
    /// Carries on the reports that were being made when Crew last closed (their run files say so). Called once
    /// at startup; people already scored are not asked again.
    /// </summary>
    public void ResumeReports()
    {
        try
        {
            foreach (var run in Reports.Interrupted())
            {
                Log.Write($"resuming the {run.Year}-{run.Month:00} report ({run.Done.Count} people already scored)");
                StartReport(run.Year, run.Month);
            }
        }
        catch (Exception ex) { Log.Write("couldn't resume reports: " + ex.Message); }
    }

    /// <summary>Starts making a month's report in the background (once at a time per month). <paramref name="failed"/> gets errors; Stop isn't one.</summary>
    public void StartReport(int year, int month, Action<Exception>? failed = null)
    {
        var id = Crew.Core.Reports.MonthReport.Key(year, month);
        var cts = new CancellationTokenSource();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? stopping = null;
        lock (_reportRuns)
        {
            if (_reportRuns.TryGetValue(id, out var run))
            {
                if (!run.Cts.IsCancellationRequested) return; // already being made
                stopping = run.Done; // Make report right after Stop: start once the stopped run has unwound
            }
            _reportRuns[id] = (cts, done.Task);
        }
        _ = Task.Run(async () =>
        {
            try
            {
                if (stopping is not null) await stopping;
                await GenerateReportAsync(year, month, cts.Token);
            }
            catch (OperationCanceledException) { /* stopped */ }
            catch (Exception ex) { if (!cts.IsCancellationRequested) failed?.Invoke(ex); }
            finally
            {
                lock (_reportRuns) if (_reportRuns.TryGetValue(id, out var r) && r.Cts == cts) _reportRuns.Remove(id);
                cts.Dispose();
                done.SetResult();
                ReportChanged?.Invoke(id);
            }
        });
    }

    /// <summary>Stops making a month's report: nothing is saved, the month stays as it was.</summary>
    public void StopReport(int year, int month)
    {
        var id = Crew.Core.Reports.MonthReport.Key(year, month);
        lock (_reportRuns) if (_reportRuns.TryGetValue(id, out var run)) run.Cts.Cancel();
        try { Reports.DeleteRun(year, month); } catch (IOException) { /* in use: the run removes it as it stops */ }
        lock (ReportProgress) ReportProgress.Remove(id); // the page shows it stopped at once
        ReportChanged?.Invoke(id);
    }

    /// <summary>Deletes a month's cached report (the lead's anchors stay in Settings).</summary>
    public void ClearReport(int year, int month)
    {
        Reports.Delete(year, month);
        ReportChanged?.Invoke(Crew.Core.Reports.MonthReport.Key(year, month));
    }

    /// <summary>The lead sets an item's score: saved in the report, and kept as an anchor for scoring later months.</summary>
    public Crew.Core.Reports.MonthReport SetReportScore(Crew.Core.Reports.MonthReport report, string accountId, int index, int score)
    {
        var updated = report.WithScore(accountId, index, score);
        Reports.Save(updated);
        var item = updated.Members.First(m => m.AccountId == accountId).Items[index];
        var anchor = new Crew.Core.Reports.ScoreAnchor(string.Join(", ", item.Keys), item.Title, score);
        void Add(CrewSettings x)
        {
            x.ReportAnchors.RemoveAll(a => a.Key == anchor.Key);
            x.ReportAnchors.Add(anchor);
            if (x.ReportAnchors.Count > 60) x.ReportAnchors.RemoveRange(0, x.ReportAnchors.Count - 60);
        }
        Add(Settings);
        var onDisk = SettingsStore.Load();
        Add(onDisk);
        SettingsStore.Save(onDisk);
        return updated;
    }

    public void MarkActionDone(string target, string note)
    {
        State.RecordAction(target, "done", note, null, DateTimeOffset.UtcNow);
        ActionTaken?.Invoke();
    }

    /// <summary>Raised after a comment is posted or a card is marked done (from the window or the API).</summary>
    public event Action? ActionTaken;

    /// <summary>
    /// An issue was changed from Crew (moved, assigned, commented ...): open views of it update. Status = the new
    /// status after a move, so they can show it at once, before Jira is read again.
    /// </summary>
    public event Action<string, string?>? IssueChanged;

    /// <summary>
    /// Every change to an issue, made here or read from Jira, field by field: the board's row, the issue's tabs and
    /// Home's side panel each change those fields in place. Nothing is read again and nothing is redrawn.
    /// </summary>
    public IssueHub Issues { get; } = new();

    /// <summary>Ask Claude's threads in the Git tab, one file a repo.</summary>
    public Crew.Core.Git.GitThreadStore GitThreads { get; } = new(System.IO.Path.Combine(Paths.LocalState, "git-threads"));

    /// <summary>Ask Claude's Compare: each repo's models and how often each was picked.</summary>
    public Crew.Core.Git.CompareStore GitCompare { get; } = new(System.IO.Path.Combine(Paths.LocalState, "git-compare.json"));

    /// <summary>What the developer taught Ask Claude in each repo (spec 8), sent with every thread there.</summary>

    /// <summary>The saved in-progress board gained or lost an issue (the board places its rows again, building none it has).</summary>
    public event Action<string>? BoardIssueChanged;

    /// <summary>A change the shared fields can't carry (a new sub-task): open views of the issue read it again.</summary>
    public event Action<string>? IssueReread;

    /// <summary>
    /// An edit Jira accepted, made here: every view of the issue takes it from the hub, and the saved in-progress board
    /// too, by the board's rule. Jira is read only when the issue now belongs on that board and Crew has no copy of it.
    /// </summary>
    private void Edited(IssuePatch patch)
    {
        Issues.Publish(patch);
        var before = State.LoadBoard();
        var (board, ask) = BoardPatch.Apply(before, patch with { Key = patch.Key.ToUpperInvariant() },
            Settings.Team.Select(m => m.AccountId).ToHashSet(), Settings.InProgressStatuses);
        if (ask) { _ = RefreshIssueAsync(patch.Key); return; }
        if (ReferenceEquals(board, before)) return;
        var joinedOrLeft = board.Count != before.Count;
        State.SaveBoard(board);
        if (joinedOrLeft) BoardIssueChanged?.Invoke(patch.Key.ToUpperInvariant());
    }

    /// <summary>
    /// Jira's copy of an issue, read anywhere (an open issue, the board's check): the saved in-progress board takes it
    /// when it holds an older copy, by the board's rule. Edits made here are saved by <see cref="Edited"/>.
    /// </summary>
    private void SaveJiraCopy(IssuePatch p)
    {
        if (p.Updated is not { } updated) return;
        var board = State.LoadBoard();
        if (board.FirstOrDefault(i => i.Key.Equals(p.Key, StringComparison.OrdinalIgnoreCase)) is not { } held || held.Updated >= updated) return;
        var fresh = p.ApplyTo(held);
        var stays = BoardPatch.OnInProgressBoard(fresh, Settings.Team.Select(m => m.AccountId).ToHashSet(), Settings.InProgressStatuses);
        State.SaveBoard(BoardPatch.With(board, p.Key, stays ? fresh : null));
        if (!stays) BoardIssueChanged?.Invoke(p.Key);
    }

    /// <summary>
    /// An issue that may have joined the in-progress board (or was just created): read that one issue with the board's
    /// query, put it on the saved board or take it off, and hand Jira's copy to every view.
    /// </summary>
    public async Task RefreshIssueAsync(string issueKey)
    {
        if (!IsConfigured) return;
        var key = issueKey.Trim().ToUpperInvariant();
        try
        {
            var board = await Poller.RefreshIssueAsync(key, CancellationToken.None);
            if (board.FirstOrDefault(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) is { } fresh) Issues.Publish(IssuePatch.Of(fresh));
            BoardIssueChanged?.Invoke(key);
        }
        catch (Exception ex) { Log.Write($"board: couldn't read {key} again: {ex.Message}"); }
    }

    /// <param name="what">What the lead changed, in words ("moved to In Review"): broadcast as an issue I changed.</param>
    /// <param name="reread">The change isn't one of the shared fields: open views of the issue read it again.</param>
    private void Changed(string issueKey, string? status = null, string? what = null, bool reread = false)
    {
        var key = issueKey.Trim().ToUpperInvariant();
        lock (_issueCache) _issueCache.Remove(key);
        IssueChanged?.Invoke(key, status);
        if (reread) IssueReread?.Invoke(key);
        if (what is not null)
            CrewBus.Publish(new CrewSignal(SignalKinds.IssueEdited, $"{key} {what}", "", key, ByMe: true, DateTimeOffset.UtcNow));
    }

    public Task<(IssueDraft? Draft, string? Error)> DraftIssueAsync(string text, CancellationToken ct) =>
        Task.Run(() => QuickIssues.DraftAsync(text, Settings, ct), ct); // AI work off the UI thread

    public async Task<CreatedIssue> CreateIssueAsync(IssueDraft draft, CancellationToken ct, Crew.Core.Issues.TaskPlan? plan = null,
        IReadOnlyList<UploadFile>? images = null)
    {
        var created = await QuickIssues.CreateAsync(draft, ct, plan, images, Settings.Team); // @names in it mention them
        // A new issue can be a parent at once (e.g. an epic made to hold tasks), before Jira's search knows it.
        OpenIssues.Add(new JiraIssue(created.Key, draft.Summary, "To Do", draft.Assignee is { } a ? new JiraUser(a.AccountId, a.DisplayName) : null,
            null, DateTimeOffset.UtcNow, null, 0, 0, StatusCategory: "new", Type: CapType(draft.Type)));
        _ = RefreshIssueAsync(created.Key); // show it on the board if it is already In Progress
        IssueCreated?.Invoke(created);
        CrewBus.Publish(new CrewSignal(SignalKinds.IssueCreated, $"I created {created.Key}: {draft.Summary}", draft.Description, created.Key, ByMe: true, DateTimeOffset.UtcNow));
        return created;
    }

    private static string CapType(string type) => type.Length == 0 ? type : char.ToUpperInvariant(type[0]) + type[1..];

    public event Action<CreatedIssue>? IssueCreated;
    public PollResult? Last { get; private set; }

    /// <summary>Raised on a background thread after every poll.</summary>
    public event Action<PollResult>? Polled;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Settings.JiraEmail) && Secrets.Get(SecretNames.Jira) is not null;

    /// <summary>Older settings have your account id but not your name ("@me" shows it): fetch and save it once.</summary>
    private async Task LearnMyNameAsync()
    {
        try
        {
            var me = await Jira.MyselfAsync(CancellationToken.None);
            var s = SettingsStore.Load();
            s.MyDisplayName = me.DisplayName;
            SettingsStore.Save(s);
            Settings.MyDisplayName = me.DisplayName;
            Crew.Core.Issues.Handles.Me = Settings.Me();
        }
        catch (Exception ex) { Log.Write("couldn't read your Jira name: " + ex.Message); }
    }

    private static int _relayIsOld;

    /// <summary>Relay ran a question of Ask Claude's without the tools Crew sent along: said once until Crew starts again, and only when there is a newer Relay to install.</summary>
    private static void RelayIsOld()
    {
        Log.Write("relay: it doesn't take Crew's tools yet, it needs an update");
        if (Updates.Status?.Relay is null || Interlocked.Exchange(ref _relayIsOld, 1) == 1) return;
        Toasts.ShowText("Relay needs an update", "This Relay can't give Ask Claude Crew's tools (Jira, pull requests, the browser). Update it in Settings \u2192 General.", opensSettings: true);
    }

    /// <summary>Jeff again from the stored key (Settings' Test saves a key that works, before Save).</summary>
    public void ReloadJeff() => Jeff = new JeffClient(_jeffHttp, Secrets.Get(SecretNames.Jeff));

    public void ReloadSettings()
    {
        Settings = SettingsStore.Load();
        Crew.Core.Issues.Handles.Me = Settings.Me();
        Jira = new JiraClient(_http, Settings.JiraBaseUrl, Settings.JiraEmail, Secrets.Get(SecretNames.Jira) ?? "");
        Jira.KnowPeopleFields(SavedPeopleFields()); // the role fields learned before: searches read who holds them
        FindDevField();
        if (Settings.MyAccountId is not null && Settings.MyDisplayName is null) _ = LearnMyNameAsync(); // needs the Jira client above
        Poller = new Poller(Jira, State, () => Settings, TimeProvider.System);

        Jeff = new JeffClient(_jeffHttp, Secrets.Get(SecretNames.Jeff));
        ReloadKv();
        _ = SyncKvKeyAsync(); // the key the team shares in Jira, read with this login
        var old = _relay;
        var key = Secrets.Get(SecretNames.Relay);
#if CREW_TEST
        // The test copy may ask a Relay of its own: address, key and home folder, a line each.
        if (File.Exists(Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "test-relay.txt")))
        {
            var at = File.ReadAllLines(Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "test-relay.txt"));
            Environment.SetEnvironmentVariable("RELAY_HOME", at[2]);
            _relay = new RelayClient(new Uri(at[0]), at[1]) { NoToolsFolder = Paths.NoTools, Tools = LocalApi.ForRelay, ToolsIgnored = RelayIsOld };
        }
        else
#endif
        _relay = key is null ? new MissingKeyRelay() : new RelayClient(RelayClient.DefaultEndpoint, key) { NoToolsFolder = Paths.NoTools, Tools = LocalApi.ForRelay, ToolsIgnored = RelayIsOld, StopsFile = Path.Combine(Paths.LocalState, "relay-stops.txt") };
        (_relay as RelayClient)?.ResumeStops();
        Health = new ModelHealth(State, (title, body, model) =>
        {
            State.AddNotification(title, body, model, DateTimeOffset.UtcNow);
            NotificationsChanged?.Invoke();
        });
        Briefs = new BriefService(_relay, Health);
        QuickIssues = new QuickIssueService(Jira, _relay, Health);
        Comments = new CommentService(Jira);
        Descriptions = new DescriptionService(Jira);
        Assignments = new AssignmentService(Jira);
        Insights = new InsightService(Jira, _relay, Health);
        // Close the old connection only after calls already running on it could have finished (a report or brief
        // in progress keeps going); closing it at once cut them off mid-answer.
        if (old is RelayClient d) _ = d.CloseWhenIdleAsync(TimeSpan.FromMinutes(10));
        // Warm up the Relay connection in the background so the first AI action doesn't stall.
        if (_relay is RelayClient warm) _ = Task.Run(async () => { try { await warm.ModelsAsync(CancellationToken.None); } catch (Exception) { } });
        SettingsReloaded?.Invoke();
    }

    public async Task<PollResult?> PollAsync(CancellationToken ct)
    {
        if (!IsConfigured) return null;
        var r = await Poller.PollAsync(ct);
        Last = r;
        Polled?.Invoke(r);
        if (r.Ok) _ = StatusIconStore.FillAsync(this); // icons for statuses the AI hasn't seen yet (once each)
        return r;
    }

    /// <summary>
    /// Action cards. Reuses the saved cards when the board, comments, recent activity, team and model are
    /// unchanged (same fingerprint), unless <paramref name="force"/>.
    /// </summary>
    public async Task<BriefOutcome> GenerateBriefAsync(CancellationToken ct, bool force = false)
    {
        var now = DateTimeOffset.UtcNow;
        if (Settings.MyAccountId is not { } myId) return new BriefOutcome(null, null, null, "Actions need your Jira account: test it in Settings → Jira");
        var me = Settings.Team.FirstOrDefault(m => m.AccountId == myId) ?? Crew.Core.Issues.Handles.Me ?? new TeamMember(myId, "the user");
        // The person's own issues, whoever they are on the team: everyone runs Crew, not only a lead.
        IReadOnlyList<MyDeadline> mine;
        try { mine = await MyDeadlinesAsync(ct); }
        catch (Exception ex) when (ex is JiraException or HttpRequestException) { return new BriefOutcome(null, null, null, "Actions unavailable: " + ex.Message); }
        var issues = mine.Select(d => d.Issue).ToList();
        var keys = issues.Select(i => i.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var events = State.RecentEvents(StateStore.FeedLimit, now.AddHours(-24)).Where(e => keys.Contains(e.IssueKey)).ToList();
        // The comments and the git facts don't wait on each other: read at the same time.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var commentsTask = LatestCommentsAsync(issues, ct);
        var gitTask = BoardGitAsync(issues, now, ct);
        await Task.WhenAll(commentsTask, gitTask);
        var (comments, git) = (commentsTask.Result, gitTask.Result);
        Log.Write($"timing: AI suggested actions' data of {issues.Count} issue(s) in {watch.ElapsedMilliseconds} ms");
        // Where each issue can go from its status, so the AI suggests only moves that exist: one read per status Crew hasn't met.
        await Task.WhenAll(BriefPrompt.Pick(mine, comments, myId, now).Select(d => d.Issue)
            .Where(i => KnownMoves(i.Key, i.Status) is null).DistinctBy(i => ProjectOf(i.Key) + "|" + i.Status)
            .Select(async i =>
            {
                try { await MovesAsync(i.Key, i.Status, ct); }
                catch (Exception ex) when (ex is JiraException or HttpRequestException) { Log.Write($"moves {i.Key}: {ex.Message}"); }
            }));
        IReadOnlyList<string>? Moves(JiraIssue i) => KnownMoves(i.Key, i.Status)?.Select(t => t.ToStatus).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var fingerprint = Fingerprint.Actions(mine, events, comments, Settings, now, git);

        BriefOutcome outcome;
        if (!force && State.GetCached("actions", fingerprint) is not null && LastBrief() is { } saved)
        {
            outcome = new BriefOutcome(saved.Brief, saved.Provider, saved.Model, null, Cached: true, At: saved.At);
        }
        else
        {
            outcome = await Task.Run(() => Briefs.GenerateAsync(mine, me, events, Settings, now, ct, comments, git, Moves), ct) with { At = now };
            if (outcome.Brief is { } b)
            {
                var json = JsonSerializer.Serialize(b, BriefService.Json);
                State.SaveBrief(json, outcome.Provider ?? "?", outcome.Model ?? "?", now);
                State.SetCached("actions", fingerprint, json, now);
            }
        }
        BriefChanged?.Invoke(outcome);
        return outcome;
    }

    /// <summary>Comments per issue, kept while the issue's "updated" time is unchanged (no Jira call needed).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTimeOffset Updated, IReadOnlyList<IssueComment> Comments)> _commentCache = new();

    public event Action<BriefOutcome>? BriefChanged;

    /// <summary>Raised after saved AI answers are cleared.</summary>
    public event Action? AiCacheCleared;

    public void ClearAiCache()
    {
        State.ClearAiCache();
        _counts = null;
        AiCacheCleared?.Invoke();
    }

    /// <summary>
    /// Git facts for every board issue in one pass per repo (about 8 git commands per repo), not issue by issue (~2,000
    /// git commands for 48 issues, close to a minute). No wait for a fetch: what is local is used, and the fetch runs in
    /// the background for next time. Null when no repos are set.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, Crew.Core.Git.GitFacts>?> BoardGitAsync(IReadOnlyList<JiraIssue> board, DateTimeOffset now, CancellationToken ct)
    {
        var repos = Settings.GitRepos();
        if (repos.Count == 0) return null;
        _ = Git.FetchAsync(repos, now, CancellationToken.None);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try { return await Task.Run(() => Git.RecentFactsAsync(repos, Settings.BaseBranches, board.Select(i => i.Key), BriefPrompt.GitDays, now, ct), ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write("git: " + ex.Message); return null; }
        finally { Log.Write($"timing: git facts in one pass for {board.Count} issue(s) in {repos.Count} repo(s) in {watch.ElapsedMilliseconds} ms"); }
    }

    /// <summary>
    /// Latest comments of each board issue for the action cards: the ones not known yet in one Jira search (a read per
    /// issue, 48 of them, kept the first cards after a start waiting ~4 s); an issue with more comments than the search
    /// returns is read on its own, 4 at a time. Failures are skipped.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, IReadOnlyList<IssueComment>>> LatestCommentsAsync(IReadOnlyList<JiraIssue> board, CancellationToken ct)
    {
        var result = new System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<IssueComment>>();
        var unknown = board.Where(i => !(_commentCache.TryGetValue(i.Key, out var known) && known.Updated == i.Updated)).ToList();
        if (unknown.Count > 1)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var found = await Jira.CommentsOfAsync(unknown.Select(i => i.Key).ToList(), ct);
                foreach (var i in unknown)
                    if (found.TryGetValue(i.Key, out var c) && c.Total <= c.Comments.Count)
                        _commentCache[i.Key] = (i.Updated, c.Comments.OrderBy(x => x.Created).TakeLast(BriefPrompt.CommentsPerIssue).ToList());
            }
            catch (Exception ex) when (ex is JiraException or HttpRequestException or TaskCanceledException) { }
            Log.Write($"timing: comments of {unknown.Count} issue(s) in one search in {watch.ElapsedMilliseconds} ms");
        }
        using var gate = new SemaphoreSlim(4);
        await Task.WhenAll(board.Select(async i =>
        {
            if (_commentCache.TryGetValue(i.Key, out var known) && known.Updated == i.Updated)
            {
                if (known.Comments.Count > 0) result[i.Key] = known.Comments;
                return;
            }
            await gate.WaitAsync(ct);
            try
            {
                var d = await Jira.GetIssueAsync(i.Key, ct);
                var latest = d.Comments.OrderBy(c => c.Created).TakeLast(BriefPrompt.CommentsPerIssue).ToList();
                _commentCache[i.Key] = (i.Updated, latest);
                if (latest.Count > 0) result[i.Key] = latest;
            }
            catch (Exception ex) when (ex is JiraException or HttpRequestException or TaskCanceledException) { }
            finally { gate.Release(); }
        }));
        return result;
    }

    public (ActionBrief Brief, string Provider, string Model, DateTimeOffset At)? LastBrief()
    {
        if (State.LoadBrief() is not { } b) return null;
        try
        {
            var brief = JsonSerializer.Deserialize<ActionBrief>(b.Json, BriefService.Json);
            // A brief saved by an older Crew (prose, or follow-ups on the whole team): treat as none.
            return brief is { Cards: not null, Mine: true } ? (brief, b.Provider, b.Model, b.At) : null;
        }
        catch (JsonException) { return null; }
    }

    private sealed class MissingKeyRelay : IRelay
    {
        private const string Error = "Relay key not set — open Settings → Relay";
        public Task<IReadOnlyList<RelayProviderModels>> ModelsAsync(CancellationToken ct) => throw new InvalidOperationException(Error);
        public Task<AskResult> AskAsync(AskRequest r, CancellationToken ct) => Task.FromResult(new AskResult(null, null, null, null, Error, 0));
    }
}
