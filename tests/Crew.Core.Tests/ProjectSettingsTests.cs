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

    [Fact]
    public void Terminals_start_with_the_venv_and_node_tools_on_PATH()
    {
        var venvPy = Path.Combine(Repo, ".venv", "Scripts", "python.exe");
        var bin = Path.Combine(Repo, "node_modules", ".bin");
        bool Exists(string f) => f == venvPy || f == bin;
        var s = new ProjectSettings { Variables = [new() { Name = "MODE", Value = "dev" }] };

        var env = ProjectRuns.TerminalEnv(Repo, s, Exists, _ => null, _ => null, @"C:\Windows");
        Assert.Equal(Path.Combine(Repo, ".venv"), env["VIRTUAL_ENV"]);
        Assert.Equal($@"{Path.Combine(Repo, ".venv", "Scripts")};{bin};C:\Windows", env["PATH"]);
        Assert.Equal("dev", env["MODE"]);

        s.PythonInterpreter = @"D:\envs\py311\Scripts\python.exe";
        s.NodeRunner = @"C:\node20\node.exe";
        env = ProjectRuns.TerminalEnv(Repo, s, Exists, _ => null, _ => null, @"C:\Windows");
        Assert.Equal(@"D:\envs\py311", env["VIRTUAL_ENV"]);
        Assert.Equal($@"D:\envs\py311\Scripts;{bin};C:\node20;C:\Windows", env["PATH"]);

        s.ActivateTools = false;
        env = ProjectRuns.TerminalEnv(Repo, s, Exists, _ => null, _ => null, @"C:\Windows");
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

    // ---- The ▶ command: Settings → Commands' entries ---------------------------------------------------------------

    [Fact]
    public void The_run_command_is_the_same_entry_Settings_shows()
    {
        var any = new ProjectCommand { Project = ProjectCommand.CurrentProject, Title = "Any", Command = "make run", Run = true };
        var commands = new List<ProjectCommand> { any };

        Assert.False(ProjectRuns.SetRun(commands, Repo, "make run")); // what the any-project one runs already: nothing added
        Assert.True(ProjectRuns.SetRun(commands, Repo, " pnpm run dev "));
        var own = ProjectRuns.OwnRun(commands, Repo + "\\")!;
        Assert.Equal(("terminal", "pnpm run dev", true), (own.Program, own.Command, own.Run));
        Assert.Same(own, ProjectCommand.RunFor(commands, Repo));

        Assert.True(ProjectRuns.SetRun(commands, Repo, "pnpm run start"));
        Assert.Equal(2, commands.Count); // the same entry changed
        Assert.Equal("pnpm run start", own.Command);

        own.Merge = true;
        Assert.True(ProjectRuns.SetRun(commands, Repo, ""));
        Assert.False(own.Run); // kept for the merge button, not ▶ any more
        Assert.Same(any, ProjectCommand.RunFor(commands, Repo));
        own.Merge = false;
        own.Run = true;
        Assert.True(ProjectRuns.SetRun(commands, Repo, ""));
        Assert.Equal([any], commands);
    }

    [Fact]
    public void Search_leaves_the_hidden_folders_out()
    {
        Assert.Equal(["grep", "-z", "-n", "--column", "-I", "--untracked", "--no-color", "-i", "-F", "-e", "x", "--", ".", ":(exclude)node_modules", ":(exclude)build/out"],
            RepoSearch.Args("x", new SearchOptions(), null, exclude: ["node_modules", "build/out/"]));
        Assert.Equal(["--", "app"], RepoSearch.Args("x", new SearchOptions(), "app").TakeLast(2));
    }
}
