using System.Text;
using System.Text.RegularExpressions;

namespace Crew.Core.Handlers;

/// <summary>An installed handler's skill: its name, the files it takes (".figcraft", "Dockerfile", ".env…") and its skill.md.</summary>
public sealed record FileSkill(string Slug, string Name, IReadOnlyList<string> Takes, string Path);

/// <summary>
/// File skills: a Marketplace handler can ship a skill.md beside its meta.json that tells an AI agent how to read,
/// create and change its kind of file (FigCraft's document format, the SQL viewer's database). Only installed handlers
/// count, so a skill comes and goes with its handler. Ask Claude's prompt lists them and carries in full the open file's
/// and those the request is about: the files are outside the repository, where an agent may not be allowed to read.
/// Crew's MCP tool get_file_skill gives any of them.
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

    /// <summary>The most skills a request brings in full, beside the open file's.</summary>
    public const int MaxAsked = 2;

    // Handlers whose name is an everyday word: only their extension, or the name with its capital, asks for them.
    private static readonly HashSet<string> Everyday = new(StringComparer.OrdinalIgnoreCase) { "browser", "word" };

    // What people call a kind of file without naming its handler ("a login design", "put it in Excel"), by slug. Words
    // common in code ("icon", "graph", "table") stay out: each match sends a page or two.
    private static readonly Dictionary<string, Regex> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        ["figcraft"] = Any(@"designs?|redesign|mock-?ups?|wireframes?|figma"),
        ["deckcraft"] = Any(@"presentations?(?! (layer|component|logic))|slides|slide ?decks?|pitch decks?|power ?point"),
        ["vectorcraft"] = Any(@"logos?|illustrations?|vector (art|drawing|graphic)s?"),
        ["mermaid"] = Any(@"diagrams?|flow ?charts?"),
        ["drawio"] = Any(@"diagrams?|flow ?charts?"),
        ["spreadsheet"] = Any(@"excel|spreadsheets?|workbooks?"),
        ["word"] = Any(@"(ms|microsoft) word|word (doc|docs|document|documents|file|files)"),
        ["postman"] = Any(@"api collections?"),
    };

    private static Regex Any(string words) => new(@"\b(" + words + @")\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The skills a request is about: it names the handler ("use figcraft") a file it takes ("login.figcraft") or what people call its files ("a design").</summary>
    public static IReadOnlyList<FileSkill> Asked(IReadOnlyList<FileSkill> skills, string request)
    {
        bool Has(string word, bool exact = false) => Regex.IsMatch(request, @"(?<!\w)" + Regex.Escape(word) + @"(?!\w)",
            RegexOptions.CultureInvariant | (exact ? RegexOptions.None : RegexOptions.IgnoreCase));
        bool Named(FileSkill s) => Everyday.Contains(s.Slug) || Everyday.Contains(s.Name) ? Has(s.Name, exact: true) : Has(s.Name) || Has(s.Slug);
        bool Takes(FileSkill s) => s.Takes.Any(t => t.StartsWith('.') && !t.EndsWith('…')
            && Regex.IsMatch(request, Regex.Escape(t) + @"(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
        bool Called(FileSkill s) => Words.TryGetValue(s.Slug, out var words) && words.IsMatch(request);
        return skills.Select(s => (Skill: s, Rank: Named(s) ? 0 : Takes(s) ? 1 : Called(s) ? 2 : 3))
            .Where(x => x.Rank < 3).OrderBy(x => x.Rank).Take(MaxAsked).Select(x => x.Skill).ToList();
    }

    /// <summary>
    /// The prompt's part about skills: the list with each one's path, then in full the open (or attached) file's and
    /// those <paramref name="request"/> (what the developer asked) is about. Nothing when there are none.
    /// </summary>
    /// <param name="given">A session carried on: the slugs whose skill it already has. Only a skill it lacks is added, no list.</param>
    /// <returns>The slugs given in full.</returns>
    public static IReadOnlyList<string> Append(StringBuilder b, IReadOnlyList<FileSkill>? skills, FileSkill? open = null, string? openText = null, string? openFile = null,
        string? request = null, IReadOnlyCollection<string>? given = null)
    {
        if (skills is not { Count: > 0 }) return [];
        var full = new List<string>();
        bool Has(FileSkill s) => given?.Contains(s.Slug, StringComparer.OrdinalIgnoreCase) == true;
        if (given is null) AppendList(b, skills);
        if (open is not null && openText is { Length: > 0 } && !Has(open))
        {
            b.AppendLine($"The skill for {(openFile is { Length: > 0 } f ? f : "the open file")} ({open.Name}), so you needn't read it:");
            b.AppendLine(openText);
            full.Add(open.Slug);
        }
        if (request is not { Length: > 0 }) return full;
        foreach (var s in Asked(skills, request))
        {
            if (Has(s) || full.Contains(s.Slug) || Text(s) is not { } text) continue;
            b.AppendLine($"The skill for {s.Name} files, so you needn't read it:");
            b.AppendLine(text);
            full.Add(s.Slug);
        }
        return full;
    }

    private static void AppendList(StringBuilder b, IReadOnlyList<FileSkill> skills)
    {
        b.AppendLine("File skills: Crew's file handlers say how to read, create and change these kinds of file. Before you read, create or");
        b.AppendLine("change one, read its skill (a format guessed from its name won't open in Crew): given below, else from Crew's tool");
        b.AppendLine("get_file_skill, else the file here. They're outside the repository: if you can't read one, use the tool, and don't");
        b.AppendLine("ask the developer to change their permissions for it.");
        foreach (var s in skills) b.AppendLine($"- {s.Name} ({string.Join(", ", s.Takes)}): {s.Path}");
    }
}
