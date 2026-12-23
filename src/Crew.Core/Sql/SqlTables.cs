using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Crew.Core.Sql;

/// <summary>A table the SQL viewer's menu acts on: its schema, name, whether it's a view, and a new name (duplicate, rename).</summary>
public sealed record SqlTableRef(string Schema, string Name, bool View = false, string? To = null);

/// <summary>What a menu action did: how many tables it went through, and each one that failed with why.</summary>
public sealed record SqlTablesResult(int Done, IReadOnlyList<(string Table, string Error)> Failed);

/// <summary>
/// The SQL viewer's table menu: whole tables duplicated (with or without their rows), renamed, emptied (truncate) or
/// dropped, and exported as CSV, JSON or SQL inserts. Names are quoted for the engine; nothing here runs without the
/// user's click, and a read-only connection refuses every change.
/// </summary>
public static class SqlTables
{
    public const string Duplicate = "duplicate", DuplicateEmpty = "duplicate-empty", Rename = "rename", Truncate = "truncate", Drop = "drop";
    public const string Csv = "csv", Json = "json", Sql = "sql";

    /// <summary>The statements that do <paramref name="action"/> to one table, in order, or why it can't be done.</summary>
    public static (IReadOnlyList<string>? Sql, string? Error) Statements(SqlEngine e, string action, SqlTableRef t)
    {
        if (action is Duplicate or DuplicateEmpty or Rename && string.IsNullOrWhiteSpace(t.To)) return (null, "No new name.");
        if (t.View && action is Duplicate or DuplicateEmpty or Truncate) return (null, $"{t.Name} is a view.");
        var from = SqlBrowse.Table(e, t.Schema, t.Name);
        var to = t.To is { } n ? SqlBrowse.Table(e, t.Schema, n.Trim()) : "";
        return action switch
        {
            Duplicate or DuplicateEmpty => (Copy(e, from, to, rows: action == Duplicate), null),
            Rename => ([RenameSql(e, t)], null),
            Truncate => ([e == SqlEngine.Sqlite ? $"DELETE FROM {from}" : $"TRUNCATE TABLE {from}"], null),
            Drop => ([$"DROP {(t.View ? "VIEW" : "TABLE")} {from}"], null),
            _ => (null, "Unknown action."),
        };
    }

    /// <summary>
    /// A copy of a table: MySQL and PostgreSQL keep its columns, keys, indexes and defaults (CREATE … LIKE); SQL Server
    /// and SQLite make it from a SELECT, so it has the columns but not the keys.
    /// </summary>
    private static IReadOnlyList<string> Copy(SqlEngine e, string from, string to, bool rows) => e switch
    {
        SqlEngine.MySql => rows ? [$"CREATE TABLE {to} LIKE {from}", $"INSERT INTO {to} SELECT * FROM {from}"] : [$"CREATE TABLE {to} LIKE {from}"],
        // OVERRIDING SYSTEM VALUE: an identity column ALWAYS generated takes the copied values.
        SqlEngine.PostgreSql => rows
            ? [$"CREATE TABLE {to} (LIKE {from} INCLUDING ALL)", $"INSERT INTO {to} OVERRIDING SYSTEM VALUE SELECT * FROM {from}"]
            : [$"CREATE TABLE {to} (LIKE {from} INCLUDING ALL)"],
        SqlEngine.SqlServer => [rows ? $"SELECT * INTO {to} FROM {from}" : $"SELECT TOP (0) * INTO {to} FROM {from}"],
        _ => [rows ? $"CREATE TABLE {to} AS SELECT * FROM {from}" : $"CREATE TABLE {to} AS SELECT * FROM {from} WHERE 0"],
    };

    private static string RenameSql(SqlEngine e, SqlTableRef t)
    {
        var to = t.To!.Trim();
        return e switch
        {
            SqlEngine.MySql => $"RENAME TABLE {SqlBrowse.Table(e, t.Schema, t.Name)} TO {SqlBrowse.Quote(e, to)}",
            SqlEngine.SqlServer => $"EXEC sp_rename {Text(e, SqlBrowse.Table(e, t.Schema, t.Name))}, {Text(e, to)}",
            _ => $"ALTER {(t.View ? "VIEW" : "TABLE")} {SqlBrowse.Table(e, t.Schema, t.Name)} RENAME TO {SqlBrowse.Quote(e, to)}",
        };
    }

    /// <summary>
    /// Does <paramref name="action"/> to each table, one statement at a time (DDL commits as it goes on most engines). A
    /// copy whose rows failed is dropped again. Tables that failed to drop are tried once more after the others: one
    /// may have been held by another's foreign key.
    /// </summary>
    public static async Task<SqlTablesResult> ApplyAsync(SqlConnectionInfo c, string? password, string repo, string action, IReadOnlyList<SqlTableRef> tables, CancellationToken ct)
    {
        if (c.ReadOnly) return new SqlTablesResult(0, [("", "This connection is read only.")]);
        await using var conn = SqlEngines.Create(c, password, repo, readOnly: false);
        await conn.OpenAsync(ct);
        var failed = new List<(SqlTableRef Table, string Error)>();
        var done = 0;
        foreach (var t in tables)
        {
            if (await OneAsync(conn, c.Engine, action, t, ct) is { } error) failed.Add((t, error));
            else done++;
        }
        if (action == Drop && failed.Count > 0 && done > 0)
        {
            var again = failed.ToList();
            failed.Clear();
            foreach (var (t, _) in again)
            {
                if (await OneAsync(conn, c.Engine, action, t, ct) is { } error) failed.Add((t, error));
                else done++;
            }
        }
        return new SqlTablesResult(done, failed.Select(f => (f.Table.Name, f.Error)).ToList());
    }

    private static async Task<string?> OneAsync(DbConnection conn, SqlEngine e, string action, SqlTableRef t, CancellationToken ct)
    {
        var (sql, why) = Statements(e, action, t);
        if (sql is null) return why;
        for (var i = 0; i < sql.Count; i++)
        {
            try
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = sql[i];
                await cmd.ExecuteNonQueryAsync(ct);
            }
            catch (Exception ex) when (Failure(ex))
            {
                if (i > 0 && action == Duplicate) // the copy was made but its rows weren't: no half copy left behind
                {
                    try
                    {
                        await using var undo = conn.CreateCommand();
                        undo.CommandText = $"DROP TABLE {SqlBrowse.Table(e, t.Schema, t.To!.Trim())}";
                        await undo.ExecuteNonQueryAsync(CancellationToken.None);
                    }
                    catch (Exception ex2) when (Failure(ex2)) { }
                }
                return SqlEngines.Describe(ex);
            }
        }
        return null;
    }

    // ------------------------------------------------------------------ export

    /// <summary>
    /// Every row of a table written to <paramref name="output"/> as it's read (a big table never sits in memory): CSV
    /// with a header, JSON objects with numbers and booleans as JSON's own, or SQL INSERT statements for the same engine.
    /// Read on a read-only connection. Returns the rows written, or why it stopped.
    /// </summary>
    public static async Task<(long Rows, string? Error)> ExportAsync(SqlConnectionInfo c, string? password, string repo, SqlTableRef t, string format,
        Stream output, CancellationToken ct)
    {
        try
        {
            await using var conn = SqlEngines.Create(c, password, repo, readOnly: true);
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            var table = SqlBrowse.Table(c.Engine, t.Schema, t.Name);
            cmd.CommandText = $"SELECT * FROM {table}";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var columns = Enumerable.Range(0, reader.FieldCount)
                .Select(i => new SqlColumn(reader.GetName(i), reader.GetDataTypeName(i), SqlRunner.KindOf(reader.GetFieldType(i), reader.GetDataTypeName(i)))).ToList();
            long rows = 0;
            if (format == Json)
            {
                var names = SqlExport.UniqueNames(columns.Select(x => x.Name).ToList());
                await using var w = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
                w.WriteStartArray();
                while (await reader.ReadAsync(ct))
                {
                    w.WriteStartObject();
                    for (var i = 0; i < columns.Count; i++)
                    {
                        w.WritePropertyName(names[i]);
                        SqlExport.Value(w, columns[i].Kind, Show(reader, i));
                    }
                    w.WriteEndObject();
                    if (++rows % 500 == 0) await w.FlushAsync(ct);
                }
                w.WriteEndArray();
                await w.FlushAsync(ct);
                return (rows, null);
            }
            await using var text = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: format == Csv), 1 << 16, leaveOpen: true) { NewLine = format == Csv ? "\r\n" : "\n" };
            if (format == Csv) await text.WriteLineAsync(string.Join(",", columns.Select(x => SqlExport.CsvValue(x.Name))));
            var head = format == Sql ? $"INSERT INTO {table} ({string.Join(", ", columns.Select(x => SqlBrowse.Quote(c.Engine, x.Name)))}) VALUES (" : "";
            var values = new string[columns.Count];
            while (await reader.ReadAsync(ct))
            {
                for (var i = 0; i < values.Length; i++)
                    values[i] = format == Sql ? Literal(c.Engine, reader.IsDBNull(i) ? null : reader.GetValue(i)) : SqlExport.CsvValue(Show(reader, i));
                await text.WriteLineAsync(format == Sql ? head + string.Join(", ", values) + ");" : string.Join(",", values));
                rows++;
            }
            await text.FlushAsync(ct);
            return (rows, null);
        }
        catch (Exception e) when (Failure(e))
        {
            return (0, SqlEngines.Describe(e));
        }
    }

    /// <summary>A value as text for CSV and JSON: as the grid shows it, but bytes whole.</summary>
    private static string? Show(DbDataReader reader, int i)
    {
        if (reader.IsDBNull(i)) return null;
        var v = reader.GetValue(i);
        return v is byte[] bytes ? "0x" + Convert.ToHexString(bytes) : SqlRunner.Show(v);
    }

    /// <summary>A value written in a statement for the engine: numbers bare, booleans as the engine writes them, bytes as hex, the rest quoted.</summary>
    public static string Literal(SqlEngine e, object? v) => v switch
    {
        null or DBNull => "NULL",
        bool b => e == SqlEngine.SqlServer ? (b ? "1" : "0") : b ? "TRUE" : "FALSE",
        double d when double.IsFinite(d) => d.ToString("R", CultureInfo.InvariantCulture),
        float f when float.IsFinite(f) => f.ToString("R", CultureInfo.InvariantCulture),
        decimal or long or int or short or byte or sbyte or ulong or uint or ushort => ((IFormattable)v).ToString(null, CultureInfo.InvariantCulture),
        byte[] bytes => e switch
        {
            SqlEngine.SqlServer => "0x" + Convert.ToHexString(bytes),
            SqlEngine.PostgreSql => "'\\x" + Convert.ToHexString(bytes) + "'",
            _ => "X'" + Convert.ToHexString(bytes) + "'",
        },
        _ => Text(e, SqlRunner.Show(v) ?? ""),
    };

    /// <summary>Text as a string literal: its quote doubled (and MySQL's backslash, an escape there); N'…' on SQL Server.</summary>
    public static string Text(SqlEngine e, string s) => e switch
    {
        SqlEngine.MySql => "'" + s.Replace("\\", "\\\\").Replace("'", "''") + "'",
        SqlEngine.SqlServer => "N'" + s.Replace("'", "''") + "'",
        _ => "'" + s.Replace("'", "''") + "'",
    };

    private static bool Failure(Exception e) =>
        e is DbException or InvalidOperationException or IOException or TimeoutException or ArgumentException or FormatException
            or System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException;
}
