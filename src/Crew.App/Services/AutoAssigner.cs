using Crew.App.Views;
using Crew.Core.Ai;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.App.Services;

/// <summary>
/// Auto assign, shared by every assignee picker: reads the devs' latest issues and the open issues from Jira, asks
/// Jeff (<see cref="AutoAssign.Function"/>) who fits the issue best, and returns its first choice with how well they
/// fit. Nothing is assigned here: the picker marks the pick for the lead to confirm, and its toast's More opens the
/// run (what Jeff was given, each person's score).
/// </summary>
public sealed class AutoAssigner(AppHost host)
{
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(5);
    private (DateTimeOffset At, string Team, Dictionary<TeamMember, IReadOnlyList<JiraIssue>> Recent, IReadOnlyList<JiraIssue> Open)? _cache;

    /// <summary>
    /// A picker's <see cref="PeoplePicker.Auto"/>: <paramref name="issue"/> reads the issue as it is at the click (a
    /// title typed so far, the sub-task chosen). With Jeff not set up yet, its toast says so with a Settings button.
    /// </summary>
    public Func<CancellationToken, Task<AutoAnswer>> For(Func<AutoAssign.Issue?> issue) =>
        async ct =>
        {
            if (!host.Jeff.Configured) return NotSetUp();
            if (issue() is not { } i) return new(null, null, "Nothing to assign yet.", []);
            var (run, problem) = await RunAsync(i, ct);
            CrewToast.Button[] more = run is null ? [] : [new("More", () => App.OpenAutoAssign(run))];
            var scores = run?.Ranking.ToDictionary(r => r.Candidate.Member.AccountId, r => r.Probability);
            return run?.Pick is { } pick
                ? new(pick.Member.AccountId, pick.Fit, null, more, scores)
                : new(null, null, problem ?? "Jeff didn't name anyone.", more);
        };

    private static AutoAnswer NotSetUp() =>
        new(null, null, "Jeff needs setting up: add its API key.", [new("Settings", () => App.ShowSettings("Decision"))]);

    /// <summary>
    /// A parent picker's <see cref="SearchPicker.Auto"/>: Jeff picks the epic the issue belongs under, from the active
    /// sprint's epics (<see cref="AutoParent"/>). Its toast's More opens what Jeff was given and each epic's score.
    /// </summary>
    public Func<CancellationToken, Task<AutoAnswer>> ForParent(Func<AutoAssign.Issue?> issue) =>
        async ct =>
        {
            if (!host.Jeff.Configured) return NotSetUp();
            if (issue() is not { } i) return new(null, null, "Nothing to place yet.", []);
            var (run, problem) = await RunParentAsync(i, ct);
            CrewToast.Button[] more = run is null ? [] : [new("More", () => App.OpenAutoParent(run))];
            var scores = run?.Ranking.ToDictionary(r => r.Epic.Key, r => r.Probability);
            return run?.Pick is { } pick
                ? new(pick.Epic.Key, pick.Fit, null, more, scores)
                : new(null, null, problem ?? "Jeff didn't name an epic.", more);
        };

    private (DateTimeOffset At, string Projects, IReadOnlyList<DetailedIssue> Issues)? _sprint;

    /// <summary>Asks Jeff for the issue's epic; the run or the reason there's none.</summary>
    public async Task<(AutoParent.Run? Run, string? Problem)> RunParentAsync(AutoAssign.Issue issue, CancellationToken ct)
    {
        if (issue.Title.Trim().Length == 0) return (null, "Add a title first.");
        if (string.Equals(issue.Type, "Epic", StringComparison.OrdinalIgnoreCase)) return (null, "An epic doesn't go under another epic.");
        try
        {
            var open = await host.ParentChoicesAsync(ct);
            var epics = AutoParent.SprintEpics(await SprintAsync(ct), open, issue.Key);
            var from = "the active sprint";
            if (epics.Count == 0) { epics = AutoParent.RecentEpics(open, issue.Key); from = "the most recently updated open epics (no active sprint epics)"; }
            if (epics.Count == 0) return (null, "There's no open epic to put it under.");
            var keys = AutoParent.Keys(epics);
            var answer = await host.Jeff.DecideAsync(AutoParent.Function, AutoParent.Prompt(issue, keys), ct);
            var run = new AutoParent.Run(issue, from, epics, keys, answer, AutoParent.Read(answer, keys), DateTimeOffset.Now);
            Log.Write($"auto parent: {issue.Key ?? "new issue"} -> {run.Pick?.Epic.Key ?? "none"} ({run.Pick?.Confidence:0.00}) of {epics.Count}");
            return (run, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return (null, "Jeff couldn't pick: " + ex.Message); }
    }

    /// <summary>The active sprints' issues with their parents, newest update first; kept 5 minutes. None without sprints.</summary>
    private async Task<IReadOnlyList<DetailedIssue>> SprintAsync(CancellationToken ct)
    {
        var projects = string.Join(", ", host.Settings.ProjectKeys.Select(k => '"' + k + '"'));
        if (_sprint is { } s && s.Projects == projects && DateTimeOffset.UtcNow - s.At < Fresh) return s.Issues;
        IReadOnlyList<DetailedIssue> issues;
        try
        {
            issues = await host.Jira.SearchDetailedAsync($"project in ({projects}) AND sprint in openSprints() ORDER BY updated DESC", ct, 0, 300);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Write("auto parent: no sprint to read: " + ex.Message); // e.g. a project without sprints
            issues = [];
        }
        _sprint = (DateTimeOffset.UtcNow, projects, issues);
        return issues;
    }

    /// <summary>Asks Jeff; the run (what it was given and answered) or the reason there's none.</summary>
    public async Task<(AutoAssign.Run? Run, string? Problem)> RunAsync(AutoAssign.Issue issue, CancellationToken ct)
    {
        if (issue.Title.Trim().Length == 0) return (null, "Add a title first.");
        var settings = host.Settings;
        var devs = AutoAssign.Devs(settings.Team);
        if (devs.Count == 0) return (null, "Auto picks from your devs: put them in a group named Dev (Settings → Jira → Team).");

        try
        {
            var (recent, open) = await HistoryAsync(devs, ct);
            var candidates = AutoAssign.Candidates(recent, DateTimeOffset.UtcNow, issue.Key);
            if (candidates.Count == 0) return (null, "No dev has any issue yet to judge by.");
            var keys = AutoAssign.Keys(candidates);
            var project = AutoAssign.Project(settings);
            var prompt = AutoAssign.Prompt(issue, project, open, candidates, keys);
            var answer = await host.Jeff.DecideAsync(AutoAssign.Function, prompt, ct);
            var run = new AutoAssign.Run(issue, project, AutoAssign.OpenLines(issue, open), candidates, keys, answer,
                AutoAssign.Read(answer, keys), "jeff", DateTimeOffset.Now);
            Log.Write($"auto assign: {issue.Key ?? "new issue"} -> {run.Pick?.Member.DisplayName ?? "nobody"} ({run.Pick?.Confidence:0.00}) of {candidates.Count}");
            return (run, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return (null, "Jeff couldn't pick: " + ex.Message); }
    }

    /// <summary>Each dev's latest issues (one search each, side by side) and the open issues; kept 5 minutes.</summary>
    private async Task<(IReadOnlyDictionary<TeamMember, IReadOnlyList<JiraIssue>>, IReadOnlyList<JiraIssue>)> HistoryAsync(
        IReadOnlyList<TeamMember> devs, CancellationToken ct)
    {
        var team = string.Join(",", devs.Select(d => d.AccountId));
        if (_cache is { } c && c.Team == team && DateTimeOffset.UtcNow - c.At < Fresh) return (c.Recent, c.Open);
        var projects = string.Join(", ", host.Settings.ProjectKeys.Select(k => '"' + k + '"'));
        var searches = devs.Select(async d => (d, await host.Jira.SearchAsync(
            $"project in ({projects}) AND assignee = \"{d.AccountId}\" ORDER BY updated DESC", ct, AutoAssign.RecentPerPerson + 1))).ToList();
        var open = host.Jira.SearchAsync($"project in ({projects}) AND statusCategory != Done ORDER BY updated DESC", ct, 40);
        var recent = (await Task.WhenAll(searches)).ToDictionary(x => x.d, x => x.Item2);
        var openIssues = await open;
        _cache = (DateTimeOffset.UtcNow, team, recent, openIssues);
        return (recent, openIssues);
    }
}
