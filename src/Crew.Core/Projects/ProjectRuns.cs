using Crew.Core.Git;
using Crew.Core.Runs;
using Crew.Core.Settings;

namespace Crew.Core.Projects;

/// <summary>
/// What a repo's <see cref="ProjectSettings"/> change in how its files run, format and open in a terminal: new run
/// configurations start from its defaults (the Python, the node runner); every run and terminal gets its environment
/// (.env files, variables, working folder); terminals start with its venv or node_modules/.bin on PATH; its source
/// folders join PYTHONPATH; and its ▶ command is the same entry Settings → Commands shows.
/// </summary>
public static class ProjectRuns
{
    /// <summary>
    /// The run configuration Run makes for a file that has none (and New configuration starts from): what the project
    /// has (<see cref="RunConfigs.Detect"/>), with the project's Python or node runner when it names one.
    /// </summary>
    public static RunConfig? Detect(string repo, string rel, Func<string, bool> exists, Func<string, string?> onPath, ProjectSettings? s)
    {
        var c = RunConfigs.Detect(repo, rel, exists, onPath);
        if (c is null || s is null) return c;
        if (c.Kind == RunKinds.Python && s.PythonInterpreter.Trim() is { Length: > 0 } python) c.Interpreter = python;
        if (c.Kind == RunKinds.Node && s.NodeRunner.Trim() is { Length: > 0 } runner) c.Interpreter = runner;
        return c;
    }

    /// <summary>The folders for PYTHONPATH after the repo: PyCharm's (<paramref name="idea"/>), then the project's own.</summary>
    public static IReadOnlyList<string> Roots(string repo, IReadOnlyList<string> idea, ProjectSettings? s) =>
        idea.Concat((s?.SourceFolders ?? []).Where(f => f.Trim().Length > 0).Select(f => RepoFileOps.FromTop(repo, f)).OfType<string>())
            .Where(r => !SamePath(r, repo))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// The project's environment: its .env files in order (one that isn't there is skipped), then its variables (a
    /// secret one's value from <paramref name="secret"/>, by name; none kept: left out). ${NAME} in a plain value is
    /// filled from what's above it, then from <paramref name="outer"/> (Windows' environment, <see cref="EnvFile.Process"/>):
    /// PATH=${PATH};C:\tools adds to PATH. A secret is taken as it is.
    /// </summary>
    /// <param name="read">A file's text, or null when it isn't there.</param>
    public static Dictionary<string, string> Variables(string repo, ProjectSettings? s, Func<string, string?> read, Func<string, string?> secret,
        IReadOnlyDictionary<string, string>? outer = null)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (s is null) return env;
        var known = EnvFile.Known(outer);
        foreach (var f in s.EnvFiles.Where(f => f.Trim().Length > 0))
        {
            if (RepoFileOps.FromTop(repo, f) is not { } full || read(full) is not { } text) continue;
            foreach (var (k, v) in EnvFile.Parse(text, known)) env[k] = known[k] = v;
        }
        foreach (var v in s.Variables)
        {
            var name = v.Name.Trim();
            if (name.Length == 0) continue;
            if (v.Secret)
            {
                if (secret(name) is { } kept) env[name] = known[name] = kept;
            }
            else env[name] = known[name] = EnvFile.Fill(v.Value, known);
        }
        return env;
    }

    /// <summary>
    /// The terminal command a run configuration runs with, in the project's environment: its working folder (the
    /// project's when it names none), PYTHONPATH with the project's source folders, and the project's variables under
    /// its own (the configuration's .env files and variables win).
    /// </summary>
    /// <param name="outer">Windows' environment (<see cref="EnvFile.Process"/>), for ${NAME} in the variables.</param>
    public static (FileRun? Run, string? Problem) Command(string repo, RunConfig c, ProjectSettings? s, Func<string, string?> read, IReadOnlyList<string> idea, Func<string, string?> secret,
        IReadOnlyDictionary<string, string>? outer = null)
    {
        var effective = c;
        if (s is not null && c.WorkDir.Trim().Length == 0 && s.WorkDir.Trim().Length > 0)
        {
            effective = c.Copy();
            effective.WorkDir = s.WorkDir.Trim();
        }
        var (run, problem) = RunConfigs.Command(repo, effective, read, Roots(repo, idea, s), outer);
        if (run is null) return (null, problem);
        var env = Variables(repo, s, read, secret, outer);
        if (env.Count == 0) return (run, null);
        foreach (var (k, v) in run.Env ?? new Dictionary<string, string>()) env[k] = v;
        return (run with { Env = env }, null);
    }

    /// <summary>Where the project's runs and terminals start: its working folder, full (else the repo).</summary>
    public static string WorkFolder(string repo, ProjectSettings? s) =>
        (s?.WorkDir ?? "").Trim().Trim('/', '\\') is "" or "." ? repo : RepoFileOps.FromTop(repo, s!.WorkDir) ?? repo;

    /// <summary>
    /// The project's tools for a terminal: its venv (the project's Python when that's a venv's, else .venv, venv or env
    /// with a python in it) and the folders to put first on PATH (the venv's Scripts, node_modules\.bin, the folder of
    /// the node runner or Python named by path).
    /// </summary>
    /// <param name="exists">Whether a file or folder is there.</param>
    public static (string? Venv, IReadOnlyList<string> PathFirst) Tools(string repo, ProjectSettings? s, Func<string, bool> exists)
    {
        string? venv = null;
        var first = new List<string>();
        var python = (s?.PythonInterpreter ?? "").Trim();
        if (IsPath(python) && Path.GetDirectoryName(python) is { Length: > 0 } dir)
        {
            if (Path.GetFileName(dir) is "Scripts" or "bin") venv = Path.GetDirectoryName(dir);
            else first.AddRange([dir, Path.Combine(dir, "Scripts")]); // a Python of its own (not a venv): it and its tools
        }
        venv ??= first.Count > 0 ? null : RunConfigs.VenvFolders.Select(v => Path.Combine(repo, v)).FirstOrDefault(v => exists(Path.Combine(v, "Scripts", "python.exe")));
        if (venv is not null) first.Insert(0, Path.Combine(venv, "Scripts"));
        var bin = Path.Combine(repo, "node_modules", ".bin");
        if (exists(bin)) first.Add(bin);
        var node = (s?.NodeRunner ?? "").Trim();
        if (IsPath(node) && Path.GetDirectoryName(node) is { Length: > 0 } nodeDir) first.Add(nodeDir);
        return (venv, first.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>
    /// The environment for a terminal of the project (Open in terminal, ▶, Run tests): its variables, and with
    /// <see cref="ProjectSettings.ActivateTools"/> its venv active (VIRTUAL_ENV, its Scripts first on PATH) and its
    /// node tools on PATH. <paramref name="outer"/> is the environment the terminal would have had (Windows', <see
    /// cref="EnvFile.Process"/>): its PATH comes after the tools, and ${NAME} in the variables falls back on it.
    /// </summary>
    public static Dictionary<string, string> TerminalEnv(string repo, ProjectSettings? s, Func<string, bool> exists, Func<string, string?> read, Func<string, string?> secret,
        IReadOnlyDictionary<string, string>? outer)
    {
        var env = Variables(repo, s, read, secret, outer);
        var pathNow = outer is not null && EnvFile.Known(outer).TryGetValue("PATH", out var p) ? p : null;
        if (!(s?.ActivateTools ?? true)) return env;
        var (venv, first) = Tools(repo, s, exists);
        if (venv is not null) env["VIRTUAL_ENV"] = venv;
        if (first.Count > 0)
        {
            var rest = env.TryGetValue("PATH", out var own) ? own : pathNow ?? "";
            env["PATH"] = string.Join(';', first.Append(rest).Where(p => p.Length > 0));
        }
        return env;
    }

    /// <summary>The package manager for a node project's scripts: the one picked, else the guess (<see cref="NodeProject.GuessManager"/>).</summary>
    public static string Manager(string repo, ProjectSettings? s, Func<string, bool> exists, string? packageJson) =>
        s?.PackageManager is { Length: > 0 } picked && NodeProject.Managers.Contains(picked) ? picked : NodeProject.GuessManager(repo, exists, packageJson);

    /// <summary>
    /// What Run tests runs when none is set: Django's own runner for a Django project that doesn't use pytest, else
    /// pytest; the package.json's test script; dotnet test; go test ./...; cargo test. "" when there's nothing to guess.
    /// </summary>
    public static string GuessTest(string repo, ProjectInfo info, Func<string, string?> read, string manager)
    {
        if (info.Is(ProjectKinds.Python))
        {
            var pytest = new[] { "pyproject.toml", "requirements.txt", "requirements-dev.txt", "requirements_dev.txt", "setup.cfg", "tox.ini" }
                .Any(f => read(Path.Combine(repo, f))?.Contains("pytest", StringComparison.OrdinalIgnoreCase) == true)
                || read(Path.Combine(repo, "pytest.ini")) is not null || read(Path.Combine(repo, "conftest.py")) is not null;
            return read(Path.Combine(repo, "manage.py")) is not null && !pytest ? "python manage.py test" : "python -m pytest";
        }
        if (info.Is(ProjectKinds.Node) && NodeProject.Scripts(read(Path.Combine(repo, "package.json"))).Any(x => x.Name == "test"))
            return NodeProject.ScriptCommand(manager, "test");
        if (info.Is(ProjectKinds.DotNet)) return "dotnet test";
        if (info.Is(ProjectKinds.Go)) return "go test ./...";
        if (info.Is(ProjectKinds.Rust)) return "cargo test";
        return "";
    }

    /// <summary>The formatters the project's kinds can pick first ("" is Auto): ruff and black for Python, Prettier for node.</summary>
    public static IReadOnlyList<string> Formatters(ProjectInfo info)
    {
        var list = new List<string> { "" };
        if (info.Is(ProjectKinds.Python)) list.AddRange([ProjectSettings.Ruff, ProjectSettings.Black]);
        if (info.Is(ProjectKinds.Node) || info.Is(ProjectKinds.Python)) list.Add(ProjectSettings.Prettier); // a Python repo's web files too
        return list;
    }

    // ---- The project's ▶ command: Settings → Commands' entries ----------------------------------------------------

    /// <summary>The project's own ▶ command (marked Run for this folder), not one for any project.</summary>
    public static ProjectCommand? OwnRun(IEnumerable<ProjectCommand> commands, string repo) =>
        commands.FirstOrDefault(c => c.Run && !c.ForCurrentProject && SamePath(c.Project, repo));

    /// <summary>
    /// Sets what ▶ runs for <paramref name="repo"/> in Settings' commands: its own entry's command changes; with none, a
    /// new entry marked Run for this project (unless it's what the any-project one runs already). Empty: its own entry
    /// isn't ▶ any more (and goes when nothing else keeps it). True when the list changed.
    /// </summary>
    public static bool SetRun(List<ProjectCommand> commands, string repo, string command)
    {
        var text = command.Trim();
        if (OwnRun(commands, repo) is { } own)
        {
            if (text.Length == 0)
            {
                own.Run = false;
                if (!own.Merge) commands.Remove(own);
                return true;
            }
            if (own.Command == text) return false;
            own.Command = text;
            return true;
        }
        if (text.Length == 0 || ProjectCommand.RunFor(commands, repo)?.Command == text) return false;
        commands.Add(new ProjectCommand { Program = "terminal", Project = repo, Title = "Run", Command = text, Run = true });
        return true;
    }

    // ---- Paths ---------------------------------------------------------------------------------------------------

    private static bool IsPath(string s) => s.Contains('\\') || s.Contains('/');

    private static bool SamePath(string a, string b) =>
        string.Equals(a.Trim().TrimEnd('\\', '/').Replace('/', '\\'), b.Trim().TrimEnd('\\', '/').Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);
}
