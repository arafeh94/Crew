using System.Text;

namespace Crew.Core.Sql;

/// <summary>
/// A database's schema as an agent reads it (the database_schema tool): first the tables' names, then the columns and
/// keys of the ones it asks for. The whole of a big database would be 45,000 characters in every question about it.
/// </summary>
public static class SqlSchemaText
{
    /// <summary>The most tables described in one answer, and listed by name.</summary>
    public const int MaxTables = 25, MaxNames = 600;

    /// <param name="wanted">Tables to describe, each a name (schema.name too) or a part of one; none: the names of all.</param>
    public static string Of(SqlSchemaInfo schema, IReadOnlyList<string>? wanted)
    {
        var words = (wanted ?? []).Select(w => w.Trim()).Where(w => w.Length > 0).ToList();
        if (words.Count == 0)
        {
            if (schema.Tables.Count == 0) return "It has no tables.";
            var names = schema.Tables.Take(MaxNames).Select(t => Name(t) + (t.View ? " (view)" : ""));
            return $"{schema.Tables.Count} tables: {string.Join(", ", names)}{(schema.Tables.Count > MaxNames ? ", … (give words in tables to find the others)" : "")}";
        }
        var found = new List<SqlTable>();
        var missing = new List<string>();
        foreach (var w in words)
        {
            // The table of that name; without one, those whose name has it ("order": orders, order_items).
            var hits = schema.Tables.Where(t => Same(t.Name, w) || Same(t.Schema + "." + t.Name, w)).ToList();
            if (hits.Count == 0) hits = schema.Tables.Where(t => t.Name.Contains(w, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 0) missing.Add(w);
            found.AddRange(hits.Where(t => !found.Contains(t)));
        }
        var b = new StringBuilder();
        foreach (var t in found.Take(MaxTables))
        {
            b.Append(Name(t)).Append(t.View ? " (view)" : "").Append('\n');
            foreach (var c in t.Detail ?? t.Columns.Select(c => new SqlTableColumn(c)).ToList())
                b.Append("  ").Append(c.Name).Append(c.Type.Length > 0 ? " " + c.Type : "").Append(c.Key ? " primary key" : c.Nullable ? "" : " not null").Append('\n');
            foreach (var k in schema.Keys.Where(k => Same(k.Table, t.Name))) b.Append($"  {k.Column} -> {k.RefTable}.{k.RefColumn}\n");
            foreach (var k in schema.Keys.Where(k => Same(k.RefTable, t.Name) && !Same(k.Table, t.Name))) b.Append($"  referenced by {k.Table}.{k.Column}\n");
        }
        if (found.Count > MaxTables) b.Append($"… and {found.Count - MaxTables} more: {string.Join(", ", found.Skip(MaxTables).Take(MaxNames).Select(Name))}\n");
        if (missing.Count > 0) b.Append($"No table like {string.Join(", ", missing)}. Call it without tables for every name.\n");
        return b.ToString().TrimEnd();
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string Name(SqlTable t) => t.Schema is "" or "public" or "dbo" or "main" ? t.Name : $"{t.Schema}.{t.Name}";
}
