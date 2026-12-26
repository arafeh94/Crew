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

    /// <summary>
    /// Starts what isn't running and starts again what changed since it started (<paramref name="everything"/>: all of
    /// them). One that waits for another starts once that one is up; if that one fails it doesn't start, and a toast says so.
    /// </summary>
    private async Task RunAllAsync(bool everything)
    {
        if (_link is not { } link || _runningAll) return;
        _runningAll = true;
        ShowRunAll();
        var was = link.Repos.Where(r => RunningOf(r) is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var up = new Dictionary<string, Task<bool>>(StringComparer.OrdinalIgnoreCase);
        var started = new List<string>();
        try
        {
            Task<bool> Start(string repo) => up.TryGetValue(repo, out var t) ? t : up[repo] = StartAsync(repo);
            async Task<bool> StartAsync(string repo)
            {
                await Task.Yield(); // in the table before it asks for the one it waits for
                if (link.WaitsFor(repo) is { } first && !was.Contains(repo))
                {
                    WaitingFor[repo] = first;
                    ProjectRunsChanged?.Invoke();
                    bool ok;
                    try { ok = await Start(first); }
                    finally { WaitingFor.Remove(repo); ProjectRunsChanged?.Invoke(); }
                    if (!ok)
                    {
                        Toast(_root, $"{Name(repo)} didn't start: {Name(first)} isn't running", error: true);
                        return false;
                    }
                }
                if (was.Contains(repo) && !everything && !await ChangedSinceStartAsync(repo)) return true;
                started.Add(repo);
                UpAt.Remove(repo);
                await RunRepoAsync(_runAll, repo);
                return await UpAsync(repo);
            }
            var all = link.Repos.Select(Start).ToList();
            // The button comes back once everything has been started; being up can take longer.
            _ = Task.WhenAll(all).ContinueWith(_ => ProjectRunsChanged?.Invoke(), TaskScheduler.Default);
            await Task.WhenAll(all.Select(async t => { try { await t; } catch (Exception ex) { Log.Error("git run all", ex); } }));
            Log.Write($"git run all: {link.Name}: {(started.Count == 0 ? "nothing changed" : "started " + string.Join(", ", started.Select(Name)))}");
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
    private async Task<bool> UpAsync(string repo)
    {
        if (!ProjectTerminals.TryGetValue(repo, out var at) || Terminals.Find(at.Terminal) is not { } session) return false;
        var set = ProjectOf(repo).RunAddress.Trim();
        var until = DateTime.UtcNow + UpPatience;
        while (DateTime.UtcNow < until)
        {
            if (!session.Running) return session.ExitCode == 0;
            var url = set.Length > 0 ? set : ProjectRuns.LocalAddress(session.Tail(8000));
            if (url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri) && await AnswersAsync(uri))
            {
                UpAt[repo] = url;
                ProjectRunsChanged?.Invoke();
                return true;
            }
            await Task.Delay(500);
        }
        if (!session.Running) return session.ExitCode == 0;
        UpAt[repo] = "";
        ProjectRunsChanged?.Invoke();
        Log.Write($"git run all: {Name(repo)} gave no address in {UpPatience.TotalSeconds:0} s, going on");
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
        var sessions = repos.Select(r => RunningOf(r) is { } at ? Terminals.Find(at.Terminal) : null).OfType<TerminalSession>().ToList();
        foreach (var r in repos) UpAt.Remove(r);
        await Task.WhenAll(sessions.Select(s => Task.Run(s.Stop)));
        Log.Write($"git run all: stopped {sessions.Count}");
        ProjectRunsChanged?.Invoke();
    }
}
