using Crew.Core.Sql;
using Microsoft.Data.Sqlite;

namespace Crew.Core.Tests;

public class SqlBrowseTests
{
    [Fact]
    public void Names_are_quoted_for_each_engine()
    {
        Assert.Equal("\"a\"\"b\"", SqlBrowse.Quote(SqlEngine.PostgreSql, "a\"b"));
        Assert.Equal("`a``b`", SqlBrowse.Quote(SqlEngine.MySql, "a`b"));
        Assert.Equal("[a]]b]", SqlBrowse.Quote(SqlEngine.SqlServer, "a]b"));
        Assert.Equal("\"public\".\"users\"", SqlBrowse.Table(SqlEngine.PostgreSql, "public", "users"));
        Assert.Equal("\"users\"", SqlBrowse.Table(SqlEngine.Sqlite, "main", "users"));
        Assert.Equal("`users`", SqlBrowse.Table(SqlEngine.MySql, "shop", "users"));
    }

    [Fact]
    public void A_page_asks_one_row_more_than_it_shows()
    {
        Assert.Equal("SELECT * FROM \"public\".\"users\" WHERE age > 3 ORDER BY \"id\" DESC LIMIT 51 OFFSET 100",
            SqlBrowse.SelectSql(SqlEngine.PostgreSql, "public", "users", ["id"], true, " age > 3 ", 50, 100));
        Assert.Equal("SELECT TOP (51) * FROM [dbo].[users]", SqlBrowse.SelectSql(SqlEngine.SqlServer, "dbo", "users", [], false, null, 50, 0));
        Assert.Equal("SELECT * FROM [dbo].[users] ORDER BY (SELECT NULL) OFFSET 50 ROWS FETCH NEXT 51 ROWS ONLY",
            SqlBrowse.SelectSql(SqlEngine.SqlServer, "dbo", "users", [], false, null, 50, 50));
    }

    [Fact]
    public void Edits_become_parameterised_statements_by_key()
    {
        var update = new SqlEdit(SqlEdit.Update, new Dictionary<string, string?> { ["id"] = "7" }, new Dictionary<string, string?> { ["email"] = "a@b.c", ["name"] = null });
        var (sql, ps, error) = SqlBrowse.EditSql(SqlEngine.PostgreSql, "public", "users", update);
        Assert.Null(error);
        Assert.Equal("UPDATE \"public\".\"users\" SET \"email\" = @p0, \"name\" = NULL WHERE \"id\" = @p1", sql);
        Assert.Equal([("@p0", "a@b.c"), ("@p1", (string?)"7")], ps);
        Assert.Equal("UPDATE \"public\".\"users\" SET \"email\" = 'a@b.c', \"name\" = NULL WHERE \"id\" = '7';", SqlBrowse.Preview(SqlEngine.PostgreSql, "public", "users", update));

        var noKey = new SqlEdit(SqlEdit.Delete, new Dictionary<string, string?>(), new Dictionary<string, string?>());
        Assert.NotNull(SqlBrowse.EditSql(SqlEngine.Sqlite, "", "t", noKey).Error);
        var insert = new SqlEdit(SqlEdit.Insert, new Dictionary<string, string?>(), new Dictionary<string, string?>());
        Assert.Equal("INSERT INTO `t` () VALUES ()", SqlBrowse.EditSql(SqlEngine.MySql, "", "t", insert).Sql);
    }

    [Fact]
    public async Task A_sqlite_table_is_read_by_page_and_its_edits_apply_together_or_not_at_all()
    {
        var folder = Directory.CreateTempSubdirectory("crew-browse-");
        var file = Path.Combine(folder.FullName, "app.db");
        try
        {
            await using (var db = new SqliteConnection($"Data Source={file}"))
            {
                await db.OpenAsync();
                await using var cmd = db.CreateCommand();
                cmd.CommandText = "CREATE TABLE users (id INTEGER PRIMARY KEY, email TEXT, age INTEGER); "
                    + "INSERT INTO users VALUES (1, 'a@x', 30), (2, 'b@x', 40), (3, NULL, 50); CREATE VIEW adults AS SELECT * FROM users WHERE age > 35;";
                await cmd.ExecuteNonQueryAsync();
            }
            SqliteConnection.ClearAllPools();
            var c = new SqlConnectionInfo { Engine = SqlEngine.Sqlite, Database = file };

            var (schema, _) = await SqlSchema.ReadAsync(c, null, folder.FullName, CancellationToken.None);
            var users = schema!.Tables.Single(t => t.Name == "users");
            Assert.Equal(["id"], users.Key);
            Assert.Equal("INTEGER", users.Detail![0].Type);
            Assert.True(schema.Tables.Single(t => t.Name == "adults").View);

            var (page, error) = await SqlBrowse.RowsAsync(c, null, folder.FullName, "main", "users", ["id"], false, null, 2, 0, CancellationToken.None);
            Assert.Null(error);
            Assert.Equal(["id", "email", "age"], page!.Columns);
            Assert.Equal(2, page.Rows.Count);
            Assert.True(page.More);
            Assert.Equal("1", page.Rows[0][0]);

            var ok = await SqlBrowse.ApplyAsync(c, null, folder.FullName, "main", "users",
            [
                new SqlEdit(SqlEdit.Update, new Dictionary<string, string?> { ["id"] = "1" }, new Dictionary<string, string?> { ["email"] = "new@x", ["age"] = "31" }),
                new SqlEdit(SqlEdit.Insert, new Dictionary<string, string?>(), new Dictionary<string, string?> { ["email"] = "d@x", ["age"] = "20" }),
                new SqlEdit(SqlEdit.Delete, new Dictionary<string, string?> { ["id"] = "3" }, new Dictionary<string, string?>()),
            ], CancellationToken.None);
            Assert.True(ok.Ok, ok.Error);
            Assert.Equal(3, ok.Rows);

            // A key that matches nothing: the whole set rolls back, the first edit too.
            var miss = await SqlBrowse.ApplyAsync(c, null, folder.FullName, "main", "users",
            [
                new SqlEdit(SqlEdit.Update, new Dictionary<string, string?> { ["id"] = "2" }, new Dictionary<string, string?> { ["email"] = "kept?" }),
                new SqlEdit(SqlEdit.Delete, new Dictionary<string, string?> { ["id"] = "99" }, new Dictionary<string, string?>()),
            ], CancellationToken.None);
            Assert.False(miss.Ok);
            Assert.Equal(1, miss.At);

            var (after, _) = await SqlBrowse.RowsAsync(c, null, folder.FullName, "main", "users", ["id"], false, null, 10, 0, CancellationToken.None);
            Assert.Equal(["1|new@x|31", "2|b@x|40", "4|d@x|20"], after!.Rows.Select(r => string.Join("|", r)));

            var readOnly = await SqlBrowse.ApplyAsync(new SqlConnectionInfo { Engine = SqlEngine.Sqlite, Database = file, ReadOnly = true }, null, folder.FullName, "main", "users",
                [new SqlEdit(SqlEdit.Delete, new Dictionary<string, string?> { ["id"] = "1" }, new Dictionary<string, string?>())], CancellationToken.None);
            Assert.False(readOnly.Ok);
            SqliteConnection.ClearAllPools();
        }
        finally { try { folder.Delete(true); } catch (IOException) { } }
    }
}
