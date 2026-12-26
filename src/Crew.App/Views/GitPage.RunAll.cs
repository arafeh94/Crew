using System.Net.Sockets;
using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Projects;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Run all, for a linked project: each repository's own ▶ (its Run command, environment and folder), all at once unless
/// one is set to start after another (<see cref="LinkedProject.After"/>): it waits until that one's address answers.
/// While any runs the button is Reload: only the repositories that changed since they started start again
/// (<see cref="RunStamp"/>), and the ones that aren't running start.
/// </summary>
internal sealed partial class GitPage
{
    /// <summary>What each run started with, by repository. UI thread only, as <see cref="ProjectTerminals"/>.</summary>
    private static readonly Dictionary<string, string> RunStamps = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The address each run answers at once it's up ("" for one with none). UI thread only.</summary>
    private static readonly Dictionary<string, string> UpAt = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Repositories waiting for another one in Run all, and which.</summary>
    private static readonly Dictionary<string, string> WaitingFor = new(StringComparer.OrdinalIgnoreCase);

    private static readonly TimeSpan UpPatience = TimeSpan.FromSeconds(90);

    private readonly Button _runAll = CrewButton("\uE768", "Run all", primary: true);
    private readonly Button _runAllMore = ToolButton("\uE70D", "Run options", glyphSize: 11, size: 32);
    private readonly StackPanel _runAllBox = new() { Orientation = Orientation.Horizontal, Spacing = 2, Visibility = Visibility.Collapsed };
    private bool _runningAll;
    private CancellationTokenSource? _runAllStop;

    /// <summary>
    /// A run that just started: what it started with is kept for Reload, and its row says when it's up (any run, also one
    /// started on its own).
    /// </summary>
    private async Task FollowRunAsync(string repo, string terminal, Task<string> stamp)
    {
        UpAt.Remove(repo);
        RunStamps.Remove(repo);
        ProjectRunsChanged?.Invoke();
        var up = WatchUpAsync(repo, terminal);
        RunsUp[repo] = up;
        RunStamps[repo] = await stamp;
        await up;
    }

    /// <summary>Each repository's last run coming up: true once it answers. UI thread only.</summary>
    private static readonly Dictionary<string, Task<bool>> RunsUp = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the repository's run is up, waiting until it is; false when it failed, or Stop all was clicked.</summary>
    private static async Task<bool> UpAsync(string repo, CancellationToken stop)
    {
        if (!RunsUp.TryGetValue(repo, out var up)) return false;
        try { return await up.WaitAsync(stop); }
        catch (OperationCanceledException) { return false; }
    }

    private StackPanel RunAllButton()
    {
        _runAll.Click += (_, _) => _ = RunAllAsync(everything: false);
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            if (_link is not { } link) return;
            var any = link.Repos.Any(r => RunningOf(r) is not null);
            menu.Items.Add(MenuItem("Reload all", "\uE72C", () => _ = RunAllAsync(everything: true), enabled: any));
            menu.Items.Add(MenuItem("Stop all", "\uE71A", () => _ = StopRunsAsync(link.Repos), enabled: any));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem("Edit link", "\uE71B", () => _ = LinkDialogAsync(link)));
        };
        _runAllMore.Flyout = menu;
        void Changed() => App.RunOnUi(() => { ShowRunAll(); ShowParts(); });
        _runAllBox.Loaded += (_, _) => { ProjectRunsChanged -= Changed; ProjectRunsChanged += Changed; ShowRunAll(); };
        _runAllBox.Unloaded += (_, _) => ProjectRunsChanged -= Changed;
        _runAllBox.Children.Add(_runAll);
        _runAllBox.Children.Add(_runAllMore);
        return _runAllBox;
    }

    private void ShowRunAll()
    {
        ShowRun(); // the ▶ in Files does the same
        _runAllBox.Visibility = _link is null ? Visibility.Collapsed : Visibility.Visible;
        if (_link is not { } link) return;
        var any = link.Repos.Any(r => RunningOf(r) is not null);
        Relabel(_runAll, any ? "\uE72C" : "\uE768", any ? "Reload" : "Run all");
        _runAll.IsEnabled = !_runningAll;
    }

    /// <summary>A repository's row while it runs: its dot's colour, and its address or what it's waiting for.</summary>
    private static (string? Dot, string Text) RunLook(string repo)
    {
        if (WaitingFor.TryGetValue(repo, out var first)) return (P.Text3, "after " + Letters(first));
        if (!ProjectTerminals.TryGetValue(repo, out var at) || Terminals.Find(at.Terminal) is not { } session) return (null, "");
        if (!session.Running) return session.ExitCode is null or 0 ? (null, "") : (P.CriticalText, "failed");
        return UpAt.TryGetValue(repo, out var url) ? (P.SuccessText, url.Length > 0 ? ":" + new Uri(url).Port : "") : (P.WarningText, "starting");
    }

    /// <summary>Where a repository's last run is, and a word more: its address, what it waits for, or why it failed.</summary>
    internal static (RunState State, string Detail) StateOf(string repo)
    {
        if (WaitingFor.TryGetValue(repo, out var first)) return (RunState.Waiting, "for " + Name(first));
        if (!ProjectTerminals.TryGetValue(repo, out var at) || Terminals.Find(at.Terminal) is not { } session) return (RunState.None, "");
        if (session.Running) return UpAt.TryGetValue(repo, out var url) ? (RunState.Ready, url) : (RunState.Starting, "");
        if (session.Stopped) return (RunState.Stopped, "");
        return session.ExitCode is null or 0 ? (RunState.Finished, "") : (RunState.Failed, Crew.Core.Runs.RunFailure.Reason(session.Tail(4000)));
    }

    /// <summary>What a run of the repository starts with now; "" when it can't be read (it then always reloads).</summary>
    private async Task<string> StampAsync(string repo, string command)
    {
        var s = ProjectOf(repo);
        try
        {
            var extra = command + "\n" + System.Text.Json.JsonSerializer.Serialize(s);
            var env = s.EnvFiles.Append(".env").ToList();
            return await Task.Run(() => RunStamp.OfAsync(new ProcessGitRunner(), repo, extra, env, CancellationToken.None));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Write($"git run: what {Name(repo)} starts with: {First(ex.Message)}");
            return "";
        }
    }

    private async Task<bool> ChangedSinceStartAsync(string repo)
    {
        if (!RunStamps.TryGetValue(repo, out var was) || was.Length == 0) return true;
        var s = ProjectOf(repo);
        var command = await Task.Run(() => ProjectRuns.RunOf(s, s.RunCommand.Trim().Length > 0 ? null : GuessRunOf(repo, s)).Command);
        return await StampAsync(repo, command) != was;
    }

    private async Task OpenAndRunAsync(LinkedProject link)
    {
        await OpenLinkAsync(link);
        await RunAllAsync(everything: false);
    }

    /// <summary>Whether ▶ has a command to run in the repository: a module of shared code has none.</summary>
    private async Task<bool> CanRunAsync(string repo)
    {
        var s = ProjectOf(repo);
        try
        {
            var guess = await Task.Run(() => GuessRunOf(repo, s));
            return ProjectRuns.RunOf(s, guess).Command.Length > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return s.RunCommand.Trim().Length > 0; }
    }

    /// <summary>
    /// Starts what isn't running and starts again what changed since it started (<paramref name="everything"/>: all of
    /// them). One that waits for another starts once that one is up; if that one fails it doesn't start, and a toast
    /// says so. A repository with nothing to run is left out, and nobody waits for it. Stop all ends the waiting too.
    /// </summary>
    private async Task RunAllAsync(bool everything)
    {
        if (_link is not { } link || _runningAll) return;
        _runningAll = true;
        ShowRunAll();
        var stop = (_runAllStop = new CancellationTokenSource()).Token;
        var was = link.Repos.Where(r => RunningOf(r) is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var started = new List<string>();
        try
        {
            var can = await Task.WhenAll(link.Repos.Select(async r => (Repo: r, Can: await CanRunAsync(r))));
            var runs = can.Where(c => c.Can).Select(c => c.Repo).ToList();
            if (runs.Count == 0)
            {
                Toast(_root, $"Nothing to run in {link.Name} yet", error: true, ("Set", () => _ = OpenProjectTabAsync(link.Repos[0], "Run")));
                return;
            }
            // Each one started (or left as it is); whether it's up can take longer, and only the ones after it wait for that.
            var launched = runs.ToDictionary(r => r, _ => new TaskCompletionSource(), StringComparer.OrdinalIgnoreCase);
            var up = runs.ToDictionary(r => r, _ => new TaskCompletionSource<bool>(), StringComparer.OrdinalIgnoreCase);
            async Task<bool> StartAsync(string repo)
            {
                if (link.WaitsFor(repo) is { } first && up.TryGetValue(first, out var firstUp) && !was.Contains(repo))
                {
                    WaitingFor[repo] = first;
                    ProjectRunsChanged?.Invoke();
                    bool ok;
                    try { ok = await firstUp.Task; }
                    finally { WaitingFor.Remove(repo); ProjectRunsChanged?.Invoke(); }
                    if (stop.IsCancellationRequested) return false;
                    if (!ok)
                    {
                        Toast(_root, $"{Name(repo)} didn't start: {Name(first)} isn't running", error: true);
                        return false;
                    }
                }
                if (!was.Contains(repo) || everything || await ChangedSinceStartAsync(repo))
                {
                    if (stop.IsCancellationRequested) return false;
                    started.Add(repo);
                    await RunRepoAsync(_runAll, repo);
                }
                launched[repo].TrySetResult();
                return await UpAsync(repo, stop);
            }
            async Task FollowAsync(string repo)
            {
                var ok = false;
                try { ok = await StartAsync(repo); }
                catch (Exception ex) { Log.Error("git run all " + Name(repo), ex); }
                launched[repo].TrySetResult();
                up[repo].TrySetResult(ok);
            }
            foreach (var repo in runs) _ = FollowAsync(repo);
            await Task.WhenAll(launched.Values.Select(l => l.Task));
            Log.Write($"git run all: {link.Name}: {(started.Count == 0 ? "nothing changed" : "started " + string.Join(", ", started.Select(Name)))}");
            if (stop.IsCancellationRequested) return;
            if (started.Count == 0) Toast(_root, "Nothing changed since they started", action: ("Reload all", () => _ = RunAllAsync(everything: true)));
            else if (was.Count > 0) Toast(_root, "Reloaded " + string.Join(", ", started.Select(Name)));
        }
        finally
        {
            _runningAll = false;
            ShowRunAll();
            ShowParts();
        }
    }
    /// <summary>
    /// Waits until the repository's run is up: the address it prints (or Project settings' address) answers. One that
    /// ends without errors counts (a build step), one that fails doesn't; one that says no address in 90 s is let go on.
    /// </summary>
    private async Task<bool> WatchUpAsync(string repo, string terminal)
    {
        if (Terminals.Find(terminal) is not { } session) return false;
        var set = ProjectOf(repo).RunAddress.Trim();
        var until = DateTime.UtcNow + UpPatience;
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(500);
            if (!session.Running) return session.ExitCode == 0 && !session.Stopped;
            var url = set.Length > 0 ? set : ProjectRuns.LocalAddress(session.Tail(8000));
            if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !await AnswersAsync(uri)) continue;
            UpAt[repo] = url;
            ProjectRunsChanged?.Invoke();
            return true;
        }
        UpAt[repo] = "";
        ProjectRunsChanged?.Invoke();
        Log.Write($"git run: {Name(repo)} gave no address in {UpPatience.TotalSeconds:0} s");
        return true;
    }

    private static async Task<bool> AnswersAsync(Uri uri)
    {
        using var client = new TcpClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try
        {
            await client.ConnectAsync(uri.Host, uri.Port, cts.Token);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException) { return false; }
    }

    /// <summary>Stops the runs, each with everything it started; their tabs stay with what they printed.</summary>
    private async Task StopRunsAsync(IReadOnlyList<string> repos)
    {
        StopWaiting(); // the ones waiting for another don't start either
        await EndRunsAsync(repos);
    }

    internal void StopWaiting() => _runAllStop?.Cancel();

    /// <summary>Stops one repository's run; what waits for it doesn't start.</summary>
    internal Task StopRunAsync(string repo) => EndRunsAsync([repo]);

    private async Task EndRunsAsync(IReadOnlyList<string> repos)
    {
        var sessions = repos.Select(r => RunningOf(r) is { } at ? Terminals.Find(at.Terminal) : null).OfType<TerminalSession>().ToList();
        foreach (var r in repos) UpAt.Remove(r);
        await Task.WhenAll(sessions.Select(s => Task.Run(s.Stop)));
        Log.Write($"git run all: stopped {sessions.Count}");
        ProjectRunsChanged?.Invoke();
    }
}
