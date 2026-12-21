using Crew.Core.Sql;
using Xunit;

namespace Crew.Core.Tests;

/// <summary>Splitting a .sql script into what runs, per engine, as each engine's own client does.</summary>
public class SqlScriptTests
{
    private static List<string> Texts(string script, SqlEngine engine) => SqlScript.Split(script, engine).Select(s => s.Text).ToList();

    [Fact]
    public void PostgreSQL_splits_on_semicolons_outside_strings_comments_and_dollar_bodies()
    {
        const string script = """
            -- seed; not a statement
            INSERT INTO notes(text) VALUES ('a; b'), (E'it\'s; fine');
            /* block; /* nested; */ still comment; */
            CREATE FUNCTION add(a int, b int) RETURNS int AS $$
              BEGIN RETURN a + b; END;
            $$ LANGUAGE plpgsql;
            DO $body$ BEGIN RAISE NOTICE 'x;y'; END $body$;
            SELECT "odd;name", $1 FROM t
            """;

        var all = SqlScript.Split(script, SqlEngine.PostgreSql);

        Assert.Equal(4, all.Count);
        Assert.StartsWith("-- seed; not a statement\nINSERT INTO notes", all[0].Text.Replace("\r\n", "\n"));
        Assert.Equal(1, all[0].Line);
        Assert.StartsWith("/* block;", all[1].Text);
        Assert.Contains("RETURN a + b; END;", all[1].Text);
        Assert.Equal(3, all[1].Line);
        Assert.StartsWith("DO $body$", all[2].Text);
        Assert.Equal("SELECT \"odd;name\", $1 FROM t", all[3].Text);
        Assert.Equal(8, all[3].Line);
    }

    [Fact]
    public void A_piece_of_only_comments_is_left_out()
    {
        Assert.Equal(["SELECT 1"], Texts("SELECT 1;\n-- the end;\n/* done */;\n", SqlEngine.PostgreSql));
        Assert.Empty(SqlScript.Split("  -- nothing\n", SqlEngine.Sqlite));
    }

    [Fact]
    public void MySQL_takes_DELIMITER_lines_backslash_escapes_hash_comments_and_backticks()
    {
        const string script = """
            # set up; really
            INSERT INTO `odd;table` VALUES ('it\'s; ok');
            DELIMITER //
            CREATE PROCEDURE p()
            BEGIN
              SELECT 1;
              SELECT 2;
            END //
            DELIMITER ;
            CALL p();
            """;

        var all = SqlScript.Split(script, SqlEngine.MySql);

        Assert.Equal(3, all.Count);
        Assert.EndsWith("VALUES ('it\\'s; ok')", all[0].Text);
        Assert.StartsWith("CREATE PROCEDURE p()", all[1].Text);
        Assert.EndsWith("END", all[1].Text);
        Assert.Equal(4, all[1].Line);
        Assert.Equal("CALL p()", all[2].Text);
        Assert.Equal(10, all[2].Line);
    }

    [Fact]
    public void SQL_Server_runs_batches_between_GO_lines_and_keeps_a_procedure_whole()
    {
        const string script = """
            DECLARE @n int = 1;
            SELECT @n AS n, [a;b] FROM t;
            GO
            CREATE PROCEDURE dbo.p AS
              SELECT 1;
              SELECT 2;
            go 2
            SELECT 3
            """;

        var batches = SqlScript.Split(script, SqlEngine.SqlServer);

        Assert.Equal(3, batches.Count);
        Assert.Contains("SELECT @n AS n", batches[0].Text); // DECLARE'd variables stay with their batch
        Assert.StartsWith("CREATE PROCEDURE dbo.p AS", batches[1].Text);
        Assert.EndsWith("SELECT 2;", batches[1].Text);
        Assert.Equal(4, batches[1].Line);
        Assert.Equal("SELECT 3", batches[2].Text);
        Assert.Equal(8, batches[2].Line);
    }

    [Fact]
    public void SQL_Server_s_statement_at_the_cursor_is_one_of_its_batch_but_a_block_stays_whole()
    {
        const string script = "SELECT 1;\nSELECT 2;\nIF 1 = 1\nBEGIN\n  PRINT 'a';\n  PRINT 'b';\nEND;\nSELECT CASE WHEN 1 = 1 THEN 'x' END;";

        Assert.Equal("SELECT 2", SqlScript.At(script, SqlEngine.SqlServer, script.IndexOf("SELECT 2", StringComparison.Ordinal) + 3)!.Text);
        var block = SqlScript.At(script, SqlEngine.SqlServer, script.IndexOf("PRINT 'b'", StringComparison.Ordinal))!;
        Assert.StartsWith("IF 1 = 1", block.Text);
        Assert.EndsWith("END", block.Text);
        Assert.Equal(3, block.Line);
        Assert.StartsWith("SELECT CASE", SqlScript.At(script, SqlEngine.SqlServer, script.Length - 2)!.Text);
    }

    [Fact]
    public void SQLite_keeps_a_trigger_s_body_whole_and_splits_its_transaction_statements()
    {
        const string script = """
            BEGIN TRANSACTION;
            CREATE TRIGGER t AFTER INSERT ON a BEGIN
              UPDATE b SET n = n + 1;
              INSERT INTO log VALUES (CASE WHEN 1 THEN 'x' END);
            END;
            COMMIT;
            """;

        var texts = Texts(script, SqlEngine.Sqlite);

        Assert.Equal(3, texts.Count);
        Assert.Equal("BEGIN TRANSACTION", texts[0]);
        Assert.StartsWith("CREATE TRIGGER", texts[1]);
        Assert.EndsWith("END", texts[1]);
        Assert.Equal("COMMIT", texts[2]);
    }

    [Fact]
    public void The_statement_at_the_cursor()
    {
        const string script = "SELECT 1;\n\nSELECT 2\n  FROM t;  \nSELECT 3;";

        Assert.Equal("SELECT 1", SqlScript.At(script, SqlEngine.PostgreSql, 3)!.Text);
        Assert.Equal("SELECT 2\n  FROM t", SqlScript.At(script, SqlEngine.PostgreSql, script.IndexOf("FROM", StringComparison.Ordinal))!.Text);
        // Just after the ";" (and the spaces after it): the statement it ended.
        Assert.Equal("SELECT 2\n  FROM t", SqlScript.At(script, SqlEngine.PostgreSql, script.IndexOf("t;", StringComparison.Ordinal) + 4)!.Text);
        // On the blank line: the next one.
        Assert.Equal("SELECT 2\n  FROM t", SqlScript.At(script, SqlEngine.PostgreSql, 10)!.Text);
        Assert.Null(SqlScript.At("  ", SqlEngine.PostgreSql, 1));
    }

    [Fact]
    public void A_selection_splits_with_its_lines_counted_in_the_file()
    {
        const string script = "SELECT 0;\nSELECT 1;\nSELECT 2;\nSELECT 3;";
        var from = script.IndexOf("SELECT 1", StringComparison.Ordinal);
        var to = script.IndexOf("SELECT 3", StringComparison.Ordinal);

        var part = SqlScript.SplitPart(script, SqlEngine.Sqlite, from, to);

        Assert.Equal(["SELECT 1", "SELECT 2"], part.Select(p => p.Text));
        Assert.Equal([2, 3], part.Select(p => p.Line));
        Assert.Equal(from, part[0].Start);
    }

    [Theory]
    [InlineData("SELECT * FROM t", false)]
    [InlineData("select 'DELETE FROM t' -- update", false)]
    [InlineData("WITH x AS (SELECT 1) SELECT * FROM x", false)]
    [InlineData("WITH gone AS (DELETE FROM t RETURNING *) SELECT * FROM gone", true)]
    [InlineData("SELECT * INTO backup FROM t", true)]
    [InlineData("EXPLAIN SELECT * FROM t", false)]
    [InlineData("EXPLAIN ANALYZE DELETE FROM t", true)]
    [InlineData("SHOW CREATE TABLE t", false)]
    [InlineData("insert into t values (1)", true)]
    [InlineData("TRUNCATE t", true)]
    [InlineData("VACUUM", true)]
    [InlineData("PRAGMA table_info(t)", false)]
    [InlineData("PRAGMA journal_mode = WAL", true)]
    [InlineData("-- only a comment", false)]
    public void Whether_a_statement_can_change_something(string sql, bool writes) =>
        Assert.Equal(writes, SqlScript.Writes(sql, SqlEngine.PostgreSql));

    [Fact]
    public void A_SQL_Server_batch_writes_when_any_statement_in_it_does()
    {
        var batches = SqlScript.Split("SELECT 1;\nUPDATE t SET a = 1;\nGO\nSELECT 2", SqlEngine.SqlServer);

        Assert.True(SqlScript.AnyWrites(batches, SqlEngine.SqlServer));
        Assert.False(SqlScript.AnyWrites([batches[1]], SqlEngine.SqlServer));
    }
}
