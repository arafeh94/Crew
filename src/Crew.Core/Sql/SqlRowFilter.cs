using System.Globalization;

namespace Crew.Core.Sql;

public enum SqlFilterOp { Contains, NotContains, Equals, NotEquals, StartsWith, EndsWith, Greater, Less, IsNull, IsNotNull }

/// <summary>
/// One column's filter in a run's results: a condition, or the values ticked (<paramref name="Values"/>, null among them
/// for NULL), which then count instead of the condition.
/// </summary>
public sealed record SqlColumnFilter(int Column, SqlFilterOp Op, string Text, IReadOnlyList<string?>? Values = null)
{
    /// <summary>The conditions offered for a kind of value, the usual one first.</summary>
    public static IReadOnlyList<SqlFilterOp> Offered(SqlValueKind kind) => kind switch
    {
        SqlValueKind.Number => [SqlFilterOp.Equals, SqlFilterOp.NotEquals, SqlFilterOp.Greater, SqlFilterOp.Less, SqlFilterOp.Contains, SqlFilterOp.IsNull, SqlFilterOp.IsNotNull],
        SqlValueKind.Date => [SqlFilterOp.Contains, SqlFilterOp.Greater, SqlFilterOp.Less, SqlFilterOp.Equals, SqlFilterOp.NotEquals, SqlFilterOp.IsNull, SqlFilterOp.IsNotNull],
        SqlValueKind.Bool => [SqlFilterOp.Equals, SqlFilterOp.NotEquals, SqlFilterOp.IsNull, SqlFilterOp.IsNotNull],
        _ => [SqlFilterOp.Contains, SqlFilterOp.NotContains, SqlFilterOp.Equals, SqlFilterOp.NotEquals, SqlFilterOp.StartsWith, SqlFilterOp.EndsWith, SqlFilterOp.IsNull, SqlFilterOp.IsNotNull],
    };

    public static string Name(SqlFilterOp op, SqlValueKind kind) => op switch
    {
        SqlFilterOp.Contains => "contains",
        SqlFilterOp.NotContains => "doesn't contain",
        SqlFilterOp.Equals => "is",
        SqlFilterOp.NotEquals => "is not",
        SqlFilterOp.StartsWith => "starts with",
        SqlFilterOp.EndsWith => "ends with",
        SqlFilterOp.Greater => kind == SqlValueKind.Date ? "after" : "more than",
        SqlFilterOp.Less => kind == SqlValueKind.Date ? "before" : "less than",
        SqlFilterOp.IsNull => "is NULL",
        _ => "is not NULL",
    };

    /// <summary>The condition needs something typed.</summary>
    public static bool TakesText(SqlFilterOp op) => op is not (SqlFilterOp.IsNull or SqlFilterOp.IsNotNull);

    /// <summary>It filters nothing: no value ticked and nothing typed.</summary>
    public bool Empty => Values is not { Count: > 0 } && TakesText(Op) && Text.Length == 0;

    /// <summary>What its chip says after the column's name: "contains noor", "is one of 3".</summary>
    public string Describe(SqlValueKind kind) => Values is { Count: > 0 } v
        ? v.Count > 1 ? $"is one of {v.Count}" : v[0] is { } one ? "is " + (one.Length == 0 ? "empty" : one) : "is NULL"
        : TakesText(Op) ? $"{Name(Op, kind)} {Text}" : Name(Op, kind);

    /// <summary>Whether a value passes. As in SQL, NULL passes only when it's asked for.</summary>
    public bool Matches(string? v)
    {
        if (Values is { Count: > 0 }) return Values.Contains(v);
        if (Op == SqlFilterOp.IsNull) return v is null;
        if (v is null) return false;
        return Op switch
        {
            SqlFilterOp.IsNotNull => true,
            SqlFilterOp.Contains => v.Contains(Text, StringComparison.OrdinalIgnoreCase),
            SqlFilterOp.NotContains => !v.Contains(Text, StringComparison.OrdinalIgnoreCase),
            SqlFilterOp.StartsWith => v.StartsWith(Text, StringComparison.OrdinalIgnoreCase),
            SqlFilterOp.EndsWith => v.EndsWith(Text, StringComparison.OrdinalIgnoreCase),
            SqlFilterOp.Equals => Compare(v, Text) == 0,
            SqlFilterOp.NotEquals => Compare(v, Text) != 0,
            SqlFilterOp.Greater => Compare(v, Text) > 0,
            _ => Compare(v, Text) < 0,
        };
    }

    /// <summary>Two numbers as numbers, else as text (the results' dates are ISO: their text sorts as they do).</summary>
    private static int Compare(string a, string b) =>
        decimal.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && decimal.TryParse(b.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
            ? x.CompareTo(y) : string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>The filter over a run's results: text looked for in every column, and one filter a column; a row passes them all.</summary>
public sealed class SqlRowFilter
{
    public string Search { get; set; } = "";

    /// <summary>By column.</summary>
    public SortedDictionary<int, SqlColumnFilter> Columns { get; } = [];

    public bool On => Search.Length > 0 || Columns.Count > 0;

    public bool Matches(string?[] row)
    {
        foreach (var (c, f) in Columns)
            if (!f.Matches(c < row.Length ? row[c] : null)) return false;
        return Search.Length == 0 || row.Any(v => v is not null && v.Contains(Search, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The same filter on its own (a run filters with it in the background while this one may change).</summary>
    public SqlRowFilter Copy()
    {
        var copy = new SqlRowFilter { Search = Search };
        foreach (var (c, f) in Columns) copy.Columns[c] = f;
        return copy;
    }

    /// <summary>A column's values with how many rows have each, the most first; only those containing <paramref name="part"/>, at most <paramref name="max"/>.</summary>
    public static IReadOnlyList<(string? Value, int Rows)> Values(IEnumerable<string?[]> rows, int column, string part, int max)
    {
        var (counts, nulls) = (new Dictionary<string, int>(StringComparer.Ordinal), 0);
        foreach (var row in rows)
        {
            if (column >= row.Length || row[column] is not { } v) { nulls++; continue; }
            if (part.Length > 0 && !v.Contains(part, StringComparison.OrdinalIgnoreCase)) continue;
            counts[v] = counts.GetValueOrDefault(v) + 1;
        }
        var list = counts.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => ((string?)p.Key, p.Value)).Take(max).ToList();
        if (nulls > 0 && (part.Length == 0 || "NULL".Contains(part, StringComparison.OrdinalIgnoreCase))) list.Insert(0, (null, nulls));
        return list;
    }
}
