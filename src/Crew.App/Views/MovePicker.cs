using Crew.Core.Issues;
using Crew.Core.Jira;

namespace Crew.App.Views;

/// <summary>
/// The status move picker, one for every place that moves an issue (the board row's ⏩, the issue's Status tile):
/// "Move KEY from Status to", then the statuses it can go to (<see cref="Workflow.Moves"/>: forward first, the next
/// one first), never the status it is in. No tile is highlighted: none is chosen until it's clicked. Picking a tile raises Changed with that move's name.
/// </summary>
internal static class MovePicker
{
    /// <summary>The moves to offer from <paramref name="status"/>, out of the moves Jira allows.</summary>
    public static IReadOnlyList<Transition> Moves(string status, IReadOnlyList<Transition> transitions) => Workflow.Moves(status, transitions);

    /// <summary>
    /// A paused task's move back to the status it was paused from: the name a Jira automation saved in the
    /// statusBeforePause issue property (<see cref="Workflow.Resume"/>). Null when it isn't paused, nothing was saved
    /// or the property can't be read (the menu then shows the usual moves).
    /// </summary>
    public static async Task<Transition?> ResumeAsync(string key, string status, IReadOnlyList<Transition> transitions)
    {
        if (!Workflow.IsPaused(status)) return null;
        try
        {
            var saved = await Crew.App.Services.AppHost.Instance.Jira.IssuePropertyAsync(key, Workflow.StatusBeforePause, CancellationToken.None);
            return Workflow.Resume(status, transitions, saved);
        }
        catch (Exception ex)
        {
            Crew.App.Services.Log.Write($"moves {key}: couldn't read the status before the pause: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// The picker for <paramref name="moves"/> (from <see cref="Moves"/>), with "Resume → status" first when the task
    /// was paused from a status it can go back to; null when there is nowhere to go. Tiles are tagged by move ID.
    /// </summary>
    public static GridPicker? Build(string key, string status, IReadOnlyList<Transition> moves, Transition? resume = null)
    {
        // Paused with a status to go back to: Resume first, then only the moves that stop work (Workflow.WhilePaused).
        var shown = Workflow.WhilePaused(moves, resume);
        var tiles = Glyphs.Moves(shown.Where(m => resume is null || m.Id != resume.Id).ToList());
        if (resume is not null) tiles.Insert(0, (resume.Id, $"Resume → {resume.ToStatus}", Glyphs.Status(resume.ToStatus, resume.ToCategory)));
        if (tiles.Count == 0) return null;
        var pick = new GridPicker { Header = $"Move {key} from {status} to", Command = true };
        pick.Set(tiles, "");
        return pick;
    }

    /// <summary>What to say when there is no move to offer.</summary>
    public static string Nowhere(string key, string status) => $"{key} has no status after {status}.";
}
