using Crew.Core.Sql;
using Xunit;

namespace Crew.Core.Tests;

/// <summary>
/// What keeps a Roll back or Read only run inside its own transaction, per engine: the statements it skips, the ones
/// it refuses before anything runs, and when a Prod run asks first. Logic only: no server.
/// </summary>
public class SqlGuardTests
{
    private static IReadOnlyList<SqlRefusal> Refused(string script, SqlEngine engine, bool readOnly = false) =>
        SqlGuard.Refusals(SqlScript.Split(script, engine), engine, readOnly);

    [Fact]
    public void SQL_Server_refuses_a_COMMIT_with_no_BEGIN_TRAN_before_it()
    {
        // One batch: the UPDATE, then a COMMIT that would commit the run's own transaction.
        var bare = Refused("SELECT 1;\nGO\nUPDATE orders SET status = 'x';\nCOMMIT;", SqlEngine.SqlServer);
        Assert.Equal((1, 3), (bare.Single().Statement, bare.Single().Line));
        Assert.StartsWith("COMMIT with no BEGIN TRAN", bare.Single().Reason);

        // Its own BEGIN TRAN … COMMIT nest inside the run's: fine, across batches too.
        Assert.Empty(Refused("BEGIN TRAN;\nUPDATE t SET a = 1;\nCOMMIT TRAN;", SqlEngine.SqlServer));
        Assert.Empty(Refused("BEGIN TRANSACTION\nGO\nUPDATE t SET a = 1\nGO\nCOMMIT\nGO", SqlEngine.SqlServer));
        Assert.Empty(Refused("BEGIN TRY\n  BEGIN TRAN;\n  UPDATE t SET a = 1;\n  COMMIT;\nEND TRY\nBEGIN CATCH\n  IF @@TRANCOUNT > 0 ROLLBACK;\n  THROW;\nEND CATCH", SqlEngine.SqlServer));
        // One COMMIT too many, inside an IF.
        Assert.Single(Refused("BEGIN TRAN; UPDATE t SET a = 1; COMMIT; IF @@TRANCOUNT > 0 COMMIT;", SqlEngine.SqlServer));
        // A procedure's body isn't run by making it.
        Assert.Empty(Refused("CREATE PROCEDURE dbo.p AS\n  UPDATE t SET a = 1;\n  COMMIT;", SqlEngine.SqlServer));
        // "COMMITTED" and a string aren't COMMIT.
        Assert.Empty(Refused("SET TRANSACTION ISOLATION LEVEL READ COMMITTED; SELECT 'COMMIT';", SqlEngine.SqlServer));
    }

    [Fact]
    public void SQL_Server_leaves_ROLLBACK_to_the_check_after_each_statement()
    {
        // TRY/CATCH's standard ROLLBACK, a bare one, one after an IF: all run (one rule for all of them). A ROLLBACK
        // ends the run's own transaction too, which the check after the statement finds and says.
        Assert.Empty(Refused("UPDATE t SET a = 1;\nROLLBACK;\nUPDATE t SET a = 2;", SqlEngine.SqlServer));
        Assert.Empty(Refused("BEGIN TRAN; DELETE FROM t; ROLLBACK TRANSACTION;", SqlEngine.SqlServer));
        Assert.Empty(Refused("BEGIN TRY\n  DELETE FROM t;\nEND TRY\nBEGIN CATCH\n  ROLLBACK TRAN;\n  THROW;\nEND CATCH", SqlEngine.SqlServer));
        Assert.Empty(Refused("IF @@TRANCOUNT > 0 ROLLBACK;", SqlEngine.SqlServer));
        Assert.Empty(Refused("SAVE TRAN before_delete; DELETE FROM t; ROLLBACK TRAN before_delete;", SqlEngine.SqlServer));
    }

    [Fact]
    public void MySQL_refuses_CALL_PREPARE_and_EXECUTE_in_a_Roll_back_or_Read_only_run()
    {
        // What they run can commit by itself (DDL, or a procedure's COMMIT), and plain MySQL can't say afterwards.
        var prepared = Refused("DELETE FROM t;\nPREPARE s FROM 'CREATE TABLE x (i int)';\nEXECUTE s;", SqlEngine.MySql);
        Assert.Equal([(1, 2), (2, 3)], prepared.Select(r => (r.Statement, r.Line)));
        Assert.StartsWith("PREPARE S runs SQL", prepared[0].Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Roll back", prepared[0].Reason);
        Assert.Single(Refused("DELETE FROM t; CALL archive_orders();", SqlEngine.MySql));
        Assert.Single(Refused("EXECUTE IMMEDIATE 'DROP TABLE t'", SqlEngine.MySql)); // MariaDB
        Assert.Contains("Read only", Refused("CALL p()", SqlEngine.MySql, readOnly: true).Single().Reason);
        Assert.Empty(Refused("DEALLOCATE PREPARE s; SELECT 1", SqlEngine.MySql));
        // PostgreSQL's procedures and prepared statements can't commit inside the run's transaction block.
        Assert.Empty(Refused("CALL p(); PREPARE q AS SELECT 1; EXECUTE q;", SqlEngine.PostgreSql));
    }

    [Theory]
    [InlineData("CREATE INDEX i ON t(x)", true)]
    [InlineData("create table t2 (a int)", true)]
    [InlineData("ALTER TABLE t ADD c int", true)]
    [InlineData("DROP TABLE t", true)]
    [InlineData("TRUNCATE t", true)]
    [InlineData("RENAME TABLE a TO b", true)]
    [InlineData("LOCK TABLES t WRITE", true)]
    [InlineData("SET autocommit = 1", true)]
    [InlineData("SET @@autocommit = 1", true)]
    [InlineData("SET SESSION autocommit = ON", true)]
    [InlineData("SET @@session.autocommit = 0", true)]
    [InlineData("SET @note = 'turn autocommit off'", false)] // a string, not the setting
    [InlineData("SET @x = 1 /* autocommit */", false)]
    [InlineData("GRANT SELECT ON shop.* TO 'ro'", true)]
    [InlineData("ANALYZE TABLE t", true)]
    [InlineData("FLUSH PRIVILEGES", true)]
    [InlineData("START REPLICA", true)]
    [InlineData("STOP SLAVE", true)]
    [InlineData("LOAD INDEX INTO CACHE t", true)]
    [InlineData("CREATE TEMPORARY TABLE tmp (a int)", false)]
    [InlineData("CREATE OR REPLACE TEMPORARY TABLE tmp (a int)", false)]
    [InlineData("DROP TEMPORARY TABLE tmp", false)]
    [InlineData("UPDATE t SET a = 1", false)]
    [InlineData("SET @x = 1", false)]
    [InlineData("UNLOCK TABLES", false)]
    [InlineData("RESET PERSIST", false)]
    public void MySQL_statements_that_commit_by_themselves(string sql, bool commits) =>
        Assert.Equal(commits, SqlGuard.CommitsByItself(sql));

    [Fact]
    public void MySQL_refuses_an_implicit_commit_in_a_Roll_back_or_Read_only_run_naming_it()
    {
        var refused = Refused("DELETE FROM orders WHERE id = 1;\nCREATE INDEX i ON t(x);\nUPDATE t SET a = 1;", SqlEngine.MySql);

        Assert.Equal((1, 2), (refused.Single().Statement, refused.Single().Line));
        Assert.StartsWith("CREATE INDEX commits by itself on MySQL", refused.Single().Reason);
        Assert.Contains("Roll back", refused.Single().Reason);
        Assert.Contains("Read only", Refused("CREATE INDEX i ON t(x)", SqlEngine.MySql, readOnly: true).Single().Reason);
        // Its own COMMIT, BEGIN … are skipped, not refused.
        Assert.Empty(Refused("START TRANSACTION; UPDATE t SET a = 1; COMMIT;", SqlEngine.MySql));
    }

    [Fact]
    public void A_read_only_run_refuses_what_would_make_its_transaction_write()
    {
        Assert.Single(Refused("SET SESSION TRANSACTION READ WRITE", SqlEngine.MySql, readOnly: true));
        Assert.Single(Refused("SET @@transaction_read_only = 0", SqlEngine.MySql, readOnly: true));
        Assert.Empty(Refused("SET SESSION TRANSACTION READ WRITE", SqlEngine.MySql)); // Roll back: harmless
        Assert.Empty(Refused("SET @why = 'tx_read_only is on'; SELECT @why", SqlEngine.MySql, readOnly: true)); // a string

        Assert.Single(Refused("SET TRANSACTION READ WRITE", SqlEngine.PostgreSql, readOnly: true));
        Assert.Single(Refused("SET SESSION CHARACTERISTICS AS TRANSACTION READ WRITE", SqlEngine.PostgreSql, readOnly: true));
        Assert.Single(Refused("set local transaction_read_only = off", SqlEngine.PostgreSql, readOnly: true));
        Assert.Single(Refused("RESET default_transaction_read_only", SqlEngine.PostgreSql, readOnly: true));
        Assert.Empty(Refused("SET search_path = shop; SELECT 1", SqlEngine.PostgreSql, readOnly: true));
        // The isolation level can't make it write: refused only because the transaction has started, and it says so.
        var level = Refused("SET TRANSACTION ISOLATION LEVEL REPEATABLE READ", SqlEngine.PostgreSql, readOnly: true).Single().Reason;
        Assert.Contains("isolation level", level);
        Assert.DoesNotContain("write", level);
        Assert.Empty(Refused("SET TRANSACTION READ WRITE", SqlEngine.PostgreSql)); // Roll back: tables are rolled back anyway
        Assert.Empty(Refused("CREATE TABLE t (a int); DROP TABLE t", SqlEngine.PostgreSql)); // PostgreSQL's DDL is transactional
    }

    [Theory]
    [InlineData("COMMIT", SqlEngine.PostgreSql, true)]
    [InlineData("END", SqlEngine.PostgreSql, true)]
    [InlineData("ABORT", SqlEngine.PostgreSql, true)]
    [InlineData("PREPARE TRANSACTION 'x'", SqlEngine.PostgreSql, true)]
    [InlineData("PREPARE q AS SELECT 1", SqlEngine.PostgreSql, false)]
    [InlineData("ROLLBACK TO SAVEPOINT a", SqlEngine.PostgreSql, false)]
    [InlineData("ROLLBACK TRANSACTION TO SAVEPOINT a", SqlEngine.Sqlite, false)]
    [InlineData("ROLLBACK", SqlEngine.Sqlite, true)]
    [InlineData("BEGIN WORK", SqlEngine.MySql, true)]
    [InlineData("BEGIN", SqlEngine.MySql, true)]
    [InlineData("BEGIN NOT ATOMIC\n  UPDATE t SET a = 1;\nEND", SqlEngine.MySql, false)] // MariaDB's compound statement: it runs
    [InlineData("BEGIN IMMEDIATE", SqlEngine.Sqlite, true)]
    [InlineData("BEGIN ISOLATION LEVEL SERIALIZABLE", SqlEngine.PostgreSql, true)]
    [InlineData("END", SqlEngine.MySql, false)]
    [InlineData("COMMIT", SqlEngine.SqlServer, false)] // refused instead (or nested)
    public void Statements_a_rolled_back_run_skips(string sql, SqlEngine engine, bool skipped) =>
        Assert.Equal(skipped, SqlGuard.Skipped(new SqlStatement(sql, 0, 1), engine));

    [Theory]
    [InlineData(SqlEngine.PostgreSql, "Prod", false, false, true, true)]
    [InlineData(SqlEngine.PostgreSql, "Prod", false, false, false, false)] // reads only
    [InlineData(SqlEngine.PostgreSql, "Dev", false, false, true, false)]
    [InlineData(SqlEngine.PostgreSql, "Prod", true, false, true, false)] // rolled back
    [InlineData(SqlEngine.PostgreSql, "Prod", false, true, true, false)] // a read-only session
    [InlineData(SqlEngine.MySql, "Prod", false, true, true, false)]
    [InlineData(SqlEngine.SqlServer, "Prod", false, true, true, true)] // no read-only session: still asks
    [InlineData(SqlEngine.SqlServer, "Prod", true, false, true, false)]
    public void When_a_Prod_run_asks_first(SqlEngine engine, string environment, bool rollback, bool readOnly, bool writes, bool asks) =>
        Assert.Equal(asks, SqlGuard.AsksOnProd(new SqlConnectionInfo { Engine = engine, Environment = environment, ReadOnly = readOnly },
            new SqlRunOptions(Rollback: rollback, ReadOnly: readOnly), writes));

    [Theory]
    [InlineData(SqlEngine.SqlServer, false, true)]
    [InlineData(SqlEngine.SqlServer, true, false)] // an attention under XACT_ABORT ON rolls the run's transaction back
    [InlineData(SqlEngine.MySql, true, true)]
    [InlineData(SqlEngine.PostgreSql, false, true)]
    [InlineData(SqlEngine.PostgreSql, true, false)] // a cancel would abort the run's transaction
    [InlineData(SqlEngine.Sqlite, false, false)]
    public void A_cut_result_s_rest_is_stopped_on_the_server(SqlEngine engine, bool inTransaction, bool stops) =>
        Assert.Equal(stops, SqlEngines.StopsTheRest(engine, inTransaction));

    [Theory]
    [InlineData(1205, false, 0, true)] // the deadlock's victim: SQL Server rolled it all back
    [InlineData(547, true, 0, true)] // any error with XACT_ABORT ON
    [InlineData(547, false, 0, false)] // ended otherwise: the script's own ROLLBACK or COMMIT (a CATCH block)
    [InlineData(1205, false, 1, false)] // still open: the run rolls it back itself
    [InlineData(null, true, 0, false)] // no error of the server's
    public void SQL_Server_says_when_the_server_rolled_the_run_back(int? error, bool xactAbort, long tranCount, bool byServer) =>
        Assert.Equal(byServer, SqlEngines.RolledBackByServer(error, xactAbort, tranCount));
}
