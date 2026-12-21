using System.Data.Common;
using System.Text;

namespace Crew.Core.Sql;

/// <summary>A page of a table's rows as text (null for NULL), and whether more follow.</summary>
public sealed record SqlGrid(IReadOnlyList<string> Columns, IReadOnlyList<string?[]> Rows, bool More);

/// <summary>
/// One change to a table's rows from the SQL viewer: <see cref="Update"/> sets <see cref="Values"/> on the row whose
/// primary key is <see cref="Key"/>, <see cref="Insert"/> adds a row of <see cref="Values"/>, <see cref="Delete"/>
/// removes the row with that key. A value of null is SQL NULL; every other value is text the database reads as the
/// column's type.
/// </summary>
public sealed record SqlEdit(string Kind, IReadOnlyDictionary<string, string?> Key, IReadOnlyDictionary<string, string?> Values)
{
    public const string Update = "update", Insert = "insert", Delete = "delete";
}

/// <summary>What applying edits did: all of them (one transaction) or none, the rows they touched, or why not and which edit.</summary>
public sealed record SqlApplied(bool Ok, int Rows, string? Error = null, int At = -1);

/// <summary>
/// The SQL viewer's table work: a page of rows (read-only connection), and edits made in its grid applied as one
/// transaction of parameterised statements, each update and delete by its primary key and required to touch exactly one
/// row (else everything rolls back). Names are quoted for the engine; values are always parameters.
/// </summary>
public static class SqlBrowse
{
    /// <summary>The most rows one page reads.</summary>
    public const int MaxPage = 1000;

    /// <summary>A name quoted for the engine ("x", `x`, [x]), its own quote doubled.</summary>
    public static string Quote(SqlEngine e, string name) => e switch
    {
        SqlEngine.MySql => "`" + name.Replace("`", "``") + "`",
        SqlEngine.SqlServer => "[" + name.Replace("]", "]]") + "]",
        _ => "\"" + name.Replace("\"", "\"\"") + "\"",
    };

    /// <summary>A table's name with its schema when it has one that matters (SQLite's "main" and none don't).</summary>
    public static string Table(SqlEngine e, string schema, string table) =>
        schema.Length == 0 || (e == SqlEngine.Sqlite && schema == "main") || e == SqlEngine.MySql ? Quote(e, table) : Quote(e, schema) + "." + Quote(e, table);

    /// <summary>
    /// A page of a table: its columns (all when none are named), ordered by <paramref name="order"/> (else the key, else
    /// none), filtered by <paramref name="where"/> as typed, one row more than <paramref name="limit"/> (to know there are more).
    /// </summary>
    public static string SelectSql(SqlEngine e, string schema, string table, IReadOnlyList<string> order, bool desc, string? where, int limit, int offset)
    {
        limit = Math.Clamp(limit, 1, MaxPage) + 1;
        offset = Math.Max(0, offset);
        var sql = new StringBuilder("SELECT ");
        sql.Append(e == SqlEngine.SqlServer && offset == 0 && order.Count == 0 ? $"TOP ({limit}) * " : "* ");
        sql.Append("FROM ").Append(Table(e, schema, table));
        if (where is { Length: > 0 } w && w.Trim().Length > 0) sql.Append(" WHERE ").Append(w.Trim());
        if (order.Count > 0) sql.Append(" ORDER BY ").Append(string.Join(", ", order.Select(c => Quote(e, c) + (desc ? " DESC" : ""))));
        if (e == SqlEngine.SqlServer)
        {
            if (offset > 0 || order.Count > 0)
            {
                if (order.Count == 0) sql.Append(" ORDER BY (SELECT NULL)");
                sql.Append($" OFFSET {offset} ROWS FETCH NEXT {limit} ROWS ONLY");
            }
        }
        else sql.Append($" LIMIT {limit}").Append(offset > 0 ? $" OFFSET {offset}" : "");
        return sql.ToString();
    }

    /// <summary>An edit as one statement with its parameters (@p0 …; named in order), or why it can't be made.</summary>
    public static (string? Sql, IReadOnlyList<(string Name, string? Value)> Params, string? Error) EditSql(SqlEngine e, string schema, string table, SqlEdit edit)
    {
        var ps = new List<(string, string?)>();
        string P(string? v)
        {
            var n = "@p" + ps.Count;
            ps.Add((n, v));
            return n;
        }
        string Match(KeyValuePair<string, string?> k) => k.Value is null ? Quote(e, k.Key) + " IS NULL" : Quote(e, k.Key) + " = " + P(k.Value);
        var name = Table(e, schema, table);
        switch (edit.Kind)
        {
            case SqlEdit.Update:
                if (edit.Key.Count == 0) return (null, ps, "This table has no primary key: its rows can't be told apart.");
                if (edit.Values.Count == 0) return (null, ps, "Nothing changed.");
                var set = string.Join(", ", edit.Values.Select(v => Quote(e, v.Key) + " = " + (v.Value is null ? "NULL" : P(v.Value))));
                return ($"UPDATE {name} SET {set} WHERE {string.Join(" AND ", edit.Key.Select(Match))}", ps, null);
            case SqlEdit.Delete:
                if (edit.Key.Count == 0) return (null, ps, "This table has no primary key: its rows can't be told apart.");
                return ($"DELETE FROM {name} WHERE {string.Join(" AND ", edit.Key.Select(Match))}", ps, null);
            case SqlEdit.Insert:
                if (edit.Values.Count == 0)
                    return (e == SqlEngine.MySql ? $"INSERT INTO {name} () VALUES ()" : $"INSERT INTO {name} DEFAULT VALUES", ps, null);
                var cols = string.Join(", ", edit.Values.Keys.Select(c => Quote(e, c)));
                var vals = string.Join(", ", edit.Values.Values.Select(v => v is null ? "NULL" : P(v)));
                return ($"INSERT INTO {name} ({cols}) VALUES ({vals})", ps, null);
            default:
                return (null, ps, $"Unknown change \"{edit.Kind}\".");
        }
    }

    /// <summary>The edit as the viewer shows it before it's applied: the statement with its values written in.</summary>
    public static string Preview(SqlEngine e, string schema, string table, SqlEdit edit)
    {
        var (sql, ps, error) = EditSql(e, schema, table, edit);
        if (sql is null) return "-- " + error;
        foreach (var (n, v) in ps.Reverse()) sql = sql.Replace(n, v is null ? "NULL" : "'" + v.Replace("'", "''") + "'");
        return sql + ";";
    }

    /// <summary>A page of a table's rows, read on a read-only connection.</summary>
    public static async Task<(SqlGrid? Grid, string? Error)> RowsAsync(SqlConnectionInfo c, string? password, string repo, string schema, string table,
        IReadOnlyList<string> order, bool desc, string? where, int limit, int offset, CancellationToken ct)
    {
        try
        {
            await using var conn = SqlEngines.Create(c, password, repo, readOnly: true);
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = SelectSql(c.Engine, schema, table, order, desc, where, limit, offset);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
            var rows = new List<string?[]>();
            var max = Math.Clamp(limit, 1, MaxPage);
            var more = false;
            while (await reader.ReadAsync(ct))
            {
                if (rows.Count == max) { more = true; break; }
                var row = new string?[reader.FieldCount];
                for (var i = 0; i < row.Length; i++) row[i] = reader.IsDBNull(i) ? null : SqlRunner.Show(reader.GetValue(i));
                rows.Add(row);
            }
            return (new SqlGrid(columns, rows, more), null);
        }
        catch (Exception e) when (Failure(e))
        {
            return (null, SqlEngines.Describe(e));
        }
    }

    /// <summary>
    /// Applies the edits in order in one transaction: every update and delete must touch exactly one row, else nothing is
    /// kept. Refused on a read-only connection.
    /// </summary>
    public static async Task<SqlApplied> ApplyAsync(SqlConnectionInfo c, string? password, string repo, string schema, string table, IReadOnlyList<SqlEdit> edits, CancellationToken ct)
    {
        if (c.ReadOnly) return new SqlApplied(false, 0, "This connection is read only.");
        if (edits.Count == 0) return new SqlApplied(true, 0);
        var statements = new List<(string Sql, IReadOnlyList<(string Name, string? Value)> Params, string Kind)>();
        for (var i = 0; i < edits.Count; i++)
        {
            var (sql, ps, error) = EditSql(c.Engine, schema, table, edits[i]);
            if (sql is null) return new SqlApplied(false, 0, error, i);
            statements.Add((sql, ps, edits[i].Kind));
        }
        try
        {
            await using var conn = SqlEngines.Create(c, password, repo, readOnly: false);
            await conn.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var total = 0;
            for (var i = 0; i < statements.Count; i++)
            {
                var (sql, ps, kind) = statements[i];
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                foreach (var (n, v) in ps) cmd.Parameters.Add(Param(cmd, c.Engine, n, v));
                int n1;
                try { n1 = await cmd.ExecuteNonQueryAsync(ct); }
                catch (Exception e) when (Failure(e))
                {
                    await tx.RollbackAsync(CancellationToken.None);
                    return new SqlApplied(false, 0, SqlEngines.Describe(e), i);
                }
                if (kind != SqlEdit.Insert && n1 != 1)
                {
                    await tx.RollbackAsync(CancellationToken.None);
                    return new SqlApplied(false, 0, n1 == 0 ? "That row isn't there any more (changed meanwhile?): nothing was saved."
                        : $"That key matches {n1} rows: nothing was saved.", i);
                }
                total += Math.Max(0, n1);
            }
            await tx.CommitAsync(ct);
            return new SqlApplied(true, total);
        }
        catch (Exception e) when (Failure(e))
        {
            return new SqlApplied(false, 0, SqlEngines.Describe(e));
        }
    }

    /// <summary>
    /// A text parameter the database reads as the column's type: PostgreSQL gets it untyped (as a literal written in the
    /// statement, so an integer key compares with "5"); the others convert text themselves.
    /// </summary>
    private static DbParameter Param(DbCommand cmd, SqlEngine e, string name, string? value)
    {
        if (e == SqlEngine.PostgreSql)
            return new Npgsql.NpgsqlParameter(name, NpgsqlTypes.NpgsqlDbType.Unknown) { Value = (object?)value ?? DBNull.Value };
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = (object?)value ?? DBNull.Value;
        return p;
    }

    private static bool Failure(Exception e) =>
        e is DbException or InvalidOperationException or IOException or TimeoutException or ArgumentException or FormatException
            or System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException;
}
