using Crew.Core.Jira;

namespace Crew.Core.Issues;

/// <summary>
/// Which way a status move goes. Stages by name (to do → in progress → review → QA/test → UAT/staging → ready →
/// done), else by status category. "Forward" moves the task to a later stage; blocked/on hold isn't forward.
/// </summary>
public static class Workflow
{
    /// <summary>The moves Jira allows that go forward, the next stage first. Empty at the last stage.</summary>
    public static IReadOnlyList<Transition> Forward(string currentStatus, IReadOnlyList<Transition> transitions)
    {
        var now = Stage(currentStatus, null);
        return transitions
            .Where(t => !t.ToStatus.Equals(currentStatus, StringComparison.OrdinalIgnoreCase) && !Paused(t.ToStatus))
            .Select((t, order) => (t, order, stage: Stage(t.ToStatus, t.ToCategory)))
            .Where(x => x.stage > now)
            .OrderBy(x => x.stage).ThenBy(x => x.order)
            .Select(x => x.t)
            .DistinctBy(t => t.ToStatus, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// The move back to work (an in-progress status) from a later stage such as review or QA, when Jira allows it.
    /// None from to do, in progress or done.
    /// </summary>
    public static Transition? Back(string currentStatus, IReadOnlyList<Transition> transitions)
    {
        var now = Stage(currentStatus, null);
        if (now <= 2 || now >= 9) return null;
        return transitions.FirstOrDefault(t => !t.ToStatus.Equals(currentStatus, StringComparison.OrdinalIgnoreCase)
            && !Paused(t.ToStatus) && Stage(t.ToStatus, t.ToCategory) == 2);
    }

    /// <summary>
    /// Every move Jira allows from the status, the same for every move picker (the board's ⏩ and the issue's Status
    /// tile): forward first (the next stage first), then back to work, then the rest (paused, cancelled…) in Jira's
    /// order. The current status isn't among them; one move per status.
    /// </summary>
    public static IReadOnlyList<Transition> Moves(string currentStatus, IReadOnlyList<Transition> transitions)
    {
        var list = new List<Transition>(Forward(currentStatus, transitions));
        if (Back(currentStatus, transitions) is { } back) list.Add(back);
        list.AddRange(transitions);
        return list.Where(t => !t.ToStatus.Equals(currentStatus, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(t => t.ToStatus, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// The issue property a Jira automation ("Remember status before pause") writes when a task is moved to Paused:
    /// the name of the status it came from. Crew only reads it.
    /// </summary>
    public const string StatusBeforePause = "statusBeforePause";

    /// <summary>A paused status (Paused, On Hold…): the menu offers Resume back to the status saved before the pause.</summary>
    public static bool IsPaused(string status) => Crew.Core.Board.StatusIcons.ByWords(status) == "paused";

    /// <summary>
    /// The move back to the status the task was in before it was paused (<paramref name="saved"/>, read from
    /// <see cref="StatusBeforePause"/>): the move out of the paused status whose target is that status. Null when the
    /// task isn't paused, nothing was saved (paused before the automation), or no move goes there.
    /// </summary>
    public static Transition? Resume(string currentStatus, IReadOnlyList<Transition> transitions, string? saved)
    {
        if (!IsPaused(currentStatus) || string.IsNullOrWhiteSpace(saved)) return null;
        var to = saved.Trim();
        if (to.Equals(currentStatus, StringComparison.OrdinalIgnoreCase)) return null;
        return transitions.FirstOrDefault(t => t.ToStatus.Equals(to, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// What a paused task's menu offers: Resume (back to the status it was paused from) first, then only the moves that
    /// stop work for good (Canceled…), not every status. Without a Resume (nothing saved), every move, as usual.
    /// </summary>
    public static IReadOnlyList<Transition> WhilePaused(IReadOnlyList<Transition> moves, Transition? resume) =>
        resume is null ? moves : [resume, .. moves.Where(m => m.Id != resume.Id && Paused(m.ToStatus) && !IsPaused(m.ToStatus))];

    /// <summary>
    /// After its pull request is merged: the move to QA ("Ready For QA", "QA", "Testing"), a QA status first.
    /// Null when the task is in QA or later already, or Jira offers no such move.
    /// </summary>
    public static Transition? ToQa(string currentStatus, IReadOnlyList<Transition> transitions)
    {
        if (InQaOrLater(currentStatus)) return null;
        return transitions
            .Where(t => IsQa(t.ToStatus) && !Paused(t.ToStatus) && !t.ToStatus.Equals(currentStatus, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(t => t.ToStatus.Contains("qa", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
    }

    /// <summary>The task is in QA, or past it (UAT, ready, done): a merge doesn't move it.</summary>
    public static bool InQaOrLater(string status) => IsQa(status) || Stage(status, null) >= 4;

    private static bool IsQa(string status)
    {
        var s = status.ToLowerInvariant();
        return System.Text.RegularExpressions.Regex.IsMatch(s, @"\bqa\b") || s.Contains("test") || s.Contains("verif");
    }

    private static bool Paused(string status)
    {
        // Work stops there: the same words as the status icons (paused, on hold, blocked, cancelled, duplicate…).
        if (Crew.Core.Board.StatusIcons.ByWords(status) is "paused" or "blocked" or "cancelled" or "duplicate") return true;
        var s = status.ToLowerInvariant();
        return s.Contains("block") || s.Contains("hold") || s.Contains("cancel") || s.Contains("won't") || s.Contains("reject");
    }

    /// <summary>How far along a status is (higher = later).</summary>
    public static double Stage(string status, string? category)
    {
        var s = status.ToLowerInvariant();
        if (s.Contains("done") || s.Contains("closed") || s.Contains("resolved") || s.Contains("complete") || s.Contains("released")) return 9;
        if (s.Contains("ready") || s.Contains("deploy")) return 6;
        if (s.Contains("uat") || s.Contains("staging") || s.Contains("acceptance")) return 5;
        if (s.Contains("qa") || s.Contains("test") || s.Contains("verif")) return 4;
        if (s.Contains("review")) return 3;
        if (s.Contains("to do") || s.Contains("todo") || s.Contains("open") || s.Contains("backlog") || s.Contains("new") || s.Contains("selected")) return 0;
        if (s.Contains("progress") || s.Contains("doing") || s.Contains("develop") || s.Contains("working")) return 2;
        return category?.ToLowerInvariant() switch
        {
            "new" => 0.5,
            "done" => 9,
            _ => 3.5, // an in-progress status the names above don't cover
        };
    }
}
