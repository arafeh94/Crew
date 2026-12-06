using Crew.App.Services;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.App.Views;

/// <summary>
/// The status move picker, one for every place that moves an issue (the board row's ⏩, the issue's Status tile):
/// "Move KEY from Status to", then the statuses it can go to in <see cref="MoveOrder"/>'s order (the next step first),
/// or this user's own order from Settings → Jira → Status menu order, with "Back to &lt;status&gt;" first where they
/// turned it on. Never the status it is in. No tile is highlighted. Picking a tile raises Changed with that move's ID.
/// </summary>
internal static class MovePicker
{
    /// <summary>
    /// The menu from <paramref name="status"/>, out of the moves Jira allows. Reads the issue's history only when
    /// "Back to where it was" is on for this status; a failed read just leaves "Back to" out.
    /// </summary>
    public static async Task<(Transition? Back, IReadOnlyList<Transition> Others)> MenuAsync(string key, string status, IReadOnlyList<Transition> transitions)
    {
        var host = AppHost.Instance;
        StatusMenuStore.See(key, status, transitions);
        var menu = host.Settings.For(StatusMenus.ProjectOf(key));
        var prefs = menu?.Prefs(status);
        string? previous = null;
        if (prefs?.BackFirst == true)
        {
            try { previous = MoveOrder.PreviousStatus(status, await host.Jira.ChangelogAsync(key, CancellationToken.None)); }
            catch (Exception ex) { Log.Write($"moves {key}: couldn't read where it was before {status}: {ex.Message}"); }
        }
        return MoveOrder.Menu(status, transitions, menu?.Workflow, prefs, previous);
    }

    /// <summary>Whether opening the menu on <paramref name="status"/> reads the issue's history first (show it's busy).</summary>
    public static bool ReadsHistory(string key, string status) =>
        AppHost.Instance.Settings.For(StatusMenus.ProjectOf(key))?.Prefs(status)?.BackFirst == true;

    /// <summary>The picker for a menu from <see cref="MenuAsync"/>; null when there is nowhere to go. Tiles are tagged by move ID.</summary>
    public static GridPicker? Build(string key, string status, (Transition? Back, IReadOnlyList<Transition> Others) menu)
    {
        var tiles = Glyphs.Moves(menu.Others);
        if (menu.Back is { } back) tiles.Insert(0, (back.Id, $"Back to {back.ToStatus}", Glyphs.Status(back.ToStatus, back.ToCategory)));
        if (tiles.Count == 0) return null;
        var pick = new GridPicker { Header = $"Move {key} from {status} to", Command = true };
        pick.Set(tiles, "");
        return pick;
    }

    /// <summary>What to say when there is no move to offer.</summary>
    public static string Nowhere(string key, string status) => $"{key} has no status after {status}.";
}
