using Crew.App.Services;
using Crew.Core.Git;

namespace Crew.App.Views;

/// <summary>
/// Spec 7, leave it running: a thread that ends while Crew is behind other windows says so on Windows (a click opens
/// it): done as a passing note, waiting for you or failed kept in the Inbox too.
/// </summary>
internal sealed partial class GitPage
{
    private void ThreadStateChanged(string repo, GitThread? before, GitThread now)
    {
        if (now.ParentId is not null) return;
        var cameBack = before is { IsWorking: true } && !now.IsWorking;
        if (!cameBack || WindowHelpers.CrewInFront || now.State == GitThreadState.Stopped) return;
        var (title, keep) = now.State switch
        {
            GitThreadState.Waiting => ("Waiting for you: " + now.Title, true),
            GitThreadState.Failed => ("Failed: " + now.Title, true),
            _ => ("Done: " + now.Title, false),
        };
        Toasts.ShowThread(repo, now.Id, title, now.Status is { Length: > 0 } s ? $"{Name(repo)} \u00B7 {s}" : Name(repo), keep);
    }
}
