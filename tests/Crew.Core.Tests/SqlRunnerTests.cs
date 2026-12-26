using System.Data.Common;
using Crew.Core.Sql;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Crew.Core.Tests;

/// <summary>A .sql script run end to end on SQLite (in memory, or a file in a temp folder): nothing else is touched.</summary>
public class SqlRunnerTests
{
    private static Task<SqlRunResult> Run(string script, SqlRunOptions? o = null, CancellationToken ct = default, string db = ":memory:", bool readOnly = false)
    {
        var info = new SqlConnectionInfo { Engine = SqlEngine.Sqlite, Database = db };
        var statements = SqlScript.Split(script, SqlEngine.Sqlite);
        return Task.Run(() => SqlRunner.RunAsync(() => SqlEngines.Create(info, null, Path.GetTempPath(), readOnly), SqlEngine.Sqlite, statements, o ?? new SqlRunOptions(), ct));
    }

    [Fact]
    public async Task Result_sets_and_rows_affected_in_order()
    {
        var r = await Run("""
            CREATE TABLE people (id INTEGER PRIMARY KEY, name TEXT, score REAL, note TEXT);
            INSERT INTO people (name, score, note) VALUES ('Ana', 9.5, NULL), ('Bo', 7, 'x'), ('Cy', 8.25, 'y');
            SELECT id, name, score, note FROM people ORDER BY id;
            UPDATE people SET score = score + 1 WHERE score < 9;
            SELECT count(*) AS n FROM people;
            """);

        Assert.Null(r.Error);
        Assert.False(r.Cancelled);
        Assert.Equal(5, r.Ran);
        Assert.Equal(2, r.Results.Count);
        var people = r.Results[0];
        Assert.Equal(["id", "name", "score", "note"], people.Columns.Select(c => c.Name));
        Assert.Equal(["integer", "text", "real", "text"], people.Columns.Select(c => c.Type));
        Assert.Equal(SqlValueKind.Number, people.Columns[0].Kind);
        Assert.Equal(3, people.Rows.Count);
        Assert.Equal(["1", "Ana", "9.5", null], people.Rows[0]);
        Assert.Equal(3, people.Line);
        Assert.False(people.More);
        Assert.Equal("3", r.Results[1].Rows[0][0]);
        Assert.Contains(r.Messages, m => m.Kind == SqlMessageKind.Statement && m.Line == 2 && m.Text.EndsWith("3 rows affected"));
        Assert.Contains(r.Messages, m => m.Line == 4 && m.Text.EndsWith("2 rows affected"));
    }

    [Fact]
    public async Task An_error_stops_the_run_at_its_line()
    {
        var r = await Run("""
            CREATE TABLE t (a INTEGER);

            INSERT INTO t VALUES (1);
            SELECT nope
              FROM t;
            INSERT INTO t VALUES (2);
            """);

        Assert.NotNull(r.Error);
        Assert.Equal(4, r.Error!.Line);
        Assert.Equal(2, r.Error.Statement);
        Assert.Contains("nope", r.Error.Message);
        Assert.Equal(2, r.Ran); // the last INSERT didn't run
        Assert.Equal(SqlMessageKind.Error, r.Messages[^1].Kind);
    }

    [Fact]
    public async Task The_row_limit_cuts_a_result_and_says_so()
    {
        var r = await Run("WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM c LIMIT 1000) SELECT x FROM c", new SqlRunOptions(RowLimit: 10));

        Assert.Equal(10, r.Results[0].Rows.Count);
        Assert.True(r.Results[0].More);
        Assert.Contains("10+ rows", r.Messages.Single().Text);
    }

    [Fact]
    public async Task A_run_is_stopped_when_cancelled_even_inside_a_statement()
    {
        using var cancel = new CancellationTokenSource();
        var watch = System.Diagnostics.Stopwatch.StartNew();

        // Counting forever: only SQLite's interrupt stops it. Cancelled once the first statement gave its row, however slow the machine.
        var r = await Run("SELECT 1; WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM c) SELECT count(*) FROM c; SELECT 3",
            new SqlRunOptions(Keep: _ => { cancel.CancelAfter(500); return true; }), cancel.Token);

        Assert.True(r.Cancelled);
        Assert.Null(r.Error);
        Assert.Equal(1, r.Ran);
        Assert.Single(r.Results);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_statement_past_its_time_limit_is_an_error()
    {
        var r = await Run("WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM c) SELECT count(*) FROM c", new SqlRunOptions(TimeoutSeconds: 1));

        Assert.False(r.Cancelled);
        Assert.Equal("Stopped after 1 s (the time limit)", r.Error!.Message);
        Assert.Equal(1, r.Error.Line);
    }

    [Fact]
    public async Task Roll_back_leaves_nothing_and_skips_a_COMMIT_and_read_only_can_t_write()
    {
        var folder = Path.Combine(Path.GetTempPath(), "crew-sqlite-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        var db = Path.Combine(folder, "app.db");
        try
        {
            using (var make = new SqliteConnection($"Data Source={db};Pooling=False")) make.Open(); // a file that's there (Run never makes one)
            Assert.Null((await Run("CREATE TABLE t (a INTEGER); INSERT INTO t VALUES (1);", db: db)).Error);

            var rolled = await Run("INSERT INTO t VALUES (2); COMMIT; SELECT count(*) FROM t;", new SqlRunOptions(Rollback: true), db: db);
            Assert.Null(rolled.Error);
            Assert.True(rolled.RolledBack);
            Assert.Equal("2", rolled.Results.Single().Rows[0][0]); // inside the run, the insert shows
            Assert.Contains(rolled.Messages, m => m.Kind == SqlMessageKind.Skipped && m.Line == 1);

            var after = await Run("SELECT count(*) FROM t", db: db);
            Assert.Equal("1", after.Results.Single().Rows[0][0]); // and then it's gone

            var ro = await Run("INSERT INTO t VALUES (3)", new SqlRunOptions(ReadOnly: true), db: db, readOnly: true);
            Assert.NotNull(ro.Error);
            Assert.Contains("readonly", ro.Error!.Message.Replace("-", "").Replace(" ", ""), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_statement_that_ends_the_run_s_transaction_stops_it_and_it_doesn_t_say_rolled_back()
    {
        var folder = Path.Combine(Path.GetTempPath(), "crew-sqlite-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        var db = Path.Combine(folder, "app.db");
        try
        {
            using (var make = new SqliteConnection($"Data Source={db};Pooling=False")) make.Open();
            Assert.Null((await Run("CREATE TABLE t (a INTEGER); INSERT INTO t VALUES (1);", db: db)).Error);
            var info = new SqlConnectionInfo { Engine = SqlEngine.Sqlite, Database = db };
            // One statement with a COMMIT inside it (as a SQL Server batch has, or a procedure that commits): the
            // splitter's skip can't see it, so the runner checks the transaction after each statement.
            SqlStatement[] statements = [new("INSERT INTO t VALUES (2); COMMIT", 0, 1), new("INSERT INTO t VALUES (3)", 40, 2)];

            var r = await Task.Run(() => SqlRunner.RunAsync(() => SqlEngines.Create(info, null, folder, false), SqlEngine.Sqlite, statements, new SqlRunOptions(Rollback: true), default));

            Assert.False(r.RolledBack);
            Assert.NotNull(r.NotRolledBack);
            Assert.Equal((1, 0), (r.Error!.Line, r.Error.Statement));
            Assert.StartsWith("The script ended this run's transaction itself", r.Error.Message);
            Assert.Equal(1, r.Ran); // the second never ran
            Assert.Contains(r.Messages, m => m.Kind == SqlMessageKind.Error && m.Text.StartsWith("Not rolled back by this run") && m.Text.Contains("its COMMIT kept it"));
            Assert.Equal("2", (await Run("SELECT count(*) FROM t", db: db)).Results.Single().Rows[0][0]); // 2 was kept, 3 never ran
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_rollback_the_server_can_t_confirm_doesn_t_say_rolled_back()
    {
        // MySQL itself has no @@in_transaction (MariaDB has): its check can't tell. A SQLite file stands in for it here,
        // as a connection that can't answer that question.
        var folder = Path.Combine(Path.GetTempPath(), "crew-sqlite-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        var db = Path.Combine(folder, "app.db");
        try
        {
            using (var make = new SqliteConnection($"Data Source={db};Pooling=False")) make.Open();
            Assert.Null((await Run("CREATE TABLE t (a INTEGER); INSERT INTO t VALUES (1);", db: db)).Error);
            var info = new SqlConnectionInfo { Engine = SqlEngine.Sqlite, Database = db };
            DbConnection Connect() => SqlEngines.Create(info, null, folder, false);

            // A statement the guard lets through that isn't INSERT, UPDATE, DELETE, REPLACE or a query.
            var writes = await Task.Run(() => SqlRunner.RunAsync(Connect, SqlEngine.MySql, [new("CREATE TEMPORARY TABLE tmp (a INTEGER)", 0, 1)], new SqlRunOptions(Rollback: true), default));
            Assert.Null(writes.Error);
            Assert.False(writes.RolledBack);
            Assert.Equal("MySQL can't confirm the rollback", writes.Unconfirmed);
            Assert.Contains(writes.Messages, m => m.Kind == SqlMessageKind.Notice && m.Text.StartsWith("MySQL can't confirm the rollback"));

            // INSERT, UPDATE, DELETE can't commit by themselves on MySQL (nor can the triggers and functions they run).
            var dml = await Task.Run(() => SqlRunner.RunAsync(Connect, SqlEngine.MySql, [new("INSERT INTO t VALUES (2)", 0, 1), new("UPDATE t SET a = 3", 30, 2)], new SqlRunOptions(Rollback: true), default));
            Assert.Null(dml.Error);
            Assert.True(dml.RolledBack);
            Assert.Null(dml.Unconfirmed);
            Assert.Equal("1", (await Run("SELECT count(*) FROM t", db: db)).Results.Single().Rows[0][0]); // both were rolled back

            // Reads only: nothing to confirm.
            var reads = await Task.Run(() => SqlRunner.RunAsync(Connect, SqlEngine.MySql, [new("SELECT * FROM t", 0, 1)], new SqlRunOptions(Rollback: true), default));
            Assert.True(reads.RolledBack);
            Assert.Null(reads.Unconfirmed);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_refused_run_runs_nothing_and_doesn_t_connect()
    {
        var connected = false;
        var statements = SqlScript.Split("DELETE FROM orders WHERE id = 1;\nCREATE INDEX i ON t(x);", SqlEngine.MySql);

        var r = await SqlRunner.RunAsync(() => { connected = true; throw new InvalidOperationException("no server here"); }, SqlEngine.MySql, statements, new SqlRunOptions(Rollback: true), default);

        Assert.False(connected);
        Assert.Equal(0, r.Ran);
        Assert.False(r.RolledBack);
        Assert.Null(r.NotRolledBack); // nothing ran: nothing to roll back
        Assert.Equal((2, 1), (r.Error!.Line, r.Error.Statement));
        Assert.Contains("implicit commit", r.Error.Message);

        // Committed runs aren't guarded: each statement commits anyway.
        var commit = await SqlRunner.RunAsync(() => { connected = true; throw new InvalidOperationException("no server here"); }, SqlEngine.MySql, statements, new SqlRunOptions(), default);
        Assert.True(connected);
        Assert.Equal("no server here", commit.Error!.Message);
    }

    [Fact]
    public async Task A_missing_database_file_is_an_error_not_a_new_file()
    {
        var missing = Path.Combine(Path.GetTempPath(), "crew-none-" + Guid.NewGuid().ToString("N")[..8] + ".db");

        var r = await Run("SELECT 1", db: missing);

        Assert.NotNull(r.Error);
        Assert.Equal(0, r.Error!.Line);
        Assert.False(File.Exists(missing));
    }

    [Fact]
    public void JSON_export_keeps_columns_that_share_a_name()
    {
        var set = new SqlResultSet
        {
            Statement = 0,
            Line = 1,
            Columns = [new("id", "int", SqlValueKind.Number), new("id", "int", SqlValueKind.Number), new("id_2", "text", SqlValueKind.Text)],
            Rows = [["1", "2", "x"]],
        };

        var row = System.Text.Json.JsonDocument.Parse(SqlExport.Json(set)).RootElement[0];

        Assert.Equal(["id", "id_3", "id_2"], row.EnumerateObject().Select(p => p.Name));
        Assert.Equal((1, 2, "x"), (row.GetProperty("id").GetInt32(), row.GetProperty("id_3").GetInt32(), row.GetProperty("id_2").GetString()));
        Assert.Equal(["a", "a_2", "a_3"], SqlExport.UniqueNames(["a", "a", "a"]));
    }

    [Fact]
    public async Task Exports_as_CSV_and_JSON()
    {
        var r = await Run("SELECT 1 AS id, 'a, \"b\"' AS name, NULL AS note, 2.50 AS price, x'CAFE' AS raw");
        var set = r.Results.Single();

        Assert.Equal("id,name,note,price,raw\r\n1,\"a, \"\"b\"\"\",,2.5,0xCAFE\r\n", SqlExport.Csv(set));
        var json = System.Text.Json.JsonDocument.Parse(SqlExport.Json(set)).RootElement[0];
        Assert.Equal(1, json.GetProperty("id").GetInt32());
        Assert.Equal("a, \"b\"", json.GetProperty("name").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, json.GetProperty("note").ValueKind);
        Assert.Equal(2.5m, json.GetProperty("price").GetDecimal());
        Assert.Equal("0xCAFE", json.GetProperty("raw").GetString());
        Assert.Equal("1\ta, \"b\"\t\t2.5\t0xCAFE", SqlExport.Tsv(set.Rows[0]));
    }

    [Fact]
    public void Connection_strings_per_engine()
    {
        var pg = SqlEngines.ConnectionString(new SqlConnectionInfo { Engine = SqlEngine.PostgreSql, Host = "db", Port = 5433, Database = "shop", User = "app", Ssl = SqlSsl.Require }, "pw", @"C:\r", readOnly: false);
        Assert.Contains("Host=db", pg);
        Assert.Contains("Port=5433", pg);
        Assert.Contains("SSL Mode=Require", pg);

        var ms = SqlEngines.ConnectionString(new SqlConnectionInfo { Engine = SqlEngine.SqlServer, Host = "sql01", Port = 1444, Database = "Sales" }, null, @"C:\r", readOnly: true);
        Assert.Contains("Data Source=sql01,1444", ms);
        Assert.Contains("Integrated Security=True", ms);
        Assert.DoesNotContain("Application Intent", ms); // SQL Server has no read-only session: routing to a replica isn't one
        Assert.Contains("Trust Server Certificate=True", ms); // a dev server's own certificate

        // Prod on Default SSL verifies the server; Dev keeps the engine's own.
        var prodMs = SqlEngines.ConnectionString(new SqlConnectionInfo { Engine = SqlEngine.SqlServer, Host = "sql01", Environment = "Prod" }, null, @"C:\r", readOnly: false);
        Assert.Contains("Trust Server Certificate=False", prodMs);
        Assert.Contains("SSL Mode=VerifyFull", SqlEngines.ConnectionString(new SqlConnectionInfo { Engine = SqlEngine.PostgreSql, Host = "db", Environment = "Prod" }, null, @"C:\r", false));
        Assert.Contains("SSL Mode=Prefer", SqlEngines.ConnectionString(new SqlConnectionInfo { Engine = SqlEngine.PostgreSql, Host = "db", Environment = "Dev" }, null, @"C:\r", false));
        Assert.Contains("SSL Mode=Require", SqlEngines.ConnectionString(new SqlConnectionInfo { Engine = SqlEngine.PostgreSql, Host = "db", Environment = "Prod", Ssl = SqlSsl.Require }, null, @"C:\r", false));
        Assert.Contains("sslmode=verifyfull", SqlEngines.ConnectionString(new SqlConnectionInfo { Engine = SqlEngine.MySql, Host = "db", Environment = "Prod" }, null, @"C:\r", false).Replace(" ", "").ToLowerInvariant());

        var lite = SqlEngines.ConnectionString(new SqlConnectionInfo { Engine = SqlEngine.Sqlite, Database = "data/app.db" }, null, @"C:\r", readOnly: true);
        Assert.Contains(@"C:\r\data\app.db", lite);
        Assert.Contains("Mode=ReadOnly", lite);
    }
}
