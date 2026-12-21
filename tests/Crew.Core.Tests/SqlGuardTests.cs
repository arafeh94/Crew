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
        // TRY/CATCH's standard ROLLBACK, a bare one at the end, one after an IF: they run. A ROLLBACK ends the run's own
        // transaction too, which the check after the batch finds and says.
        Assert.Empty(Refused("UPDATE t SET a = 1;\nROLLBACK;\nGO\nUPDATE t SET a = 2;", SqlEngine.SqlServer)); // the check stops it at GO
        Assert.Empty(Refused("BEGIN TRAN; DELETE FROM t; ROLLBACK TRANSACTION;", SqlEngine.SqlServer));
        Assert.Empty(Refused("BEGIN TRY\n  DELETE FROM t;\nEND TRY\nBEGIN CATCH\n  ROLLBACK TRAN;\n  THROW;\nEND CATCH", SqlEngine.SqlServer));
        Assert.Empty(Refused("BEGIN TRY\n  DELETE FROM t;\nEND TRY\nBEGIN CATCH\n  IF @@TRANCOUNT > 0 ROLLBACK;\n  SELECT ERROR_NUMBER(), ERROR_MESSAGE();\n  RAISERROR('failed', 16, 1) WITH NOWAIT;\nEND CATCH", SqlEngine.SqlServer));
        Assert.Empty(Refused("IF @@TRANCOUNT > 0 ROLLBACK;", SqlEngine.SqlServer));
        Assert.Empty(Refused("IF @@ERROR <> 0 BEGIN ROLLBACK; RETURN; END; UPDATE t SET a = 2;", SqlEngine.SqlServer)); // RETURN: nothing after it runs
        Assert.Empty(Refused("SAVE TRAN before_delete; DELETE FROM t; ROLLBACK TRAN before_delete; UPDATE t SET a = 1;", SqlEngine.SqlServer));
        Assert.Empty(Refused("ALTER DATABASE shop SET SINGLE_USER WITH ROLLBACK IMMEDIATE; UPDATE t SET a = 1;", SqlEngine.SqlServer));
    }

    [Fact]
    public void SQL_Server_refuses_a_ROLLBACK_with_writes_after_it_in_its_batch()
    {
        // They'd run outside the run's transaction (autocommitted) before the check after the batch.
        var refused = Refused("BEGIN TRAN; UPDATE t SET x=1; IF @@ERROR<>0 ROLLBACK; DELETE FROM t;", SqlEngine.SqlServer).Single();
        Assert.StartsWith("ROLLBACK has more of its batch after it that writes", refused.Reason);
        Assert.Single(Refused("UPDATE t SET a = 1;\nROLLBACK;\nUPDATE t SET a = 2;", SqlEngine.SqlServer));
        Assert.Single(Refused("ROLLBACK TRAN\nEXEC dbo.archive;", SqlEngine.SqlServer));
        // The CATCH template that logs after its ROLLBACK.
        Assert.Single(Refused("SET XACT_ABORT ON;\nBEGIN TRY\n  BEGIN TRAN;\n  UPDATE t SET a = 1;\n  COMMIT;\nEND TRY\nBEGIN CATCH\n  IF @@TRANCOUNT > 0 ROLLBACK;\n  INSERT INTO dbo.ErrorLog (msg) VALUES (ERROR_MESSAGE());\n  THROW;\nEND CATCH", SqlEngine.SqlServer));
    }

    [Theory]
    [InlineData("UPDATE t SET x=1; /*!50000 DROP TABLE users */;")] // its own statement
    [InlineData("UPDATE t SET x=1 /*!50000 ; DROP TABLE users */;")] // inside one
    [InlineData("/*!40000 ALTER TABLE t DISABLE KEYS */;")] // as mysqldump writes them
    [InlineData("/*M!100100 CREATE TABLE x (i int) */;")] // MariaDB's
    [InlineData("/*!CREATE TABLE x (i int) */;")] // no version
    public void MySQL_runs_executable_comments_and_the_guard_reads_them(string script) =>
        Assert.NotEmpty(Refused(script, SqlEngine.MySql));

    [Fact]
    public void MySQL_executable_comments_are_SQL_other_comments_aren_t()
    {
        Assert.True(SqlScript.Writes("/*!50000 DROP TABLE users */", SqlEngine.MySql));
        Assert.Equal(["DROP", "TABLE", "USERS"], SqlScript.Words("/*!50000DROP TABLE users */", SqlEngine.MySql));
        Assert.Equal(2, SqlScript.Split("UPDATE t SET x=1; /*!50000 DROP TABLE users */;", SqlEngine.MySql).Count);
        // An optimizer hint and a plain comment stay comments; so does it everywhere but MySQL.
        Assert.Equal(["SELECT", "FROM", "T"], SqlScript.Words("SELECT /*+ NO_INDEX(t) */ /* DROP */ 1 FROM t", SqlEngine.MySql));
        Assert.False(SqlScript.Writes("SELECT 1 /*! DROP TABLE x */", SqlEngine.PostgreSql));
        Assert.Empty(SqlScript.Split("/*!50000 DROP TABLE users */", SqlEngine.SqlServer));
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
        // MariaDB's blocks outside a procedure: their statements aren't checked one by one.
        Assert.StartsWith("BEGIN NOT runs a block", Refused("BEGIN NOT ATOMIC CREATE TABLE x (i int); END", SqlEngine.MySql)[0].Reason);
        Assert.NotEmpty(Refused("DELIMITER $$\nBEGIN NOT ATOMIC\n  UPDATE t SET a = 1;\nEND$$\nDELIMITER ;", SqlEngine.MySql));
        Assert.NotEmpty(Refused("lbl: BEGIN NOT ATOMIC SELECT 1; END", SqlEngine.MySql, readOnly: true));
        Assert.NotEmpty(Refused("IF (SELECT 1) THEN DROP TABLE t; END IF", SqlEngine.MySql));
        Assert.Empty(Refused("BEGIN; UPDATE t SET a = 1; COMMIT;", SqlEngine.MySql)); // a transaction's BEGIN: skipped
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

    private const string Plain = "UPDATE t SET a = 1";
    private const string CatchTemplate = "BEGIN TRY\n  BEGIN TRAN;\n  UPDATE t SET a = 1;\n  COMMIT;\nEND TRY\nBEGIN CATCH\n  IF @@TRANCOUNT > 0 ROLLBACK;\n  THROW;\nEND CATCH";
    private const string CatchLogs = "BEGIN TRY\n  UPDATE t SET a = 1;\nEND TRY\nBEGIN CATCH\n  INSERT INTO dbo.ErrorLog (msg) VALUES (ERROR_MESSAGE());\n  THROW;\nEND CATCH";

    [Theory]
    [InlineData(1205, false, 0, Plain, SqlServerEnd.Server)] // the deadlock's victim: SQL Server rolled it all back
    [InlineData(1205, false, 0, CatchTemplate, SqlServerEnd.Server)] // its CATCH only throws
    [InlineData(1205, false, 0, CatchLogs, SqlServerEnd.ServerThenCatch)] // its CATCH wrote after the rollback: kept
    [InlineData(547, true, 0, Plain, SqlServerEnd.Server)] // any error with XACT_ABORT ON
    [InlineData(547, true, 0, CatchTemplate, SqlServerEnd.Script)] // XACT_ABORT ON, but its own ROLLBACK may have ended it
    [InlineData(547, true, 0, "EXEC dbo.archive", SqlServerEnd.Script)] // a procedure can roll back
    [InlineData(547, false, 0, Plain, SqlServerEnd.Script)] // ended otherwise: the script's own ROLLBACK or COMMIT
    [InlineData(1205, false, 1, Plain, null)] // still open: the run rolls it back itself
    [InlineData(null, true, 0, Plain, SqlServerEnd.Script)] // no error of the server's
    public void SQL_Server_says_how_the_run_s_transaction_ended_with_an_error(int? error, bool xactAbort, long tranCount, string batch, SqlServerEnd? ended) =>
        Assert.Equal(ended, SqlEngines.HowItEnded(error, xactAbort, tranCount, batch));

    [Theory]
    [InlineData(System.Data.ConnectionState.Open, null, false)]
    [InlineData(System.Data.ConnectionState.Open, (byte)16, false)] // an error in the script
    [InlineData(System.Data.ConnectionState.Open, (byte)20, true)] // class 20 and up close the connection
    [InlineData(System.Data.ConnectionState.Closed, null, true)]
    [InlineData(System.Data.ConnectionState.Broken, (byte)16, true)]
    public void A_broken_SQL_Server_connection_isn_t_blamed_on_the_script(System.Data.ConnectionState state, byte? errorClass, bool broke) =>
        Assert.Equal(broke, SqlEngines.Broke(state, errorClass));
}
