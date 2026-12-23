using Crew.Core.Git;
using Crew.Core.Projects;
using Crew.Core.Runs;
using Crew.Core.Settings;
using Xunit;

namespace Crew.Core.Tests;

/// <summary>
/// The Git tab's Project settings: what a project is (the shared detector), a node project's package manager and
/// scripts, the settings kept with the run configurations (secrets in the locker), and how they feed runs, the
/// formatter, terminals and the ▶ command.
/// </summary>
public class ProjectSettingsTests
{
    private const string Repo = @"C:\work\app";

    private sealed class MemorySecrets : ISecretStore
    {
        public readonly Dictionary<string, string> Kept = [];
        public string? Get(string resource) => Kept.GetValueOrDefault(resource);
        public void Set(string resource, string value) => Kept[resource] = value;
        public void Remove(string resource) => Kept.Remove(resource);
    }

    /// <summary>A temp folder with the given files (and folders, ending in "/"), removed after.</summary>
    private static void InFolder(Dictionary<string, string> files, Action<string> test)
    {
        var dir = Path.Combine(Path.GetTempPath(), "crew-project-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var (name, text) in files)
            {
                var full = Path.Combine(dir, name.TrimEnd('/'));
                if (name.EndsWith('/')) Directory.CreateDirectory(full);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                    File.WriteAllText(full, text);
                }
            }
            test(dir);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // ---- The detector ---------------------------------------------------------------------------------------------

    [Fact]
    public void The_detector_finds_each_kind_from_the_files_at_the_top()
    {
        InFolder(new() { ["requirements-dev.txt"] = "pytest" }, dir =>
            Assert.Equal((ProjectKinds.Python, "Python project"), (ProjectDetector.Detect(dir).Kinds, ProjectDetector.Detect(dir).Label)));
        InFolder(new() { ["pyproject.toml"] = "" }, dir => Assert.True(ProjectDetector.Detect(dir).Is(ProjectKinds.Python)));
        InFolder(new() { ["package.json"] = "{\"dependencies\":{\"next\":\"14\",\"react\":\"18\"}}" }, dir =>
            Assert.Equal((ProjectKinds.Node, "Next.js web app"), (ProjectDetector.Detect(dir).Kinds, ProjectDetector.Detect(dir).Label)));
        InFolder(new() { ["src/App.csproj"] = "", ["App.sln"] = "" }, dir =>
            Assert.Equal((ProjectKinds.DotNet, ".NET project"), (ProjectDetector.Detect(dir).Kinds, ProjectDetector.Detect(dir).Label)));
        InFolder(new() { ["go.mod"] = "module x" }, dir => Assert.Equal("Go project", ProjectDetector.Detect(dir).Label));
        InFolder(new() { ["Cargo.toml"] = "" }, dir => Assert.Equal((ProjectKinds.Rust, "Rust project"), (ProjectDetector.Detect(dir).Kinds, ProjectDetector.Detect(dir).Label)));
        InFolder(new() { ["README.md"] = "" }, dir => Assert.Equal((ProjectKinds.None, "project"), (ProjectDetector.Detect(dir).Kinds, ProjectDetector.Detect(dir).Label)));
        Assert.Equal("project", ProjectDetector.Detect(Path.Combine(Path.GetTempPath(), "crew-not-there-" + Guid.NewGuid().ToString("N"))).Label);
    }

    [Fact]
    public void A_repo_can_be_several_kinds_and_Django_names_it()
    {
        InFolder(new() { ["manage.py"] = "", ["requirements.txt"] = "django", ["package.json"] = "{\"devDependencies\":{\"vue\":\"3\"}}" }, dir =>
        {
            var info = ProjectDetector.Detect(dir);
            Assert.Equal(ProjectKinds.Python | ProjectKinds.Node, info.Kinds);
            Assert.Equal("Django backend", info.Label); // as the @claude watcher always named it
            Assert.Equal(["Python", "Node"], info.Names());
        });
    }

    [Fact]
    public void The_watcher_names_projects_through_the_detector()
    {
        InFolder(new() { ["package.json"] = "{\"dependencies\":{\"express\":\"4\"}}" }, dir =>
            Assert.Equal("Node backend", Crew.Core.Issues.WatcherTask.Projects([dir]).Single().Kind));
    }

    [Fact]
    public void Hiding_suggests_the_heavy_folders_the_project_has()
    {
        InFolder(new() { ["package.json"] = "{}", ["requirements.txt"] = "", ["node_modules/"] = "", [".venv/"] = "", ["src/"] = "" }, dir =>
        {
            var info = ProjectDetector.Detect(dir);
            Assert.Equal(["node_modules", ".venv"], ProjectDetector.HideSuggestions(dir, info, []));
            Assert.Equal([".venv"], ProjectDetector.HideSuggestions(dir, info, ["node_modules"]));
        });
    }

    [Fact]
    public void The_env_files_at_the_top_leave_the_examples_out()
    {
        InFolder(new() { [".env"] = "", [".env.local"] = "", [".env.example"] = "", [".envrc"] = "", ["app.env"] = "" }, dir =>
            Assert.Equal([".env", ".env.local"], ProjectDetector.EnvFiles(dir)));
    }

    // ---- Node: the package manager and the scripts ------------------------------------------------------------------

    [Fact]
    public void The_package_manager_is_guessed_from_package_json_then_the_lock_file()
    {
        string Guess(string? json, params string[] locks) => NodeProject.GuessManager(Repo, f => locks.Any(l => f == Path.Combine(Repo, l)), json);

        Assert.Equal("pnpm", Guess("{\"packageManager\":\"pnpm@9.1.0\"}", "package-lock.json"));
        Assert.Equal("pnpm", Guess("{}", "pnpm-lock.yaml"));
        Assert.Equal("yarn", Guess(null, "yarn.lock"));
        Assert.Equal("bun", Guess("{}", "bun.lockb"));
        Assert.Equal("bun", Guess("{}", "bun.lock"));
        Assert.Equal("npm", Guess("{}", "package-lock.json"));
        Assert.Equal("npm", Guess("{\"packageManager\":\"cargo@1\"}"));
        Assert.Equal("npm", Guess("not json"));
    }

    [Fact]
    public void Scripts_and_the_commands_that_run_them()
    {
        var scripts = NodeProject.Scripts("{\"scripts\":{\"dev\":\"vite\",\"test\":\"vitest run\",\"lint\":\"eslint .\"}}");
        Assert.Equal([("dev", "vite"), ("test", "vitest run"), ("lint", "eslint .")], scripts);
        Assert.Empty(NodeProject.Scripts("{\"scripts\":[]}"));
        Assert.Empty(NodeProject.Scripts("{"));

        Assert.Equal("pnpm run dev", NodeProject.ScriptCommand("pnpm", "dev"));
        Assert.Equal(("pnpm", "dev"), NodeProject.ScriptOf("pnpm run dev"));
        Assert.Equal(("npm", "start"), NodeProject.ScriptOf("npm start"));
        Assert.Equal(("yarn", "dev"), NodeProject.ScriptOf("yarn dev"));
        Assert.Null(NodeProject.ScriptOf("npm dev")); // npm needs run
        Assert.Null(NodeProject.ScriptOf("yarn install"));
        Assert.Null(NodeProject.ScriptOf("bun test")); // bun's own test runner
        Assert.Null(NodeProject.ScriptOf("npm run dev -- --port 3000"));
        Assert.Null(NodeProject.ScriptOf("python manage.py runserver"));
        Assert.Equal("bun run dev", NodeProject.WithManager("npm run dev", "bun"));
        Assert.Equal("make run", NodeProject.WithManager("make run", "bun"));
    }

    // ---- Kept with the run configurations ---------------------------------------------------------------------------

    [Fact]
    public void Settings_round_trip_through_the_store_with_secrets_only_in_the_locker()
    {
        var folder = Path.Combine(Path.GetTempPath(), "crew-project-store-" + Guid.NewGuid().ToString("N")[..8]);
        var path = Path.Combine(folder, "run-configs.json");
        var secrets = new MemorySecrets();
        try
        {
            var store = new RunConfigStore(path, secrets);
            var s = store.For(Repo).Project;
            s.PackageManager = "pnpm";
            s.TestCommand = "pnpm run test -- --run";
            s.PythonInterpreter = @"C:\work\app\.venv\Scripts\python.exe";
            s.NodeRunner = "tsx";
            s.EnvFiles = [".env", ".env.local"];
            s.Variables = [new() { Name = "MODE", Value = "dev" }, new() { Name = "API_KEY", Secret = true }];
            s.WorkDir = "backend";
            s.ActivateTools = false;
            s.Formatter = ProjectSettings.Black;
            s.FormatOnSave = true;
            s.SourceFolders = ["src"];
            store.SetProjectSecret(Repo, "API_KEY", "sk-very-secret");
            Assert.True(store.Save(Repo));

            var json = File.ReadAllText(path);
            Assert.DoesNotContain("sk-very-secret", json);
            Assert.Equal("sk-very-secret", secrets.Kept[RunConfigStore.ProjectSecretName(Repo, "API_KEY")]);
            Assert.StartsWith("Crew/Project/", RunConfigStore.ProjectSecretName(Repo, "API_KEY"));
            Assert.Equal(RunConfigStore.ProjectSecretName(Repo, "API_KEY"), RunConfigStore.ProjectSecretName(@"c:/work/app/", "API_KEY")); // the same folder
            Assert.NotEqual(RunConfigStore.ProjectSecretName(Repo, "API_KEY"), RunConfigStore.ProjectSecretName(@"C:\work\other", "API_KEY"));

            var again = new RunConfigStore(path, secrets);
            var back = again.For(Repo.ToUpperInvariant()).Project;
            Assert.True(back.SameAs(s));
            Assert.Equal("sk-very-secret", again.ProjectSecret(Repo, "API_KEY"));
            again.SetProjectSecret(Repo, "API_KEY", null);
            Assert.Empty(secrets.Kept);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void An_older_file_without_project_settings_gets_the_defaults()
    {
        var file = RunConfigFile.Parse("{\"repos\":{\"C:\\\\work\\\\app\":{\"configs\":[],\"project\":{\"envFiles\":null,\"variables\":[{\"name\":null},{\"name\":\"A\",\"value\":null}]}},\"C:\\\\x\":{}}}");

        var s = file.For(Repo).Project;
        Assert.Empty(s.EnvFiles);
        Assert.Equal("A", Assert.Single(s.Variables).Name);
        Assert.Equal("", s.Variables[0].Value);
        Assert.True(file.For(@"C:\x").Project.ActivateTools); // terminals activate the venv unless turned off
    }

    // ---- The defaults feeding runs, the formatter and terminals ------------------------------------------------------

    [Fact]
    public void New_run_configurations_start_from_the_project_s_defaults()
    {
        var s = new ProjectSettings { PythonInterpreter = @"D:\envs\py311\Scripts\python.exe", NodeRunner = "bun" };
        var venv = Path.Combine(Repo, ".venv", "Scripts", "python.exe");

        Assert.Equal(s.PythonInterpreter, ProjectRuns.Detect(Repo, "jobs/sync.py", f => f == venv, _ => null, s)!.Interpreter);
        Assert.Equal(venv, ProjectRuns.Detect(Repo, "jobs/sync.py", f => f == venv, _ => null, new ProjectSettings())!.Interpreter); // Auto: the venv
        Assert.Equal("bun", ProjectRuns.Detect(Repo, "src/seed.ts", _ => false, _ => null, s)!.Interpreter);
        Assert.Equal("tsx", ProjectRuns.Detect(Repo, "src/seed.ts", _ => false, _ => null, null)!.Interpreter);

        var run = FileRuns.For(Repo, "jobs/sync.py", _ => false, _ => null, project: s)!; // plain Run, no configuration
        Assert.Contains(@"D:\envs\py311\Scripts\python.exe jobs\sync.py", run.Command);
        Assert.Contains(@"set ""VIRTUAL_ENV=D:\envs\py311""", run.Command);
    }

    [Fact]
    public void Runs_get_the_project_s_environment_folder_and_source_folders_under_their_own()
    {
        var s = new ProjectSettings
        {
            EnvFiles = [".env", ".env.missing"],
            Variables = [new() { Name = "MODE", Value = "${STAGE}-x" }, new() { Name = "TOKEN", Secret = true }, new() { Name = "GONE", Secret = true }],
            WorkDir = "backend",
            SourceFolders = ["lib", Repo],
        };
        var files = new Dictionary<string, string> { [Path.Combine(Repo, ".env")] = "STAGE=dev\nSHARED=project\n", [Path.Combine(Repo, "jobs", ".env")] = "SHARED=config\n" };
        string? Read(string f) => files.GetValueOrDefault(f);
        string? Secret(string name) => name == "TOKEN" ? "t0k3n" : null;
        var c = new RunConfig { File = "jobs/sync.py", Kind = RunKinds.Python, Name = "sync.py", Interpreter = "python", TestRunner = "none", EnvFiles = ["jobs/.env"] };

        var (run, problem) = ProjectRuns.Command(Repo, c, s, Read, [Path.Combine(Repo, "app")], Secret);

        Assert.Null(problem);
        Assert.Equal(Path.Combine(Repo, "backend"), run!.Folder);
        Assert.Contains($@"set ""PYTHONPATH={Repo};{Path.Combine(Repo, "app")};{Path.Combine(Repo, "lib")}""", run.Command);
        Assert.Equal("dev-x", run.Env!["MODE"]);
        Assert.Equal("t0k3n", run.Env["TOKEN"]);
        Assert.False(run.Env.ContainsKey("GONE")); // a secret not kept: left out
        Assert.Equal("config", run.Env["SHARED"]); // the configuration's own win

        c.WorkDir = "jobs";
        Assert.Equal(Path.Combine(Repo, "jobs"), ProjectRuns.Command(Repo, c, s, Read, [], Secret).Run!.Folder);
        Assert.Equal(Path.Combine(Repo, "backend"), ProjectRuns.WorkFolder(Repo, s));
        Assert.Equal(Repo, ProjectRuns.WorkFolder(Repo, null));
    }

    [Fact]
    public void A_configuration_s_own_Python_wins_over_the_project_s_tools()
    {
        // Activate tools on, a default Python picked, a venv in the project: the configuration names its own.
        var s = new ProjectSettings { ActivateTools = true, PythonInterpreter = @"D:\envs\py311\Scripts\python.exe" };
        var c = new RunConfig { File = "jobs/sync.py", Kind = RunKinds.Python, Name = "sync.py", Interpreter = @"C:\Python312\python.exe", TestRunner = "none" };

        var (run, problem) = ProjectRuns.Command(Repo, c, s, _ => null, [], _ => null);

        Assert.Null(problem);
        Assert.Contains(@"C:\Python312\python.exe jobs\sync.py", run!.Command);
        Assert.DoesNotContain("py311", run.Command);
        // The venv isn't put first on PATH for a run: only ▶, Run tests and terminals get the project's tools.
        Assert.False(run.Env?.ContainsKey("PATH") ?? false);
        Assert.False(run.Env?.ContainsKey("VIRTUAL_ENV") ?? false);

        // Python on PATH, by name: that one, not the venv's.
        c.Interpreter = "python";
        run = ProjectRuns.Command(Repo, c, s, _ => null, [], _ => null).Run;
        Assert.Contains(@"python jobs\sync.py", run!.Command);
        Assert.DoesNotContain("py311", run.Command);
        Assert.False(run.Env?.ContainsKey("PATH") ?? false);

        // A new configuration starts from the project's Python.
        Assert.Equal(s.PythonInterpreter, ProjectRuns.Detect(Repo, "jobs/sync.py", _ => true, _ => null, s)!.Interpreter);
    }

    [Fact]
    public void The_project_s_formatter_comes_first()
    {
        Formatter? For(string rel, string? prefer, string? pyproject = null, params string[] onPath) =>
            CodeFormat.For(Repo, rel, _ => false, n => onPath.Contains(n) ? $@"C:\tools\{n}.exe" : null, f => f.EndsWith("pyproject.toml") ? pyproject : null, prefer);

        Assert.Equal("black", For("main.py", ProjectSettings.Black, "[tool.ruff]", "black", "ruff")?.Name);
        Assert.Equal("ruff", For("main.py", ProjectSettings.Ruff, "[tool.black]", "black", "ruff")?.Name);
        Assert.Equal("black", For("main.py", "", "[tool.black]", "black", "ruff")?.Name); // Auto: as the project sets up
        Assert.Equal("JSON", For("a.json", null, null, "npx")?.Name);
        Assert.Equal("Prettier", For("a.json", ProjectSettings.Prettier, null, "npx")?.Name);
        Assert.Equal(["", "ruff", "black", "prettier"], ProjectRuns.Formatters(new ProjectInfo(ProjectKinds.Python, "")));
        Assert.Equal(["", "prettier"], ProjectRuns.Formatters(new ProjectInfo(ProjectKinds.Node, "")));
        Assert.Equal([""], ProjectRuns.Formatters(new ProjectInfo(ProjectKinds.Go, "")));
    }

    /// <summary>The environment a terminal would have had: Windows', with its PATH (named Path, as Windows has it).</summary>
    private static readonly Dictionary<string, string> Windows = new(StringComparer.OrdinalIgnoreCase) { ["Path"] = @"C:\Windows", ["USERPROFILE"] = @"C:\Users\me" };

    [Fact]
    public void Terminals_start_with_the_venv_and_node_tools_on_PATH()
    {
        var venvPy = Path.Combine(Repo, ".venv", "Scripts", "python.exe");
        var bin = Path.Combine(Repo, "node_modules", ".bin");
        bool Exists(string f) => f == venvPy || f == bin;
        var s = new ProjectSettings { Variables = [new() { Name = "MODE", Value = "dev" }] };

        var env = ProjectRuns.TerminalEnv(Repo, s, Exists, _ => null, _ => null, Windows);
        Assert.Equal(Path.Combine(Repo, ".venv"), env["VIRTUAL_ENV"]);
        Assert.Equal($@"{Path.Combine(Repo, ".venv", "Scripts")};{bin};C:\Windows", env["PATH"]);
        Assert.Equal("dev", env["MODE"]);

        s.PythonInterpreter = @"D:\envs\py311\Scripts\python.exe";
        s.NodeRunner = @"C:\node20\node.exe";
        env = ProjectRuns.TerminalEnv(Repo, s, Exists, _ => null, _ => null, Windows);
        Assert.Equal(@"D:\envs\py311", env["VIRTUAL_ENV"]);
        Assert.Equal($@"D:\envs\py311\Scripts;{bin};C:\node20;C:\Windows", env["PATH"]);

        s.ActivateTools = false;
        env = ProjectRuns.TerminalEnv(Repo, s, Exists, _ => null, _ => null, Windows);
        Assert.False(env.ContainsKey("PATH"));
        Assert.False(env.ContainsKey("VIRTUAL_ENV"));
        Assert.Equal("dev", env["MODE"]);
    }

    [Fact]
    public void The_test_command_is_guessed_from_the_project()
    {
        string Guess(ProjectKinds kinds, Dictionary<string, string> files, string manager = "npm") =>
            ProjectRuns.GuessTest(Repo, new ProjectInfo(kinds, ""), f => files.TryGetValue(Path.GetFileName(f), out var t) ? t : null, manager);

        Assert.Equal("python manage.py test", Guess(ProjectKinds.Python, new() { ["manage.py"] = "", ["requirements.txt"] = "django" }));
        Assert.Equal("python -m pytest", Guess(ProjectKinds.Python, new() { ["manage.py"] = "", ["requirements.txt"] = "django\npytest-django" }));
        Assert.Equal("python -m pytest", Guess(ProjectKinds.Python, new() { ["pyproject.toml"] = "" }));
        Assert.Equal("pnpm run test", Guess(ProjectKinds.Node, new() { ["package.json"] = "{\"scripts\":{\"test\":\"vitest\"}}" }, "pnpm"));
        Assert.Equal("", Guess(ProjectKinds.Node, new() { ["package.json"] = "{\"scripts\":{\"dev\":\"vite\"}}" }));
        Assert.Equal("dotnet test", Guess(ProjectKinds.DotNet, []));
        Assert.Equal("go test ./...", Guess(ProjectKinds.Go, []));
        Assert.Equal("cargo test", Guess(ProjectKinds.Rust, []));
        Assert.Equal("pnpm", ProjectRuns.Manager(Repo, new ProjectSettings { PackageManager = "pnpm" }, _ => false, null));
        Assert.Equal("yarn", ProjectRuns.Manager(Repo, new ProjectSettings(), f => f.EndsWith("yarn.lock"), null));
    }

    // ---- The ▶ command: the project's own, else its framework's ------------------------------------------------

    [Fact]
    public void Settings_commands_marked_run_move_into_each_project_once()
    {
        var any = new ProjectCommand { Project = ProjectCommand.CurrentProject, Title = "Any", Command = "make run", Run = true };
        var own = new ProjectCommand { Program = "powershell", Project = Repo + "\\", Title = "Run", Command = " uvicorn app.main:app ", Run = true };
        var merge = new ProjectCommand { Project = @"C:\Web", Title = "Run", Command = "npm run dev", Run = true, Merge = true };
        var commands = new List<ProjectCommand> { any, own, merge };
        var projects = new Dictionary<string, ProjectSettings>
        {
            [Repo] = new(), [@"C:\Web"] = new(), [@"C:\Set"] = new() { RunCommand = "go run ." }, [@"C:\Other"] = new(),
        };

        var (moved, changed) = ProjectRuns.MoveRuns(commands, projects.Keys, r => projects[r]);
        Assert.True(changed);
        Assert.Equal([Repo, @"C:\Web", @"C:\Other"], moved);
        Assert.Equal(("uvicorn app.main:app", "powershell"), (projects[Repo].RunCommand, projects[Repo].RunProgram));
        Assert.Equal(("npm run dev", ""), (projects[@"C:\Web"].RunCommand, projects[@"C:\Web"].RunProgram));
        Assert.Equal("make run", projects[@"C:\Other"].RunCommand); // the one for any project
        Assert.Equal("go run .", projects[@"C:\Set"].RunCommand); // its own stays
        Assert.Equal([any, merge], commands); // the entry made only for ▶ goes; the merge button's stays
        Assert.All(commands, c => Assert.False(c.Run));
        Assert.Equal(([], false), ProjectRuns.MoveRuns(commands, projects.Keys, r => projects[r])); // once
    }

    private static RunGuess? GuessRun(ProjectKinds kinds, Dictionary<string, string> files, IReadOnlyList<string>? dotnet = null) =>
        ProjectRuns.GuessRun(Repo, new ProjectInfo(kinds, ""), f => files.TryGetValue(Path.GetRelativePath(Repo, f).Replace('\\', '/'), out var t) ? t : null, "pnpm", dotnet);

    [Fact]
    public void Run_is_guessed_from_the_framework()
    {
        Assert.Equal(("python manage.py runserver", true, "Django"), Of(GuessRun(ProjectKinds.Python, new() { ["manage.py"] = "", ["main.py"] = "" })));
        Assert.Equal(("python -m uvicorn app.main:api --reload", true, "FastAPI"),
            Of(GuessRun(ProjectKinds.Python, new() { ["requirements.txt"] = "fastapi", ["app/main.py"] = "from fastapi import FastAPI\napi = FastAPI(title=\"x\")\n" })));
        Assert.Equal(("python -m flask --app app run --debug", true, "Flask"), Of(GuessRun(ProjectKinds.Python, new() { ["app.py"] = "app = Flask(__name__)" })));
        Assert.Equal(("python -m streamlit run streamlit_app.py", true, "Streamlit"), Of(GuessRun(ProjectKinds.Python, new() { ["streamlit_app.py"] = "import streamlit as st" })));
        Assert.Equal(("python main.py", false, "Python"), Of(GuessRun(ProjectKinds.Python, new() { ["main.py"] = "print(1)" })));
        Assert.Equal(("pnpm run dev", true, "Vite"),
            Of(GuessRun(ProjectKinds.Node, new() { ["package.json"] = """{"scripts":{"build":"vite build","dev":"vite"},"devDependencies":{"vite":"5"}}""" })));
        Assert.Equal(("pnpm run start", true, "React"),
            Of(GuessRun(ProjectKinds.Node, new() { ["package.json"] = """{"scripts":{"start":"react-scripts start"},"dependencies":{"react-scripts":"5","react":"18"}}""" })));
        Assert.Equal(("pnpm run start", false, "Node"), Of(GuessRun(ProjectKinds.Node, new() { ["package.json"] = """{"scripts":{"start":"node bot.js"}}""" })));
        Assert.Null(GuessRun(ProjectKinds.Node, new() { ["package.json"] = """{"scripts":{"build":"tsc"}}""" }));
        Assert.Equal(("dotnet run --project src/Api/Api.csproj", true, "ASP.NET"), Of(GuessRun(ProjectKinds.DotNet,
            new() { ["src/Lib/Lib.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\">", ["src/Api/Api.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\">" },
            ["src/Lib/Lib.csproj", "src/Api/Api.csproj"])));
        Assert.Equal(("go run .", false, "Go"), Of(GuessRun(ProjectKinds.Go, [])));
        Assert.Equal(("ruby bin/rails server", true, "Rails"), Of(GuessRun(ProjectKinds.None, new() { ["bin/rails"] = "" })));
        Assert.Equal(("php artisan serve", true, "Laravel"), Of(GuessRun(ProjectKinds.None, new() { ["artisan"] = "" })));
        var page = GuessRun(ProjectKinds.None, new() { ["index.html"] = "<html>" })!;
        Assert.Equal(("", true, "HTML", "index.html"), (page.Command, page.Web, page.Framework, page.Page)); // plain pages: no server
        Assert.Null(GuessRun(ProjectKinds.None, []));

        static (string, bool, string) Of(RunGuess? g) => (g!.Command, g.Web, g.Framework);
    }

    [Fact]
    public void The_project_s_own_run_wins_and_the_browser_follows_the_guess_unless_set()
    {
        var vite = new RunGuess("npm run dev", Web: true, Framework: "Vite");
        Assert.Equal(("npm run dev", "terminal", true), ProjectRuns.RunOf(new ProjectSettings(), vite));
        Assert.Equal(("make serve", "powershell", true), ProjectRuns.RunOf(new ProjectSettings { RunCommand = " make serve ", RunProgram = "powershell" }, vite));
        Assert.Equal(("npm run dev", "terminal", false), ProjectRuns.RunOf(new ProjectSettings { RunBrowser = ProjectSettings.Off, RunProgram = "powershell" }, vite));
        // Opened in Crew's browser, the dev server doesn't open the system's too (unless the project says otherwise).
        Assert.Equal("none", ProjectRuns.NoOwnBrowser(new Dictionary<string, string> { ["PATH"] = "x" })["BROWSER"]);
        Assert.Equal("chrome", ProjectRuns.NoOwnBrowser(new Dictionary<string, string> { ["browser"] = "chrome" })["BROWSER"]);
        Assert.Equal(("", "terminal", true), ProjectRuns.RunOf(new ProjectSettings { RunBrowser = ProjectSettings.On }, null));
        Assert.Equal(("", "terminal", true), ProjectRuns.RunOf(new ProjectSettings { RunBrowser = ProjectSettings.System }, null));
    }

    [Theory]
    [InlineData("\u001b[32m  ➜  Local:   \u001b[1mhttp://localhost:\u001b[22m5173\u001b[0m/\n", null)] // split by colours: read after they're stripped below
    [InlineData("  ➜  Local:   http://localhost:5173/\n  ➜  Network: use --host", "http://localhost:5173/")]
    [InlineData("INFO:     Uvicorn running on http://127.0.0.1:8000 (Press CTRL+C to quit)", "http://127.0.0.1:8000")]
    [InlineData(" * Running on http://0.0.0.0:5000", "http://localhost:5000")]
    [InlineData("Starting development server at http://127.0.0.1:8000/.", "http://127.0.0.1:8000/")]
    [InlineData("Now listening on: https://localhost:7043", "https://localhost:7043")]
    [InlineData("Compiling…", null)]
    public void A_dev_server_s_address_is_read_from_what_it_prints(string output, string? url)
    {
        if (output.StartsWith('\u001b')) Assert.Equal("http://localhost:5173/", ProjectRuns.LocalAddress(output));
        else Assert.Equal(url, ProjectRuns.LocalAddress(output));
    }

    [Fact]
    public void Settings_commands_move_into_their_projects_and_any_project_ones_into_every_project()
    {
        var a = new ProjectSettings();
        var b = new ProjectSettings { Commands = [new ProjectCommand { Title = "Lint", Command = "npm run lint" }] };
        var settings = new Dictionary<string, ProjectSettings>(StringComparer.OrdinalIgnoreCase) { [@"C:\A"] = a, [@"C:\B"] = b };
        List<ProjectCommand> commands =
        [
            new() { Project = @"c:\a\", Title = "Deploy", Command = "deploy {branch}", Program = "powershell", Merge = true },
            new() { Project = ProjectCommand.CurrentProject, Title = "Lint", Command = "npm run lint" },
            new() { Project = @"C:\B", Title = "Empty", Command = " " },
        ];
        var deploy = commands[0].Id;
        var moved = ProjectRuns.MoveCommands(commands, [@"C:\A", @"C:\B"], r => settings[r]);

        Assert.Empty(commands);
        Assert.Equal([@"C:\A"], moved); // B already had Lint, and Empty isn't a command
        Assert.Equal(["Deploy", "Lint"], a.Commands.Select(c => c.Title));
        Assert.Equal((deploy, "powershell", true, ""), (a.Commands[0].Id, a.Commands[0].Program, a.Commands[0].Merge, a.Commands[0].Project));
        Assert.Single(b.Commands);
    }

    [Fact]
    public void The_project_s_files_offer_its_commands_but_not_what_run_and_tests_already_run()
    {
        var files = new Dictionary<string, string>
        {
            [@"C:\R\package.json"] = """{ "scripts": { "dev": "vite", "build": "vite build", "lint:fix": "eslint --fix ." } }""",
            [@"C:\R\Makefile"] = ".PHONY: deploy\ndeploy:\n\t./deploy.sh\nVERSION := 1\nclean-all: deploy\n\trm -rf out\n",
            [@"C:\R\compose.yaml"] = "services: {}",
        };
        var info = new ProjectInfo(ProjectKinds.Node, "node");
        var found = ProjectRuns.FoundCommands(@"C:\R", info, f => files.GetValueOrDefault(f), "pnpm", run: "pnpm run dev");
        Assert.Equal(
            [("Build", "pnpm run build"), ("Lint fix", "pnpm run lint:fix"), ("Deploy", "make deploy"), ("Clean all", "make clean-all"),
             ("Compose up", "docker compose up -d"), ("Compose down", "docker compose down")],
            found);
    }

    [Fact]
    public void An_agent_reads_and_sets_a_project_s_run_settings_and_a_wrong_value_changes_nothing()
    {
        var s = new ProjectSettings { Commands = [new ProjectCommand { Title = "Deploy", Command = "old" }] };
        var keep = s.Commands[0].Id;
        string[] programs = ["claude", "terminal", "powershell"];
        Assert.Contains("browser", ProjectRunCall.Apply(s, new ProjectRunCall("set", "r", RunCommand: "x", Browser: "chrome"), programs));
        Assert.Equal("", s.RunCommand); // nothing changed

        Assert.Null(ProjectRunCall.Apply(s, new ProjectRunCall("set", "r", RunCommand: " npm run dev ", RunsIn: "PowerShell", Browser: "system",
            Commands: [new("Deploy", "new {pr}", "claude", true), new("Build", "npm run build")]), programs));
        Assert.Equal(("npm run dev", "powershell", ProjectSettings.System), (s.RunCommand, s.RunProgram, s.RunBrowser));
        Assert.Equal([("Deploy", "new {pr}", "claude", true, keep), ("Build", "npm run build", "terminal", false, s.Commands[1].Id)],
            s.Commands.Select(c => (c.Title, c.Command, c.Program, c.Merge, c.Id)));

        Assert.Contains("no command", ProjectRunCall.Apply(s, new ProjectRunCall("set", "r", Commands: [new("Build", " ")]), programs));
        Assert.Null(ProjectRunCall.Apply(s, new ProjectRunCall("set", "r", RunsIn: "terminal"), programs));
        Assert.Equal("", s.RunProgram);
        Assert.Equal(2, s.Commands.Count); // commands not given: kept
    }

    // ---- Secret variables in the locker: names in any case, a Save tried again ---------------------------------------

    /// <summary>
    /// The credential locker as Windows has it: a name in any case finds the same entry. Removes can be made to fail, and
    /// the n-th write (<see cref="FailWrite"/>, counted from <see cref="Writes"/>).
    /// </summary>
    private sealed class Locker : ISecretStore
    {
        public readonly Dictionary<string, string> Kept = new(StringComparer.OrdinalIgnoreCase);
        public int FailRemoves;
        public int Writes;
        public int FailWrite;
        public string? Get(string resource) => Kept.GetValueOrDefault(resource);
        public void Set(string resource, string value)
        {
            if (++Writes == FailWrite) throw new InvalidOperationException("The locker said no");
            Kept.Remove(resource);
            Kept[resource] = value;
        }
        public void Remove(string resource)
        {
            if (FailRemoves > 0)
            {
                FailRemoves--;
                throw new InvalidOperationException("The locker said no");
            }
            Kept.Remove(resource);
        }
        public IEnumerable<string> Names(string prefix) => Kept.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>A store on a file never written (only its secrets are used).</summary>
    private static RunConfigStore StoreOn(ISecretStore secrets) => new(Path.Combine(Path.GetTempPath(), "crew-none-" + Guid.NewGuid().ToString("N")[..8], "run-configs.json"), secrets);

    private static HashSet<string> Gone(params string[] names) => new(names, ProjectSecrets.Names);

    [Fact]
    public void A_secret_renamed_only_in_case_keeps_its_value()
    {
        var store = StoreOn(new Locker());
        store.SetProjectSecret(Repo, "token", "t0k3n");
        var row = new VariableEdit { Var = new() { Name = "TOKEN", Secret = true }, Kept = "token" };

        ProjectSecrets.Keep(store, Repo, [row], Gone("token"));

        Assert.Equal("t0k3n", store.ProjectSecret(Repo, "TOKEN"));
        Assert.Equal("TOKEN", row.Kept);
        Assert.Equal("t0k3n", ProjectRuns.Variables(Repo, new ProjectSettings { Variables = [row.Var] }, _ => null, n => store.ProjectSecret(Repo, n))["TOKEN"]);

        // token and TOKEN are one variable (Windows' environment, the locker): two rows can't take both names.
        Assert.Equal("token", ProjectSecrets.Twice(["token", "MODE", " TOKEN "]));
        Assert.Null(ProjectSecrets.Twice(["token", "MODE", "", " "]));

        // TOKEN typed while token, renamed away, still holds the old value: each ends with its own, neither removed.
        store.SetProjectSecret(Repo, "token", "old");
        var away = new VariableEdit { Var = new() { Name = "OTHER", Secret = true }, Kept = "token" };
        var typed = new VariableEdit { Var = new() { Name = "TOKEN", Secret = true }, Typed = "new" };
        ProjectSecrets.Keep(store, Repo, [away, typed], Gone());
        Assert.Equal(("old", "new"), (store.ProjectSecret(Repo, "OTHER"), store.ProjectSecret(Repo, "TOKEN")));
        Assert.Equal(("OTHER", "TOKEN", (string?)null), (away.Kept, typed.Kept, typed.Typed));
    }

    [Fact]
    public void A_Save_tried_again_after_a_failure_keeps_a_renamed_secret()
    {
        // API_KEY renamed KEY; Save moves it, then the settings can't be written (a locked file); Save again.
        var locker = new Locker();
        var store = StoreOn(locker);
        store.SetProjectSecret(Repo, "API_KEY", "sk-1");
        var row = new VariableEdit { Var = new() { Name = "KEY", Secret = true }, Kept = "API_KEY" };
        var gone = Gone("API_KEY"); // saved as a secret before

        ProjectSecrets.Keep(store, Repo, [row], gone);
        ProjectSecrets.Keep(store, Repo, [row], gone); // the retry, with the rows as the first try left them

        Assert.Equal("sk-1", store.ProjectSecret(Repo, "KEY"));
        Assert.Null(store.ProjectSecret(Repo, "API_KEY"));
        Assert.Equal(("KEY", (string?)null), (row.Kept, row.Typed));
        Assert.Empty(gone);
        Assert.Single(locker.Kept);

        // A rename whose old name holds nothing moves nothing, and removes nothing under the new name: the row shows the
        // value that name holds, the one runs get.
        var empty = new VariableEdit { Var = new() { Name = "KEY", Secret = true }, Kept = "NEVER_KEPT" };
        ProjectSecrets.Keep(store, Repo, [empty], Gone());
        Assert.Equal("sk-1", store.ProjectSecret(Repo, "KEY"));
        Assert.Equal("KEY", empty.Kept);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Secrets_swapped_or_renamed_in_a_chain_keep_their_values_whichever_write_fails(bool chain)
    {
        // A↔B swapped, or A→B and B→C: the locker fails on the first, second … write, and Save is tried again.
        for (var n = 1; n <= 4; n++)
        {
            var locker = new Locker();
            var store = StoreOn(locker);
            store.SetProjectSecret(Repo, "A", "a");
            store.SetProjectSecret(Repo, "B", "b");
            VariableEdit[] rows =
            [
                new() { Var = new() { Name = "B", Secret = true }, Kept = "A" },
                new() { Var = new() { Name = chain ? "C" : "A", Secret = true }, Kept = "B" },
            ];
            var gone = Gone("A", "B"); // saved before
            (locker.Writes, locker.FailWrite) = (0, n);

            try { ProjectSecrets.Keep(store, Repo, rows, gone); }
            catch (InvalidOperationException) { }
            // Whatever failed, each row's value is still in the locker where the row says.
            Assert.Equal(["a", "b"], rows.Select(r => store.ProjectSecret(Repo, r.Kept!)));

            ProjectSecrets.Keep(store, Repo, rows, gone);

            Assert.Equal(["a", "b"], rows.Select(r => store.ProjectSecret(Repo, r.Var.Name)));
            Assert.Equal(rows.Select(r => r.Var.Name), rows.Select(r => r.Kept));
            Assert.All(rows, r => Assert.Null(r.Moving));
            Assert.Equal(2, locker.Kept.Count); // A, in the chain, and any value parked aside removed
            Assert.Empty(gone);
        }
    }

    [Fact]
    public void A_secret_removed_and_added_again_with_nothing_typed_shows_the_value_runs_get()
    {
        // TOKEN's row removed, a TOKEN row added back, nothing typed, Save: the value stays (runs read it by name), and
        // the row says so (Saved, not an empty Value).
        var store = StoreOn(new Locker());
        store.SetProjectSecret(Repo, "TOKEN", "t");
        var again = new VariableEdit { Var = new() { Name = "TOKEN", Secret = true } };

        ProjectSecrets.Keep(store, Repo, [again], Gone("TOKEN"));

        Assert.Equal("t", store.ProjectSecret(Repo, "TOKEN"));
        Assert.Equal("TOKEN", again.Kept);
    }

    // ---- A Save cut short: the tab closed after a failure, opened again ----------------------------------------------

    /// <summary>A Save as the tab does it: the settings and the journal in one write, then the secrets.</summary>
    private static void SaveAsTheTab(RunConfigStore store, IReadOnlyList<VariableEdit> rows, ISet<string> gone)
    {
        var runs = store.For(Repo);
        runs.Project = new ProjectSettings { Variables = rows.Select(r => r.Var.Copy()).ToList() };
        runs.SecretSave = ProjectSecrets.Journal(rows, gone);
        Assert.True(store.Save(Repo));
        ProjectSecrets.Save(store, Repo, rows, gone);
    }

    /// <summary>The tab opened again: its rows from the file (the old ones dropped with the tab), a Save cut short finished.</summary>
    private static List<VariableEdit> OpenAgain(RunConfigStore store)
    {
        var (rows, gone) = ProjectSecrets.Rows(store, Repo, store.For(Repo).Project.Variables);
        ProjectSecrets.Finish(store, Repo, rows, gone);
        ProjectSecrets.Sweep(store, Repo, ProjectSecrets.InUse(rows, store.For(Repo).SecretSave));
        return rows;
    }

    private static VariableEdit Secret(string name, string? kept) => new() { Var = new() { Name = name, Secret = true }, Kept = kept };

    [Theory]
    [InlineData("swap")] // A↔B
    [InlineData("chain")] // A→B, B→C
    [InlineData("onto a removed name")] // C's row removed, A renamed C
    public void A_Save_cut_short_and_the_tab_closed_is_finished_when_it_opens_again(string kind)
    {
        // The locker fails on the n-th write (n = 0: on the first removal instead), then the tab is closed.
        for (var n = 0; n <= 6; n++)
        {
            InFolder([], dir =>
            {
                var file = Path.Combine(dir, "run-configs.json");
                var locker = new Locker();
                var store = new RunConfigStore(file, locker);
                foreach (var (k, v) in new[] { ("A", "a"), ("B", "b"), ("C", "c") }) store.SetProjectSecret(Repo, k, v);
                var (rows, gone, want) = kind switch
                {
                    "swap" => (new[] { Secret("B", "A"), Secret("A", "B") }, Gone("A", "B", "C"), new[] { ("B", "a"), ("A", "b") }),
                    "chain" => ([Secret("B", "A"), Secret("C", "B")], Gone("A", "B", "C"), [("B", "a"), ("C", "b")]),
                    _ => ([Secret("B", "B"), Secret("C", "A")], Gone("A", "B", "C"), [("B", "b"), ("C", "a")]),
                };
                (locker.Writes, locker.FailWrite, locker.FailRemoves) = (0, n, n == 0 ? 1 : 0);

                try { SaveAsTheTab(store, rows, gone); }
                catch (InvalidOperationException) { }

                // Before it's finished, runs already get each value under the settings' names (through the journal).
                foreach (var (name, value) in want) Assert.Equal(value, ProjectSecrets.Value(store, Repo, name));

                // The tab closed (its rows and the values they held go with it) and opened again, Crew restarted too.
                var reopened = new RunConfigStore(file, locker);
                var shown = OpenAgain(reopened);

                foreach (var (name, value) in want) Assert.Equal(value, reopened.ProjectSecret(Repo, name));
                Assert.Equal(want.Select(w => w.Item1), shown.Select(r => r.Kept)); // each shows as Saved, under its own name
                Assert.Equal(2, locker.Kept.Count); // nothing parked or renamed away left behind
                Assert.Null(new RunConfigStore(file, locker).For(Repo).SecretSave); // the journal is gone from the file
            });
        }
    }

    [Fact]
    public void Values_parked_by_a_Save_that_never_finished_are_swept_when_the_tab_opens()
    {
        // An older build parked B's value under A.moving and stopped there: no journal knows it.
        var locker = new Locker();
        var store = StoreOn(locker);
        store.SetProjectSecret(Repo, "A", "b");
        store.SetProjectSecret(Repo, "A.moving", "a");
        store.SetProjectSecret(Repo, "B.moving2", "x");
        store.SetProjectSecret(Repo, "CACHE.moving", "kept"); // a variable's own name
        store.SetProjectSecret(@"C:\work\other", "Z.moving", "z"); // another repo's
        var rows = new[] { Secret("A", "A"), Secret("CACHE.moving", "CACHE.moving") };

        Assert.Equal(2, ProjectSecrets.Sweep(store, Repo, ProjectSecrets.InUse(rows, null)));

        Assert.Null(store.ProjectSecret(Repo, "A.moving"));
        Assert.Null(store.ProjectSecret(Repo, "B.moving2"));
        Assert.Equal(("b", "kept", "z"), (store.ProjectSecret(Repo, "A"), store.ProjectSecret(Repo, "CACHE.moving"), store.ProjectSecret(@"C:\work\other", "Z.moving")));

        // One an unfinished Save's journal still points at stays until that Save is finished.
        store.SetProjectSecret(Repo, "B.moving", "a");
        var journal = new SecretSave { Kept = new(StringComparer.OrdinalIgnoreCase) { ["B"] = "B.moving" } };
        Assert.Equal(0, ProjectSecrets.Sweep(store, Repo, ProjectSecrets.InUse([Secret("B", "B.moving"), rows[1]], journal)));
        Assert.Equal("a", store.ProjectSecret(Repo, "B.moving"));
    }

    [Fact]
    public void A_locker_failing_part_way_is_finished_by_the_retry()
    {
        var locker = new Locker();
        var store = StoreOn(locker);
        store.SetProjectSecret(Repo, "API_KEY", "sk-1");
        store.SetProjectSecret(Repo, "OLD", "o");
        store.SetProjectSecret(Repo, "PLAIN", "p");
        var renamed = new VariableEdit { Var = new() { Name = "KEY", Secret = true }, Kept = "API_KEY" };
        var typed = new VariableEdit { Var = new() { Name = "NEW", Secret = true }, Typed = "n" };
        var unlocked = new VariableEdit { Var = new() { Name = "PLAIN", Value = "p" }, Kept = "PLAIN" };
        var rows = new[] { renamed, typed, unlocked };
        var gone = Gone("OLD"); // a removed row's
        locker.FailRemoves = 1;

        Assert.Throws<InvalidOperationException>(() => ProjectSecrets.Keep(store, Repo, rows, gone));
        ProjectSecrets.Keep(store, Repo, rows, gone);

        Assert.Equal(("sk-1", "n"), (store.ProjectSecret(Repo, "KEY"), store.ProjectSecret(Repo, "NEW")));
        Assert.Equal(2, locker.Kept.Count); // API_KEY, OLD and PLAIN removed
        Assert.Equal(("KEY", "NEW", (string?)null), (renamed.Kept, typed.Kept, unlocked.Kept));
    }

    // ---- Hidden, paths from the repo's top, Windows' environment ------------------------------------------------------

    [Fact]
    public void Hidden_saved_from_the_tab_keeps_what_Files_hid_or_showed_meanwhile()
    {
        // The tab opened with build and docs hidden, then added out and took docs away. Meanwhile Files hid dist and
        // showed build again: Save takes the tab's two changes onto Files' list as it is now.
        Assert.Equal(["dist", "out"], SettingsEdit.Apply(now: ["dist", "docs"], opened: ["build", "docs"], edited: ["build", "out"], StringComparer.Ordinal));
        Assert.Equal(["a", "b"], SettingsEdit.Apply(now: ["a"], opened: [], edited: ["b", "a"], StringComparer.Ordinal)); // added twice: once
    }

    [Fact]
    public void Paths_from_the_repo_s_top_may_start_with_a_slash()
    {
        Assert.Equal(Path.Combine(Repo, "config", ".env"), RepoFileOps.FromTop(Repo, "/config/.env"));
        Assert.Equal(Path.Combine(Repo, "src"), RepoFileOps.FromTop(Repo, @" \src\ "));
        Assert.Equal(Path.Combine(Repo, "lib"), RepoFileOps.FromTop(Repo, "lib"));
        Assert.Equal(Repo, RepoFileOps.FromTop(Repo, "/"));
        Assert.Equal(@"D:\keys\app.env", RepoFileOps.FromTop(Repo, @"D:\keys\app.env")); // a drive: as it is
        Assert.Equal(@"\\server\share\app", RepoFileOps.FromTop(Repo, @"\\server\share\app")); // a share too
        Assert.Equal("D:/keys/app.env", RepoFileOps.FromTop(Repo, "D:/keys/app.env"));
        // A drive without its separator is a drive's current folder (whatever the process has), x:y a file's hidden
        // stream, NUL (nul.env too) a device: none is a path, and Save says why.
        Assert.False(RepoFileOps.HasRoot("C:app.env"));
        Assert.False(RepoFileOps.HasRoot("C:"));
        Assert.True(RepoFileOps.HasRoot(@"C:\"));
        foreach (var odd in new[] { "C:app.env", "C:", "config/a:b.env", @"\\server\share\x:y", "NUL", "config/nul.env", "con", @"D:\logs\COM1.txt", "lpt9", "aux " })
            Assert.Null(RepoFileOps.FromTop(Repo, odd));
        Assert.Equal("C:x: a ':' goes only after a drive letter (C:\\…)", RepoFileOps.PathProblem("C:x"));
        Assert.Equal("nul.env is a Windows device name, not a file or folder", RepoFileOps.PathProblem("config/nul.env"));
        foreach (var fine in new[] { @"C:\Secrets, Inc\.env", "D:/keys/app.env", "/config/.env", "console", "nullable", "COM0", "LPT10", "com1x", "" })
            Assert.Null(RepoFileOps.PathProblem(fine));
        Assert.Equal("config/.env", RepoFileOps.Setting(Repo, Path.Combine(Repo, "config", ".env")));
        Assert.Equal(@"D:\keys\app.env", RepoFileOps.Setting(Repo, @"D:\keys\app.env")); // Browse outside the repo: kept in full

        var files = new Dictionary<string, string> { [Path.Combine(Repo, "config", ".env")] = "MODE=dev\n" };
        var s = new ProjectSettings { EnvFiles = ["/config/.env"], SourceFolders = ["/src"], WorkDir = @"\\server\share\app" };
        Assert.Equal("dev", ProjectRuns.Variables(Repo, s, f => files.GetValueOrDefault(f), _ => null)["MODE"]);
        Assert.Equal([Path.Combine(Repo, "src")], ProjectRuns.Roots(Repo, [], s));
        Assert.Equal(@"\\server\share\app", ProjectRuns.WorkFolder(Repo, s));

        var c = new RunConfig { File = "app.py", Kind = RunKinds.Python, Name = "app.py", Interpreter = "python", TestRunner = "none", EnvFiles = ["/config/.env"], WorkDir = "/jobs/" };
        var (run, problem) = RunConfigs.Command(Repo, c, f => files.GetValueOrDefault(f));
        Assert.Null(problem);
        Assert.Equal("dev", run!.Env!["MODE"]);
        Assert.Equal(Path.Combine(Repo, "jobs"), run.Folder);

        // One that can't be a path stops the run and says why, as Save does.
        c.EnvFiles = ["nul"];
        Assert.Equal("nul is a Windows device name, not a file or folder: remove it from the configuration's .env files", RunConfigs.Command(Repo, c, _ => "").Problem);
        (c.EnvFiles, c.WorkDir) = ([], "C:x");
        Assert.StartsWith("Working folder: C:x: a ':'", RunConfigs.Command(Repo, c, _ => null).Problem);
        Assert.Equal(Repo, ProjectRuns.WorkFolder(Repo, new ProjectSettings { WorkDir = "C:x" })); // a terminal starts in the repo
    }

    [Fact]
    public void A_variable_s_NAME_falls_back_on_Windows_environment()
    {
        var s = new ProjectSettings { Variables = [new() { Name = "PATH", Value = @"${PATH};C:\tools" }, new() { Name = "DATA", Value = @"${userprofile}\data" }] };

        var env = ProjectRuns.Variables(Repo, s, _ => null, _ => null, Windows);
        Assert.Equal(@"C:\Windows;C:\tools", env["PATH"]);
        Assert.Equal(@"C:\Users\me\data", env["DATA"]);

        // A terminal with the project's tools: they first, then the PATH the variable made.
        var venvPy = Path.Combine(Repo, ".venv", "Scripts", "python.exe");
        var term = ProjectRuns.TerminalEnv(Repo, s, f => f == venvPy, _ => null, _ => null, Windows);
        Assert.Equal($@"{Path.Combine(Repo, ".venv", "Scripts")};C:\Windows;C:\tools", term["PATH"]);

        // A run configuration's own variables and .env files too.
        var c = new RunConfig
        {
            File = "app.py", Kind = RunKinds.Python, Name = "app.py", Interpreter = "python", TestRunner = "none",
            EnvFiles = [".env"], Env = new() { ["PATH"] = @"${PATH};D:\bin" },
        };
        var run = RunConfigs.Command(Repo, c, f => f == Path.Combine(Repo, ".env") ? "CACHE=${USERPROFILE}\\cache\n" : null, outer: Windows).Run!;
        Assert.Equal(@"C:\Windows;D:\bin", run.Env!["PATH"]);
        Assert.Equal(@"C:\Users\me\cache", run.Env["CACHE"]);
        Assert.Equal(@"C:\Windows;D:\bin", ProjectRuns.Command(Repo, c, s, f => f == Path.Combine(Repo, ".env") ? "" : null, [], _ => null, Windows).Run!.Env!["PATH"]); // the configuration's own wins
    }

    [Fact]
    public void Search_leaves_the_hidden_folders_out()
    {
        Assert.Equal(["grep", "-z", "-n", "--column", "-I", "--untracked", "--no-color", "-i", "-F", "-e", "x", "--", ".", ":(exclude)node_modules", ":(exclude)build/out"],
            RepoSearch.Args("x", new SearchOptions(), null, exclude: ["node_modules", "build/out/"]));
        Assert.Equal(["--", "app"], RepoSearch.Args("x", new SearchOptions(), "app").TakeLast(2));
    }
}
