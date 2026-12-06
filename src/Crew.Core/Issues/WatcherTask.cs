using System.Text.Json;
using System.Text.RegularExpressions;

namespace Crew.Core.Issues;

/// <summary>A project an @claude task can name: its folder name and what kind of code it holds.</summary>
public record ClaudeProject(string Name, string Kind);

/// <summary>The projects and base branches an @claude task asks for, as settings spell them.</summary>
public record ClaudePicks(IReadOnlyList<string> Projects, IReadOnlyList<string> Bases);

/// <summary>
/// @claude in the New issue note (Settings → Projects → "Claude tasks"): a task for the user's own Jira watcher. Its
/// title starts with "@claude " and its description ends with "projects:" and "bases:" lines the watcher reads. The AI
/// picks the projects and branches; Crew's code writes and checks the lines.
/// </summary>
public static partial class WatcherTask
{
    public const string Handle = "claude";
    public const string TitlePrefix = "@claude ";

    /// <summary>
    /// The note asks for @claude while "Claude tasks" is off, and no teammate answers to @claude: the note can't do what
    /// it asks until the switch is on.
    /// </summary>
    public static bool AskedWhileOff(string note, NoteContext ctx) =>
        !ctx.Watcher && MentionRx().IsMatch(note) && NoteTokens.Resolve(Handle, ctx) is null;

    [GeneratedRegex(@"(?<![\w@])@claude\b", RegexOptions.IgnoreCase)]
    private static partial Regex MentionRx();

    /// <summary>One entry per project folder, named by the folder, with the kind of code found in it.</summary>
    public static IReadOnlyList<ClaudeProject> Projects(IEnumerable<string> paths) =>
        paths.Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim().TrimEnd('\\', '/'))
            .Select(p => new ClaudeProject(Path.GetFileName(p), Kind(p)))
            .Where(p => p.Name.Length > 0)
            .DistinctBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>What the folder holds, from its top-level files ("Django backend", "React web app"…).</summary>
    public static string Kind(string folder)
    {
        try
        {
            bool Has(string name) => File.Exists(Path.Combine(folder, name));
            if (Has("manage.py")) return "Django backend";
            if (Has("package.json"))
            {
                var json = File.ReadAllText(Path.Combine(folder, "package.json"));
                foreach (var (dep, kind) in new[] { ("\"next\"", "Next.js web app"), ("\"react\"", "React web app"), ("\"vue\"", "Vue web app"),
                             ("\"@angular/core\"", "Angular web app"), ("\"express\"", "Node backend") })
                    if (json.Contains(dep, StringComparison.Ordinal)) return kind;
                return "JavaScript project";
            }
            if (Has("pyproject.toml") || Has("requirements.txt")) return "Python project";
            if (Has("Cargo.toml")) return "Rust project";
            if (Has("go.mod")) return "Go project";
            if (Directory.EnumerateFiles(folder, "*.sln").Any() || Directory.EnumerateFiles(folder, "*.csproj").Any()) return ".NET project";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return "project";
    }

    /// <summary>"@claude " and the title (a title that already has the prefix keeps one).</summary>
    public static string Title(string summary) => TitlePrefix + Prefix().Replace(summary.Trim(), "").Trim();

    /// <summary>The title is an @claude task's: it starts with "@claude" as a whole word.</summary>
    public static bool IsTitle(string? title) => title is not null && Prefix().IsMatch(title.TrimStart());

    /// <summary>
    /// Line ends as \n: a WinUI TextBox gives its text with \r between lines, and Regex's multiline ^ and $ only know \n,
    /// so the box's whole description read as one line and its "projects:" line was never found.
    /// </summary>
    private static string Unix(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>The two lines the watcher reads.</summary>
    public static string Lines(ClaudePicks p) => $"projects: {string.Join(", ", p.Projects)}\nbases: {string.Join(", ", p.Bases)}";

    /// <summary>The description with its projects/bases lines replaced by <paramref name="p"/>'s, at the end.</summary>
    public static string WithLines(string description, ClaudePicks p)
    {
        var kept = Line().Replace(Unix(description), "").TrimEnd();
        return (kept.Length > 0 ? kept + "\n\n" : "") + Lines(p);
    }

    /// <summary>
    /// The AI's picks checked against settings: names as settings spell them, once each, in settings' order. No project:
    /// the only one when there's one. No branch: the least released (the last base branch).
    /// </summary>
    public static (ClaudePicks? Picks, string? Error) Check(IEnumerable<string>? projects, IEnumerable<string>? bases,
        IReadOnlyList<ClaudeProject> known, IReadOnlyList<string> baseBranches)
    {
        if (known.Count == 0) return (null, "Add your project folders in Settings → Projects first.");
        if (baseBranches.Count == 0) return (null, "Add base branches in Settings → Projects first.");
        var names = known.Select(k => k.Name).ToList();

        var wanted = Clean(projects);
        if (wanted.FirstOrDefault(w => !names.Contains(w, StringComparer.OrdinalIgnoreCase)) is { } badProject)
            return (null, $"Unknown project \"{badProject}\". Projects: {string.Join(", ", names)}.");
        var pickedProjects = names.Where(n => wanted.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        if (pickedProjects.Count == 0)
        {
            if (names.Count > 1) return (null, $"Say which project in the note: {string.Join(", ", names)}.");
            pickedProjects = [names[0]];
        }

        var branches = Clean(bases);
        if (branches.FirstOrDefault(b => !baseBranches.Contains(b, StringComparer.OrdinalIgnoreCase)) is { } badBase)
            return (null, $"Unknown branch \"{badBase}\". Branches: {string.Join(", ", baseBranches)}.");
        var pickedBases = baseBranches.Where(b => branches.Contains(b, StringComparer.OrdinalIgnoreCase)).ToList();
        if (pickedBases.Count == 0) pickedBases = [baseBranches[^1]];

        return (new ClaudePicks(pickedProjects, pickedBases), null);
    }

    /// <summary>The picks a description's lines name, for the check before Create (the lines may have been edited).</summary>
    public static (ClaudePicks? Picks, string? Error) Read(string description, IReadOnlyList<ClaudeProject> known, IReadOnlyList<string> baseBranches)
    {
        string? projects = null, bases = null;
        foreach (Match m in Line().Matches(Unix(description)))
        {
            var key = m.Groups[1].Value.ToLowerInvariant();
            if (key.StartsWith("project", StringComparison.Ordinal)) projects = m.Groups[2].Value;
            else bases = m.Groups[2].Value;
        }
        if (projects is null) return (null, "An @claude task needs a \"projects:\" line in the description.");
        if (bases is null) return (null, "An @claude task needs a \"bases:\" line in the description.");
        var p = Split(projects);
        if (p.Count == 0) return (null, "The \"projects:\" line is empty.");
        var b = Split(bases);
        if (b.Count == 0) return (null, "The \"bases:\" line is empty.");
        return Check(p, b, known, baseBranches);
    }

    /// <summary>What the AI is told about an @claude task, before the note.</summary>
    public static string PromptPart(IReadOnlyList<ClaudeProject> known, IReadOnlyList<string> baseBranches)
    {
        var lines = new List<string>
        {
            "This task is for a coding agent, which works from the title and description alone and opens pull requests:",
            "name the behaviour to change precisely, and the screens, endpoints or files when the note names them.",
            "Never write the projects or branches in the description: Crew adds them.",
            "Also return:",
            "- projects: the projects the work changes, by exact name, from this list (a change to an API and the screen that uses it needs both):",
        };
        lines.AddRange(known.Select(k => $"  - {k.Name}: {k.Kind}"));
        lines.Add($"- bases: the branches to open pull requests against, from this list, ordered from the release to the least released: {string.Join(" -> ", baseBranches)}.");
        lines.Add($"  Pick the ones the note asks for (a release or hotfix can need several). When the note names none, pick only the least released one ({baseBranches[^1]}).");
        return string.Join("\n", lines);
    }

    /// <summary>The New issue draft's JSON shape, plus the projects and bases lists.</summary>
    public static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["summary", "description", "points", "days", "projects", "bases"],
          "properties": {
            "summary": { "type": "string" },
            "description": { "type": "string" },
            "points": { "type": "integer", "enum": [1, 2, 3, 5, 8, 13, 21] },
            "days": { "type": "integer", "minimum": 1, "maximum": 30 },
            "projects": { "type": "array", "items": { "type": "string" } },
            "bases": { "type": "array", "items": { "type": "string" } }
          }
        }
        """).RootElement.Clone();

    private static List<string> Clean(IEnumerable<string>? values) =>
        (values ?? []).Select(v => v.Trim().Trim('`', '*', '"', '\'').Trim()).Where(v => v.Length > 0).ToList();

    private static List<string> Split(string line) => Clean(line.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries));

    [GeneratedRegex(@"^@claude\b[\s:,\-]*", RegexOptions.IgnoreCase)]
    private static partial Regex Prefix();

    /// <summary>A "projects:" or "bases:" line (also project:/base:), with markdown bullets, bold or backticks around it.</summary>
    [GeneratedRegex(@"^[ \t]*(?:[-*][ \t]+)?[`*]*(projects?|bases?)[`*]*[ \t]*:[ \t]*(.*?)[ \t]*\r?$\n?", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Line();
}
