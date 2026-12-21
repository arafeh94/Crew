namespace Crew.Core.Sql;

/// <summary>A statement a Roll back or Read only run won't run, and why (before anything runs).</summary>
/// <param name="Statement">Its place in the run's list.</param>
/// <param name="Line">Its line in the file.</param>
public sealed record SqlRefusal(int Statement, int Line, string Reason);

/// <summary>
/// What keeps a Roll back or Read only run inside its own transaction, which is always rolled back at the end. The
/// script's own COMMIT, BEGIN … are skipped where each is a statement of its own; what would still end that
/// transaction, or make a read-only one write, is refused before anything runs: SQL Server's COMMIT with no BEGIN TRAN
/// before it (it commits the run's transaction), MySQL's statements that commit by themselves (CREATE, ALTER, DROP,
/// TRUNCATE, RENAME, LOCK TABLES, SET autocommit …) and the ones that run SQL it can't see (CALL, PREPARE, EXECUTE),
/// MariaDB's blocks (BEGIN NOT ATOMIC, IF …), and a SET TRANSACTION that would undo read only. SQL Server's ROLLBACK
/// runs when nothing that writes comes after it in its batch (TRY/CATCH's template: ROLLBACK, then THROW): like what a
/// procedure or dynamic SQL does, it's found by the check after each batch (<see cref="SqlEngines.InTransactionAsync"/>),
/// which stops the run and says the script ended its transaction. One followed by writes in its batch is refused: they'd
/// run outside the transaction before the check.
/// </summary>
public static class SqlGuard
{
    /// <summary>Whether the engine has a read-only session the script can't leave (SQL Server has none: its Read only is only rolled back).</summary>
    public static bool HasReadOnlySession(SqlEngine engine) => engine != SqlEngine.SqlServer;

    /// <summary>
    /// Whether a run asks first: a script that can change a Prod database, unless it's rolled back at the end or read
    /// only on an engine whose read-only session holds (SQL Server's Read only still asks).
    /// </summary>
    public static bool AsksOnProd(SqlConnectionInfo connection, SqlRunOptions o, bool writes) =>
        connection.IsProd && writes && !o.Rollback && !(o.ReadOnly && HasReadOnlySession(connection.Engine));

    /// <summary>
    /// A statement of its own that would end the run's transaction (COMMIT, ROLLBACK, BEGIN, START TRANSACTION,
    /// PostgreSQL's END, ABORT and PREPARE TRANSACTION): skipped in a Roll back or Read only run. Not on SQL Server,
    /// where BEGIN TRAN … COMMIT nest inside it and the rest is refused (<see cref="Refusals"/>).
    /// </summary>
    public static bool Skipped(SqlStatement st, SqlEngine engine)
    {
        if (engine == SqlEngine.SqlServer) return false;
        var words = SqlScript.Words(st.Text, engine).Take(3).ToList();
        if (words.Count == 0) return false;
        return words[0] switch
        {
            "COMMIT" => true,
            // MySQL's BEGIN [WORK]; MariaDB's BEGIN NOT ATOMIC … END is a block of statements that runs.
            "BEGIN" => engine != SqlEngine.MySql || words.Count == 1 || words[1] is "WORK" or "TRANSACTION",
            "ROLLBACK" => !words.Skip(1).Contains("TO"), // ROLLBACK [TRANSACTION] TO a savepoint stays inside
            "END" => engine != SqlEngine.MySql, // PostgreSQL's and SQLite's COMMIT
            "ABORT" => engine == SqlEngine.PostgreSql,
            "PREPARE" => engine == SqlEngine.PostgreSql && words.Count > 1 && words[1] == "TRANSACTION",
            "START" => words.Count > 1 && words[1] == "TRANSACTION",
            _ => false,
        };
    }

    /// <summary>
    /// What a Roll back (<paramref name="readOnly"/>: Read only) run of <paramref name="statements"/> refuses, in order;
    /// empty: it can run. Nothing runs when one is refused.
    /// </summary>
    public static IReadOnlyList<SqlRefusal> Refusals(IReadOnlyList<SqlStatement> statements, SqlEngine engine, bool readOnly)
    {
        var list = new List<SqlRefusal>();
        var mode = readOnly ? "Read only" : "Roll back";
        var depth = 0; // SQL Server: the script's own BEGIN TRAN still open
        for (var k = 0; k < statements.Count; k++)
        {
            var st = statements[k];
            void Refuse(string reason) => list.Add(new SqlRefusal(k, st.Line, reason));
            switch (engine)
            {
                case SqlEngine.SqlServer:
                    foreach (var piece in SqlScript.PiecesOf(st.Text, engine))
                    {
                        var words = SqlScript.Words(piece.Text, engine).ToList();
                        // A procedure's (function's, trigger's) body isn't run by making it.
                        if (words.Count == 0 || words[0] is "CREATE" or "ALTER" && words.Skip(1).Take(3).Any(w => w is "PROC" or "PROCEDURE" or "FUNCTION" or "TRIGGER")) continue;
                        for (var i = 0; i < words.Count; i++)
                        {
                            var next = i + 1 < words.Count ? words[i + 1] : "";
                            if (words[i] == "BEGIN" && next is "TRAN" or "TRANSACTION" or "DISTRIBUTED") depth++;
                            else if (words[i] == "COMMIT")
                            {
                                if (depth == 0) Refuse($"COMMIT with no BEGIN TRAN before it would commit this run's own transaction: take it out, or run with Commit");
                                else depth--;
                            }
                        }
                        // What runs after a ROLLBACK in its batch runs before the check, outside the transaction.
                        foreach (var end in Rollbacks(piece.Text))
                        {
                            var rest = st.Text[(piece.Start + end)..];
                            if (SqlScript.Words(rest, engine).FirstOrDefault() != "RETURN" && SqlScript.WritesAnywhere(rest, engine))
                                Refuse("ROLLBACK has more of its batch after it that writes, which would run outside the run's transaction and be kept: put GO after it (the run stops there), or run with Commit");
                        }
                    }
                    break;
                case SqlEngine.MySql:
                    if (Skipped(st, engine)) break;
                    var my = SqlScript.Words(st.Text, engine, variables: true).ToList();
                    if (my.Count == 0) break;
                    if (CommitsByItself(st.Text))
                        Refuse($"{Head(my)} commits by itself on MySQL (an implicit commit), so {mode} couldn't undo what runs before it: run it with Commit");
                    else if (my[0] is "CALL" or "PREPARE" or "EXECUTE")
                        Refuse($"{Head(my)} runs SQL that can commit by itself on MySQL (a procedure's, a prepared statement's), and MySQL can't say whether it did, so {mode} couldn't promise to undo it: run it with Commit");
                    // MariaDB's compound statements outside a procedure: BEGIN NOT ATOMIC … END, [label:] BEGIN …, IF, loops.
                    else if (my[0] is "BEGIN" or "IF" or "WHILE" or "LOOP" or "REPEAT" or "FOR" or "CASE" || my.Count > 1 && my[1] == "BEGIN")
                        Refuse($"{Head(my)} runs a block of statements that aren't checked one by one (one can commit by itself), so {mode} couldn't promise to undo it: run it with Commit");
                    else if (readOnly && my[0] == "SET" && my.Any(w => w is "TRANSACTION" or "TRANSACTION_READ_ONLY" or "@@TRANSACTION_READ_ONLY" or "TX_READ_ONLY" or "@@TX_READ_ONLY"))
                        Refuse($"{Head(my)} would change the read-only transaction: not in a Read only run");
                    break;
                case SqlEngine.PostgreSql:
                    if (!readOnly) break;
                    var pg = SqlScript.Words(st.Text, engine).ToList();
                    if (pg.Count > 2 && pg[0] == "SET" && pg[1] == "TRANSACTION" && pg[2] == "ISOLATION")
                        Refuse("SET TRANSACTION ISOLATION LEVEL comes too late here: a Read only run's transaction has started, and PostgreSQL takes the isolation level only before its first query");
                    else if (pg.Count > 1 && pg[0] is "SET" or "RESET" && pg.Skip(1).Any(w => w is "TRANSACTION" or "CHARACTERISTICS" or "TRANSACTION_READ_ONLY" or "DEFAULT_TRANSACTION_READ_ONLY"))
                        Refuse($"{Head(pg)} could make the read-only transaction write: not in a Read only run");
                    break;
            }
        }
        return list;
    }

    /// <summary>MySQL's statements that commit the open transaction by themselves (its manual's "implicit commit" list).</summary>
    public static bool CommitsByItself(string statement)
    {
        var words = SqlScript.Words(statement, SqlEngine.MySql, variables: true).ToList();
        if (words.Count == 0) return false;
        var second = words.Count > 1 ? words[1] : "";
        return words[0] switch
        {
            "ALTER" or "RENAME" or "TRUNCATE" or "GRANT" or "REVOKE" or "INSTALL" or "UNINSTALL" or "ANALYZE" or "CACHE" or "CHECK" or "FLUSH"
                or "OPTIMIZE" or "REPAIR" or "CHANGE" or "STOP" or "IMPORT" => true,
            // CREATE / DROP TEMPORARY TABLE don't (CREATE OR REPLACE TEMPORARY TABLE neither).
            "CREATE" or "DROP" => !words.Take(4).Contains("TEMPORARY"),
            "LOCK" => second is "TABLE" or "TABLES",
            "RESET" => second != "PERSIST",
            "START" => second != "TRANSACTION", // START REPLICA, START SLAVE, START GROUP_REPLICATION
            "LOAD" => second == "INDEX",
            // The setting by its name (SET autocommit, @@autocommit, @@session.autocommit), not the word in a string.
            "SET" => second == "PASSWORD" || words.Any(w => w is "AUTOCOMMIT" or "@@AUTOCOMMIT"),
            _ => false,
        };
    }

    /// <summary>T-SQL words that start a statement (reserved): after ROLLBACK TRAN, one of these isn't a savepoint's name.</summary>
    private static readonly HashSet<string> StatementWords = ["SELECT", "INSERT", "UPDATE", "DELETE", "MERGE", "IF", "ELSE", "BEGIN", "END", "RETURN", "SET",
        "DECLARE", "EXEC", "EXECUTE", "COMMIT", "ROLLBACK", "SAVE", "PRINT", "RAISERROR", "WHILE", "GOTO", "BREAK", "CONTINUE", "TRUNCATE", "CREATE",
        "ALTER", "DROP", "WITH", "USE", "GRANT", "REVOKE", "DENY", "WAITFOR", "BULK", "DBCC", "KILL", "OPEN", "CLOSE", "FETCH", "DEALLOCATE"];

    /// <summary>
    /// A T-SQL text's ROLLBACKs that end the transaction (ROLLBACK, ROLLBACK WORK, ROLLBACK TRAN): where each ends in
    /// the text. Not one to a savepoint (ROLLBACK TRAN name, @name: it stays inside), nor ALTER DATABASE's WITH ROLLBACK.
    /// </summary>
    internal static IEnumerable<int> Rollbacks(string text)
    {
        var w = SqlScript.Spans(text, SqlEngine.SqlServer, variables: true).ToList();
        // The next word belongs to this statement: no ";" between them.
        bool Joined(int end, int k) => k < w.Count && text.IndexOf(';', end, w[k].Start - end) < 0;
        for (var i = 0; i < w.Count; i++)
        {
            if (w[i].Word != "ROLLBACK" || i > 0 && w[i - 1].Word == "WITH") continue;
            var end = w[i].End;
            var k = i + 1;
            if (Joined(end, k) && w[k].Word == "WORK") end = w[k].End;
            else if (Joined(end, k) && w[k].Word is "TRAN" or "TRANSACTION")
            {
                end = w[k].End;
                if (Joined(end, k + 1) && !StatementWords.Contains(w[k + 1].Word)) continue; // to a savepoint
            }
            yield return end;
        }
    }

    /// <summary>
    /// Whether a SQL Server batch can end the run's transaction itself, so an error's ending can't be called the
    /// server's: a ROLLBACK of its own (<see cref="Rollbacks"/>), or a procedure or dynamic SQL it runs (EXEC), which can.
    /// </summary>
    public static bool EndsItself(string batch) =>
        Rollbacks(batch).Any() || SqlScript.Words(batch, SqlEngine.SqlServer).Any(w => w is "EXEC" or "EXECUTE");

    /// <summary>
    /// Whether a SQL Server batch's CATCH block (and what follows it) writes: after a deadlock the server has rolled the
    /// transaction back, so what it writes there is kept.
    /// </summary>
    public static bool CatchWrites(string batch)
    {
        var w = SqlScript.Spans(batch, SqlEngine.SqlServer).ToList();
        for (var i = 1; i < w.Count; i++)
            if (w[i].Word == "CATCH" && w[i - 1].Word == "BEGIN" && SqlScript.WritesAnywhere(batch[w[i].End..], SqlEngine.SqlServer)) return true;
        return false;
    }

    /// <summary>A statement's first two words, as people write them: "CREATE TABLE", "SET autocommit".</summary>
    private static string Head(IReadOnlyList<string> words) => string.Join(' ', words.Take(2));
}
