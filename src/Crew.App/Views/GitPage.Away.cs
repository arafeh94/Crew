using Crew.App.Services;
using Crew.Core.Git;

namespace Crew.App.Views;

/// <summary>
/// Spec 7, leave it running: a thread that ends while Crew is behind other windows says so on Windows (a click opens
/// it): done as a passing note, waiting for you or failed kept in the Inbox too. The Git button counts the threads at
/// work, or shows a dot while some wait for you.
/// </summary>
internal sealed partial class GitPage
{
    /// <summary>Threads at work and threads waiting for you, after each change (the Git button's mark).</summary>
    public event Action<int, int>? ThreadsAtWork;

    /// <summary>Where each thread changed this session stands, by repo|id (agents' threads aside: their thread counts).</summary>
    private readonly Dictionary<string, string> _standing = [];

    private void ThreadStateChanged(string repo, GitThread? before, GitThread now)
    {
        if (now.ParentId is not null) return;
        var cameBack = before is { IsWorking: true } && !now.IsWorking;
        // Waiting counts when Claude handed it back (a list opened to work through isn't news).
        _standing[repo + "|" + now.Id] = now.State == GitThreadState.Waiting && !cameBack ? "" : now.State;
        ThreadsAtWork?.Invoke(_standing.Values.Count(s => s == GitThreadState.Working), _standing.Values.Count(s => s == GitThreadState.Waiting));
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
