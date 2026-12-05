using Crew.Core.Ai;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.App.Services;

/// <summary>
/// Auto assign, shared by every assignee picker: reads the devs' latest issues and the open issues from Jira, asks
/// the decision provider (Jeff's <see cref="AutoAssign.Function"/>) who fits the issue best, and returns that person.
/// Nothing is assigned here: the picker shows the pick for the lead to confirm.
/// </summary>
public sealed class AutoAssigner(AppHost host)
{
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(5);
    private (DateTimeOffset At, string Team, Dictionary<TeamMember, IReadOnlyList<JiraIssue>> Recent, IReadOnlyList<JiraIssue> Open)? _cache;

    /// <summary>
    /// A picker's <see cref="Views.PeoplePicker.Auto"/>: <paramref name="issue"/> reads the issue as it is at the click
    /// (a title typed so far, the sub-task chosen); the pick comes back with how sure Jeff is ("92%").
    /// </summary>
    public Func<CancellationToken, Task<(string? AccountId, string? Note, string? Problem)>> For(Func<AutoAssign.Issue?> issue) =>
        async ct =>
        {
            if (host.Settings.DecisionProviderInUse() is not { Length: > 0 })
            {
                // No decision model yet: to Settings, at the Decision model row, to choose one.
                App.ShowSettings("Decision");
                return (null, null, null);
            }
            if (issue() is not { } i) return (null, null, "Nothing to assign yet.");
            var (pick, problem) = await PickAsync(i, ct);
            return pick is null ? (null, null, problem) : (pick.Member.AccountId, $"{Math.Round(pick.Confidence * 100):0}%", null);
        };

    /// <summary>The person Jeff picks, or the reason there's none (not set up, unsure, Relay or Jira failed).</summary>
    public async Task<(AutoAssign.Pick? Pick, string? Problem)> PickAsync(AutoAssign.Issue issue, CancellationToken ct)
    {
        if (issue.Title.Trim().Length == 0) return (null, "Add a title first.");
        var settings = host.Settings;
        if (settings.DecisionProviderInUse() is not { Length: > 0 } provider)
            return (null, "Choose a decision model first (Settings → Agentic → Models).");
        var devs = AutoAssign.Devs(settings.Team);
        if (devs.Count == 0) return (null, "Load the team first (Settings → Jira → Team).");

        try
        {
            var (recent, open) = await HistoryAsync(devs, ct);
            var candidates = AutoAssign.Candidates(recent, DateTimeOffset.UtcNow, issue.Key);
            if (candidates.Count == 0) return (null, "No dev has any issue yet to judge by.");
            var keys = AutoAssign.Keys(candidates);
            var prompt = AutoAssign.Prompt(issue, AutoAssign.Project(settings), open, candidates, keys);
            // No mode: a decision provider runs no tools (Relay refuses readonly for one).
            var r = await host.Relay.AskAsync(new AskRequest(prompt, null, provider, AutoAssign.Function, null, null), ct);
            if (r.Error is { Length: > 0 } error) return (null, "Jeff couldn't pick: " + error);
            if (AutoAssign.Read(r.Answer, keys, settings.DecisionMinConfidence) is { } pick)
            {
                Log.Write($"auto assign: {issue.Key ?? "new issue"} -> {pick.Member.DisplayName} ({pick.Confidence:0.00}) of {candidates.Count}");
                return (pick, null);
            }
            Log.Write($"auto assign: {issue.Key ?? "new issue"} unsure: {r.Answer}");
            return (null, "Jeff isn't sure who fits best.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return (null, "Couldn't pick: " + ex.Message); }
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
