using System.Diagnostics;
using Crew.Core.Ai;
using Crew.Core.AppChanges;

namespace Crew.App.Services;

/// <summary>
/// Self heal and Idea! (the widget builder's two buttons): an agent changes Crew's own code in a clone of its own
/// (%USERPROFILE%\CrewChanges\Crew, a branch per change). Self heal reads crew.log and fixes what it shows (the user's
/// words, if any, add instructions or name a problem); Idea! builds what the user describes. Restart installs that
/// build and starts Crew again, Crew asks whether it works, and "It works" has the agent open the pull request.
/// Rounds run here, not in the tab: closing the tab doesn't stop the agent, and a round left running when Crew closed
/// is waited for again at the next start.
/// </summary>
public static class AppChanges
{
    private const string FallbackOrigin = "https://github.com/arafeh94/Crew.git";
    private static readonly Dictionary<string, CancellationTokenSource> Rounds = [];

    public static AppChangeStore Store { get; } = NewStore();

    private static AppChangeStore NewStore()
    {
        var store = new AppChangeStore(Path.Combine(Paths.LocalState, "app-changes"));
        store.Saved += change => App.RunOnUi(() => Changed?.Invoke(change));
        return store;
    }

    /// <summary>The folder the agent starts in; the clone is its Crew subfolder.</summary>
    private static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "CrewChanges");
    public static string Clone => Path.Combine(Root, "Crew");
    private static string ResultPath => Path.Combine(Paths.LocalState, "app-change-result.txt");
    private static string ScriptPath => Path.Combine(Paths.LocalState, "app-change-install.ps1");

    /// <summary>A change was saved (its phase, a new round, a round's answer). On the UI thread.</summary>
    public static event Action<AppChange>? Changed;

    /// <summary>A running round's agent took a step: the change's id and the step. On the UI thread.</summary>
    public static event Action<string, AgentStep>? Step;

    private static AppChangeRunner Runner() => new(Store,
        AppHost.Instance.RelayTasks ?? throw new RelayTaskException("Relay key not set — open Settings → Relay"),
        Root, Origin, Path.Combine(Paths.LocalState, "crew.log"), () => AppHost.Instance.Settings.WidgetBuilder, BuiltFrom());

    /// <summary>
    /// The commit this Crew was built from: the build puts it after the "+" of the informational version
    /// ("1.0.0+6544011…"). The agent's branch starts there, so it changes the code that runs. Null when it isn't there.
    /// </summary>
    private static string? BuiltFrom()
    {
        var version = typeof(AppChanges).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
        var plus = version?.IndexOf('+') ?? -1;
        var commit = plus >= 0 ? version![(plus + 1)..].Trim() : "";
        return commit.Length >= 7 && commit.All(Uri.IsHexDigit) ? commit : null;
    }

    /// <summary>At Crew's start: rounds left running carry on, and a Restart that installed a change asks whether it works.</summary>
    public static void Start()
    {
        foreach (var change in Store.All().Where(c => c.Open))
        {
            if (change.Busy) Run(change.Id, (r, ct, step) => r.ResumeAsync(change.Id, ct, step));
            else if (change.Phase == AppChangePhase.Installing) Installed(change);
        }
    }

    /// <summary>
    /// Starts a change and returns it (its first round runs), or returns the one still going: changes share one clone,
    /// so one runs at a time. <paramref name="started"/> says which.
    /// </summary>
    public static AppChange New(AppChangeKind kind, string request, out bool started)
    {
        if (Store.Active() is { } open) { started = false; return open; }
        var change = Store.Create(kind, request, DateTimeOffset.Now);
        Log.Write($"app change {change.Id}: {kind} started on {change.Branch}");
        Run(change.Id, (r, ct, step) => r.ChangeAsync(change.Id, request, ct, step));
        started = true;
        return change;
    }

    /// <summary>"Not yet" (with what's still wrong), or Try again after a stop: another round on the code.</summary>
    public static void Again(string id, string request) => Run(id, (r, ct, step) => r.ChangeAsync(id, request, ct, step));

    /// <summary>"It works": the agent pushes the branch and opens the pull request.</summary>
    public static void Works(string id) => Run(id, (r, ct, step) => r.PullRequestAsync(id, ct, step));

    /// <summary>Stops the running round (its task is stopped in Relay).</summary>
    public static void StopRound(string id)
    {
        lock (Rounds) if (Rounds.TryGetValue(id, out var cts)) cts.Cancel();
    }

    public static void Drop(string id)
    {
        StopRound(id);
        if (Store.Get(id) is not { } change) return;
        Store.Put(change with { Phase = AppChangePhase.Dropped });
        Log.Write($"app change {id}: dropped");
    }

    /// <summary>
    /// Restart: writes app-change-install.ps1 and runs it as a one-time scheduled task (outside Crew's package, since
    /// installing closes Crew). It builds and installs the clone, then starts Crew; on a release install it first makes a
    /// signing certificate on this PC and has Windows trust it (one permission prompt). Crew keeps running while it
    /// builds; a failed build is reported here. Returns why it can't start, or null.
    /// </summary>
    public static string? Restart(string id)
    {
        if (Store.Get(id) is not { Phase: AppChangePhase.Ready or AppChangePhase.Checking } change) return "There's nothing new to install.";
        if (!File.Exists(Path.Combine(Clone, "build", "package.ps1"))) return $"{Clone} is missing.";
        try
        {
            File.Delete(ResultPath);
            File.WriteAllText(ScriptPath, AppChangeInstall.Script(Clone, Updates.Source?.Repo, Path.Combine(Paths.LocalState, "source.json"), ResultPath),
                new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            Store.Put(change with { Phase = AppChangePhase.Installing, Error = null });
            Updates.Schtasks("/create", "/tn", AppChangeInstall.TaskName, "/sc", "once", "/st", "00:00", "/f",
                "/tr", $"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{ScriptPath}\"");
            Updates.Schtasks("/run", "/tn", AppChangeInstall.TaskName);
        }
        catch (Exception ex)
        {
            Store.Put(change with { Phase = AppChangePhase.Ready });
            return "Couldn't start the install: " + ex.Message;
        }
        Log.Write($"app change {id}: installing from {Clone}");
        _ = WatchInstallAsync(id);
        return null;
    }

    /// <summary>While Crew still runs during the install: a failed build comes back to Ready with its reason.</summary>
    private static async Task WatchInstallAsync(string id)
    {
        for (var i = 0; i < 60 * 20; i++) // the build takes minutes; on success Crew is closed before this ends
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            if (AppChangeInstall.Read(ResultPath) is not { Ok: false } r) continue;
            if (Store.Get(id) is { Phase: AppChangePhase.Installing } change)
            {
                Store.Put(change with { Phase = AppChangePhase.Ready, Error = r.Error });
                App.RunOnUi(() => { if (!App.ChangeShown(id)) Toasts.ShowChange("The new Crew didn't install", r.Error ?? "The build failed.", id); });
            }
            return;
        }
    }

    /// <summary>Crew started after a Restart: installed means "does it work?" in its tab; failed goes back to Ready.</summary>
    private static void Installed(AppChange change)
    {
        var r = AppChangeInstall.Read(ResultPath);
        if (r is { Ok: true })
        {
            Store.Put(change with { Phase = AppChangePhase.Checking, Installed = true, Error = null });
            Log.Write($"app change {change.Id}: installed, asking whether it works");
            App.RunOnUi(() => App.OpenChange(change.Id));
            return;
        }
        var why = r?.Error ?? "The install didn't finish.";
        Store.Put(change with { Phase = AppChangePhase.Ready, Error = why });
        Toasts.ShowChange("The new Crew didn't install", why, change.Id);
    }

    private static void Run(string id, Func<AppChangeRunner, CancellationToken, Action<AgentStep>, Task<AppChange>> round)
    {
        var cts = new CancellationTokenSource();
        lock (Rounds)
        {
            if (Rounds.ContainsKey(id)) return; // one round at a time
            Rounds[id] = cts;
        }
        _ = Task.Run(async () =>
        {
            AppChange? done = null;
            try { done = await round(Runner(), cts.Token, step => App.RunOnUi(() => Step?.Invoke(id, step))); }
            catch (Exception ex)
            {
                Log.Error($"app change {id}", ex);
                if (Store.Get(id) is { } c) { done = c with { Phase = AppChangePhase.Stopped, Error = ex.Message }; Store.Put(done); }
            }
            finally
            {
                lock (Rounds) Rounds.Remove(id);
                cts.Dispose();
            }
            if (done is null) return;
            Log.Write($"app change {id}: {done.Phase}{(done.Error is { } e ? " (" + e + ")" : "")}");
            var (title, body) = done.Phase switch
            {
                AppChangePhase.Ready => (done.Kind == AppChangeKind.Heal ? "The fix is ready" : "Your idea is built", "Restart Crew to try it."),
                AppChangePhase.Done => ("Pull request opened", done.PrUrl ?? (done.Kind == AppChangeKind.Heal ? "Self heal" : "Idea!")),
                AppChangePhase.Nothing => ("Nothing to fix", "Crew's log shows nothing worth fixing."),
                _ when done.Error == AppChangeRunner.StoppedByUser => (null, null),
                _ => ("The agent stopped", done.Error ?? "It couldn't finish."),
            };
            if (title is not null) App.RunOnUi(() => { if (!App.ChangeShown(id)) Toasts.ShowChange(title, body!, id); });
        });
    }

    /// <summary>The user's clone's origin, for the agent to clone; Crew's GitHub repo when it can't be read.</summary>
    private static string Origin()
    {
        if (Updates.Source is not { } source) return FallbackOrigin;
        try
        {
            var psi = new ProcessStartInfo("git") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "-C", source.Repo, "remote", "get-url", "origin" }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return FallbackOrigin;
            var url = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(10000);
            return p.ExitCode == 0 && url.Length > 0 ? url : FallbackOrigin;
        }
        catch (Exception) { return FallbackOrigin; }
    }
}
