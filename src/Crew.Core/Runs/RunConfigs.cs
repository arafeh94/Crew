using Crew.Core.Git;

namespace Crew.Core.Runs;

/// <summary>
/// Run configurations' logic: one made from what the project has (today's Run: Python in the project's venv, pytest
/// for a test file, tsx for TypeScript …), what one still needs (a .sql file needs a database: that can't be guessed),
/// and the terminal command one runs with (its interpreter, arguments, working folder, .env files and variables).
/// </summary>
public static class RunConfigs
{
    /// <summary>The venv folders Run looks for, in order (as PyCharm's).</summary>
    public static readonly string[] VenvFolders = [".venv", "venv", "env"];

    /// <summary>
    /// The configuration Run makes for a file that has none, from what the project has; null when its type doesn't
    /// run. It may still need something (<see cref="Missing"/>): a .sql file's database, bash for a .sh.
    /// </summary>
    public static RunConfig? Detect(string repo, string rel, Func<string, bool> exists, Func<string, string?> onPath)
    {
        if (RunKinds.Of(rel) is not { } kind) return null;
        var name = NameOf(rel);
        var c = new RunConfig { File = rel, Kind = kind, Name = name };
        switch (kind)
        {
            case RunKinds.Python:
                var venv = VenvFolders.Select(v => Path.Combine(repo, v, "Scripts", "python.exe")).FirstOrDefault(exists);
                c.Interpreter = venv ?? "python";
                c.TestRunner = FileRuns.IsTest(name) ? "pytest" : "none";
                break;
            case RunKinds.Node:
                c.Interpreter = Path.GetExtension(name).ToLowerInvariant() is ".ts" or ".mts" or ".cts" ? "tsx" : "node";
                break;
            case RunKinds.PowerShell:
                c.Interpreter = "powershell";
                break;
            case RunKinds.Shell:
                c.Interpreter = onPath("bash") ?? "";
                break;
            case RunKinds.Go:
                c.Interpreter = "go";
                break;
            case RunKinds.Rust:
                c.Interpreter = "cargo";
                break;
        }
        return c;
    }

    /// <summary>What the configuration still needs before it runs (null: nothing).</summary>
    public static string? Missing(RunConfig c, RepoRuns? runs) => c.Kind switch
    {
        RunKinds.Sql when c.Connection.Length == 0 => "Pick a database to run it on",
        RunKinds.Sql when runs?.ConnectionOf(c) is null => "Its database connection is gone: pick another",
        RunKinds.Shell when c.Interpreter.Trim().Length == 0 => "No bash on PATH: set the program that runs it",
        _ => null,
    };

    /// <summary>
    /// The terminal command <paramref name="c"/> runs with, in the repo's folder (or its working folder), with its .env
    /// files and variables for the process's environment; or why it can't (an .env file that isn't there).
    /// </summary>
    /// <param name="read">A file's text, or null when it isn't there (the .env files).</param>
    /// <param name="roots">More folders for PYTHONPATH after the repo (<see cref="FileRuns.SourceRoots"/>).</param>
    /// <param name="outer">Windows' environment (<see cref="EnvFile.Process"/>): ${NAME} falls back on it, so PATH=${PATH};C:\tools keeps PATH.</param>
    public static (FileRun? Run, string? Problem) Command(string repo, RunConfig c, Func<string, string?> read, IReadOnlyList<string>? roots = null,
        IReadOnlyDictionary<string, string>? outer = null)
    {
        if (c.Kind == RunKinds.Sql) return (null, "A .sql file runs in Crew, not in a terminal");
        if (RepoFileOps.PathProblem(c.WorkDir) is { } badFolder) return (null, "Working folder: " + badFolder);
        var rel = c.File;
        var name = NameOf(rel);
        var folder = WorkFolder(repo, c);
        var file = Quote(folder is null ? rel.Replace('/', '\\') : Path.Combine(repo, rel.Replace('/', '\\')));
        var args = c.Args.Trim().Length > 0 ? " " + c.Args.Trim() : "";

        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var known = EnvFile.Known(outer);
        foreach (var f in c.EnvFiles.Where(f => f.Trim().Length > 0))
        {
            if (RepoFileOps.FromTop(repo, f) is not { } full) return (null, $"{RepoFileOps.PathProblem(f)}: remove it from the configuration's .env files");
            var text = read(full);
            if (text is null) return (null, $"{f} isn't there: remove it from the configuration's .env files");
            foreach (var (k, v) in EnvFile.Parse(text, known)) env[k] = known[k] = v;
        }
        foreach (var (k, v) in c.Env.Where(kv => kv.Key.Trim().Length > 0)) env[k.Trim()] = known[k.Trim()] = EnvFile.Fill(v, known);

        var test = c.Kind == RunKinds.Python && c.TestRunner is "pytest" or "unittest";
        var title = (test ? "Test " : "Run ") + name + (c.Name.Length > 0 && c.Name != name ? " · " + c.Name : "");
        string command;
        switch (c.Kind)
        {
            case RunKinds.Python:
                var py = c.Interpreter.Trim().Length > 0 ? c.Interpreter.Trim() : "python";
                var scripts = Path.GetDirectoryName(py);
                var venv = scripts is { Length: > 0 } && Path.GetFileName(scripts) is "Scripts" or "bin" ? Path.GetDirectoryName(scripts) : null;
                var python = py.Contains('\\') || py.Contains('/') ? Quote(py) : py;
                var setup = (venv is null ? "" : $"set \"VIRTUAL_ENV={venv}\" && set \"PATH={scripts};%PATH%\" && ")
                    + $"set \"PYTHONPATH={string.Join(";", [repo, .. roots ?? []])}{(env.ContainsKey("PYTHONPATH") ? ";%PYTHONPATH%" : "")}\" && set \"PYTHONIOENCODING=utf-8\" && ";
                command = setup + c.TestRunner switch
                {
                    "pytest" => $"{python} -m pytest {file}{args}",
                    "unittest" => $"{python} -m unittest {file}{args}",
                    _ => $"{python} {file}{args}",
                };
                break;
            case RunKinds.Node:
                command = c.Interpreter.Trim() switch
                {
                    "tsx" => $"npx --yes tsx {file}{args}",
                    "" or "node" => $"node {file}{args}",
                    var other => $"{Quote(other)} {file}{args}",
                };
                break;
            case RunKinds.PowerShell:
                var shell = c.Interpreter.Trim() is { Length: > 0 } ps ? ps : "powershell";
                command = $"{Quote(shell)} -NoLogo -NoProfile -ExecutionPolicy Bypass -File {file}{args}";
                break;
            case RunKinds.Cmd:
                command = $"call {file}{args}";
                break;
            case RunKinds.Shell:
                if (c.Interpreter.Trim().Length == 0) return (null, Missing(c, null));
                var script = folder is null ? rel : Path.Combine(repo, rel).Replace('\\', '/');
                command = $"{Quote(c.Interpreter.Trim())} {Quote(script)}{args}";
                break;
            case RunKinds.Go:
                command = $"{(c.Interpreter.Trim() is { Length: > 0 } go ? Quote(go) : "go")} run {file}{args}";
                break;
            case RunKinds.Rust:
                if (Projects.RustProject.RunOf(repo, rel, read) is not { } cargo) return (null, $"{name} has no program or tests to run");
                if (cargo.Test) title = "Test" + title["Run".Length..];
                command = $"{(c.Interpreter.Trim() is { Length: > 0 } rust ? Quote(rust) : "cargo")} {cargo.Args(folder is null ? "" : repo)}{(args.Length == 0 ? "" : cargo.Test ? args : " --" + args)}";
                break;
            default:
                return (null, $"Crew doesn't know how to run {name}");
        }
        return (new FileRun(title, command) { Folder = folder, Env = env.Count > 0 ? env : null }, null);
    }

    /// <summary>The configuration's working folder, full (null: the repo's own).</summary>
    public static string? WorkFolder(string repo, RunConfig c) =>
        c.WorkDir.Trim().Trim('/', '\\') is "" or "." ? null : RepoFileOps.FromTop(repo, c.WorkDir);

    /// <summary>
    /// The Python interpreters to offer: the repo's venvs (.venv, venv, env, any top folder with Scripts\python.exe),
    /// the active VIRTUAL_ENV, then python on PATH. (Path, label) each, the path full.
    /// </summary>
    /// <param name="folders">The repo's top folders' names (where another venv may be).</param>
    public static IReadOnlyList<(string Path, string Label)> PythonInterpreters(string repo, IEnumerable<string> folders, Func<string, bool> exists, Func<string, string?> onPath, string? virtualEnv)
    {
        var list = new List<(string, string)>();
        void Add(string path, string label)
        {
            if (!list.Any(x => string.Equals(x.Item1, path, StringComparison.OrdinalIgnoreCase))) list.Add((path, label));
        }
        foreach (var dir in VenvFolders.Concat(folders.Except(VenvFolders, StringComparer.OrdinalIgnoreCase)))
        {
            var py = Path.Combine(repo, dir, "Scripts", "python.exe");
            if (exists(py)) Add(py, $"{dir} (this project)");
        }
        if (!string.IsNullOrEmpty(virtualEnv) && Path.Combine(virtualEnv, "Scripts", "python.exe") is var active && exists(active)) Add(active, $"{Path.GetFileName(virtualEnv)} (active venv)");
        foreach (var exe in new[] { "python", "python3" })
            if (onPath(exe) is { } found && !found.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)) Add(found, $"{exe} on PATH");
        return list;
    }

    public static string NameOf(string rel) => rel[(rel.LastIndexOf('/') + 1)..];

    public static string Quote(string s) => s.Contains(' ') || s.Contains('&') || s.Contains('(') ? $"\"{s}\"" : s;
}
