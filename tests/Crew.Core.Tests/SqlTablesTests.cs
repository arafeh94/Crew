using System.Text;
using Crew.Core.Sql;
using Microsoft.Data.Sqlite;

namespace Crew.Core.Tests;

public class SqlTablesTests
{
    [Fact]
    public void Each_engine_gets_its_own_statements()
    {
        var users = new SqlTableRef("public", "users", To: "users_copy");
        Assert.Equal(["CREATE TABLE \"public\".\"users_copy\" (LIKE \"public\".\"users\" INCLUDING ALL)",
            "INSERT INTO \"public\".\"users_copy\" OVERRIDING SYSTEM VALUE SELECT * FROM \"public\".\"users\""],
            SqlTables.Statements(SqlEngine.PostgreSql, SqlTables.Duplicate, users).Sql);
        Assert.Equal(["CREATE TABLE `users_copy` LIKE `users`"], SqlTables.Statements(SqlEngine.MySql, SqlTables.DuplicateEmpty, users).Sql);
        Assert.Equal(["SELECT * INTO [public].[users_copy] FROM [public].[users]"], SqlTables.Statements(SqlEngine.SqlServer, SqlTables.Duplicate, users).Sql);
        Assert.Equal(["TRUNCATE TABLE `users`"], SqlTables.Statements(SqlEngine.MySql, SqlTables.Truncate, users).Sql);
        Assert.Equal(["DELETE FROM \"users\""], SqlTables.Statements(SqlEngine.Sqlite, SqlTables.Truncate, users with { Schema = "main" }).Sql);
        Assert.Equal(["RENAME TABLE `users` TO `people`"], SqlTables.Statements(SqlEngine.MySql, SqlTables.Rename, users with { To = "people" }).Sql);
        Assert.Equal(["EXEC sp_rename N'[dbo].[o''k]', N'people'"], SqlTables.Statements(SqlEngine.SqlServer, SqlTables.Rename, new SqlTableRef("dbo", "o'k", To: "people")).Sql);
        Assert.Equal(["DROP VIEW \"public\".\"adults\""], SqlTables.Statements(SqlEngine.PostgreSql, SqlTables.Drop, new SqlTableRef("public", "adults", View: true)).Sql);
        // A view has no rows of its own to copy or empty; a copy needs a name.
        Assert.Null(SqlTables.Statements(SqlEngine.PostgreSql, SqlTables.Truncate, new SqlTableRef("public", "adults", View: true)).Sql);
        Assert.Null(SqlTables.Statements(SqlEngine.PostgreSql, SqlTables.Duplicate, users with { To = " " }).Sql);
    }

    [Fact]
    public void Values_are_written_for_the_engine()
    {
        Assert.Equal("NULL", SqlTables.Literal(SqlEngine.MySql, DBNull.Value));
        Assert.Equal("TRUE", SqlTables.Literal(SqlEngine.PostgreSql, true));
        Assert.Equal("0", SqlTables.Literal(SqlEngine.SqlServer, false));
        Assert.Equal("1.5", SqlTables.Literal(SqlEngine.MySql, 1.5m));
        Assert.Equal("'it''s \\\\ here'", SqlTables.Literal(SqlEngine.MySql, "it's \\ here"));
        Assert.Equal("N'x'", SqlTables.Literal(SqlEngine.SqlServer, "x"));
        Assert.Equal("X'0AFF'", SqlTables.Literal(SqlEngine.Sqlite, new byte[] { 10, 255 }));
        Assert.Equal("'\\x0AFF'", SqlTables.Literal(SqlEngine.PostgreSql, new byte[] { 10, 255 }));
        Assert.Equal("'2026-12-22'", SqlTables.Literal(SqlEngine.PostgreSql, new DateOnly(2026, 12, 22)));
    }

    [Fact]
    public async Task Tables_are_copied_emptied_renamed_dropped_and_exported_on_a_real_database()
    {
        var folder = Directory.CreateTempSubdirectory("crew-sqltables-");
        var file = Path.Combine(folder.FullName, "t.db");
        try
        {
            await using (var db = new SqliteConnection($"Data Source={file}"))
            {
                await db.OpenAsync();
                await using var cmd = db.CreateCommand();
                cmd.CommandText = "CREATE TABLE users (id INTEGER PRIMARY KEY, email TEXT, age INTEGER); "
                    + "INSERT INTO users VALUES (1, 'a@x', 30), (2, 'b,\"c\"', 40), (3, NULL, 50);";
                await cmd.ExecuteNonQueryAsync();
            }
            SqliteConnection.ClearAllPools();
            var c = new SqlConnectionInfo { Engine = SqlEngine.Sqlite, Database = file };
            var repo = folder.FullName;
            async Task<string[]> Rows(string table) =>
                (await SqlBrowse.RowsAsync(c, null, repo, "main", table, [], false, null, 10, 0, CancellationToken.None)).Grid!.Rows.Select(r => string.Join("|", r)).ToArray();

            var copied = await SqlTables.ApplyAsync(c, null, repo, SqlTables.Duplicate, [new SqlTableRef("main", "users", To: "users_copy")], CancellationToken.None);
            Assert.Equal(1, copied.Done);
            Assert.Equal(3, (await Rows("users_copy")).Length);

            var emptied = await SqlTables.ApplyAsync(c, null, repo, SqlTables.Truncate, [new SqlTableRef("main", "users_copy")], CancellationToken.None);
            Assert.Equal(1, emptied.Done);
            Assert.Empty(await Rows("users_copy"));

            await SqlTables.ApplyAsync(c, null, repo, SqlTables.Rename, [new SqlTableRef("main", "users_copy", To: "people")], CancellationToken.None);
            Assert.Empty(await Rows("people"));

            // One fails (no such table), the other is still dropped.
            var dropped = await SqlTables.ApplyAsync(c, null, repo, SqlTables.Drop, [new SqlTableRef("main", "nope"), new SqlTableRef("main", "people")], CancellationToken.None);
            Assert.Equal(1, dropped.Done);
            Assert.Equal("nope", Assert.Single(dropped.Failed).Table);

            var refused = await SqlTables.ApplyAsync(new SqlConnectionInfo { Engine = SqlEngine.Sqlite, Database = file, ReadOnly = true }, null, repo,
                SqlTables.Drop, [new SqlTableRef("main", "users")], CancellationToken.None);
            Assert.Equal(0, refused.Done);

            async Task<string> Export(string format)
            {
                using var stream = new MemoryStream();
                var (n, error) = await SqlTables.ExportAsync(c, null, repo, new SqlTableRef("main", "users"), format, stream, CancellationToken.None);
                Assert.Null(error);
                Assert.Equal(3, n);
                return Encoding.UTF8.GetString(stream.ToArray()).TrimStart('\uFEFF');
            }
            Assert.Equal("id,email,age\r\n1,a@x,30\r\n2,\"b,\"\"c\"\"\",40\r\n3,,50\r\n", await Export(SqlTables.Csv));
            Assert.Contains("\"email\": null", await Export(SqlTables.Json));
            Assert.Contains("\"age\": 30", await Export(SqlTables.Json));
            var inserts = await Export(SqlTables.Sql);
            Assert.StartsWith("INSERT INTO \"users\" (\"id\", \"email\", \"age\") VALUES (1, 'a@x', 30);\n", inserts);
            Assert.Contains("(3, NULL, 50);", inserts);
            SqliteConnection.ClearAllPools();
        }
        finally
        {
            try { folder.Delete(recursive: true); } catch (IOException) { }
        }
    }
}
