using Crew.Core.Runs;
using Crew.Core.Sql;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class SqlConsoleTests
{
    private static readonly SqlTable Students = new("students", "public", ["id", "name"], [new("id", "integer", false, true), new("name", "text")]);

    [Fact]
    public void A_tables_first_rows_come_by_its_key_and_stop()
    {
        Assert.Equal("SELECT * FROM \"public\".\"students\" ORDER BY \"id\" LIMIT 500", SqlConsole.FirstRowsOf(SqlEngine.PostgreSql, Students));
        Assert.Equal("SELECT TOP (500) * FROM [dbo].[log]", SqlConsole.FirstRowsOf(SqlEngine.SqlServer, new SqlTable("log", "dbo", ["at"])));
        Assert.False(SqlScript.AnyWrites(SqlScript.Split(SqlConsole.FirstRowsOf(SqlEngine.PostgreSql, Students), SqlEngine.PostgreSql), SqlEngine.PostgreSql));
    }

    [Fact]
    public void Run_takes_the_selection_else_the_statement_at_the_cursor()
    {
        const string text = "select 1;\nselect 2;";
        var (picked, what) = SqlConsole.Pick(text, SqlEngine.Sqlite, 0, 8, 8);
        Assert.Equal(("select 1", "the selection"), (Assert.Single(picked).Text.TrimEnd(';'), what));
        (picked, what) = SqlConsole.Pick(text, SqlEngine.Sqlite, 12, 12, 12);
        Assert.Equal(("select 2", "the statement at the cursor"), (Assert.Single(picked).Text.TrimEnd(';'), what));
        Assert.Equal(2, SqlConsole.Pick(text, SqlEngine.Sqlite, -1, -1, -1).Statements.Count);
        Assert.Equal("the query", SqlConsole.Pick("select 1", SqlEngine.Sqlite, 0, 0, 0).What);
        Assert.Empty(SqlConsole.Pick("  ", SqlEngine.Sqlite, 0, 0, 0).Statements);
    }

    [Fact]
    public void Found_databases_are_offered_once_and_not_when_saved()
    {
        static SqlConnectionInfo On(string db) => new() { Name = db, Engine = SqlEngine.PostgreSql, Host = "localhost", Database = db };
        var left = SqlConsole.NotSaved([new(".env", On("a"), null), new(".env", On("b"), null), new("compose.yml", On("b"), null)], [On("a")]);
        Assert.Equal((".env", "b"), (Assert.Single(left).Source, left[0].Connection.Name));
        Assert.Equal("A (2)", SqlConsole.FreeName([On("a")], "A"));
    }

    [Fact]
    public void A_connection_is_saved_with_its_password_only_in_the_locker()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var secrets = new FakeSecrets();
            var store = new RunConfigStore(path, secrets);
            var x = new SqlConnectionInfo { Name = "shop", Host = "localhost" };
            Assert.True(store.SaveConnection("C:/r", x, "hunter2"));
            x.Environment = SqlConnectionInfo.Prod;
            Assert.False(Assert.Single(store.For("C:/r").Connections).IsProd); // a copy: the form's edits aren't in until saved
            Assert.True(store.SaveConnection("C:/r", x, null));
            Assert.True(Assert.Single(store.For("C:/r").Connections).IsProd);
            Assert.Equal("hunter2", store.Password(x.Id));
            Assert.DoesNotContain("hunter2", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }
}
