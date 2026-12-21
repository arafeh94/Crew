namespace Crew.Core.Projects;

/// <summary>The kinds of code a project folder holds (a repo can be several: a Django backend with a node front end).</summary>
[Flags]
public enum ProjectKinds
{
    None = 0,
    Python = 1,
    Node = 2,
    DotNet = 4,
    Go = 8,
    Rust = 16,
}

/// <summary>What <see cref="ProjectDetector"/> found in a folder: its kinds, and a few words for people ("Django backend").</summary>
public sealed record ProjectInfo(ProjectKinds Kinds, string Label)
{
    public bool Is(ProjectKinds kind) => (Kinds & kind) != 0;

    /// <summary>The kinds' names, in a fixed order ("Python · Node").</summary>
    public IReadOnlyList<string> Names() =>
        new[] { (ProjectKinds.Python, "Python"), (ProjectKinds.Node, "Node"), (ProjectKinds.DotNet, ".NET"), (ProjectKinds.Go, "Go"), (ProjectKinds.Rust, "Rust") }
            .Where(k => Is(k.Item1)).Select(k => k.Item2).ToList();
}

/// <summary>
/// Crew's one look at what a project is, from the files at its top: Python (pyproject.toml, requirements*.txt,
/// manage.py, setup.py, Pipfile), Node (package.json), .NET (a solution or project file), Go (go.mod) and Rust
/// (Cargo.toml). The Git tab's Project settings adapt their sections to it, and an @claude task names a project by its
/// <see cref="ProjectInfo.Label"/>. Reads only; a folder it can't read is a plain "project".
/// </summary>
public static class ProjectDetector
{
    private static readonly string[] PythonFiles = ["pyproject.toml", "manage.py", "setup.py", "Pipfile"];

    /// <summary>The node frameworks named in package.json, first match wins (the label says what it is).</summary>
    private static readonly (string Dependency, string Label)[] NodeLabels =
    [
        ("\"next\"", "Next.js web app"), ("\"react\"", "React web app"), ("\"vue\"", "Vue web app"),
        ("\"@angular/core\"", "Angular web app"), ("\"express\"", "Node backend"),
    ];

    public static ProjectInfo Detect(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return new ProjectInfo(ProjectKinds.None, "project");
            bool Has(string name) => File.Exists(Path.Combine(folder, name));
            bool Any(string pattern) => Directory.EnumerateFiles(folder, pattern).Any();

            var kinds = ProjectKinds.None;
            if (PythonFiles.Any(Has) || Any("requirements*.txt")) kinds |= ProjectKinds.Python;
            var package = Has("package.json") ? Read(Path.Combine(folder, "package.json")) : null;
            if (package is not null) kinds |= ProjectKinds.Node;
            if (Any("*.sln") || Any("*.slnx") || Any("*.csproj") || Any("*.fsproj")) kinds |= ProjectKinds.DotNet;
            if (Has("go.mod")) kinds |= ProjectKinds.Go;
            if (Has("Cargo.toml")) kinds |= ProjectKinds.Rust;

            // The label in the order the @claude watcher always named them: Django first, then a web app, then the rest.
            string label;
            if (Has("manage.py")) label = "Django backend";
            else if (package is not null) label = NodeLabels.FirstOrDefault(l => package.Contains(l.Dependency, StringComparison.Ordinal)).Label ?? "JavaScript project";
            else if ((kinds & ProjectKinds.Python) != 0) label = "Python project";
            else if ((kinds & ProjectKinds.Rust) != 0) label = "Rust project";
            else if ((kinds & ProjectKinds.Go) != 0) label = "Go project";
            else if ((kinds & ProjectKinds.DotNet) != 0) label = ".NET project";
            else label = "project";
            return new ProjectInfo(kinds, label);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new ProjectInfo(ProjectKinds.None, "project"); }
    }

    /// <summary>
    /// Folders worth hiding from Files, search and the watcher that the project has at its top (and that aren't hidden
    /// yet): node_modules and build output for node, venvs and caches for Python, bin/obj for .NET, target for Rust.
    /// </summary>
    public static IReadOnlyList<string> HideSuggestions(string folder, ProjectInfo info, IEnumerable<string> hidden)
    {
        var already = hidden.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        if (info.Is(ProjectKinds.Node)) names.AddRange(["node_modules", "dist", ".next"]);
        if (info.Is(ProjectKinds.Python)) names.AddRange([.. Runs.RunConfigs.VenvFolders, "__pycache__", ".pytest_cache", ".mypy_cache", ".ruff_cache"]);
        if (info.Is(ProjectKinds.DotNet)) names.AddRange(["bin", "obj"]);
        if (info.Is(ProjectKinds.Rust)) names.Add("target");
        return names.Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(n => !already.Contains(n) && Directory.Exists(Path.Combine(folder, n)))
            .ToList();
    }

    /// <summary>The .env files at the project's top (.env, .env.local …; not the examples), for its environment.</summary>
    public static IReadOnlyList<string> EnvFiles(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return [];
            return Directory.EnumerateFiles(folder, ".env*")
                .Select(f => Path.GetFileName(f))
                .Where(n => n == ".env" || n.StartsWith(".env.", StringComparison.OrdinalIgnoreCase))
                .Where(n => !n.EndsWith(".example", StringComparison.OrdinalIgnoreCase) && !n.EndsWith(".sample", StringComparison.OrdinalIgnoreCase)
                            && !n.EndsWith(".template", StringComparison.OrdinalIgnoreCase) && !n.EndsWith(".dist", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string? Read(string path)
    {
        try { return File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }
}
