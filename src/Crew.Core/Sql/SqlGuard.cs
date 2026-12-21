using System.Text.RegularExpressions;

namespace Crew.Core.Sql;

/// <summary>A statement a Roll back or Read only run won't run, and why (before anything runs).</summary>
/// <param name="Statement">Its place in the run's list.</param>
/// <param name="Line">Its line in the file.</param>
public sealed record SqlRefusal(int Statement, int Line, string Reason);

/// <summary>
/// What keeps a Roll back or Read only run inside its own transaction, which is always rolled back at the end. The
/// script's own COMMIT, BEGIN … are skipped where each is a statement of its own; what would still end that
/// transaction, or make a read-only one write, is refused before anything runs: SQL Server's COMMIT with no BEGIN TRAN
/// before it and its ROLLBACK (both end the run's transaction), MySQL's statements that commit by themselves (CREATE,
/// ALTER, DROP, TRUNCATE, RENAME, LOCK TABLES, SET autocommit …), and a SET TRANSACTION that would undo read only. What
/// a procedure or dynamic SQL does can't be seen here: the runner checks the transaction is still open after each
/// statement (<see cref="SqlEngines.InTransactionAsync"/>).
/// </summary>
public static partial class SqlGuard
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
            "COMMIT" or "BEGIN" => true,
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
                    foreach (var piece in SqlScript.Pieces(st.Text, engine))
                    {
                        var words = SqlScript.Words(piece, engine).ToList();
                        // A procedure's (function's, trigger's) body isn't run by making it.
                        if (words.Count == 0 || words[0] is "CREATE" or "ALTER" && words.Skip(1).Take(3).Any(w => w is "PROC" or "PROCEDURE" or "FUNCTION" or "TRIGGER")) continue;
                        if (words[0] == "ROLLBACK" && words.Skip(1).All(w => w is "TRAN" or "TRANSACTION" or "WORK"))
                            Refuse($"ROLLBACK ends this run's own transaction too, and what runs after it would be kept: take it out ({mode} rolls back at the end)");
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
                    }
                    break;
                case SqlEngine.MySql:
                    if (Skipped(st, engine)) break;
                    var my = SqlScript.Words(st.Text, engine).ToList();
                    if (my.Count == 0) break;
                    if (CommitsByItself(my, st.Text))
                        Refuse($"{Head(my)} commits by itself on MySQL (an implicit commit), so {mode} couldn't undo what runs before it: run it with Commit");
                    else if (readOnly && my[0] == "SET" && (my.Contains("TRANSACTION") || ReadOnlyVariable().IsMatch(SqlScript.Strip(st.Text, engine))))
                        Refuse($"{Head(my)} would change the read-only transaction: not in a Read only run");
                    break;
                case SqlEngine.PostgreSql:
                    if (!readOnly) break;
                    var pg = SqlScript.Words(st.Text, engine).ToList();
                    if (pg.Count > 1 && pg[0] is "SET" or "RESET" && pg.Skip(1).Any(w => w is "TRANSACTION" or "CHARACTERISTICS" or "TRANSACTION_READ_ONLY" or "DEFAULT_TRANSACTION_READ_ONLY"))
                        Refuse($"{Head(pg)} could make the read-only transaction write: not in a Read only run");
                    break;
            }
        }
        return list;
    }

    /// <summary>MySQL's statements that commit the open transaction by themselves (its manual's "implicit commit" list).</summary>
    public static bool CommitsByItself(IReadOnlyList<string> words, string text)
    {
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
            "SET" => second == "PASSWORD" || Autocommit().IsMatch(SqlScript.Strip(text, SqlEngine.MySql)),
            _ => false,
        };
    }

    /// <summary>A statement's first two words, as people write them: "CREATE TABLE", "SET autocommit".</summary>
    private static string Head(IReadOnlyList<string> words) => string.Join(' ', words.Take(2));

    [GeneratedRegex(@"\bautocommit\b", RegexOptions.IgnoreCase)]
    private static partial Regex Autocommit();

    [GeneratedRegex(@"\b(transaction_read_only|tx_read_only)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ReadOnlyVariable();
}
