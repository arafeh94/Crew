using Crew.App.Services;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.App.Views;

/// <summary>
/// The status move picker, one for every place that moves an issue (the board row's ⏩, the issue's Status tile):
/// the statuses it can go to in <see cref="MoveOrder"/>'s order (the next step first),
/// or this user's own order from Settings → Jira → Status menu order, with "Back to &lt;status&gt;" first where they
/// turned it on. Never the status it is in. No tile is highlighted. Picking a tile raises Changed with that move's ID.
/// </summary>
internal static class MovePicker
{
    /// <summary>
    /// The menu from <paramref name="status"/>, out of the moves Jira allows. Reads the issue's history only when
    /// "Back to where it was" is on for this status; a failed read just leaves "Back to" out.
    /// </summary>
    public static async Task<Menu> MenuAsync(string key, string status, IReadOnlyList<Transition> transitions)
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
        var (back, others) = MoveOrder.Menu(status, transitions, menu?.Workflow, prefs, previous);
        return new Menu(back, MoveOrder.Grouped(others, s => host.Settings.MyStatusSection(s)));
    }

    /// <summary>A status menu: "Back to" (or null), then the moves in their sections (no section first, untitled).</summary>
    public sealed record Menu(Transition? Back, IReadOnlyList<(string Section, IReadOnlyList<Transition> Moves)> Groups);

    /// <summary>Whether opening the menu on <paramref name="status"/> reads the issue's history first (show it's busy).</summary>
    public static bool ReadsHistory(string key, string status) =>
        AppHost.Instance.Settings.For(StatusMenus.ProjectOf(key))?.Prefs(status)?.BackFirst == true;

    /// <summary>
    /// The picker for a menu from <see cref="MenuAsync"/>; null when there is nowhere to go. Tiles are tagged by move ID.
    /// <paramref name="command"/>: a pick moves at once (the issue's status); otherwise it's a choice kept for later (Update Jira).
    /// </summary>
    public static GridPicker? Build(string key, string status, Menu menu, bool command = true)
    {
        // Labels from every move at once: two moves to one status are told apart by name, whatever their section.
        var all = menu.Groups.SelectMany(g => g.Moves).ToList();
        var labelled = Glyphs.Moves(all);
        var tiles = new List<(string Tag, string Label, string Glyph)>();
        var sections = new List<(string Title, int Count)>();
        if (menu.Back is { } back)
        {
            tiles.Add((back.Id, $"Back to {back.ToStatus}", Glyphs.Status(back.ToStatus, back.ToCategory)));
            sections.Add(("", 1));
        }
        var at = 0;
        foreach (var (section, moves) in menu.Groups)
        {
            tiles.AddRange(labelled.Skip(at).Take(moves.Count));
            at += moves.Count;
            if (section.Length == 0 && sections.Count == 1 && menu.Back is not null) sections[0] = ("", 1 + moves.Count); // "Back to" sits with the unsectioned moves
            else sections.Add((section, moves.Count));
        }
        if (tiles.Count == 0) return null;
        var pick = new GridPicker { Command = command, Sections = sections, Placeholder = command ? null : "Move to" };
        pick.Set(tiles, "");
        return pick;
    }

    /// <summary>What to say when there is no move to offer.</summary>
    public static string Nowhere(string key, string status) => $"{key} has no status after {status}.";
}
