using Crew.Core.Sql;

namespace Crew.Core.Tests;

/// <summary>Editing a run's result where it's shown: which results can be, and their edits by key.</summary>
public class SqlResultEditTests
{
    private static readonly SqlSchemaInfo Schema = new(
    [
        new SqlTable("user", "app", ["id", "username", "email"],
            [new SqlTableColumn("id", "int", false, true), new SqlTableColumn("username", "varchar"), new SqlTableColumn("email", "varchar")]),
        new SqlTable("log", "app", ["at", "what"], [new SqlTableColumn("at", "datetime"), new SqlTableColumn("what", "text")]),
        new SqlTable("active", "app", ["id"], [new SqlTableColumn("id", "int")], View: true),
    ], []);

    private static IReadOnlyList<SqlColumn> Cols(params string[] names) => names.Select(n => new SqlColumn(n, "", SqlValueKind.Text)).ToList();

    [Theory]
    [InlineData("select * from user", "", "user")]
    [InlineData("SELECT u.* FROM `app`.`user` u WHERE id > 3 ORDER BY id LIMIT 10;", "app", "user")]
    [InlineData("select * from [db].[dbo].[user] with (nolock) where 1=1", "dbo", "user")]
    [InlineData("select id, 'a,b from x' from \"user\" as u -- from other\n", "", "user")]
    [InlineData("select * from user where id in (select id from log)", "", "user")]
    public void A_select_from_one_table_names_it(string sql, string schema, string table)
    {
        var e = sql.Contains('`') ? SqlEngine.MySql : sql.Contains('[') ? SqlEngine.SqlServer : SqlEngine.PostgreSql;
        Assert.Equal((schema, table), SqlResultEdit.TableOf(sql, e, out _));
    }

    [Theory]
    [InlineData("select * from user u join log l on 1=1", "JOIN")]
    [InlineData("select count(*) from user group by email", "GROUP")]
    [InlineData("select distinct email from user", "DISTINCT")]
    [InlineData("select * from user, log", "several")]
    [InlineData("select * from (select * from user) x", "subquery")]
    [InlineData("update user set email = 'x'", "SELECT")]
    [InlineData("select * from user union select * from user", "UNION")]
    public void Joins_groups_and_other_reads_are_not_one_table(string sql, string word)
    {
        Assert.Null(SqlResultEdit.TableOf(sql, SqlEngine.MySql, out var why));
        Assert.Contains(word, why);
    }

    [Fact]
    public void A_result_is_editable_when_it_shows_its_tables_whole_key()
    {
        var (s, why) = SqlResultEdit.SourceOf("select email, id, upper(username) as username2 from user", SqlEngine.MySql, Cols("email", "id", "username2"), Schema);
        Assert.Null(why);
        Assert.Equal(("app", "user"), (s!.Schema, s.Table));
        Assert.Equal(["email", "id", null], s.Columns);
        Assert.Equal([1], s.Key);

        var row = new string?[] { "a@x", "7", "ANN" };
        var update = SqlResultEdit.Update(s, row, new Dictionary<int, string?> { [0] = "b@x", [2] = "ignored: not a column" });
        Assert.Equal((SqlEdit.Update, "7"), (update.Kind, update.Key["id"]));
        Assert.Equal(["email"], update.Values.Keys);
        Assert.Equal(SqlEdit.Delete, SqlResultEdit.Delete(s, row).Kind);
    }

    [Fact]
    public void Without_its_key_a_view_or_an_unknown_table_says_why()
    {
        Assert.Contains("Add id", SqlResultEdit.SourceOf("select email from user", SqlEngine.MySql, Cols("email"), Schema).Why);
        Assert.Contains("no primary key", SqlResultEdit.SourceOf("select * from log", SqlEngine.MySql, Cols("at", "what"), Schema).Why);
        Assert.Contains("view", SqlResultEdit.SourceOf("select * from active", SqlEngine.MySql, Cols("id"), Schema).Why);
        Assert.Contains("isn't one", SqlResultEdit.SourceOf("select * from nope", SqlEngine.MySql, Cols("id"), Schema).Why);
        Assert.Contains("couldn't be read", SqlResultEdit.SourceOf("select * from user", SqlEngine.MySql, Cols("id"), null).Why);
    }
}
