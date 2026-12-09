using Crew.Core.Issues;
using Crew.Core.Jira;

namespace Crew.Core.Settings;

/// <summary>One user's choices for the status menu from one status: their order (move IDs) and "Back to where it was".</summary>
public class StatusMenuPrefs
{
    /// <summary>Move IDs, first to last. Empty = the default order.</summary>
    public List<string> Order { get; set; } = [];

    /// <summary>Put "Back to &lt;the status before&gt;" first in the menu for this status.</summary>
    public bool BackFirst { get; set; }

    public bool IsDefault => Order.Count == 0 && !BackFirst;
}

/// <summary>
/// One project's status menu, kept in this user's settings only (never in Jira): their choices per "from" status, the
/// last copy of the project's workflow (read by a Jira admin), and the moves Crew has seen per status (for everyone
/// else).
/// </summary>
public class ProjectStatusMenu
{
    public Dictionary<string, StatusMenuPrefs> Statuses { get; set; } = [];
    public ProjectWorkflow? Workflow { get; set; }
    public Dictionary<string, List<Transition>> Seen { get; set; } = [];

    /// <summary>The user's choices for <paramref name="status"/> (any case), null when they kept the default.</summary>
    public StatusMenuPrefs? Prefs(string status) =>
        Statuses.FirstOrDefault(p => p.Key.Equals(status, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>The moves from <paramref name="status"/>: from the workflow copy, else those Crew saw; empty if neither.</summary>
    public IReadOnlyList<Transition> MovesFrom(string status) =>
        Workflow?.MovesFrom(status) is { Count: > 0 } w ? w
            : Seen.FirstOrDefault(p => p.Key.Equals(status, StringComparison.OrdinalIgnoreCase)).Value ?? [];

    /// <summary>The statuses to choose from: the workflow's (main path first), else those Crew saw moves from.</summary>
    public IReadOnlyList<string> StatusNames() => Workflow?.StatusNames() is { Count: > 0 } w ? w : Seen.Keys.ToList();
}

public static class StatusMenus
{
    /// <summary>The project of an issue key (PROJ-12 → PROJ).</summary>
    public static string ProjectOf(string key) => key.Split('-')[0].ToUpperInvariant();

    /// <summary>The project's status menu in <paramref name="s"/> (any case), null when there's none yet.</summary>
    public static ProjectStatusMenu? For(this CrewSettings s, string project) =>
        s.StatusMenus.FirstOrDefault(p => p.Key.Equals(project, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>The project's status menu, made when it's missing.</summary>
    public static ProjectStatusMenu Make(this CrewSettings s, string project)
    {
        if (s.For(project) is { } m) return m;
        return s.StatusMenus[project.ToUpperInvariant()] = new ProjectStatusMenu();
    }

    /// <summary>
    /// Remembers the moves Jira listed from a status (for the Settings list when there's no workflow copy). True when
    /// that changed anything (worth saving).
    /// </summary>
    public static bool See(this CrewSettings s, string project, string status, IReadOnlyList<Transition> moves)
    {
        if (moves.Count == 0) return false;
        var menu = s.Make(project);
        var key = menu.Seen.Keys.FirstOrDefault(k => k.Equals(status, StringComparison.OrdinalIgnoreCase)) ?? status;
        if (menu.Seen.TryGetValue(key, out var had) && had.SequenceEqual(moves)) return false;
        menu.Seen[key] = moves.ToList();
        return true;
    }

    /// <summary>
    /// The icon this user picked for a status (an id from <see cref="Board.StatusIcons.All"/>), null for automatic
    /// (the AI's pick, else the name's words, else the category).
    /// </summary>
    public static string? MyStatusIcon(this CrewSettings s, string status) =>
        s.StatusIconPicks.FirstOrDefault(p => p.Key.Equals(status, StringComparison.OrdinalIgnoreCase)).Value is { } id
            && Board.StatusIcons.All.Any(i => i.Id == id) ? id : null;

    /// <summary>Sets this user's icon for a status; null or empty = automatic again.</summary>
    public static void SetStatusIcon(this CrewSettings s, string status, string? id)
    {
        foreach (var k in s.StatusIconPicks.Keys.Where(k => k.Equals(status, StringComparison.OrdinalIgnoreCase)).ToList()) s.StatusIconPicks.Remove(k);
        if (!string.IsNullOrEmpty(id)) s.StatusIconPicks[status] = id;
    }

    /// <summary>The status menu section a status is in for this user ("Stop" for Paused…), null for none.</summary>
    public static string? MyStatusSection(this CrewSettings s, string status) =>
        s.StatusSections.FirstOrDefault(p => p.Key.Equals(status, StringComparison.OrdinalIgnoreCase)).Value?.Trim() is { Length: > 0 } v ? v : null;

    /// <summary>
    /// The status is in this user's done phase: its status menu section also holds a status whose name says done
    /// ("Finish": Done, Ready for Release). A status in no section, or in one without a done status, isn't.
    /// </summary>
    public static bool InDonePhase(this CrewSettings s, string status)
    {
        if (s.MyStatusSection(status) is not { } section) return false;
        return s.StatusSections.Any(p => p.Value.Trim().Equals(section, StringComparison.OrdinalIgnoreCase)
            && Board.StatusIcons.ByWords(p.Key) == "done");
    }

    /// <summary>Puts a status in a section; null or blank = no section.</summary>
    public static void SetStatusSection(this CrewSettings s, string status, string? section)
    {
        foreach (var k in s.StatusSections.Keys.Where(k => k.Equals(status, StringComparison.OrdinalIgnoreCase)).ToList()) s.StatusSections.Remove(k);
        if (!string.IsNullOrWhiteSpace(section)) s.StatusSections[status] = section.Trim();
    }

    /// <summary>
    /// Moves this user's choices kept under a status's old name to its new one (the workflow's stored name to the one
    /// Jira shows): its icon, its section, and each project's order and moves seen. A choice already under the new
    /// name stays.
    /// </summary>
    public static void RenameStatus(this CrewSettings s, string from, string to)
    {
        static void Move<T>(Dictionary<string, T> d, string from, string to)
        {
            var old = d.Keys.FirstOrDefault(k => k.Equals(from, StringComparison.OrdinalIgnoreCase));
            if (old is null) return;
            if (!d.Keys.Any(k => k.Equals(to, StringComparison.OrdinalIgnoreCase))) d[to] = d[old];
            d.Remove(old);
        }
        Move(s.StatusIconPicks, from, to);
        Move(s.StatusSections, from, to);
        foreach (var menu in s.StatusMenus.Values)
        {
            Move(menu.Statuses, from, to);
            Move(menu.Seen, from, to);
        }
    }

    /// <summary>Sets (or, back at the default, removes) the user's choices for one status.</summary>
    public static void SetPrefs(this CrewSettings s, string project, string status, StatusMenuPrefs? prefs)
    {
        var menu = s.Make(project);
        foreach (var k in menu.Statuses.Keys.Where(k => k.Equals(status, StringComparison.OrdinalIgnoreCase)).ToList()) menu.Statuses.Remove(k);
        if (prefs is { IsDefault: false }) menu.Statuses[status] = prefs;
    }
}
