namespace Crew.Core.Terminal;

/// <summary>
/// A terminal open in Crew, as an agent sees it: its id, its name, whether it's still running, and its project (the
/// project whose folder it started in; null for one started elsewhere).
/// </summary>
public sealed record TerminalInfo(string Id, string Title, bool Running, int? ExitCode, string? Project = null)
{
    public string State => Running ? "running" : ExitCode is { } code ? $"ended ({code})" : "not running";
}

/// <summary>
/// What an agent reads of Crew's terminals (the terminal_output tool): the list, and a terminal's output as numbered
/// lines, the last ones or those matching a filter. A ▶ run's server log is read this way.
/// </summary>
public static class TerminalOutput
{
    public const int DefaultLines = 200, MaxLines = 2000;

    /// <summary>The terminals by project (those of no project last), each with its id, name and state.</summary>
    public static string List(IReadOnlyList<TerminalInfo> terminals, string? project = null)
    {
        if (terminals.Count == 0) return project is null ? "No terminal is open in Crew." : $"No terminal of {project} is open in Crew.";
        var groups = terminals.GroupBy(t => t.Project).OrderBy(g => g.Key is null).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
        return "Crew's terminals (read one by its id, or words of its name, with its project):\n" + string.Join("\n", groups.Select(g =>
            (g.Key ?? "No project") + ":\n" + string.Join("\n", g.Select(t => $"  {t.Id}  {t.Title}  [{t.State}]"))));
    }

    /// <summary>
    /// The project whose folder holds <paramref name="folder"/> (the deepest one), by its folder name; null for none.
    /// </summary>
    public static string? ProjectOf(string? folder, IEnumerable<string> projects)
    {
        if (string.IsNullOrWhiteSpace(folder)) return null;
        static string Norm(string p) => p.Replace('/', '\\').TrimEnd('\\') + "\\";
        var f = Norm(folder);
        var best = projects.Where(p => !string.IsNullOrWhiteSpace(p) && f.StartsWith(Norm(p), StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => Norm(p).Length).FirstOrDefault();
        return best is null ? null : Path.GetFileName(best.Replace('/', '\\').TrimEnd('\\'));
    }

    /// <summary>The terminals of a project named by its folder name (or words of it); all of them for none.</summary>
    public static IReadOnlyList<TerminalInfo> OfProject(IReadOnlyList<TerminalInfo> terminals, string? project) =>
        string.IsNullOrWhiteSpace(project) ? terminals
            : terminals.Where(t => t.Project is { } p && (string.Equals(p, project.Trim(), StringComparison.OrdinalIgnoreCase)
                || p.Contains(project.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();

    /// <summary>
    /// The terminal to read when only a project was named: its only one, or its only running one; null when that's
    /// not clear (the list is shown instead).
    /// </summary>
    public static TerminalInfo? Only(IReadOnlyList<TerminalInfo> terminals) =>
        terminals.Count == 1 ? terminals[0] : terminals.Count(t => t.Running) == 1 ? terminals.Single(t => t.Running) : null;

    /// <summary>The terminal named by its id, else by words of its name (a running one first); null when none fits.</summary>
    public static TerminalInfo? Find(IReadOnlyList<TerminalInfo> terminals, string name)
    {
        name = name.Trim();
        if (terminals.FirstOrDefault(t => string.Equals(t.Id, name, StringComparison.OrdinalIgnoreCase)) is { } byId) return byId;
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return terminals.Where(t => words.All(w => t.Title.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(t => t.Running).FirstOrDefault();
    }

    /// <summary>
    /// The output's last <paramref name="lines"/> lines, or with <paramref name="filter"/> the last ones holding it (any
    /// case), each with its line number in what's kept, so the agent can ask again around one.
    /// </summary>
    public static string Read(TerminalInfo t, string output, int lines = DefaultLines, string? filter = null)
    {
        lines = Math.Clamp(lines <= 0 ? DefaultLines : lines, 1, MaxLines);
        var all = output.Split('\n').Select(l => l.TrimEnd()).ToList();
        while (all.Count > 0 && all[^1].Length == 0) all.RemoveAt(all.Count - 1);
        var numbered = all.Select((text, i) => (No: i + 1, Text: text));
        var hasFilter = !string.IsNullOrWhiteSpace(filter);
        if (hasFilter) numbered = numbered.Where(l => l.Text.Contains(filter!.Trim(), StringComparison.OrdinalIgnoreCase));
        var picked = numbered.ToList();
        var shown = picked.Skip(Math.Max(0, picked.Count - lines)).ToList();
        var head = $"{t.Title} ({t.Id}, {t.State}): " + (hasFilter
            ? $"{picked.Count} of {all.Count} lines hold \"{filter!.Trim()}\"" + (shown.Count < picked.Count ? $", the last {shown.Count} shown" : "")
            : shown.Count < all.Count ? $"the last {shown.Count} of {all.Count} lines" : $"{all.Count} lines");
        if (shown.Count == 0) return head + ".";
        var width = shown[^1].No.ToString().Length;
        return head + ":\n" + string.Join("\n", shown.Select(l => l.No.ToString().PadLeft(width) + "  " + l.Text));
    }
}
