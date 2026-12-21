namespace Crew.Core.Sql;

/// <summary>
/// Where a result's rows come from, so they can be edited where they're shown: the one table a plain SELECT reads, and
/// for each result column the table's column it shows (null: an expression, an alias of one, a column the table hasn't).
/// <paramref name="Key"/>: the result columns holding the table's primary key, every one of them.
/// </summary>
public sealed record SqlResultSource(string Schema, string Table, IReadOnlyList<string?> Columns, IReadOnlyList<int> Key);

/// <summary>
/// Editing a run's result in place: which results can be (<see cref="SourceOf"/>: a SELECT from one table whose rows
/// show its whole primary key), and a changed cell or a deleted row as the edit <see cref="SqlBrowse.ApplyAsync"/> runs
/// (by the row's key, one row each, all in one transaction).
/// </summary>
public static class SqlResultEdit
{
    private enum Kind { Word, Quoted, Punct, Other }

    /// <summary>The statement's tokens outside strings and comments: words, quoted names (without their quotes), ( ) , . ;</summary>
    private static List<(Kind Kind, string Text)> Tokens(string s, SqlEngine e)
    {
        var list = new List<(Kind, string)>();
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            var next = i + 1 < s.Length ? s[i + 1] : '\0';
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '-' && next == '-' || c == '#' && e == SqlEngine.MySql)
            {
                var nl = s.IndexOf('\n', i);
                i = nl < 0 ? s.Length : nl + 1;
                continue;
            }
            if (c == '/' && next == '*')
            {
                var end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? s.Length : end + 2;
                continue;
            }
            if (c == '\'' || c == '"' && e == SqlEngine.MySql)
            {
                var j = i + 1;
                while (j < s.Length && !(s[j] == c && (j + 1 >= s.Length || s[j + 1] != c))) j += s[j] == c || s[j] == '\\' && e == SqlEngine.MySql ? 2 : 1;
                list.Add((Kind.Other, "'"));
                i = Math.Min(s.Length, j + 1);
                continue;
            }
            if (c == '"' || c == '`' || c == '[' && e == SqlEngine.SqlServer)
            {
                var close = c == '[' ? ']' : c;
                var j = i + 1;
                var name = new System.Text.StringBuilder();
                while (j < s.Length)
                {
                    if (s[j] == close)
                    {
                        if (j + 1 < s.Length && s[j + 1] == close) { name.Append(close); j += 2; continue; }
                        break;
                    }
                    name.Append(s[j++]);
                }
                list.Add((Kind.Quoted, name.ToString()));
                i = Math.Min(s.Length, j + 1);
                continue;
            }
            if (char.IsLetter(c) || c == '_')
            {
                var j = i + 1;
                while (j < s.Length && (char.IsLetterOrDigit(s[j]) || s[j] is '_' or '$')) j++;
                list.Add((Kind.Word, s[i..j]));
                i = j;
                continue;
            }
            list.Add((c is '(' or ')' or ',' or '.' or ';' ? Kind.Punct : Kind.Other, c.ToString()));
            i++;
        }
        return list;
    }

    private static readonly HashSet<string> NotOneTable = new(StringComparer.OrdinalIgnoreCase)
    {
        "JOIN", "UNION", "INTERSECT", "EXCEPT", "MINUS", "GROUP", "HAVING", "DISTINCT", "INTO", "PIVOT", "UNPIVOT", "WINDOW", "CONNECT", "APPLY", "LATERAL",
    };
    private static readonly HashSet<string> AfterTable = new(StringComparer.OrdinalIgnoreCase)
    {
        "WHERE", "ORDER", "LIMIT", "OFFSET", "FETCH", "FOR", "OPTION", "QUALIFY",
    };

    /// <summary>
    /// The one table a plain SELECT reads (schema "" when it doesn't name one), or why its rows can't be edited:
    /// a join, a group, DISTINCT, a union, a subquery or a function in FROM, more than one table.
    /// </summary>
    public static (string Schema, string Table)? TableOf(string sql, SqlEngine e, out string why)
    {
        why = "Only a SELECT from one table can be edited here.";
        var t = Tokens(sql, e);
        while (t.Count > 0 && t[^1].Text == ";") t.RemoveAt(t.Count - 1);
        if (t.Count == 0 || !t[0].Text.Equals("SELECT", StringComparison.OrdinalIgnoreCase)) return null;
        var depth = 0;
        var from = -1;
        for (var i = 0; i < t.Count; i++)
        {
            var (k, x) = t[i];
            if (x == "(") { depth++; continue; }
            if (x == ")") { depth--; continue; }
            if (depth != 0 || k != Kind.Word) continue;
            if (NotOneTable.Contains(x)) { why = $"A result with {x.ToUpperInvariant()} can't be edited here."; return null; }
            if (x.Equals("FROM", StringComparison.OrdinalIgnoreCase)) { if (from >= 0) return null; from = i; }
        }
        if (from < 0) return null;
        // FROM name [. name] [AS] [alias], then nothing but WHERE / ORDER / LIMIT … (or the end).
        var p = from + 1;
        if (p >= t.Count || t[p].Kind is not (Kind.Word or Kind.Quoted)) { why = "A result from a subquery can't be edited here."; return null; }
        var parts = new List<string> { t[p].Text };
        p++;
        while (p + 1 < t.Count && t[p].Text == "." && t[p + 1].Kind is Kind.Word or Kind.Quoted) { parts.Add(t[p + 1].Text); p += 2; }
        if (p < t.Count && t[p].Text == "(") { why = "A result from a function can't be edited here."; return null; }
        if (p < t.Count && t[p].Text.Equals("AS", StringComparison.OrdinalIgnoreCase)) p++;
        if (p < t.Count && t[p].Kind is Kind.Word or Kind.Quoted && !AfterTable.Contains(t[p].Text) && !t[p].Text.Equals("WITH", StringComparison.OrdinalIgnoreCase)) p++;
        // SQL Server's table hints: WITH (NOLOCK).
        if (p + 1 < t.Count && t[p].Text.Equals("WITH", StringComparison.OrdinalIgnoreCase) && t[p + 1].Text == "(")
            while (p < t.Count && t[p].Text != ")") p++;
        if (p < t.Count && t[p].Text == ")") p++;
        if (p < t.Count && t[p].Text == ",") { why = "A result from several tables can't be edited here."; return null; }
        if (p < t.Count && !(t[p].Kind == Kind.Word && AfterTable.Contains(t[p].Text))) return null;
        // The table's schema; a database.schema.table (SQL Server) keeps its last two names.
        return (parts.Count > 1 ? parts[^2] : "", parts[^1]);
    }

    /// <summary>
    /// What a result can be edited as, or why not (null source): its statement reads one table that the database's
    /// tables have, and its columns show every column of that table's primary key.
    /// </summary>
    public static (SqlResultSource? Source, string? Why) SourceOf(string sql, SqlEngine e, IReadOnlyList<SqlColumn> columns, SqlSchemaInfo? schema)
    {
        if (TableOf(sql, e, out var why) is not var (s, name)) return (null, why);
        if (schema is null) return (null, "The database's tables couldn't be read.");
        var table = schema.Tables.Where(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => s.Length > 0 && x.Schema.Equals(s, StringComparison.OrdinalIgnoreCase))
            .ThenBy(x => x.Name.Equals(name, StringComparison.Ordinal) ? 0 : 1).FirstOrDefault();
        if (table is null) return (null, $"{name} isn't one of the database's tables.");
        if (table.View) return (null, $"{table.Name} is a view.");
        var own = table.Detail?.Select(c => c.Name).ToList() ?? table.Columns.ToList();
        // A result column shows a table column when it has its name and is the only one with that name.
        var shown = columns.Select(c => columns.Count(x => x.Name.Equals(c.Name, StringComparison.OrdinalIgnoreCase)) == 1
            ? own.FirstOrDefault(o => o.Equals(c.Name, StringComparison.OrdinalIgnoreCase)) : null).ToList();
        if (table.Key.Count == 0) return (null, $"{table.Name} has no primary key: its rows can't be told apart.");
        var key = new List<int>();
        foreach (var k in table.Key)
        {
            var at = shown.FindIndex(x => x is not null && x.Equals(k, StringComparison.OrdinalIgnoreCase));
            if (at < 0) return (null, $"Add {k} to the SELECT to edit its rows (it's {table.Name}'s key).");
            key.Add(at);
        }
        return (new SqlResultSource(table.Schema, table.Name, shown, key), null);
    }

    private static Dictionary<string, string?> KeyOf(SqlResultSource s, string?[] row) =>
        s.Key.ToDictionary(i => s.Columns[i]!, i => i < row.Length ? row[i] : null, StringComparer.Ordinal);

    /// <summary>A row's changed cells (result column index → new value) as an update by its key.</summary>
    public static SqlEdit Update(SqlResultSource s, string?[] row, IReadOnlyDictionary<int, string?> changes) =>
        new(SqlEdit.Update, KeyOf(s, row), changes.Where(c => s.Columns[c.Key] is not null).ToDictionary(c => s.Columns[c.Key]!, c => c.Value, StringComparer.Ordinal));

    /// <summary>A row deleted by its key.</summary>
    public static SqlEdit Delete(SqlResultSource s, string?[] row) => new(SqlEdit.Delete, KeyOf(s, row), new Dictionary<string, string?>());
}
