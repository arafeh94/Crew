using Crew.App.Views;
using Crew.Core.Git;

namespace Crew.App.Services;

/// <summary>
/// After a merge command (a project command used as a merge method) starts: Crew doesn't know when or whether it
/// merges, so it asks GitHub every minute, for up to 6 hours. Merged: the same follow-up as Crew's own merges (the
/// task to QA when Jira allows it, the notification, a fetch). Closed without merging: it stops, nothing changes.
/// </summary>
public static class MergeWatch
{
    private static readonly PullRequests Prs = new(new ProcessGitRunner("gh"));
    private static readonly HashSet<string> Watching = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1), For = TimeSpan.FromHours(6);

    /// <param name="by">The command's title, for the notification.</param>
    /// <param name="merged">Called on the UI thread once GitHub shows it merged.</param>
    public static void Start(PrDetails pr, string by, Action<IReadOnlyList<PrDetails>>? merged)
    {
        var key = $"{pr.Repo}#{pr.Pr.Number}";
        lock (Watching) if (!Watching.Add(key)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var until = DateTime.UtcNow + For;
                while (DateTime.UtcNow < until)
                {
                    await Task.Delay(Every);
                    PrDetails? now;
                    try { now = await Prs.DetailsAsync(pr.Repo, pr.Pr.Number, CancellationToken.None); }
                    catch (Exception ex) { Log.Write($"merge watch {key}: {ex.Message}"); continue; }
                    if (now is null) continue;
                    if (now.State.Equals("CLOSED", StringComparison.OrdinalIgnoreCase)) { Log.Write($"merge watch {key}: closed without merging"); return; }
                    if (!now.State.Equals("MERGED", StringComparison.OrdinalIgnoreCase)) continue;
                    await MergeDialog.AfterMergeAsync(now, $"#{now.Pr.Number} merged into {now.Pr.Base}", by, await ToQaAsync(now));
                    if (merged is not null) App.RunOnUi(() => merged([now]));
                    return;
                }
                Log.Write($"merge watch {key}: not merged after {For.TotalHours} hours, stopped watching");
            }
            finally { lock (Watching) Watching.Remove(key); }
        });
    }

    /// <summary>The task's move to QA, when the pull request names one and Jira allows the move. Never throws.</summary>
    internal static async Task<(string Key, Crew.Core.Jira.Transition Move)?> ToQaAsync(PrDetails pr)
    {
        if (PullRequests.IssueKeyOf(pr.Pr) is not { } key) return null;
        try
        {
            var jira = AppHost.Instance.Jira;
            var status = (await jira.GetIssueAsync(key, CancellationToken.None)).Status;
            var qa = Crew.Core.Issues.Workflow.ToQa(status, await jira.TransitionsAsync(key, CancellationToken.None));
            return qa is null ? null : (key, qa);
        }
        catch (Exception ex)
        {
            Log.Write($"merge watch {pr.Repo}#{pr.Pr.Number}: {key} moves: {ex.Message}");
            return null;
        }
    }
}
