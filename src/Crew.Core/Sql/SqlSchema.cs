using System.Data.Common;

namespace Crew.Core.Sql;

/// <summary>A table (or view) of a database and its columns, in their order.</summary>
public sealed record SqlTable(string Name, string Schema, IReadOnlyList<string> Columns);

/// <summary>A foreign key's column pair: <c>Table.Column</c> points at <c>RefTable.RefColumn</c>.</summary>
public sealed record SqlForeignKey(string Table, string Column, string RefTable, string RefColumn);

/// <summary>What the editor suggests from in a .sql file: the tables of its run configuration's database, and how they join.</summary>
public sealed record SqlSchemaInfo(IReadOnlyList<SqlTable> Tables, IReadOnlyList<SqlForeignKey> Keys);

/// <summary>
/// Reads a database's tables, columns and foreign keys (read-only; the database the connection names), for the .sql
/// editor's suggestions: tables after FROM and JOIN, a table's columns after its name or alias and a dot, and the ON
/// condition of a join from the foreign keys.
/// </summary>
public static class SqlSchema
{
    /// <summary>The most columns read: a huge database still answers quickly.</summary>
    public const int MaxColumns = 20000;

    /// <summary>Rows of (schema, table, column), in each table's column order.</summary>
    public static string ColumnsQuery(SqlEngine engine) => engine switch
    {
        SqlEngine.PostgreSql => "SELECT table_schema, table_name, column_name FROM information_schema.columns "
            + "WHERE table_schema NOT IN ('pg_catalog', 'information_schema') AND table_schema NOT LIKE 'pg_toast%' "
            + "ORDER BY table_schema, table_name, ordinal_position",
        SqlEngine.MySql => "SELECT table_schema, table_name, column_name FROM information_schema.columns "
            + "WHERE table_schema = DATABASE() ORDER BY table_name, ordinal_position",
        SqlEngine.SqlServer => "SELECT TABLE_SCHEMA, TABLE_NAME, COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS "
            + "ORDER BY TABLE_SCHEMA, TABLE_NAME, ORDINAL_POSITION",
        _ => "SELECT 'main', m.name, p.name FROM sqlite_master m JOIN pragma_table_info(m.name) p "
            + "WHERE m.type IN ('table', 'view') AND m.name NOT LIKE 'sqlite_%' ORDER BY m.name, p.cid",
    };

    /// <summary>Rows of (table, column, referenced table, referenced column), one per column pair of a foreign key.</summary>
    public static string KeysQuery(SqlEngine engine) => engine switch
    {
        SqlEngine.PostgreSql => "SELECT cl.relname, a.attname, fcl.relname, fa.attname FROM pg_constraint c "
            + "JOIN pg_class cl ON cl.oid = c.conrelid JOIN pg_namespace n ON n.oid = cl.relnamespace "
            + "JOIN pg_class fcl ON fcl.oid = c.confrelid "
            + "CROSS JOIN LATERAL unnest(c.conkey, c.confkey) AS k(col, fcol) "
            + "JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k.col "
            + "JOIN pg_attribute fa ON fa.attrelid = c.confrelid AND fa.attnum = k.fcol "
            + "WHERE c.contype = 'f' AND n.nspname NOT IN ('pg_catalog', 'information_schema')",
        SqlEngine.MySql => "SELECT table_name, column_name, referenced_table_name, referenced_column_name "
            + "FROM information_schema.key_column_usage WHERE table_schema = DATABASE() AND referenced_table_name IS NOT NULL",
        SqlEngine.SqlServer => "SELECT OBJECT_NAME(f.parent_object_id), pc.name, OBJECT_NAME(f.referenced_object_id), rc.name "
            + "FROM sys.foreign_key_columns f "
            + "JOIN sys.columns pc ON pc.object_id = f.parent_object_id AND pc.column_id = f.parent_column_id "
            + "JOIN sys.columns rc ON rc.object_id = f.referenced_object_id AND rc.column_id = f.referenced_column_id",
        _ => "SELECT m.name, f.\"from\", f.\"table\", f.\"to\" FROM sqlite_master m JOIN pragma_foreign_key_list(m.name) f "
            + "WHERE m.type = 'table'",
    };

    /// <summary>The tables from (schema, table, column) rows, each with its columns in the order read.</summary>
    public static IReadOnlyList<SqlTable> Tables(IEnumerable<(string Schema, string Table, string Column)> rows)
    {
        var order = new List<(string Schema, string Table)>();
        var columns = new Dictionary<(string, string), List<string>>();
        foreach (var (schema, table, column) in rows)
        {
            if (table.Length == 0) continue;
            if (!columns.TryGetValue((schema, table), out var list))
            {
                columns[(schema, table)] = list = [];
                order.Add((schema, table));
            }
            if (column.Length > 0 && !list.Contains(column)) list.Add(column);
        }
        return order.Select(k => new SqlTable(k.Table, k.Schema, columns[k])).ToList();
    }

    public static async Task<(SqlSchemaInfo? Schema, string? Error)> ReadAsync(SqlConnectionInfo c, string? password, string repo, CancellationToken ct)
    {
        try
        {
            await using var conn = SqlEngines.Create(c, password, repo, readOnly: true);
            await conn.OpenAsync(ct);
            var rows = new List<(string, string, string)>();
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = ColumnsQuery(c.Engine);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (rows.Count < MaxColumns && await reader.ReadAsync(ct))
                    rows.Add((Text(reader, 0), Text(reader, 1), Text(reader, 2)));
            }
            var keys = new List<SqlForeignKey>();
            try
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = KeysQuery(c.Engine);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    if (new SqlForeignKey(Text(reader, 0), Text(reader, 1), Text(reader, 2), Text(reader, 3)) is { Table.Length: > 0, RefTable.Length: > 0 } key)
                        keys.Add(key);
            }
            catch (DbException) { } // no right to read the keys: the tables and columns still help
            return (new SqlSchemaInfo(Tables(rows), keys.Distinct().ToList()), null);
        }
        catch (Exception e) when (e is DbException or InvalidOperationException or IOException or TimeoutException or ArgumentException or System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException)
        {
            return (null, SqlEngines.Describe(e));
        }
    }

    private static string Text(DbDataReader r, int i) => r.IsDBNull(i) ? "" : r.GetValue(i)?.ToString() ?? "";
}
