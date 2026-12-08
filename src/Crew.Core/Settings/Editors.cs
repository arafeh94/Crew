namespace Crew.Core.Settings;

/// <summary>An app a project can be opened in after Crew creates its branch (Settings → Projects → Branches).</summary>
public sealed record Editor(string Id, string Name);

/// <summary>
/// The editors Crew offers, the best known first (VS Code, then IntelliJ IDEA, ...), and where each is installed:
/// the usual install folders, and for JetBrains IDEs also the Toolbox's scripts. Checks files only, never runs anything.
/// </summary>
public static class Editors
{
    public const string Default = "vscode";

    public static readonly IReadOnlyList<Editor> All =
    [
        new("vscode", "VS Code"),
        new("idea", "IntelliJ IDEA"),
        new("cursor", "Cursor"),
        new("pycharm", "PyCharm"),
        new("phpstorm", "PhpStorm"),
        new("webstorm", "WebStorm"),
        new("rider", "Rider"),
        new("visualstudio", "Visual Studio"),
        new("zed", "Zed"),
        new("sublime", "Sublime Text"),
    ];

    /// <summary>The folders installs are looked for in: this PC's, or a test's.</summary>
    public sealed record Roots(string LocalAppData, string ProgramFiles, string ProgramFilesX86)
    {
        public static Roots ThisPc => new(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
    }

    // JetBrains: the install folder's name starts with the product's ("PyCharm 2025.2", "PyCharm Community Edition ..."),
    // the program is bin\<exe>; the Toolbox puts a <script>.cmd in its scripts folder.
    private static readonly Dictionary<string, (string Folder, string Exe, string Script)> JetBrains = new()
    {
        ["idea"] = ("IntelliJ IDEA", "idea64.exe", "idea"),
        ["pycharm"] = ("PyCharm", "pycharm64.exe", "pycharm"),
        ["phpstorm"] = ("PhpStorm", "phpstorm64.exe", "phpstorm"),
        ["webstorm"] = ("WebStorm", "webstorm64.exe", "webstorm"),
        ["rider"] = ("JetBrains Rider", "rider64.exe", "rider"),
    };

    public static Editor? Get(string? id) => All.FirstOrDefault(e => e.Id == id);

    /// <summary>The program that opens a folder in the editor, or null when it isn't installed.</summary>
    public static string? Find(string id, Roots roots)
    {
        if (JetBrains.TryGetValue(id, out var jb))
        {
            foreach (var parent in new[] { Path.Combine(roots.ProgramFiles, "JetBrains"), Path.Combine(roots.LocalAppData, "Programs"), Path.Combine(roots.LocalAppData, "JetBrains") })
                if (Newest(parent, jb.Folder + "*", Path.Combine("bin", jb.Exe)) is { } exe) return exe;
            return Existing(Path.Combine(roots.LocalAppData, "JetBrains", "Toolbox", "scripts", jb.Script + ".cmd"));
        }
        return id switch
        {
            "vscode" => Existing(Path.Combine(roots.LocalAppData, "Programs", "Microsoft VS Code", "Code.exe"), Path.Combine(roots.ProgramFiles, "Microsoft VS Code", "Code.exe")),
            "cursor" => Existing(Path.Combine(roots.LocalAppData, "Programs", "cursor", "Cursor.exe")),
            "zed" => Existing(Path.Combine(roots.LocalAppData, "Programs", "Zed", "Zed.exe")),
            "sublime" => Existing(Path.Combine(roots.ProgramFiles, "Sublime Text", "sublime_text.exe"), Path.Combine(roots.ProgramFiles, "Sublime Text 3", "sublime_text.exe")),
            // Visual Studio\<year>\<edition>\Common7\IDE\devenv.exe: 2022 and later in Program Files, older in (x86).
            "visualstudio" => new[] { roots.ProgramFiles, roots.ProgramFilesX86 }
                .Select(p => Path.Combine(p, "Microsoft Visual Studio"))
                .Where(Directory.Exists)
                .SelectMany(vs => Directory.EnumerateDirectories(vs).OrderByDescending(y => Path.GetFileName(y), StringComparer.Ordinal))
                .SelectMany(year => Directory.EnumerateDirectories(year))
                .Select(edition => Path.Combine(edition, "Common7", "IDE", "devenv.exe"))
                .FirstOrDefault(File.Exists),
            _ => null,
        };
    }

    private static string? Existing(params string[] paths) => paths.FirstOrDefault(File.Exists);

    /// <summary>In <paramref name="parent"/>, the newest folder named like <paramref name="pattern"/> that has the program.</summary>
    private static string? Newest(string parent, string pattern, string exe)
    {
        if (!Directory.Exists(parent)) return null;
        return Directory.EnumerateDirectories(parent, pattern)
            .OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
            .Select(d => Path.Combine(d, exe))
            .FirstOrDefault(File.Exists);
    }
}
