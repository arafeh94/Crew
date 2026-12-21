using Crew.Core.Sql;
using Microsoft.Data.Sqlite;

namespace Crew.Core.Tests;

public class SqlSchemaTests
{
    [Fact]
    public void Rows_become_tables_with_their_columns_in_order()
    {
        var tables = SqlSchema.Tables([("public", "users", "id"), ("public", "users", "email"), ("public", "orders", "id"), ("public", "users", "email"), ("", "", "x")]);

        Assert.Equal(["users", "orders"], tables.Select(t => t.Name));
        Assert.Equal(["id", "email"], tables[0].Columns);
    }

    [Theory]
    [InlineData(SqlEngine.PostgreSql)]
    [InlineData(SqlEngine.MySql)]
    [InlineData(SqlEngine.SqlServer)]
    [InlineData(SqlEngine.Sqlite)]
    public void Each_engine_has_its_queries(SqlEngine engine)
    {
        Assert.StartsWith("SELECT", SqlSchema.ColumnsQuery(engine));
        Assert.StartsWith("SELECT", SqlSchema.KeysQuery(engine));
    }

    [Fact]
    public async Task A_sqlite_database_s_tables_columns_and_foreign_keys_are_read()
    {
        var folder = Directory.CreateTempSubdirectory("crew-schema-");
        var file = Path.Combine(folder.FullName, "app.db");
        try
        {
            await using (var db = new SqliteConnection($"Data Source={file}"))
            {
                await db.OpenAsync();
                await using var cmd = db.CreateCommand();
                cmd.CommandText = "CREATE TABLE users (id INTEGER PRIMARY KEY, email TEXT); "
                    + "CREATE TABLE orders (id INTEGER PRIMARY KEY, user_id INTEGER REFERENCES users(id), total REAL);";
                await cmd.ExecuteNonQueryAsync();
            }
            SqliteConnection.ClearAllPools();

            var (schema, error) = await SqlSchema.ReadAsync(new SqlConnectionInfo { Engine = SqlEngine.Sqlite, Database = file }, null, folder.FullName, CancellationToken.None);
            SqliteConnection.ClearAllPools();

            Assert.Null(error);
            Assert.NotNull(schema);
            Assert.Equal(["orders", "users"], schema.Tables.Select(t => t.Name));
            Assert.Equal(["id", "user_id", "total"], schema.Tables[0].Columns);
            Assert.Equal(new SqlForeignKey("orders", "user_id", "users", "id"), Assert.Single(schema.Keys));
        }
        finally { try { folder.Delete(true); } catch (IOException) { } }
    }
}
