using Crew.Core.Sql;

namespace Crew.Core.Tests;

public class SqlRowFilterTests
{
    private static readonly string?[][] Rows = [["noor", "5", null], ["Noor.admin", "10", "a"], ["demo", "10.0", "a"]];

    private static int[] Shown(SqlRowFilter f) => [.. Enumerable.Range(0, Rows.Length).Where(i => f.Matches(Rows[i]))];

    private static SqlRowFilter With(params SqlColumnFilter[] filters)
    {
        var f = new SqlRowFilter();
        foreach (var x in filters) f.Columns[x.Column] = x;
        return f;
    }

    [Fact]
    public void Search_looks_in_every_column_whatever_the_case()
    {
        Assert.Equal([0, 1], Shown(new SqlRowFilter { Search = "NOOR" }));
        Assert.Equal([0, 1, 2], Shown(new SqlRowFilter()));
    }

    [Theory]
    [InlineData(1, SqlFilterOp.Equals, "10", new[] { 1, 2 })] // 10.0 is 10
    [InlineData(1, SqlFilterOp.Greater, "9", new[] { 1, 2 })] // as numbers, not text
    [InlineData(1, SqlFilterOp.Less, "9", new[] { 0 })]
    [InlineData(0, SqlFilterOp.StartsWith, "noor", new[] { 0, 1 })]
    [InlineData(0, SqlFilterOp.NotContains, "admin", new[] { 0, 2 })]
    [InlineData(2, SqlFilterOp.IsNull, "", new[] { 0 })]
    [InlineData(2, SqlFilterOp.NotEquals, "b", new[] { 1, 2 })] // as in SQL: not the NULL
    public void A_columns_condition(int column, SqlFilterOp op, string text, int[] shown) =>
        Assert.Equal(shown, Shown(With(new SqlColumnFilter(column, op, text))));

    [Fact]
    public void Ticked_values_count_instead_of_the_condition_and_every_filter_has_to_pass()
    {
        var ticked = new SqlColumnFilter(2, SqlFilterOp.Contains, "zzz", [null, "a"]);
        Assert.Equal([0, 1, 2], Shown(With(ticked)));
        Assert.Equal([1], Shown(With(ticked, new SqlColumnFilter(0, SqlFilterOp.Contains, "admin"))));
        Assert.Equal("is one of 2", ticked.Describe(SqlValueKind.Text));
        Assert.Equal("is NULL", new SqlColumnFilter(2, SqlFilterOp.Contains, "", [null]).Describe(SqlValueKind.Text));
    }

    [Fact]
    public void Values_come_with_their_counts()
    {
        Assert.Equal([(null, 1), ("a", 2)], SqlRowFilter.Values(Rows, 2, "", 10));
        Assert.Equal([("demo", 1)], SqlRowFilter.Values(Rows, 0, "dem", 10));
    }

    [Fact]
    public async Task Searching_all_rows_reads_past_the_row_limit()
    {
        var c = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        var sql = "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 1000) SELECT i FROM n";
        var f = With(new SqlColumnFilter(0, SqlFilterOp.Greater, "990"));
        var run = await SqlRunner.RunAsync(() => c, SqlEngine.Sqlite, SqlScript.Split(sql, SqlEngine.Sqlite), new SqlRunOptions(RowLimit: 10, Keep: f.Matches), CancellationToken.None);
        Assert.Equal(10, run.Results[0].Rows.Count);
        Assert.False(run.Results[0].More);
        Assert.Equal("991", run.Results[0].Rows[0][0]);
    }
}
