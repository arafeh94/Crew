using Crew.Core.Runs;
using Crew.Core.Settings;
using Crew.Core.Sql;
using Xunit;

namespace Crew.Core.Tests;

/// <summary>Run configurations: made from the project, what they still need, the command they run, and where they're kept.</summary>
public class RunConfigTests
{
    private const string Repo = @"C:\work\app";

    private sealed class MemorySecrets : ISecretStore
    {
        public readonly Dictionary<string, string> Kept = [];
        public string? Get(string resource) => Kept.GetValueOrDefault(resource);
        public void Set(string resource, string value) => Kept[resource] = value;
        public void Remove(string resource) => Kept.Remove(resource);
    }

    [Fact]
    public void A_sql_file_works_on_its_own_configuration_else_the_repositorys_used_last()
    {
        var runs = new RepoRuns();
        var dev = new SqlConnectionInfo { Name = "dev" };
        var prod = new SqlConnectionInfo { Name = "prod" };
        runs.Connections.AddRange([dev, prod]);
        runs.Configs.Add(new RunConfig { Name = "old", File = "a.sql", Kind = RunKinds.Sql, Connection = dev.Id, LastUsed = DateTimeOffset.UnixEpoch });
        runs.Configs.Add(new RunConfig { Name = "new", File = "b.sql", Kind = RunKinds.Sql, Connection = prod.Id, LastUsed = DateTimeOffset.UnixEpoch.AddDays(1) });
        runs.Configs.Add(new RunConfig { Name = "gone", File = "c.sql", Kind = RunKinds.Sql, Connection = "removed", LastUsed = DateTimeOffset.UnixEpoch.AddDays(2) });

        Assert.Equal("old", runs.SqlFor("A.sql")!.Value.Config.Name);
        Assert.Equal(("new", "prod"), (runs.SqlFor("notes/new.sql")!.Value.Config.Name, runs.SqlFor("notes/new.sql")!.Value.Connection.Name));
        Assert.Equal("new", runs.SqlFor("c.sql")!.Value.Config.Name); // its own has no connection left
        Assert.Null(new RepoRuns().SqlFor("a.sql"));
    }

    [Fact]
    public void Made_from_the_project_as_plain_Run_was()
    {
        var py = RunConfigs.Detect(Repo, "tests/test_api.py", f => f == Path.Combine(Repo, "venv", "Scripts", "python.exe"), _ => null)!;
        Assert.Equal((RunKinds.Python, "test_api.py", Path.Combine(Repo, "venv", "Scripts", "python.exe"), "pytest"), (py.Kind, py.Name, py.Interpreter, py.TestRunner));
        Assert.Equal("tsx", RunConfigs.Detect(Repo, "src/seed.ts", _ => false, _ => null)!.Interpreter);
        Assert.Null(RunConfigs.Detect(Repo, "README.md", _ => false, _ => null));
    }

    [Fact]
    public void A_sql_file_needs_a_database_before_it_runs()
    {
        var sql = RunConfigs.Detect(Repo, "db/seed.sql", _ => false, _ => null)!;
        var runs = new RepoRuns();

        Assert.Equal(RunKinds.Sql, sql.Kind);
        Assert.Equal(SqlRunMode.Auto, sql.Mode);
        Assert.Equal(500, sql.RowLimit);
        Assert.Equal("Pick a database to run it on", RunConfigs.Missing(sql, runs));
        sql.Connection = "gone";
        Assert.Contains("gone", RunConfigs.Missing(sql, runs));
        runs.Connections.Add(new SqlConnectionInfo { Id = "gone", Engine = SqlEngine.Sqlite, Database = "app.db" });
        Assert.Null(RunConfigs.Missing(sql, runs));
        Assert.Null(Crew.Core.Git.FileRuns.For(Repo, "db/seed.sql", _ => false, _ => null)); // plain Run doesn't guess one
    }

    [Fact]
    public void A_configuration_s_interpreter_arguments_folder_and_environment()
    {
        var c = new RunConfig
        {
            File = "jobs/sync.py",
            Kind = RunKinds.Python,
            Name = "Staging",
            Interpreter = @"D:\envs\py311\Scripts\python.exe",
            TestRunner = "none",
            Args = "--dry-run --limit 5",
            WorkDir = "jobs",
            EnvFiles = [".env", ".env.staging"],
            Env = new() { ["MODE"] = "${STAGE}-x", ["PYTHONPATH"] = "extra" },
        };
        var files = new Dictionary<string, string>
        {
            [Path.Combine(Repo, ".env")] = "STAGE=dev\nTOKEN=a",
            [Path.Combine(Repo, ".env.staging")] = "STAGE=staging",
        };

        var (run, problem) = RunConfigs.Command(Repo, c, f => files.GetValueOrDefault(f));

        Assert.Null(problem);
        Assert.Equal("Run sync.py · Staging", run!.Title);
        Assert.Equal(Path.Combine(Repo, "jobs"), run.Folder);
        Assert.Equal(
            @"set ""VIRTUAL_ENV=D:\envs\py311"" && set ""PATH=D:\envs\py311\Scripts;%PATH%"" && set ""PYTHONPATH=C:\work\app;%PYTHONPATH%"" && set ""PYTHONIOENCODING=utf-8"" && "
            + @"D:\envs\py311\Scripts\python.exe C:\work\app\jobs\sync.py --dry-run --limit 5",
            run.Command);
        Assert.Equal("staging", run.Env!["STAGE"]);
        Assert.Equal("a", run.Env["TOKEN"]);
        Assert.Equal("staging-x", run.Env["MODE"]);

        c.EnvFiles.Add(".env.missing");
        Assert.Contains(".env.missing", RunConfigs.Command(Repo, c, f => files.GetValueOrDefault(f)).Problem);
    }

    [Fact]
    public void A_test_file_can_run_with_unittest_or_as_a_script()
    {
        var c = new RunConfig { File = "test_x.py", Kind = RunKinds.Python, Name = "test_x.py", Interpreter = "python", TestRunner = "unittest" };
        var run = RunConfigs.Command(Repo, c, _ => null).Run!;
        Assert.Equal("Test test_x.py", run.Title);
        Assert.EndsWith("python -m unittest test_x.py", run.Command);

        c.TestRunner = "none";
        Assert.EndsWith("&& python test_x.py", RunConfigs.Command(Repo, c, _ => null).Run!.Command);
    }

    [Fact]
    public void The_file_s_configurations_last_used_first()
    {
        var runs = new RepoRuns();
        var a = new RunConfig { File = "q.sql", Name = "Dev", Kind = RunKinds.Sql };
        var b = new RunConfig { File = "q.sql", Name = "Prod", Kind = RunKinds.Sql };
        runs.Configs.AddRange([a, b, new RunConfig { File = "other.sql", Name = "x", Kind = RunKinds.Sql }]);

        Assert.Equal(["Dev", "Prod"], runs.For("q.sql").Select(c => c.Name));
        Assert.Same(a, runs.Default("q.sql"));
        b.LastUsed = DateTimeOffset.UtcNow;
        Assert.Same(b, runs.Default("q.sql"));
        Assert.Equal("Dev (2)", runs.FreeName("q.sql", "Dev"));
        Assert.True(runs.Moved("q.sql", "sql/q.sql"));
        Assert.Equal(2, runs.For("sql/q.sql").Count);
    }

    [Fact]
    public void Kept_in_local_state_with_passwords_only_in_the_locker()
    {
        var folder = Path.Combine(Path.GetTempPath(), "crew-runs-" + Guid.NewGuid().ToString("N")[..8]);
        var path = Path.Combine(folder, "run-configs.json");
        var secrets = new MemorySecrets();
        try
        {
            var store = new RunConfigStore(path, secrets);
            var runs = store.For(Repo);
            var db = new SqlConnectionInfo { Name = "Shop prod", Engine = SqlEngine.PostgreSql, Host = "db.example.com", Database = "shop", User = "app", Environment = SqlConnectionInfo.Prod, ReadOnly = true, Ssl = SqlSsl.Require };
            runs.Connections.Add(db);
            runs.Configs.Add(new RunConfig { File = "db/report.sql", Name = "report.sql", Kind = RunKinds.Sql, Connection = db.Id, Mode = SqlRunMode.Script, RowLimit = 50, Rollback = true });
            store.SetPassword(db.Id, "hunter2-secret");
            Assert.True(store.Save(Repo));

            var json = File.ReadAllText(path);
            Assert.DoesNotContain("hunter2-secret", json);
            Assert.Contains("\"PostgreSql\"", json); // enums as words

            var again = new RunConfigStore(path, secrets).For(Repo.ToUpperInvariant()); // a repo's folder in any case
            var c = again.Configs.Single();
            var conn = again.ConnectionOf(c)!;
            Assert.Equal(("Shop prod", SqlEngine.PostgreSql, "db.example.com", true, SqlSsl.Require), (conn.Name, conn.Engine, conn.Host, conn.ReadOnly, conn.Ssl));
            Assert.True(conn.IsProd);
            Assert.Equal((SqlRunMode.Script, 50, true), (c.Mode, c.RowLimit, c.Rollback));
            Assert.Equal("hunter2-secret", new RunConfigStore(path, secrets).Password(db.Id));

            store.RemoveConnection(Repo, db.Id);
            Assert.Empty(secrets.Kept);
            Assert.Empty(new RunConfigStore(path, secrets).For(Repo).Connections);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void A_broken_file_is_a_fresh_start()
    {
        Assert.Empty(RunConfigFile.Parse("{ not json").Repos);
        Assert.Empty(RunConfigFile.Parse(null).Repos);
    }

    [Fact]
    public void Dotenv_files_quotes_comments_and_references()
    {
        var vars = EnvFile.Parse("""
            # comment
            export A=1
            B = two words # note
            C="line\nnext ${A}"
            D='${A} as is'
            E=${MISSING:-fallback}
            F=pa$word
            """);

        Assert.Equal("1", vars["A"]);
        Assert.Equal("two words", vars["B"]);
        Assert.Equal("line\nnext 1", vars["C"]);
        Assert.Equal("${A} as is", vars["D"]);
        Assert.Equal("fallback", vars["E"]);
        Assert.Equal("pa$word", vars["F"]);
    }

    [Fact]
    public void Dotenv_escapes_are_read_once_from_the_left()
    {
        var vars = EnvFile.Parse("""
            A="ab\\ncd"
            B="line\nnext\ttab \"quoted\""
            C="keep \q as is"
            """);

        Assert.Equal("ab\\ncd", vars["A"]); // an escaped backslash, then n: not a line break
        Assert.Equal("line\nnext\ttab \"quoted\"", vars["B"]);
        Assert.Equal("keep \\q as is", vars["C"]);
    }

    [Fact]
    public void Python_interpreters_offered()
    {
        var found = new[] { Path.Combine(Repo, ".venv", "Scripts", "python.exe"), Path.Combine(Repo, "tools", "Scripts", "python.exe"), @"D:\active\Scripts\python.exe" };
        var list = RunConfigs.PythonInterpreters(Repo, ["src", "tools"], found.Contains,
            exe => exe == "python" ? @"C:\Python312\python.exe" : exe == "python3" ? @"C:\Users\u\AppData\Local\Microsoft\WindowsApps\python3.exe" : null, @"D:\active");

        Assert.Equal([found[0], found[1], found[2], @"C:\Python312\python.exe"], list.Select(x => x.Path));
        Assert.Equal(".venv (this project)", list[0].Label);
    }
}
