using System.Text;

namespace Crew.Core.Handlers;

/// <summary>An installed handler's skill: its name, the files it takes (".figcraft", "Dockerfile", ".env…") and its skill.md.</summary>
public sealed record FileSkill(string Slug, string Name, IReadOnlyList<string> Takes, string Path);

/// <summary>
/// File skills: a Marketplace handler can ship a skill.md beside its meta.json that tells an AI agent how to read,
/// create and change its kind of file (FigCraft's document format, the SQL viewer's database). Only installed handlers
/// count, so a skill comes and goes with its handler. Ask Claude's prompt lists them with their paths (any agent that
/// reads files can open one) and carries the open file's in full; Crew's MCP tool get_file_skill gives them too.
/// </summary>
public static class FileSkills
{
    public const string FileName = "skill.md";

    /// <summary>The most of a skill's text given at once: a skill is a page or two, not a manual.</summary>
    public const int MaxText = 16000;

    /// <summary>Every installed handler that has a skill, by name.</summary>
    public static IReadOnlyList<FileSkill> List(IEnumerable<FileHandler> installed) =>
        installed.Where(h => h.Skill is not null)
            .GroupBy(h => h.Slug, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
            .Select(Of)
            .ToList();

    private static FileSkill Of(FileHandler h) =>
        new(h.Slug, h.Name, [.. h.Filenames, .. h.Prefixes.Select(p => p + "…"), .. h.Extensions], h.Skill!);

    /// <summary>The skill for a file (its name or path), as Crew picks its handler: a viewer's first, then a language's; null when none has one.</summary>
    public static FileSkill? For(IEnumerable<FileHandler> installed, string file)
    {
        var with = installed.Where(h => h.Skill is not null).ToList();
        var h = HandlerGallery.For(with, file, HandlerKinds.Viewer) ?? HandlerGallery.For(with, file, HandlerKinds.Language);
        return h is null ? null : Of(h);
    }

    /// <summary>
    /// The skill an agent asks for: a file's name or path ("des.figcraft"), an extension (".figcraft", "figcraft") or
    /// the handler's name or slug ("FigCraft"); null when no installed handler with a skill matches.
    /// </summary>
    public static FileSkill? Find(IEnumerable<FileHandler> installed, string asked)
    {
        var q = asked.Trim();
        if (q.Length == 0) return null;
        var list = installed.Where(h => h.Skill is not null).ToList();
        if (list.FirstOrDefault(h => h.Slug.Equals(q, StringComparison.OrdinalIgnoreCase) || h.Name.Equals(q, StringComparison.OrdinalIgnoreCase)) is { } named)
            return Of(named);
        if (For(list, q) is { } byName) return byName;
        return q.StartsWith('.') || q.Contains('/') || q.Contains('\\') ? null : For(list, "file." + q); // "figcraft" as an extension
    }

    /// <summary>A skill's text (cut at <see cref="MaxText"/>), or null when it can't be read.</summary>
    public static string? Text(FileSkill skill)
    {
        try
        {
            var text = File.ReadAllText(skill.Path).Trim();
            return text.Length > MaxText ? text[..MaxText] + "\n…(cut)" : text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// The prompt's part about skills: the list with each one's path, and the open (or attached) file's skill in full.
    /// Nothing when there are none.
    /// </summary>
    public static void Append(StringBuilder b, IReadOnlyList<FileSkill>? skills, FileSkill? open = null, string? openText = null, string? openFile = null)
    {
        if (skills is not { Count: > 0 }) return;
        b.AppendLine("File skills: Crew's file handlers say how to read, create and change these kinds of file. Before you read, create or");
        b.AppendLine("change one, read its skill file (a format guessed from its name won't open in Crew):");
        foreach (var s in skills) b.AppendLine($"- {s.Name} ({string.Join(", ", s.Takes)}): {s.Path}");
        if (open is not null && openText is { Length: > 0 })
        {
            b.AppendLine($"The skill for {(openFile is { Length: > 0 } f ? f : "the open file")} ({open.Name}), so you needn't read it:");
            b.AppendLine(openText);
        }
    }
}
