using System.Text;
using System.Text.Json;

namespace Crew.Core.Sql;

/// <summary>A result set as a file (Export) or as text to paste (Copy row): CSV with a header, or JSON objects with typed values.</summary>
public static partial class SqlExport
{
    [System.Text.RegularExpressions.GeneratedRegex(@"^-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][+-]?[0-9]+)?$")]
    private static partial System.Text.RegularExpressions.Regex JsonNumber();

    /// <summary>RFC 4180: a header line, then each row; a value with a comma, quote or line break is quoted; NULL is empty.</summary>
    public static string Csv(SqlResultSet set)
    {
        var sb = new StringBuilder();
        sb.Append(string.Join(",", set.Columns.Select(c => CsvValue(c.Name)))).Append("\r\n");
        foreach (var row in set.Rows) sb.Append(string.Join(",", row.Select(CsvValue))).Append("\r\n");
        return sb.ToString();
    }

    public static string CsvValue(string? v) =>
        v is null ? "" : v.IndexOfAny([',', '"', '\r', '\n']) >= 0 || v != v.Trim() ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;

    /// <summary>
    /// An array of objects by column name: numbers and booleans as JSON's own, NULL as null, the rest as text. A name
    /// that comes again (SELECT a.id, b.id) gets a number: id, id_2.
    /// </summary>
    public static string Json(SqlResultSet set) => Json(set.Columns, set.Rows);

    public static string Json(IReadOnlyList<SqlColumn> columns, IEnumerable<string?[]> rows)
    {
        var names = UniqueNames(columns.Select(c => c.Name).ToList());
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartArray();
            foreach (var row in rows)
            {
                w.WriteStartObject();
                for (var i = 0; i < columns.Count && i < row.Length; i++)
                {
                    w.WritePropertyName(names[i]);
                    Value(w, columns[i].Kind, row[i]);
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Each name once: a repeat gets _2, _3 … (one that's taken already is passed over).</summary>
    public static IReadOnlyList<string> UniqueNames(IReadOnlyList<string> names)
    {
        var taken = new HashSet<string>(names, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>(names.Count);
        foreach (var name in names)
        {
            var unique = name;
            if (!seen.Add(name))
            {
                var n = 2;
                while (taken.Contains(unique = $"{name}_{n}")) n++;
                taken.Add(unique);
                seen.Add(unique);
            }
            list.Add(unique);
        }
        return list;
    }

    internal static void Value(Utf8JsonWriter w, SqlValueKind kind, string? v)
    {
        if (v is null) { w.WriteNullValue(); return; }
        if (kind == SqlValueKind.Bool && v is "true" or "false") { w.WriteBooleanValue(v == "true"); return; }
        if (kind == SqlValueKind.Number && JsonNumber().IsMatch(v))
        {
            w.WriteRawValue(v, skipInputValidation: true);
            return;
        }
        w.WriteStringValue(v);
    }

    /// <summary>A row as tab-separated values (Copy row: pastes into a spreadsheet's cells).</summary>
    public static string Tsv(string?[] row) => string.Join("\t", row.Select(v => (v ?? "").Replace("\t", " ").Replace("\r", " ").Replace("\n", " ")));
}
