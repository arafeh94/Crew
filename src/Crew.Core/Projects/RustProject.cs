using System.Text.RegularExpressions;
using Crew.Core.Git;

namespace Crew.Core.Projects;

/// <summary>
/// What cargo runs a file with: the command (run, test, bench), the package's folder from the repo's top, what of it
/// (<c>--bin relay</c>, <c>db::conn::</c>), and whether that runs tests.
/// </summary>
public sealed record CargoRun(string Verb, string Package, string Target, bool Test)
{
    /// <summary>The arguments after <c>cargo</c>. A package below the top is named by its Cargo.toml: it needn't be the workspace's.</summary>
    /// <param name="repo">The repo's folder, when cargo runs from another one ("" when it runs from there).</param>
    public string Args(string repo = "")
    {
        var toml = Path.Combine(repo, Package.Replace('/', Path.DirectorySeparatorChar), "Cargo.toml");
        var manifest = repo.Length == 0 && Package.Length == 0 ? "" : " --manifest-path " + Runs.RunConfigs.Quote(repo.Length == 0 ? toml.Replace('\\', '/') : toml);
        return Verb + manifest + (Target.Length > 0 ? " " + Target : "");
    }
}

/// <summary>
/// A Rust project as cargo sees it, read from its Cargo.toml files: its packages, the programs each has, the edition,
/// and how one file runs (a program, an example, a test, a benchmark, or a module's own tests).
/// </summary>
public static class RustProject
{
    /// <summary>The web frameworks, by crate, with their names for people.</summary>
    private static readonly (string Crate, string Name)[] Web =
        [("axum", "Axum"), ("actix-web", "Actix Web"), ("rocket", "Rocket"), ("warp", "Warp"), ("poem", "Poem"), ("salvo", "Salvo"), ("tide", "Tide")];

    // ---- Cargo.toml, as much as is needed ------------------------------------------------------------------------

    /// <summary>A Cargo.toml's keys by section, in order: ("package", "name", "relay"). An [[array]]'s sections come one after another, each with its number.</summary>
    public static IReadOnlyList<(string Section, int Index, string Key, string Value)> Toml(string? text)
    {
        var all = new List<(string, int, string, string)>();
        var (section, index) = ("", 0);
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (Regex.Match(line, @"^\[(\[?)\s*([^\]]+?)\s*\]") is { Success: true } head)
            {
                section = head.Groups[2].Value;
                index = head.Groups[1].Length > 0 ? index + 1 : 0;
                all.Add((section, index, "", ""));
                continue;
            }
            if (Regex.Match(line, @"^([\w.""-]+)\s*=\s*(.*)$") is { Success: true } pair) all.Add((section, index, pair.Groups[1].Value.Trim('"'), Plain(pair.Groups[2].Value)));
        }
        return all;
    }

    private static string Plain(string value) => Regex.Match(value, @"^(""([^""]*)""|'([^']*)')") is { Success: true } m ? m.Groups[2].Value + m.Groups[3].Value : Regex.Replace(value, @"\s+#.*$", "").Trim();

    private static string? Value(string? toml, string section, string key) =>
        Toml(toml).Where(x => x.Section == section && x.Key == key).Select(x => x.Value).FirstOrDefault();

    /// <summary>A package's name (null: the Cargo.toml has none, it's only a workspace).</summary>
    public static string? PackageName(string? toml) => Value(toml, "package", "name");

    private static bool IsWorkspace(string? toml) => Toml(toml).Any(x => x.Section == "workspace" || x.Section.StartsWith("workspace.", StringComparison.Ordinal));

    /// <summary>The folder of the package a file is in, from the repo's top ("" the top); null when there's no Cargo.toml above it.</summary>
    public static string? PackageOf(string repo, string rel, Func<string, string?> read)
    {
        for (var folder = Folder(rel); ; folder = Folder(folder))
        {
            if (read(Full(repo, Join(folder, "Cargo.toml"))) is { } toml && PackageName(toml) is not null) return folder;
            if (folder.Length == 0) return null;
        }
    }

    /// <summary>The edition a file is written in, for rustfmt: its package's (or its workspace's, when the package takes that); 2021 when none says.</summary>
    public static string Edition(string repo, string rel, Func<string, string?> read)
    {
        const string usual = "2021";
        if (PackageOf(repo, rel, read) is not { } package) return usual;
        var own = read(Full(repo, Join(package, "Cargo.toml")));
        if (Value(own, "package", "edition") is { } edition) return Year(edition) ? edition : FromWorkspace();
        return Value(own, "package", "edition.workspace") == "true" ? FromWorkspace() : "2015"; // cargo's own, when a package says none

        string FromWorkspace()
        {
            for (var folder = package; ; folder = Folder(folder))
            {
                if (Value(read(Full(repo, Join(folder, "Cargo.toml"))), "workspace.package", "edition") is { } shared && Year(shared)) return shared;
                if (folder.Length == 0) return usual;
            }
        }
        static bool Year(string s) => Regex.IsMatch(s, @"^20\d\d$");
    }

    // ---- Running a file ------------------------------------------------------------------------------------------

    /// <summary>
    /// How cargo runs <paramref name="rel"/>: a package's program (src/main.rs, src/bin), an example, a test or a
    /// benchmark by its name; a module with tests, its tests; any other one its package's program. Null when there's
    /// nothing to run (a library's module without tests, a file of no package).
    /// </summary>
    public static CargoRun? RunOf(string repo, string rel, Func<string, string?> read)
    {
        if (PackageOf(repo, rel, read) is not { } package) return null;
        var toml = read(Full(repo, Join(package, "Cargo.toml")));
        var name = PackageName(toml)!;
        var inside = package.Length > 0 ? rel[(package.Length + 1)..] : rel;
        var parts = inside.Split('/');

        // One the Cargo.toml names itself: [[bin]] name = "x", path = "src/tool.rs".
        foreach (var (kind, option, verb) in new[] { ("bin", "--bin", "run"), ("example", "--example", "run"), ("test", "--test", "test"), ("bench", "--bench", "bench") })
            foreach (var target in Toml(toml).Where(x => x.Section == kind).GroupBy(x => x.Index))
                if (target.Any(x => x.Key == "path" && x.Value.Replace('\\', '/') == inside) && target.FirstOrDefault(x => x.Key == "name").Value is { Length: > 0 } named)
                    return new(verb, package, $"{option} {Quote(named)}", verb == "test");

        var stem = Path.GetFileNameWithoutExtension(parts[^1]);
        // tests/api.rs, or tests/api/main.rs and the other files in tests/api/, which are parts of it.
        string? Target(int at) => parts.Length == at + 1 ? stem : parts.Length > at + 1 && read(Full(repo, Join(package, string.Join('/', parts.Take(at + 1)) + "/main.rs"))) is not null ? parts[at] : null;
        switch (parts)
        {
            case ["src", "main.rs"]: return new("run", package, "--bin " + Quote(name), false);
            case ["src", "bin", ..] when Target(2) is { } bin: return new("run", package, "--bin " + Quote(bin), false);
            case ["examples", ..] when Target(1) is { } example: return new("run", package, "--example " + Quote(example), false);
            case ["tests", ..] when Target(1) is { } test: return new("test", package, "--test " + Quote(test), true);
            case ["benches", ..] when Target(1) is { } bench: return new("bench", package, "--bench " + Quote(bench), false);
            case ["src", ..]:
                if (read(Full(repo, rel)) is { } text && new RustCode(rel, text).HasTests)
                {
                    var module = parts.Skip(1).ToList();
                    module[^1] = stem;
                    if (stem is "mod" or "lib") module.RemoveAt(module.Count - 1);
                    return new("test", package, module.Count > 0 ? string.Join("::", module) + "::" : "", true);
                }
                return read(Full(repo, Join(package, "src/main.rs"))) is not null ? new("run", package, "--bin " + Quote(name), false) : null;
            default: return null;
        }
    }

    // ---- Running the project -------------------------------------------------------------------------------------

    /// <summary>
    /// What ▶ runs in a Rust project: the package at its top, else the workspace's one with a program, a web server
    /// first. Null when none has a program (a library).
    /// </summary>
    /// <param name="files">The project's Cargo.toml files and programs, from its top (<see cref="Files"/>).</param>
    public static RunGuess? GuessRun(IReadOnlyList<string> files, Func<string, string?> read)
    {
        var packages = new List<(string Folder, string Name, IReadOnlyList<string> Bins, string? Framework, string? Default)>();
        foreach (var f in files.Where(f => f == "Cargo.toml" || f.EndsWith("/Cargo.toml", StringComparison.Ordinal)))
        {
            var toml = read(f);
            if (PackageName(toml) is not { } name) continue;
            var folder = Folder(f);
            var keys = Toml(toml);
            var named = keys.Where(x => x.Section == "bin").GroupBy(x => x.Index)
                .Select(g => (Name: g.FirstOrDefault(x => x.Key == "name").Value ?? "", Path: g.FirstOrDefault(x => x.Key == "path").Value ?? "")).Where(b => b.Name.Length > 0).ToList();
            var bins = named.Select(b => b.Name).ToList();
            foreach (var file in files)
            {
                if (!(folder.Length == 0 || file.StartsWith(folder + "/", StringComparison.Ordinal))) continue;
                var inside = folder.Length == 0 ? file : file[(folder.Length + 1)..];
                if (named.Any(b => b.Path.Replace('\\', '/') == inside)) continue; // it goes by the name the Cargo.toml gives it
                var program = inside == "src/main.rs" ? name
                    : Regex.Match(inside, @"^src/bin/(?:([^/]+)\.rs|([^/]+)/main\.rs)$") is { Success: true } m ? m.Groups[1].Value + m.Groups[2].Value : "";
                if (program.Length > 0 && !bins.Contains(program)) bins.Add(program);
            }
            if (bins.Count == 0) continue;
            packages.Add((folder, name, bins, Web.FirstOrDefault(w => keys.Any(x => Depends(x.Section, x.Key, w.Crate))).Name, Value(toml, "package", "default-run")));
        }
        if (packages.Count == 0) return null;
        var pick = packages.FirstOrDefault(p => p.Folder.Length == 0) is { Name: not null } top ? top
            : packages.FirstOrDefault(p => p.Framework is not null) is { Name: not null } web ? web : packages[0];
        var bin = pick.Bins.Count == 1 || pick.Default is not null ? "" : "--bin " + Quote(pick.Bins.Contains(pick.Name) ? pick.Name : pick.Bins[0]);
        return new("cargo " + new CargoRun("run", pick.Folder, bin, false).Args(), Web: pick.Framework is not null, Framework: pick.Framework ?? "Rust");
    }

    /// <summary>A dependency's line: `axum = "0.8"`, `axum.workspace = true`, or its own [dependencies.axum].</summary>
    private static bool Depends(string section, string key, string crate) =>
        section == "dependencies" && (key == crate || key.StartsWith(crate + ".", StringComparison.Ordinal)) || section == "dependencies." + crate;

    /// <summary>What Run tests runs: every package's in a workspace that has one at its top too (cargo test alone runs only that one's).</summary>
    public static string GuessTest(string? toml) => PackageName(toml) is not null && IsWorkspace(toml) ? "cargo test --workspace" : "cargo test";

    /// <summary>The Cargo.toml files and programs (src/main.rs, src/bin) under the repo, up to 4 folders down (no target, .git or node_modules), from its top.</summary>
    public static IReadOnlyList<string> Files(string repo)
    {
        var found = new List<string>();
        void Look(string dir, int depth)
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    var rel = Path.GetRelativePath(repo, f).Replace('\\', '/');
                    if (Regex.IsMatch(rel, @"(^|/)(Cargo\.toml|src/main\.rs|src/bin/([^/]+\.rs|[^/]+/main\.rs))$")) found.Add(rel);
                }
                if (depth == 5 || found.Count > 200) return;
                foreach (var d in Directory.EnumerateDirectories(dir).Order(StringComparer.OrdinalIgnoreCase))
                    if (Path.GetFileName(d) is not ("target" or "node_modules" or ".git" or "tests" or "examples" or "benches") && !Path.GetFileName(d).StartsWith('.')) Look(d, depth + 1);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        Look(repo, 0);
        return found;
    }

    private static string Folder(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : "";

    private static string Join(string folder, string name) => folder.Length > 0 ? folder + "/" + name : name;

    private static string Full(string repo, string rel) => Path.Combine(repo, rel.Replace('/', Path.DirectorySeparatorChar));

    private static string Quote(string s) => Runs.RunConfigs.Quote(s);
}
