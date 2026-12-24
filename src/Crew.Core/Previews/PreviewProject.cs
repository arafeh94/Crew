using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Crew.Core.Previews;

/// <summary>A component file and the Vite project that builds it (the component viewer's Preview).</summary>
/// <param name="Root">The project's folder: the nearest one above the file with a package.json that has Vite.</param>
/// <param name="File">The component, from <paramref name="Root"/> ("src/Form.tsx").</param>
/// <param name="Prefix">The root from the repository's top ("web/"), or "".</param>
/// <param name="Components">What the file exports that draws, in its order.</param>
public sealed record PreviewProject(string Root, string File, string Prefix, IReadOnlyList<string> Components)
{
    public string FullPath => Path.Combine(Root, File.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>The project of a repo's file, or why it can't be previewed (words for the page).</summary>
    public static (PreviewProject? Project, string? Why) Find(string repo, string rel)
    {
        rel = rel.Replace('\\', '/');
        var top = Path.GetFullPath(repo).TrimEnd('\\', '/');
        var full = Path.GetFullPath(Path.Combine(top, rel));
        if (!full.StartsWith(top + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !System.IO.File.Exists(full))
            return (null, "That file isn't in the folder.");
        var components = ComponentsOf(System.IO.File.ReadAllText(full));
        if (components.Count == 0) return (null, "This file exports no component.");
        for (var dir = Path.GetDirectoryName(full); dir is not null && dir.Length >= top.Length; dir = Path.GetDirectoryName(dir))
        {
            var package = Path.Combine(dir, "package.json");
            if (!System.IO.File.Exists(package) || !Uses(package, "vite")) continue;
            if (!Uses(package, "react")) return (null, "Preview draws React components, and this project doesn't use React.");
            // node looks for a package in the folders above too (a workspace's node_modules at its top).
            for (var up = dir; up is not null; up = Path.GetDirectoryName(up))
                if (System.IO.File.Exists(Path.Combine(up, "node_modules", "vite", "package.json")))
                    return (new PreviewProject(dir, Rel(dir, full), dir.Length > top.Length ? Rel(top, dir) + "/" : "", components), null);
            return (null, "The project's packages aren't installed. Run npm install, then retry.");
        }
        return (null, "Preview needs a project built with Vite.");
    }

    private static string Rel(string from, string to) => Path.GetRelativePath(from, to).Replace('\\', '/');

    private static bool Uses(string package, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(package), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return new[] { "dependencies", "devDependencies", "peerDependencies" }.Any(k =>
                doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(k, out var d) && d.ValueKind == JsonValueKind.Object && d.TryGetProperty(name, out _));
        }
        catch (Exception e) when (e is JsonException or IOException) { return false; }
    }

    /// <summary>
    /// The components a file exports: functions, classes and constants with a capital first letter (not an ALL_CAPS
    /// constant or a context), "default" for a default export with no name.
    /// </summary>
    public static IReadOnlyList<string> ComponentsOf(string code)
    {
        var found = new List<string>();
        void Add(string name) { if (!found.Contains(name)) found.Add(name); }
        bool Draws(string name) => char.IsAsciiLetterUpper(name[0]) && (name.Length == 1 || name.Any(char.IsAsciiLetterLower))
            && !Regex.IsMatch(code, $@"\b(?:const|let|var)\s+{name}\b[^=\n]*=\s*(?:React\.)?createContext\b")
            && !Regex.IsMatch(code, $@"\b(?:type|interface|enum)\s+{name}\b");
        foreach (Match m in Regex.Matches(code, @"^export\s+(?:default\s+)?(?:async\s+)?(?:function|class|const|let)\s+([A-Za-z]\w*)", RegexOptions.Multiline))
            if (Draws(m.Groups[1].Value)) Add(m.Groups[1].Value);
        foreach (Match m in Regex.Matches(code, @"^export\s*\{([^}]*)\}(?!\s*from)", RegexOptions.Multiline))
            foreach (var part in m.Groups[1].Value.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0 && !p.StartsWith("type ", StringComparison.Ordinal)))
            {
                var name = Regex.Split(part, @"\s+as\s+");
                if (name[0].Length > 0 && Draws(name[0])) Add(name[^1]);
            }
        if (Regex.Match(code, @"^export\s+default\s+(?!function\s+\w|class\s+\w|async\s)(\w+)?", RegexOptions.Multiline) is { Success: true } d
            && (d.Groups[1].Value is "" or "function" or "class" or "memo" or "forwardRef" or "React" || (char.IsAsciiLetterUpper(d.Groups[1].Value[0]) && Draws(d.Groups[1].Value))))
            Add("default");
        return found;
    }
}

/// <summary>
/// The examples Claude writes for components (their states), kept in Crew's folder and never in the repository: one
/// file per component file, in a folder per project, which also holds the project's Vite cache.
/// </summary>
public sealed class PreviewExamples(string folder)
{
    /// <summary>The ending server-lib.mjs gives a component's example.</summary>
    public const string Ending = ".example.tsx";

    /// <summary>A project's folder here, by its path (two clones don't share one).</summary>
    public string FolderOf(string root) => Path.Combine(folder,
        Path.GetFileName(root.TrimEnd('\\', '/')) + "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.Replace('\\', '/').TrimEnd('/').ToLowerInvariant())))[..10].ToLowerInvariant());

    public string StatesOf(string root) => Path.Combine(FolderOf(root), "examples");
    public string CacheOf(string root) => Path.Combine(FolderOf(root), "cache");
    public string PathOf(PreviewProject p) => Path.Combine(StatesOf(p.Root), p.File.Replace('/', Path.DirectorySeparatorChar) + Ending);

    public string? Read(PreviewProject p) => System.IO.File.Exists(PathOf(p)) ? System.IO.File.ReadAllText(PathOf(p)) : null;

    public void Save(PreviewProject p, string code)
    {
        var path = PathOf(p);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        System.IO.File.WriteAllText(temp, code, new UTF8Encoding(false));
        System.IO.File.Move(temp, path, overwrite: true);
    }
}
