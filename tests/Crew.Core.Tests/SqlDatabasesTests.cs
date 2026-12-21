using Crew.Core.Sql;

namespace Crew.Core.Tests;

public class SqlDatabasesTests
{
    [Theory]
    [InlineData(SqlEngine.PostgreSql, "pg_database", "postgres")]
    [InlineData(SqlEngine.MySql, "SHOW DATABASES", "")]
    [InlineData(SqlEngine.SqlServer, "sys.databases", "master")]
    public void Each_server_lists_its_databases_from_one_every_server_has(SqlEngine engine, string query, string from)
    {
        Assert.Contains(query, SqlEngines.DatabasesQuery(engine));
        Assert.Equal(from, SqlEngines.ServerDatabase(engine));
    }

    [Fact] public void A_file_has_no_list() => Assert.Null(SqlEngines.DatabasesQuery(SqlEngine.Sqlite));

    [Theory]
    [InlineData(SqlEngine.MySql, "information_schema", true)]
    [InlineData(SqlEngine.MySql, "MySQL", true)]
    [InlineData(SqlEngine.MySql, "instructwin", false)]
    [InlineData(SqlEngine.SqlServer, "tempdb", true)]
    [InlineData(SqlEngine.PostgreSql, "postgres", false)]
    public void The_servers_own_databases_are_left_out(SqlEngine engine, string name, bool own) =>
        Assert.Equal(own, SqlEngines.SystemDatabase(engine, name));

    [Fact] public async Task A_server_that_isnt_there_says_why()
    {
        var c = new SqlConnectionInfo { Engine = SqlEngine.MySql, Host = "127.0.0.1", Port = 1, User = "root" };
        var (names, error) = await SqlEngines.DatabasesAsync(c, null, Path.GetTempPath(), CancellationToken.None);
        Assert.Empty(names);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }
}
