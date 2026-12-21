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

    [Theory]
    // PostgreSQL's E'…' strings take \' (the write after it isn't hidden in a string).
    [InlineData("WITH a AS (SELECT E'\\'' AS x), d AS (DELETE FROM t RETURNING 1) SELECT * FROM d", SqlEngine.PostgreSql, true)]
    [InlineData("SELECT E'it\\'s' AS x", SqlEngine.PostgreSql, false)]
    // A SQL Server batch writes when any of its statements does, not only its first.
    [InlineData("SET NOCOUNT ON; UPDATE t SET x = 1; SELECT * FROM t;", SqlEngine.SqlServer, true)]
    [InlineData("SET NOCOUNT ON; SELECT * FROM t;", SqlEngine.SqlServer, false)]
    // Functions that change something from a SELECT.
    [InlineData("SELECT nextval('orders_id_seq')", SqlEngine.PostgreSql, true)]
    [InlineData("SELECT pg_terminate_backend(42)", SqlEngine.PostgreSql, true)]
    [InlineData("SELECT NEXT VALUE FOR dbo.ids", SqlEngine.SqlServer, true)]
    // The words the check used to miss.
    [InlineData("SET @@GLOBAL.max_connections = 10", SqlEngine.MySql, true)]
    [InlineData("SET @@persist.max_connections = 10", SqlEngine.MySql, true)]
    [InlineData("SET @x = 1", SqlEngine.MySql, false)]
    [InlineData("PRAGMA user_version(5)", SqlEngine.Sqlite, true)]
    [InlineData("PRAGMA optimize", SqlEngine.Sqlite, true)]
    [InlineData("PRAGMA main.table_info(t)", SqlEngine.Sqlite, false)]
    [InlineData("PRAGMA user_version", SqlEngine.Sqlite, false)]
    [InlineData("START REPLICA", SqlEngine.MySql, true)]
    [InlineData("START SLAVE", SqlEngine.MySql, true)]
    [InlineData("START TRANSACTION", SqlEngine.MySql, false)]
    public void Writes_per_engine(string sql, SqlEngine engine, bool writes) =>
        Assert.Equal(writes, SqlScript.Writes(sql, engine));

    [Fact]
    public void MySQL_s_double_dash_is_a_comment_only_before_a_space()
    {
        Assert.Equal(["SELECT 1--1", "DELETE FROM t"], Texts("SELECT 1--1; DELETE FROM t;", SqlEngine.MySql));
        Assert.Equal(["SELECT 1 -- note; not a statement\nFROM t"], Texts("SELECT 1 -- note; not a statement\nFROM t", SqlEngine.MySql));
        // PostgreSQL's "--" needs nothing after it: the rest of the line is a comment.
        Assert.Equal(["SELECT 1--1; DELETE FROM t;"], Texts("SELECT 1--1; DELETE FROM t;", SqlEngine.PostgreSql));
    }

    [Fact]
    public void T_SQL_comments_nest()
    {
        const string script = "/* a /* b; */ still; a comment */ SELECT 1;";

        var at = SqlScript.At(script, SqlEngine.SqlServer, script.IndexOf("SELECT", StringComparison.Ordinal))!;

        Assert.Equal(script.TrimEnd(';'), at.Text);
        Assert.Equal(["SELECT"], SqlScript.Words(at.Text, SqlEngine.SqlServer));
    }

    [Fact]
    public void MySQL_s_DELIMITER_is_its_first_word()
    {
        const string script = "DELIMITER $$ -- procedures below\nCREATE PROCEDURE p()\nBEGIN\n  SELECT 1;\nEND$$\nDELIMITER ;\nCALL p();";

        var all = SqlScript.Split(script, SqlEngine.MySql);

        Assert.Equal(2, all.Count);
        Assert.EndsWith("END", all[0].Text);
        Assert.Equal("CALL p()", all[1].Text);
    }

    [Fact]
    public void SQL_Server_s_statement_at_the_cursor_takes_the_variables_its_batch_declared()
    {
        const string script = "DECLARE @id int = 5;\nSELECT * FROM t WHERE id = @id;\nDELETE FROM t WHERE id = @id;\nSELECT 2;\nGO\nSELECT @id;";

        // Uses @id: its batch from the start through it (not the DELETE after it).
        var select = SqlScript.At(script, SqlEngine.SqlServer, script.IndexOf("SELECT *", StringComparison.Ordinal) + 3)!;
        Assert.Equal("DECLARE @id int = 5;\nSELECT * FROM t WHERE id = @id", select.Text);
        Assert.Equal((0, 1), (select.Start, select.Line));
        // Uses none: itself.
        Assert.Equal("SELECT 2", SqlScript.At(script, SqlEngine.SqlServer, script.IndexOf("SELECT 2", StringComparison.Ordinal))!.Text);
        // Another batch's variable isn't this batch's: itself.
        Assert.Equal("SELECT @id", SqlScript.At(script, SqlEngine.SqlServer, script.Length - 2)!.Text);
        // @@ROWCOUNT is the server's.
        Assert.Equal("SELECT @@ROWCOUNT", SqlScript.At("DECLARE @n int;\nSELECT @@ROWCOUNT;", SqlEngine.SqlServer, 20)!.Text);
    }

    [Theory]
    [InlineData("SELECT * FROM t", SqlEngine.PostgreSql, true, true)]
    [InlineData("EXPLAIN SELECT 1", SqlEngine.PostgreSql, true, true)]
    [InlineData("SELECT nextval('s')", SqlEngine.PostgreSql, false, false)]
    [InlineData("WITH d AS (DELETE FROM t RETURNING *) SELECT * FROM d", SqlEngine.PostgreSql, false, false)]
    [InlineData("SET search_path = shop", SqlEngine.PostgreSql, false, false)]
    [InlineData("CALL refresh()", SqlEngine.MySql, false, false)]
    [InlineData("SHOW TABLES", SqlEngine.MySql, true, true)]
    [InlineData("DECLARE @id int = 5; SELECT * FROM t WHERE id = @id", SqlEngine.SqlServer, true, true)]
    [InlineData("SET NOCOUNT ON; SELECT * FROM t", SqlEngine.SqlServer, true, true)] // session settings SSMS scripts start with
    [InlineData("SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED; SELECT * FROM t", SqlEngine.SqlServer, true, true)]
    [InlineData("SET DATEFORMAT dmy; SET LANGUAGE us_english; SET ARITHABORT ON; SELECT * FROM t", SqlEngine.SqlServer, true, true)]
    [InlineData("SET IDENTITY_INSERT t ON; SELECT * FROM t", SqlEngine.SqlServer, false, false)]
    [InlineData("SET SHOWPLAN_XML ON; SELECT * FROM t", SqlEngine.SqlServer, false, false)] // changes what comes back
    [InlineData("SET ROWCOUNT 10; SELECT * FROM t", SqlEngine.SqlServer, false, false)]
    [InlineData("SELECT * FROM a; SELECT * FROM b", SqlEngine.SqlServer, true, false)]
    [InlineData("SELECT * FROM a; PRINT 'done'", SqlEngine.SqlServer, true, false)]
    [InlineData("SET NOCOUNT ON; UPDATE t SET x = 1; SELECT * FROM t", SqlEngine.SqlServer, false, false)]
    public void Plain_reads_can_run_again_and_be_cut(string sql, SqlEngine engine, bool plain, bool cut)
    {
        Assert.Equal(plain, SqlScript.PlainRead(sql, engine));
        Assert.Equal(cut, SqlScript.EndsWithItsOnlyQuery(sql, engine));
    }

    [Theory]
    [InlineData("SET NOCOUNT ON", SqlEngine.SqlServer, true)]
    [InlineData("SET ANSI_NULLS ON;\nSET QUOTED_IDENTIFIER ON", SqlEngine.SqlServer, true)]
    [InlineData("DECLARE @n int = 1; PRINT @n", SqlEngine.SqlServer, true)] // its own batch's
    [InlineData("SELECT 1", SqlEngine.SqlServer, true)]
    [InlineData("USE shop", SqlEngine.SqlServer, false)]
    [InlineData("CREATE TABLE #t (a int)", SqlEngine.SqlServer, false)]
    [InlineData("SET @x = 5", SqlEngine.MySql, false)] // a session's variable: a later statement may use it
    [InlineData("SELECT 1", SqlEngine.MySql, true)]
    public void What_can_run_before_a_Load_more(string sql, SqlEngine engine, bool harmless) =>
        Assert.Equal(harmless, SqlScript.LeavesNothing(sql, engine));

    [Fact]
    public void Load_more_sets_the_session_settings_made_before_it_again()
    {
        // SET DATEFORMAT and LANGUAGE change how '01/02/2024' is read, ANSI_NULLS OFF which rows "= NULL" matches.
        var statements = SqlScript.Split("SET NOCOUNT ON;\nSET DATEFORMAT dmy;\nGO\nSET LANGUAGE us_english; SET ANSI_NULLS OFF; DECLARE @n int = 1; PRINT @n;\nGO\nSELECT * FROM t WHERE d > '01/02/2024';", SqlEngine.SqlServer);
        Assert.Equal(3, statements.Count);
        Assert.True(statements.Take(2).All(s => SqlScript.LeavesNothing(s.Text, SqlEngine.SqlServer)));

        var replay = SqlScript.Replay(statements.Take(2), SqlEngine.SqlServer)!;
        Assert.Equal("SET NOCOUNT ON;\nSET DATEFORMAT dmy;\nSET LANGUAGE us_english;\nSET ANSI_NULLS OFF", replay.Text); // the batch's variables aren't the session's
        Assert.Null(SqlScript.Replay(statements.Take(0), SqlEngine.SqlServer));
        Assert.Null(SqlScript.Replay([new SqlStatement("SELECT 1", 0, 1)], SqlEngine.SqlServer));
        Assert.Null(SqlScript.Replay([new SqlStatement("SET search_path = shop", 0, 1)], SqlEngine.PostgreSql)); // no Load more after it there
    }
}
