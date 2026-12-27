using System.Collections.Concurrent;
using Crew.App.Views;
using Crew.Core.Git;
using Crew.Core.Settings;

namespace Crew.App.Services;

/// <summary>A project's command that merges a pull request, started from a merge button or a phone.</summary>
/// <param name="Id">Its terminal's id.</param>
/// <param name="Unseen">It went to another app (VS Code, the Claude app): Crew can't see it.</param>
internal sealed record MergeRun(string Id, string Name, DateTimeOffset Since, bool Unseen)
{
    /// <summary>How it ended; null while it runs. No code: it was stopped, or its tab was closed.</summary>
    public (DateTimeOffset At, int? Code, bool Stopped)? Ended { get; internal set; }
    /// <summary>What its terminal showed when it ended.</summary>
    public string Last { get; internal set; } = "";
    public bool Running => Ended is null && !Unseen;
}

/// <summary>
/// Starts a project's merge commands and remembers how the last one of each pull request goes, as well as Crew can know
/// it: that its program runs, and how it ended. Whether it merged is GitHub's to say (<see cref="MergeWatch"/>).
/// </summary>
internal static class MergeRuns
{
    private static readonly ConcurrentDictionary<string, MergeRun> Runs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A run started or ended. On any thread.</summary>
    public static event Action? Changed;

    /// <summary>The pull request's last run, for a day after it ended.</summary>
    public static MergeRun? Of(PrDetails pr) => Runs.TryGetValue(PullRequestBoard.SeenKey(pr), out var run) && (run.Running || DateTimeOffset.Now - (run.Ended?.At ?? run.Since) < TimeSpan.FromDays(1)) ? run : null;

    /// <summary>What a run's terminal shows, or showed when it ended.</summary>
    public static string Shown(MergeRun run) => run.Running && Terminals.Find(run.Id) is { } session ? session.Shown(20_000) : run.Last;

    /// <summary>
    /// Runs the command in the pull request's project, in a tab of the bottom panel, with the pull request and the typed
    /// inputs filled in; <see cref="MergeWatch"/> then waits for GitHub to show it merged. An error, or null. On the UI thread.
    /// </summary>
    /// <param name="show">Goes to its tab; false: what the person looks at stays.</param>
    public static string? Start(PrDetails pr, ProjectCommand command, string label, IReadOnlyDictionary<string, string> typed, Action<IReadOnlyList<PrDetails>>? merged, bool show = true)
    {
        var filled = command.In(pr.Repo, MergeMethods.Fill(command.Command, pr.Pr, typed));
        var name = string.IsNullOrWhiteSpace(command.Title) ? label : command.Title;
        filled.Title = $"{name} #{pr.Pr.Number}";
        var terminal = Terminals.NewId();
        MainWindow.OpenDocked(terminal, quiet: !show);
        if (CommandRunner.Run(filled, AppHost.Instance.Settings, terminal, show: show) is { } error) return error;
        // The command's own text isn't its name here: that goes to the phone.
        var run = new MergeRun(terminal, string.IsNullOrWhiteSpace(command.Title) ? "Command" : command.Title.Trim(), DateTimeOffset.Now, AgentApps.Handles(command.Program));
        Runs[PullRequestBoard.SeenKey(pr)] = run;
        if (Terminals.Find(terminal) is { } session)
        {
            session.Changed += () => End(run, session);
            End(run, session); // it may have ended before this listened
        }
        MergeWatch.Start(pr, label, merged);
        Changed?.Invoke();
        return null;
    }

    private static void End(MergeRun run, TerminalSession session)
    {
        lock (run)
        {
            if (session.Running || !run.Running) return;
            run.Last = session.Shown(20_000);
            run.Ended = (DateTimeOffset.Now, session.Stopped ? null : session.ExitCode, session.Stopped || session.ExitCode is null);
        }
        Changed?.Invoke();
    }

    /// <summary>Stops the run's program and all it started. Not for the UI thread.</summary>
    public static void Stop(MergeRun run) => Terminals.Find(run.Id)?.Stop();

    /// <summary>The pull requests hidden on this PC changed. On the UI thread.</summary>
    public static event Action? HiddenChanged;

    /// <summary>Hides a pull request on this PC, or brings it back: saved in Crew's settings, never on GitHub. On the UI thread.</summary>
    public static void Hide(string key, bool hide)
    {
        MergeDialog.Remember(s => { if (hide) s.PrHidden.Add(key); else s.PrHidden.Remove(key); });
        HiddenChanged?.Invoke();
    }
}
