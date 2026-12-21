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
    [InlineData("select count(*) from user group by email", "GROUP")]
    [InlineData("select distinct email from user", "DISTINCT")]
    [InlineData("update user set email = 'x'", "SELECT")]
    [InlineData("select * from user union select * from user", "UNION")]
    [InlineData("select 1", "FROM")]
    public void Groups_unions_and_other_reads_are_no_tables_rows(string sql, string word)
    {
        Assert.Null(SqlResultEdit.Read(sql, SqlEngine.MySql, out var why));
        Assert.Contains(word, why);
    }

    private static readonly SqlSchemaInfo Joined = new(
    [
        new SqlTable("user", "app", ["id", "username"], [new SqlTableColumn("id", "int", false, true), new SqlTableColumn("username", "varchar")]),
        new SqlTable("member_profile", "app", ["id", "user_id", "first_name"],
            [new SqlTableColumn("id", "int", false, true), new SqlTableColumn("user_id", "int"), new SqlTableColumn("first_name", "varchar")]),
    ], []);

    [Fact]
    public void A_joined_result_edits_the_table_whose_key_it_shows()
    {
        // mp.*: the result is member_profile's columns, in order.
        var sql = "SELECT mp.* FROM user INNER JOIN member_profile mp ON mp.user_id = user.id WHERE user.id > 1";
        var (s, why) = SqlResultEdit.SourceOf(sql, SqlEngine.MySql, Cols("id", "user_id", "first_name"), Joined);
        Assert.Null(why);
        Assert.Equal("member_profile", s!.Table);
        Assert.Equal(["id", "user_id", "first_name"], s.Columns);
        Assert.Equal([0], s.Key);

        // *: both tables' columns; "id" twice, told apart by place. member_profile shows more columns: it's the one.
        (s, why) = SqlResultEdit.SourceOf("select * from user u join member_profile mp on mp.user_id = u.id", SqlEngine.MySql,
            Cols("id", "username", "id", "user_id", "first_name"), Joined);
        Assert.Equal("member_profile", s!.Table);
        Assert.Equal([2], s.Key);
        Assert.Equal([null, null, "id", "user_id", "first_name"], s.Columns);

        // Columns picked from both, and an alias: the user's key is shown, member_profile's isn't.
        (s, why) = SqlResultEdit.SourceOf("select u.id, u.username as name, mp.first_name from user u, member_profile mp", SqlEngine.MySql,
            Cols("id", "name", "first_name"), Joined);
        Assert.Equal("user", s!.Table);
        Assert.Equal(["id", "username", null], s.Columns);

        // The tables of a join, with its USING skipped.
        var read = SqlResultEdit.Read("select * from user u left outer join log l using (id), app.member_profile mp order by 1", SqlEngine.MySql, out _);
        Assert.Equal(["user u", "log l", "member_profile mp"], read!.Value.Refs.Select(r => $"{r.Table} {r.Name}"));

        // No key shown: says which to add.
        (_, why) = SqlResultEdit.SourceOf("select mp.first_name from user u join member_profile mp on mp.user_id = u.id", SqlEngine.MySql, Cols("first_name"), Joined);
        Assert.Contains("Add mp.id", why);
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
