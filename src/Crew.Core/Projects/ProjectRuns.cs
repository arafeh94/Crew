using Crew.Core.Git;
using Crew.Core.Runs;
using Crew.Core.Settings;

namespace Crew.Core.Projects;

/// <summary>
/// What a repo's <see cref="ProjectSettings"/> change in how its files run, format and open in a terminal: new run
/// configurations start from its defaults (the Python, the node runner); every run and terminal gets its environment
/// (.env files, variables, working folder); terminals start with its venv or node_modules/.bin on PATH; its source
/// folders join PYTHONPATH; and its ▶ command is its Project settings' own.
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

    // ---- The project's ▶ command: its own (Project settings → Run), else what its framework runs -----------------

    /// <summary>
    /// What ▶ runs when the project sets none, from the framework it uses: Django's runserver, a FastAPI or Flask app
    /// (found in main.py, app.py …), Streamlit, the package.json's dev (or start) script, dotnet run, go run, cargo
    /// run, Rails, Laravel, Spring Boot; a folder of plain web pages (index.html, no build) needs no command and opens
    /// in the browser as it is. Null when there's nothing to guess.
    /// </summary>
    /// <param name="read">A file's text, or null when it isn't there.</param>
    /// <param name="dotnetProjects">The .NET project files under the repo, from its top (<see cref="DotNetProjects"/>).</param>
    public static RunGuess? GuessRun(string repo, ProjectInfo info, Func<string, string?> read, string manager, IReadOnlyList<string>? dotnetProjects = null)
    {
        string? Read(string rel) => read(Path.Combine(repo, rel.Replace('/', Path.DirectorySeparatorChar)));
        bool Has(string rel) => Read(rel) is not null;

        if (info.Is(ProjectKinds.Python))
        {
            if (Has("manage.py")) return new("python manage.py runserver", Web: true, Framework: "Django");
            foreach (var file in PythonApps)
            {
                if (Read(file) is not { } code) continue;
                var module = file[..^3].Replace('/', '.');
                if (System.Text.RegularExpressions.Regex.Match(code, @"^\s*(\w+)\s*(?::[^=\n]+)?=\s*FastAPI\s*\(", System.Text.RegularExpressions.RegexOptions.Multiline) is { Success: true } fast)
                    return new($"python -m uvicorn {module}:{fast.Groups[1].Value} --reload", Web: true, Framework: "FastAPI");
                if (System.Text.RegularExpressions.Regex.IsMatch(code, @"=\s*Flask\s*\("))
                    return new($"python -m flask --app {module} run --debug", Web: true, Framework: "Flask");
                if (code.Contains("import streamlit", StringComparison.Ordinal))
                    return new($"python -m streamlit run {file}", Web: true, Framework: "Streamlit");
            }
        }
        if (info.Is(ProjectKinds.Node) && Read("package.json") is { } package)
        {
            var scripts = NodeProject.Scripts(package).Select(x => x.Name).ToHashSet();
            if (new[] { "dev", "start", "serve", "develop" }.FirstOrDefault(scripts.Contains) is { } script)
            {
                var framework = NodeWeb.FirstOrDefault(w => package.Contains($"\"{w.Dependency}\"", StringComparison.Ordinal)).Name;
                return new(NodeProject.ScriptCommand(manager, script), Web: framework is not null, Framework: framework ?? "Node");
            }
        }
        if (info.Is(ProjectKinds.Python))
            foreach (var file in new[] { "main.py", "app.py", "run.py" })
                if (Has(file)) return new($"python {file}", Web: false, Framework: "Python");
        if (info.Is(ProjectKinds.DotNet))
        {
            var projects = (dotnetProjects ?? []).Select(f => (File: f, Text: Read(f) ?? "")).ToList();
            var pick = projects.FirstOrDefault(x => x.Text.Contains("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase)) is { File: not null } web ? web
                : projects.FirstOrDefault(x => System.Text.RegularExpressions.Regex.IsMatch(x.Text, @"<OutputType>\s*(Win)?Exe\s*</OutputType>", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
            var isWeb = pick.Text?.Contains("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase) == true;
            var where = pick.File is { } f && (f.Contains('/') || f.Contains('\\')) ? " --project " + Quote(f.Replace('\\', '/')) : "";
            return new("dotnet run" + where, Web: isWeb, Framework: isWeb ? "ASP.NET" : ".NET");
        }
        if (info.Is(ProjectKinds.Go)) return new("go run .", Web: false, Framework: "Go");
        if (info.Is(ProjectKinds.Rust)) return new("cargo run", Web: false, Framework: "Rust");
        if (Has("bin/rails")) return new("ruby bin/rails server", Web: true, Framework: "Rails");
        if (Has("artisan")) return new("php artisan serve", Web: true, Framework: "Laravel");
        if (Read("pom.xml") is { } pom && pom.Contains("spring-boot", StringComparison.Ordinal))
            return new(Has("mvnw.cmd") ? @".\mvnw spring-boot:run" : "mvn spring-boot:run", Web: true, Framework: "Spring Boot");
        if ((Read("build.gradle") ?? Read("build.gradle.kts")) is { } gradle && gradle.Contains("org.springframework.boot", StringComparison.Ordinal))
            return new(Has("gradlew.bat") ? @".\gradlew bootRun" : "gradle bootRun", Web: true, Framework: "Spring Boot");
        if (info.Kinds == ProjectKinds.None && Has("index.html")) return new("", Web: true, Framework: "HTML", Page: "index.html");
        return null;
    }

    /// <summary>Where a Python web app is usually made, in the order looked at.</summary>
    private static readonly string[] PythonApps =
        ["main.py", "app.py", "app/main.py", "src/main.py", "app/__init__.py", "server.py", "api.py", "application.py", "run.py", "wsgi.py", "streamlit_app.py"];

    /// <summary>The package.json dependencies that make a project a web app, with its framework's name (first match wins).</summary>
    private static readonly (string Dependency, string Name)[] NodeWeb =
    [
        ("next", "Next.js"), ("nuxt", "Nuxt"), ("@remix-run/react", "Remix"), ("@sveltejs/kit", "SvelteKit"), ("astro", "Astro"),
        ("gatsby", "Gatsby"), ("@angular/core", "Angular"), ("react-scripts", "React"), ("vite", "Vite"), ("vue", "Vue"),
        ("react", "React"), ("svelte", "Svelte"), ("solid-js", "Solid"), ("preact", "Preact"), ("parcel", "Parcel"),
        ("webpack-dev-server", "webpack"), ("express", "Express"), ("fastify", "Fastify"), ("@nestjs/core", "NestJS"), ("koa", "Koa"), ("hono", "Hono"),
    ];

    private static string Quote(string s) => s.Contains(' ') ? $"\"{s}\"" : s;

    /// <summary>The .NET project files under the repo (up to 3 folders down; no bin, obj or node_modules), from its top.</summary>
    public static IReadOnlyList<string> DotNetProjects(string repo)
    {
        var found = new List<string>();
        void Look(string dir, int depth)
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*.csproj").Concat(Directory.EnumerateFiles(dir, "*.fsproj")))
                    found.Add(Path.GetRelativePath(repo, f).Replace('\\', '/'));
                if (depth == 3 || found.Count > 40) return;
                foreach (var d in Directory.EnumerateDirectories(dir))
                    if (Path.GetFileName(d) is not ("bin" or "obj" or "node_modules" or ".git" or "tests" or "test")) Look(d, depth + 1);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        Look(repo, 0);
        return found;
    }

    /// <summary>
    /// What ▶ runs: the project's own command, else the guess; and whether it opens in Crew's browser (the project's
    /// choice, else the guess says it's a web app).
    /// </summary>
    public static (string Command, string Program, bool Browser) RunOf(ProjectSettings s, RunGuess? guess)
    {
        var own = s.RunCommand.Trim();
        var command = own.Length > 0 ? own : guess?.Command ?? "";
        var program = own.Length > 0 && s.RunProgram.Trim() is { Length: > 0 } p ? p : "terminal";
        var browser = s.RunBrowser switch { ProjectSettings.On or ProjectSettings.System => true, ProjectSettings.Off => false, _ => guess?.Web == true };
        return (command, program, browser);
    }

    /// <summary>
    /// A run Crew opens in its own browser: the dev server mustn't open the system's too. BROWSER=none is what Create
    /// React App, Vite and the tools built on the "open" package read for that; a BROWSER the project sets itself wins.
    /// </summary>
    public static Dictionary<string, string> NoOwnBrowser(IReadOnlyDictionary<string, string> env)
    {
        var d = new Dictionary<string, string>(env, StringComparer.OrdinalIgnoreCase);
        d.TryAdd("BROWSER", "none");
        return d;
    }

    /// <summary>
    /// The first local address a dev server printed ("Local: http://localhost:5173/", "Running on http://127.0.0.1:5000"),
    /// its colours stripped; 0.0.0.0 and [::] are opened as localhost. Null when there's none yet.
    /// </summary>
    public static string? LocalAddress(string output)
    {
        var plain = System.Text.RegularExpressions.Regex.Replace(output, @"\x1B\[[0-9;?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(\x07|\x1B\\)", "");
        var m = System.Text.RegularExpressions.Regex.Match(plain, @"https?://(localhost|127\.0\.0\.1|0\.0\.0\.0|\[::1?\]|\[::\])(:\d{2,5})?(/[^\s'""<>)\]]*)?", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var url = m.Value.TrimEnd('.', ',', ';');
        return System.Text.RegularExpressions.Regex.Replace(url, @"//(0\.0\.0\.0|\[::\]|\[::1?\])", "//localhost");
    }

    /// <summary>
    /// Moves what Settings → Commands marked ▶ (once, from before ▶ was the project's own) into each project's
    /// settings: a project with no Run command takes its own marked one, else the one marked for any project. The marks
    /// go; an entry Project settings made only to be ▶ ("Run", not on the merge button) goes with them.
    /// </summary>
    /// <returns>The projects whose settings changed, and whether the commands did.</returns>
    public static (IReadOnlyList<string> Projects, bool Commands) MoveRuns(List<ProjectCommand> commands, IEnumerable<string> repos, Func<string, ProjectSettings> project)
    {
        if (!commands.Any(c => c.Run)) return ([], false);
        var moved = new List<string>();
        foreach (var repo in repos)
        {
            var s = project(repo);
            if (s.RunCommand.Trim().Length > 0 || ProjectCommand.RunFor(commands, repo) is not { } marked) continue;
            s.RunCommand = marked.Command.Trim();
            s.RunProgram = marked.Program == "terminal" ? "" : marked.Program;
            moved.Add(repo);
        }
        commands.RemoveAll(c => c.Run && !c.ForCurrentProject && !c.Merge && c.Title == "Run");
        foreach (var c in commands) c.Run = false;
        return (moved, true);
    }

    /// <summary>
    /// Moves Settings → Commands into the projects' own settings (once, from before commands were each project's): one
    /// for a project goes to that project, one for any project to every project. A project that already has the same
    /// title and command isn't given it twice. The Settings list is emptied.
    /// </summary>
    /// <returns>The projects whose settings changed.</returns>
    public static IReadOnlyList<string> MoveCommands(List<ProjectCommand> commands, IEnumerable<string> repos, Func<string, ProjectSettings> project)
    {
        var moved = new List<string>();
        var all = repos.Where(r => !string.IsNullOrWhiteSpace(r)).ToList();
        foreach (var c in commands.Where(c => c.Runnable))
        {
            var targets = c.ForCurrentProject ? all : [all.FirstOrDefault(r => SamePath(r, c.Project)) ?? c.Project];
            foreach (var repo in targets.Where(r => !string.IsNullOrWhiteSpace(r)))
            {
                var s = project(repo);
                if (s.Commands.Any(x => x.Title.Trim() == c.Title.Trim() && x.Command.Trim() == c.Command.Trim())) continue;
                var own = c.In("");
                own.Run = false;
                if (c.ForCurrentProject) own.Id = ProjectCommand.NewId(); // a copy per project: its own id
                s.Commands.Add(own);
                if (!moved.Contains(repo, StringComparer.OrdinalIgnoreCase)) moved.Add(repo);
            }
        }
        commands.Clear();
        return moved;
    }

    /// <summary>
    /// Commands the project's own files offer, for Project settings' Add found: its package.json scripts (with its
    /// package manager), its Makefile's and justfile's targets, docker compose, and its kind's usual build, test and
    /// lint. Title, command; none the project's ▶ or Tests already run.
    /// </summary>
    public static IReadOnlyList<(string Title, string Command)> FoundCommands(string repo, ProjectInfo info, Func<string, string?> read, string manager,
        string run = "", string test = "")
    {
        var found = new List<(string, string)>();
        void Add(string title, string command)
        {
            if (command == run.Trim() || command == test.Trim() || found.Any(f => f.Item2 == command)) return;
            found.Add((title, command));
        }
        static string Title(string name) => name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..].Replace('-', ' ').Replace('_', ' ').Replace(':', ' ');

        if (read(Path.Combine(repo, "package.json")) is { } package)
            foreach (var (name, _) in NodeProject.Scripts(package))
                Add(Title(name), NodeProject.ScriptCommand(manager, name));
        foreach (var make in new[] { "Makefile", "makefile", "GNUmakefile" })
            if (read(Path.Combine(repo, make)) is { } text)
            {
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"^([A-Za-z][\w.-]*)\s*:(?!=)", System.Text.RegularExpressions.RegexOptions.Multiline))
                    Add(Title(m.Groups[1].Value), "make " + m.Groups[1].Value);
                break;
            }
        if ((read(Path.Combine(repo, "justfile")) ?? read(Path.Combine(repo, "Justfile"))) is { } just)
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(just, @"^([A-Za-z][\w-]*)(?:\s+[^:=\n]*)?:(?!=)", System.Text.RegularExpressions.RegexOptions.Multiline))
                Add(Title(m.Groups[1].Value), "just " + m.Groups[1].Value);
        if (new[] { "compose.yaml", "compose.yml", "docker-compose.yml", "docker-compose.yaml" }.Any(f => read(Path.Combine(repo, f)) is not null))
        {
            Add("Compose up", "docker compose up -d");
            Add("Compose down", "docker compose down");
        }
        if (info.Is(ProjectKinds.DotNet)) { Add("Build", "dotnet build"); Add("Test", "dotnet test"); Add("Format", "dotnet format"); }
        if (info.Is(ProjectKinds.Rust)) { Add("Build", "cargo build"); Add("Test", "cargo test"); Add("Lint", "cargo clippy"); }
        if (info.Is(ProjectKinds.Go)) { Add("Build", "go build ./..."); Add("Test", "go test ./..."); Add("Vet", "go vet ./..."); }
        if (info.Is(ProjectKinds.Python))
        {
            if (read(Path.Combine(repo, "requirements.txt")) is not null) Add("Install", "python -m pip install -r requirements.txt");
            else if (read(Path.Combine(repo, "pyproject.toml")) is not null) Add("Install", "python -m pip install -e .");
            if (read(Path.Combine(repo, "manage.py")) is not null) Add("Migrate", "python manage.py migrate");
        }
        return found;
    }

    // ---- Paths ---------------------------------------------------------------------------------------------------

    private static bool IsPath(string s) => s.Contains('\\') || s.Contains('/');

    private static bool SamePath(string a, string b) =>
        string.Equals(a.Trim().TrimEnd('\\', '/').Replace('/', '\\'), b.Trim().TrimEnd('\\', '/').Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// What ▶ would run for a project that sets nothing (<see cref="ProjectRuns.GuessRun"/>): the command, whether it's a
/// web app (opens in Crew's browser), the framework's name for people, and for plain pages the page to open (no command).
/// </summary>
public sealed record RunGuess(string Command, bool Web, string Framework, string? Page = null);
