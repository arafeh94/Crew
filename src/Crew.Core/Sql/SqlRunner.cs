using System.Collections;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;

namespace Crew.Core.Sql;

/// <summary>How a run goes: rows kept per result, rolled back at the end, read only, a statement's time limit.</summary>
/// <param name="RowLimit">Rows kept per result set; a result with more says so (<see cref="SqlResultSet.More"/>).</param>
/// <param name="Rollback">One transaction, rolled back at the end (nothing stays); false: each statement commits.</param>
/// <param name="ReadOnly">The engine's read-only mode as well, and always rolled back.</param>
/// <param name="TimeoutSeconds">A statement running longer is stopped (0: no limit).</param>
public sealed record SqlRunOptions(int RowLimit = 500, bool Rollback = false, bool ReadOnly = false, int TimeoutSeconds = 0, Func<string?[], bool>? Keep = null);

public enum SqlValueKind { Text, Number, Bool, Binary, Date }

/// <summary>A result's column: its name, the server's type name ("int4", "varchar"), and what kind of value it holds.</summary>
public sealed record SqlColumn(string Name, string Type, SqlValueKind Kind);

/// <summary>One result set: its columns, its rows as text (null: NULL), and whether the row limit cut it.</summary>
public sealed class SqlResultSet
{
    /// <summary>Which statement gave it (in the run's list) and that statement's line in the file.</summary>
    public required int Statement { get; init; }
    public required int Line { get; init; }
    public required IReadOnlyList<SqlColumn> Columns { get; init; }
    public List<string?[]> Rows { get; init; } = [];
    /// <summary>More rows than the limit: "Load more" reads them.</summary>
    public bool More { get; set; }
    public double Ms { get; set; }
}

public enum SqlMessageKind { Statement, Notice, Skipped, Error }

/// <summary>
/// How SQL Server ended a run's transaction with an error: rolled it back (a deadlock, XACT_ABORT ON); rolled it back
/// with a deadlock, then the batch's CATCH block wrote outside it; the script's own ROLLBACK or COMMIT ended it; the
/// connection broke (SQL Server rolls back an open transaction then, but this run can't confirm it).
/// </summary>
public enum SqlServerEnd { Server, ServerThenCatch, Script, Broken }

/// <summary>A line of the Messages tab: a statement's outcome, a server message, or the error (with its line in the file).</summary>
public sealed record SqlMessage(SqlMessageKind Kind, string Text, int Line, double Ms = 0);

/// <summary>Why the run stopped: the error, its line in the file, and the statement.</summary>
public sealed record SqlFailure(string Message, int Line, int Statement);

/// <summary>What a run gave: the result sets, the messages, and how it ended.</summary>
public sealed class SqlRunResult
{
    public List<SqlResultSet> Results { get; } = [];
    public List<SqlMessage> Messages { get; } = [];
    public SqlFailure? Error { get; set; }
    public bool Cancelled { get; set; }
    /// <summary>The run's transaction was rolled back at the end (Roll back, read only, or an error in it): only when the rollback worked.</summary>
    public bool RolledBack { get; set; }
    /// <summary>A Roll back or Read only run whose rollback didn't happen (the script ended the transaction, the rollback failed): why. Changes may have been kept.</summary>
    public string? NotRolledBack { get; set; }
    /// <summary>
    /// A rollback that ran but can't be confirmed (instead of <see cref="RolledBack"/>): MySQL can't say whether a
    /// statement that wrote committed by itself (MariaDB can). Null when it's confirmed or there was nothing to undo.
    /// </summary>
    public string? Unconfirmed { get; set; }
    public int Ran { get; set; }
    public int Total { get; set; }
    public TimeSpan Elapsed { get; set; }
}

/// <summary>
/// Runs a script's statements in order on one connection: each result set (columns with their types, rows up to the
/// limit), each statement's rows affected and time, the server's messages. An error stops the run and names the
/// statement's line in the file (the server's own line when it says). Cancellable, with a time limit per statement.
/// Read only and Roll back run in one transaction that's always rolled back: a statement of its own that would end it
/// (COMMIT, BEGIN …) is skipped, one that would still escape it is refused before anything runs
/// (<see cref="SqlGuard"/>), and after each statement the transaction is checked to be still open; a run whose
/// rollback didn't happen says so (<see cref="SqlRunResult.NotRolledBack"/>), and one MySQL can't confirm says that
/// (<see cref="SqlRunResult.Unconfirmed"/>). SQL Server's own rollback with an error (a deadlock, XACT_ABORT ON) is
/// said as rolled back.
/// </summary>
public static class SqlRunner
{
    public static async Task<SqlRunResult> RunAsync(Func<DbConnection> connect, SqlEngine engine, IReadOnlyList<SqlStatement> statements, SqlRunOptions o, CancellationToken ct)
    {
        var result = new SqlRunResult { Total = statements.Count };
        var watch = Stopwatch.StartNew();
        var rollback = o.Rollback || o.ReadOnly;
        if (rollback && SqlGuard.Refusals(statements, engine, o.ReadOnly) is { Count: > 0 } refused)
        {
            // Nothing runs: not even the statements before it (they'd run in a transaction that can't stay rolled back).
            foreach (var r in refused) Add(result, new SqlMessage(SqlMessageKind.Error, r.Reason, r.Line));
            result.Error = new SqlFailure(refused[0].Reason, refused[0].Line, refused[0].Statement);
            result.Elapsed = watch.Elapsed;
            return result;
        }
        DbConnection? conn = null;
        DbTransaction? tx = null;
        var current = -1;
        var lost = false; // the script ended the run's transaction
        var unsure = false; // a statement that writes ran, and the engine couldn't say the transaction was still open after it
        Exception? failure = null;
        try
        {
            conn = connect();
            var line = 0;
            SqlEngines.Listen(conn, text => { lock (result.Messages) result.Messages.Add(new SqlMessage(SqlMessageKind.Notice, text.Trim(), line)); });
            await conn.OpenAsync(ct);
            if (o.ReadOnly) await SqlEngines.ReadOnlyAsync(conn, engine, ct);
            if (rollback) tx = await SqlEngines.BeginAsync(conn, engine, o.ReadOnly, ct);
            var check = tx is not null;
            for (var k = 0; k < statements.Count; k++)
            {
                ct.ThrowIfCancellationRequested();
                current = k;
                var st = statements[k];
                line = st.Line;
                if (rollback && SqlGuard.Skipped(st, engine))
                {
                    Add(result, new SqlMessage(SqlMessageKind.Skipped, $"Skipped {st.Summary(40)}: this run is rolled back at the end", st.Line));
                    continue;
                }
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (o.TimeoutSeconds > 0) limit.CancelAfter(TimeSpan.FromSeconds(o.TimeoutSeconds));
                try
                {
                    await RunOneAsync(conn, tx, engine, st, k, o, result, limit.Token);
                }
                catch (Exception e) when (!ct.IsCancellationRequested && limit.IsCancellationRequested && Stopped(e))
                {
                    throw new TimeoutException($"Stopped after {o.TimeoutSeconds} s (the time limit)");
                }
                result.Ran++;
                if (check && tx is not null)
                {
                    var open = await SqlEngines.InTransactionAsync(conn, tx, engine, ct);
                    check = open is not null; // this engine can't tell: not asked again
                    if (open == false)
                    {
                        lost = true;
                        var text = Ended(engine);
                        result.Error = new SqlFailure(text, st.Line, k);
                        Add(result, new SqlMessage(SqlMessageKind.Error, text, st.Line));
                        break;
                    }
                }
                // MySQL can't say (MariaDB can) whether a statement committed by itself. The guard refuses every one it
                // knows does; INSERT, UPDATE, DELETE, REPLACE and queries can't (nor can the triggers and functions they run).
                if (tx is not null && !check && engine == SqlEngine.MySql && SqlScript.Writes(st.Text, engine)
                    && SqlScript.Words(st.Text, engine).FirstOrDefault() is not ("INSERT" or "UPDATE" or "DELETE" or "REPLACE" or "SELECT" or "WITH")) unsure = true;
            }
        }
        catch (Exception e) when (ct.IsCancellationRequested && Stopped(e))
        {
            result.Cancelled = true;
            var at = current >= 0 && current < statements.Count ? statements[current].Line : 0;
            Add(result, new SqlMessage(SqlMessageKind.Error, "Stopped", at));
        }
        catch (Exception e) when (Failure(e))
        {
            failure = e;
            var st = current >= 0 && current < statements.Count ? statements[current] : null;
            var line = st is null ? 0 : SqlEngines.ErrorLine(e, st) ?? st.Line;
            var text = SqlEngines.Describe(e);
            result.Error = new SqlFailure(text, line, current);
            Add(result, new SqlMessage(SqlMessageKind.Error, text, line));
        }
        finally
        {
            if (tx is not null)
            {
                string? note = null; // said after how it ended
                // SQL Server ends the transaction itself with some errors: rolled back by the server, or by the script's CATCH.
                var batch = current >= 0 && current < statements.Count ? statements[current].Text : "";
                var how = !lost && failure is not null && conn is not null ? await SqlEngines.EndedWithErrorAsync(conn, tx, engine, failure, batch) : null;
                switch (how)
                {
                    case SqlServerEnd.Server:
                        result.RolledBack = true;
                        note = "The server rolled the run's transaction back with the error (a deadlock, or XACT_ABORT ON)";
                        break;
                    case SqlServerEnd.ServerThenCatch:
                        result.NotRolledBack = "the CATCH block wrote after the deadlock";
                        break;
                    case SqlServerEnd.Broken:
                        (result.Unconfirmed, note) = ("the connection broke", Broken);
                        break;
                    default:
                        lost |= how == SqlServerEnd.Script;
                        try
                        {
                            await tx.RollbackAsync(CancellationToken.None);
                            if (lost) result.NotRolledBack = ByScript;
                            else if (unsure) (result.Unconfirmed, note) = ("MySQL can't confirm the rollback", "MySQL can't confirm the rollback: it doesn't say whether a statement committed by itself (MariaDB does)");
                            else result.RolledBack = true;
                        }
                        catch (Exception e) when (Failure(e))
                        {
                            if (lost) result.NotRolledBack = ByScript;
                            else if (engine == SqlEngine.SqlServer && conn is not null && SqlEngines.Broke(conn, failure ?? e)) (result.Unconfirmed, note) = ("the connection broke", Broken);
                            else result.NotRolledBack = SqlEngines.Describe(e);
                            if (conn is not null) SqlEngines.Release(conn, tx);
                        }
                        break;
                }
                if (result.NotRolledBack is { } why)
                    Add(result, new SqlMessage(SqlMessageKind.Error,
                        how == SqlServerEnd.ServerThenCatch ? "Not rolled back in full: SQL Server rolled the transaction back with the deadlock, and what the batch's CATCH block wrote after it was kept"
                        : lost ? $"Not rolled back by this run ({why}): its ROLLBACK undid what ran before it, its COMMIT kept it" + (engine == SqlEngine.SqlServer ? ", and what ran after it in the same batch was kept" : "")
                        : $"Not rolled back ({why}): changes may have been kept", 0));
                if (note is not null) Add(result, new SqlMessage(SqlMessageKind.Notice, note, 0));
                try { await tx.DisposeAsync(); }
                catch (Exception e) when (Failure(e)) { /* it ended already */ }
            }
            if (conn is not null)
            {
                try { await conn.DisposeAsync(); }
                catch (Exception e) when (Failure(e)) { /* a connection that broke */ }
            }
            result.Elapsed = watch.Elapsed;
        }
        return result;
    }

    /// <summary>
    /// The run stopped because the script ended its transaction (a COMMIT or ROLLBACK in a batch, a CATCH block, a
    /// procedure). On SQL Server the check comes after the whole batch: what ran after it in the batch wasn't in the run's transaction.
    /// </summary>
    private static string Ended(SqlEngine engine) =>
        "The script ended this run's transaction itself (its own COMMIT or ROLLBACK, as a CATCH block has): stopped here"
        + (engine == SqlEngine.SqlServer ? ". What ran after it in the same batch was outside the transaction and kept" : "");

    /// <summary>A SQL Server connection that broke: the server rolls back what was open, but this run can't ask.</summary>
    private const string Broken = "The connection broke: SQL Server rolls back an open transaction when it does";

    private const string ByScript = "the script ended the transaction itself";

    private static void Add(SqlRunResult r, SqlMessage m)
    {
        lock (r.Messages) r.Messages.Add(m);
    }

    private static bool Stopped(Exception e) => e is OperationCanceledException || Failure(e);

    private static bool Failure(Exception e) =>
        e is DbException or InvalidOperationException or IOException or TimeoutException or ArgumentException or NotSupportedException
            or System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException or InvalidCastException or FormatException;

    private static async Task RunOneAsync(DbConnection conn, DbTransaction? tx, SqlEngine engine, SqlStatement st, int index, SqlRunOptions o, SqlRunResult result, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = st.Text;
        cmd.Transaction = tx;
        cmd.CommandTimeout = 0;
        using var stop = ct.Register(() => SqlEngines.Interrupt(conn));
        var sets = 0;
        long rows = -1;
        // A cut result of a plain read: the rest is stopped on the server, not read to the end to close the reader.
        var stopsTheRest = SqlEngines.StopsTheRest(engine, tx is not null) && SqlScript.EndsWithItsOnlyQuery(st.Text, engine);
        var cut = false;
        var reader = await cmd.ExecuteReaderAsync(ct);
        try
        {
            do
            {
                if (reader.FieldCount == 0) continue;
                var set = new SqlResultSet { Statement = index, Line = st.Line, Columns = Columns(reader) };
                while (await reader.ReadAsync(ct))
                {
                    // Searching all rows: only those that pass are kept, and count for the limit.
                    var row = o.Keep is null ? null : Row(reader);
                    if (row is not null && !o.Keep!(row)) continue;
                    if (set.Rows.Count >= Math.Max(1, o.RowLimit)) { set.More = true; break; }
                    set.Rows.Add(row ?? Row(reader));
                }
                set.Ms = watch.Elapsed.TotalMilliseconds;
                lock (result.Results) result.Results.Add(set);
                sets++;
                Add(result, new SqlMessage(SqlMessageKind.Statement,
                    $"{st.Summary()} · {set.Rows.Count}{(set.More ? "+" : "")} row{(set.Rows.Count == 1 && !set.More ? "" : "s")}", st.Line, set.Ms));
                if (set.More && stopsTheRest) { cut = true; break; }
            }
            while (await reader.NextResultAsync(ct));
            if (cut)
            {
                try
                {
                    cmd.Cancel();
                    await reader.CloseAsync();
                }
                catch (Exception e) when (!ct.IsCancellationRequested && (Failure(e) || e is OperationCanceledException)) { /* the cancel's own error */ }
            }
            else
            {
                await reader.CloseAsync();
                rows = reader.RecordsAffected;
            }
        }
        finally
        {
            try { await reader.DisposeAsync(); }
            catch (Exception e) when (cut && (Failure(e) || e is OperationCanceledException)) { }
        }
        if (sets == 0 || rows > 0)
            Add(result, new SqlMessage(SqlMessageKind.Statement,
                rows >= 0 ? $"{st.Summary()} · {rows} row{(rows == 1 ? "" : "s")} affected" : $"{st.Summary()} · done", st.Line, watch.Elapsed.TotalMilliseconds));
    }

    private static List<SqlColumn> Columns(DbDataReader reader)
    {
        var list = new List<SqlColumn>(reader.FieldCount);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            string name, type;
            Type? clr;
            try { name = reader.GetName(i); } catch (Exception e) when (Failure(e) || e is IndexOutOfRangeException) { name = ""; }
            try { type = reader.GetDataTypeName(i); } catch (Exception e) when (Failure(e) || e is IndexOutOfRangeException) { type = ""; }
            try { clr = reader.GetFieldType(i); } catch (Exception e) when (Failure(e) || e is IndexOutOfRangeException) { clr = null; }
            list.Add(new SqlColumn(name.Length > 0 ? name : $"column {i + 1}", type.ToLowerInvariant(), KindOf(clr, type)));
        }
        return list;
    }

    internal static SqlValueKind KindOf(Type? t, string typeName)
    {
        t = t is null ? null : Nullable.GetUnderlyingType(t) ?? t;
        if (t == typeof(bool)) return SqlValueKind.Bool;
        if (t == typeof(byte[])) return SqlValueKind.Binary;
        if (t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(DateOnly) || t == typeof(TimeOnly) || t == typeof(TimeSpan)) return SqlValueKind.Date;
        if (t is not null && (t == typeof(decimal) || t == typeof(double) || t == typeof(float) || t == typeof(long) || t == typeof(int) || t == typeof(short)
            || t == typeof(byte) || t == typeof(sbyte) || t == typeof(ulong) || t == typeof(uint) || t == typeof(ushort)))
            return SqlValueKind.Number;
        var n = typeName.ToLowerInvariant();
        return n is "integer" or "int" or "real" or "numeric" or "bigint" or "double" or "float" ? SqlValueKind.Number : SqlValueKind.Text;
    }

    private static string?[] Row(DbDataReader reader)
    {
        var row = new string?[reader.FieldCount];
        for (var i = 0; i < row.Length; i++)
        {
            try { row[i] = reader.IsDBNull(i) ? null : Show(reader.GetValue(i)); }
            catch (Exception e) when (Failure(e) || e is OverflowException)
            {
                try { row[i] = reader.GetString(i); }
                catch (Exception e2) when (Failure(e2) || e2 is OverflowException) { row[i] = "(can't show " + reader.GetDataTypeName(i) + ")"; }
            }
        }
        return row;
    }

    /// <summary>A value as text, the same on every machine (invariant culture, ISO dates, 0x… bytes, {a,b} arrays).</summary>
    public static string? Show(object? v) => v switch
    {
        null or DBNull => null,
        string s => s,
        bool b => b ? "true" : "false",
        byte[] bytes => "0x" + Convert.ToHexString(bytes, 0, Math.Min(bytes.Length, 512)) + (bytes.Length > 512 ? "…" : ""),
        DateTime d => d.TimeOfDay == TimeSpan.Zero && d.Kind != DateTimeKind.Utc ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture) + (d.Kind == DateTimeKind.Utc ? "Z" : ""),
        DateTimeOffset o => o.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        TimeSpan t => t.ToString("c", CultureInfo.InvariantCulture),
        BitArray bits => string.Concat(bits.Cast<bool>().Select(x => x ? '1' : '0')),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        IEnumerable list when v is not IDictionary => "{" + string.Join(",", list.Cast<object?>().Select(x => Show(x) ?? "NULL")) + "}",
        _ => v.ToString(),
    };
}
