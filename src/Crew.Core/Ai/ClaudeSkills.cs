using System.Text.RegularExpressions;

namespace Crew.Core.Ai;

/// <summary>A command typed after "/" in Ask Claude: Crew's own (run in Crew) or a Claude skill (sent to Claude).</summary>
public record SlashCommand(string Name, string Description, bool Crew);

/// <summary>
/// The "/" commands Ask Claude offers (design S1): Crew's own (/new, /clear, /threads, /model, /btw), then Claude's skills, read
/// from SKILL.md files: the repo's .claude/skills, the skills of the Claude profile the Relay provider runs with
/// (its CLAUDE_CONFIG_DIR, else ~/.claude), and Claude Code's built-in review skills.
/// </summary>
public static partial class ClaudeSkills
{
    public static readonly IReadOnlyList<SlashCommand> CrewCommands =
    [
        new("new", "Start a new thread", true),
        new("clear", "Start a new thread", true),
        new("threads", "Show or hide the conversations", true),
        new("model", "Pick the model, from a fresh list", true),
        new("btw", "Ask on the side, while Claude works", true),
    ];

    public static readonly IReadOnlyList<SlashCommand> BuiltIn =
    [
        new("code-review", "Review the changes for bugs", false),
        new("simplify", "Clean up the changed code", false),
        new("security-review", "Security review of the changes", false),
    ];

    /// <summary>The skills in these folders (each skill a folder holding SKILL.md), by the name its front matter gives.</summary>
    public static IReadOnlyList<SlashCommand> Read(IEnumerable<string> skillDirs)
    {
        var found = new List<SlashCommand>();
        foreach (var dir in skillDirs.Where(Directory.Exists))
        {
            foreach (var folder in Directory.EnumerateDirectories(dir).Order(StringComparer.OrdinalIgnoreCase))
            {
                var file = Path.Combine(folder, "SKILL.md");
                if (!File.Exists(file)) continue;
                try { if (Parse(File.ReadAllText(file), Path.GetFileName(folder)) is { } s) found.Add(s); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        return found;
    }

    /// <summary>A skill from its SKILL.md: the front matter's name (else the folder's) and the first line of its description.</summary>
    public static SlashCommand? Parse(string skillMd, string folder)
    {
        var front = FrontMatter().Match(skillMd);
        if (!front.Success) return new SlashCommand(folder, "", false);
        string Field(string key) => Regex.Match(front.Groups[1].Value, $@"^{key}:\s*(.*)$", RegexOptions.Multiline) is { Success: true } m
            ? m.Groups[1].Value.Trim().Trim('"', '\'') : "";
        var name = Field("name") is { Length: > 0 } n ? n : folder;
        var description = Field("description");
        if (description.Length > 90) description = description[..89].TrimEnd() + "…";
        return new SlashCommand(name, description, false);
    }

    /// <summary>The Claude profile a Relay provider runs with: its CLAUDE_CONFIG_DIR, else ~/.claude.</summary>
    public static string ConfigDir(string? providerToml, string home)
    {
        if (providerToml is not null && ConfigDirLine().Match(providerToml) is { Success: true } m) return m.Groups[1].Value.Replace('/', Path.DirectorySeparatorChar);
        return Path.Combine(home, ".claude");
    }

    /// <summary>Every command, Crew's first, a name once (a repo's skill wins over a profile's of the same name).</summary>
    public static IReadOnlyList<SlashCommand> All(IEnumerable<SlashCommand> skills) =>
        CrewCommands.Concat(skills.Concat(BuiltIn).DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase)).ToList();

    /// <summary>The commands whose name starts with what follows the "/" (all of them for a bare "/").</summary>
    public static IReadOnlyList<SlashCommand> Matching(IReadOnlyList<SlashCommand> all, string partial) =>
        all.Where(c => c.Name.StartsWith(partial, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>"/name rest" as typed: the command and what follows it, or null when the text isn't one of these commands.</summary>
    public static (SlashCommand Command, string Args)? Typed(string text, IReadOnlyList<SlashCommand> all)
    {
        var t = text.TrimStart();
        if (!t.StartsWith('/')) return null;
        var end = t.IndexOfAny([' ', '\n', '\r', '\t']);
        var name = end < 0 ? t[1..] : t[1..end];
        if (all.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } c) return null;
        return (c, end < 0 ? "" : t[end..].Trim());
    }

    /// <summary>What Claude is asked for a skill: to use it (its Skill tool), on what's on screen, with what was typed after it.</summary>
    public static string Request(SlashCommand skill, string args) =>
        $"Use the {skill.Name} skill (the Skill tool) on the branch on screen." + (args.Length > 0 ? " " + args : "")
        // Other providers don't have it, nor does Claude in Read only: the same review, by Crew's own steps.
        + (skill.Name.Equals("code-review", StringComparison.OrdinalIgnoreCase)
            ? "\n\nIf you have no Skill tool or no such skill, don't say so: review the branch's changes against its base branch, and what isn't committed, yourself, without changing anything:\n"
                + Git.ReviewMethod.Steps + "\nReport what you kept, most serious first, each with file:line, what goes wrong and the fix."
            : "");

    [GeneratedRegex(@"\A\s*---\r?\n(.*?)\r?\n---", RegexOptions.Singleline)]
    private static partial Regex FrontMatter();

    [GeneratedRegex(@"^\s*CLAUDE_CONFIG_DIR\s*=\s*""([^""]+)""", RegexOptions.Multiline)]
    private static partial Regex ConfigDirLine();
}
