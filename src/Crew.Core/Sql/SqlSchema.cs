using System.Data.Common;

namespace Crew.Core.Sql;

/// <summary>A column of a table: its type as the database names it, whether it takes NULL, and whether it's in the primary key.</summary>
public sealed record SqlTableColumn(string Name, string Type = "", bool Nullable = true, bool Key = false);

/// <summary>
/// A table (or view) of a database and its columns, in their order; <paramref name="Detail"/> each column's type, NULL
/// and key (null when only the names were read), <paramref name="View"/> true for a view.
/// </summary>
public sealed record SqlTable(string Name, string Schema, IReadOnlyList<string> Columns, IReadOnlyList<SqlTableColumn>? Detail = null, bool View = false)
{
    /// <summary>The primary key's columns, in the table's order (none: rows can't be told apart for an edit).</summary>
    public IReadOnlyList<string> Key => Detail?.Where(c => c.Key).Select(c => c.Name).ToList() ?? [];
}

/// <summary>A row of the columns query: where the column is, what it is.</summary>
public sealed record SqlColumnRow(string Schema, string Table, string Column, string Type, bool Nullable, bool Key, bool View);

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

    /// <summary>
    /// Rows of (schema, table, column, type, nullable, key, view), in each table's column order: nullable "YES"/"NO" or
    /// 1/0, key 1 for a primary key's column, view 1 for a view's.
    /// </summary>
    public static string ColumnsQuery(SqlEngine engine) => engine switch
    {
        SqlEngine.PostgreSql => "SELECT c.table_schema, c.table_name, c.column_name, "
            + "CASE WHEN c.data_type IN ('USER-DEFINED', 'ARRAY') THEN c.udt_name ELSE c.data_type END, c.is_nullable, "
            + "CASE WHEN pk.column_name IS NULL THEN 0 ELSE 1 END, CASE WHEN t.table_type = 'VIEW' THEN 1 ELSE 0 END "
            + "FROM information_schema.columns c "
            + "JOIN information_schema.tables t ON t.table_schema = c.table_schema AND t.table_name = c.table_name "
            + "LEFT JOIN (SELECT k.table_schema, k.table_name, k.column_name FROM information_schema.table_constraints tc "
            + "JOIN information_schema.key_column_usage k ON k.constraint_name = tc.constraint_name AND k.constraint_schema = tc.constraint_schema "
            + "WHERE tc.constraint_type = 'PRIMARY KEY') pk ON pk.table_schema = c.table_schema AND pk.table_name = c.table_name AND pk.column_name = c.column_name "
            + "WHERE c.table_schema NOT IN ('pg_catalog', 'information_schema') AND c.table_schema NOT LIKE 'pg_toast%' "
            + "ORDER BY c.table_schema, c.table_name, c.ordinal_position",
        SqlEngine.MySql => "SELECT c.table_schema, c.table_name, c.column_name, c.column_type, c.is_nullable, "
            + "CASE WHEN c.column_key = 'PRI' THEN 1 ELSE 0 END, CASE WHEN t.table_type = 'VIEW' THEN 1 ELSE 0 END "
            + "FROM information_schema.columns c JOIN information_schema.tables t ON t.table_schema = c.table_schema AND t.table_name = c.table_name "
            + "WHERE c.table_schema = DATABASE() ORDER BY c.table_name, c.ordinal_position",
        SqlEngine.SqlServer => "SELECT c.TABLE_SCHEMA, c.TABLE_NAME, c.COLUMN_NAME, c.DATA_TYPE, c.IS_NULLABLE, "
            + "CASE WHEN pk.COLUMN_NAME IS NULL THEN 0 ELSE 1 END, CASE WHEN t.TABLE_TYPE = 'VIEW' THEN 1 ELSE 0 END "
            + "FROM INFORMATION_SCHEMA.COLUMNS c "
            + "JOIN INFORMATION_SCHEMA.TABLES t ON t.TABLE_SCHEMA = c.TABLE_SCHEMA AND t.TABLE_NAME = c.TABLE_NAME "
            + "LEFT JOIN (SELECT k.TABLE_SCHEMA, k.TABLE_NAME, k.COLUMN_NAME FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS tc "
            + "JOIN INFORMATION_SCHEMA.KEY_COLUMN_USAGE k ON k.CONSTRAINT_NAME = tc.CONSTRAINT_NAME AND k.CONSTRAINT_SCHEMA = tc.CONSTRAINT_SCHEMA "
            + "WHERE tc.CONSTRAINT_TYPE = 'PRIMARY KEY') pk ON pk.TABLE_SCHEMA = c.TABLE_SCHEMA AND pk.TABLE_NAME = c.TABLE_NAME AND pk.COLUMN_NAME = c.COLUMN_NAME "
            + "ORDER BY c.TABLE_SCHEMA, c.TABLE_NAME, c.ORDINAL_POSITION",
        _ => "SELECT 'main', m.name, p.name, p.type, CASE WHEN p.\"notnull\" THEN 0 ELSE 1 END, CASE WHEN p.pk > 0 THEN 1 ELSE 0 END, "
            + "CASE WHEN m.type = 'view' THEN 1 ELSE 0 END FROM sqlite_master m JOIN pragma_table_info(m.name) p "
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

    /// <summary>The tables from the columns query's rows, each with its columns (and their type, NULL and key) in the order read.</summary>
    public static IReadOnlyList<SqlTable> Tables(IEnumerable<SqlColumnRow> rows)
    {
        var order = new List<(string Schema, string Table)>();
        var columns = new Dictionary<(string, string), List<SqlTableColumn>>();
        var views = new HashSet<(string, string)>();
        foreach (var row in rows)
        {
            if (row.Table.Length == 0) continue;
            var k = (row.Schema, row.Table);
            if (!columns.TryGetValue(k, out var list))
            {
                columns[k] = list = [];
                order.Add(k);
            }
            if (row.View) views.Add(k);
            if (row.Column.Length > 0 && !list.Any(c => c.Name == row.Column)) list.Add(new SqlTableColumn(row.Column, row.Type, row.Nullable, row.Key));
        }
        return order.Select(k => new SqlTable(k.Table, k.Schema, columns[k].Select(c => c.Name).ToList(), columns[k], views.Contains(k))).ToList();
    }

    /// <summary>A yes from a query's text: "YES", "1", "true", "t".</summary>
    public static bool Yes(string s) => s.Trim().ToLowerInvariant() is "yes" or "1" or "true" or "t" or "y";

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
            var rows = new List<SqlColumnRow>();
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = ColumnsQuery(c.Engine);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (rows.Count < MaxColumns && await reader.ReadAsync(ct))
                    rows.Add(new SqlColumnRow(Text(reader, 0), Text(reader, 1), Text(reader, 2), Text(reader, 3), Yes(Text(reader, 4)), Yes(Text(reader, 5)), Yes(Text(reader, 6))));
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
