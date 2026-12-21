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

    private static readonly HashSet<string> NotRows = new(StringComparer.OrdinalIgnoreCase)
    {
        "UNION", "INTERSECT", "EXCEPT", "MINUS", "GROUP", "HAVING", "DISTINCT", "INTO", "PIVOT", "UNPIVOT", "WINDOW", "CONNECT", "APPLY", "LATERAL",
    };
    private static readonly HashSet<string> AfterTables = new(StringComparer.OrdinalIgnoreCase)
    {
        "WHERE", "ORDER", "LIMIT", "OFFSET", "FETCH", "FOR", "OPTION", "QUALIFY",
    };
    private static readonly HashSet<string> JoinWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "NATURAL", "STRAIGHT_JOIN",
    };

    /// <summary>A table the statement reads (its schema "" when not named), and the name it's called by (its alias, else its own).</summary>
    public sealed record SqlRef(string Schema, string Table, string Name, bool Derived = false);

    /// <summary>
    /// What a select list item shows: every column of every table (<c>*</c>, Ref null), every column of one
    /// (<c>t.*</c>), one column (Column, called Shown in the result), or an expression (Column null).
    /// </summary>
    public sealed record SqlItem(bool Star, string? Ref, string? Column, string? Shown);

    /// <summary>
    /// The tables a plain SELECT reads (FROM, its JOINs and comma lists) and its select list; null with why when its
    /// rows aren't a table's rows: a GROUP BY, DISTINCT, a UNION, not a SELECT.
    /// </summary>
    public static (IReadOnlyList<SqlRef> Refs, IReadOnlyList<SqlItem> Items)? Read(string sql, SqlEngine e, out string why)
    {
        why = "Only a SELECT's rows can be edited here.";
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
            if (NotRows.Contains(x)) { why = $"A result with {x.ToUpperInvariant()} can't be edited here: its rows aren't a table's."; return null; }
            if (x.Equals("FROM", StringComparison.OrdinalIgnoreCase)) { if (from >= 0) return null; from = i; }
        }
        if (from < 0) { why = "A SELECT without FROM has no table to edit."; return null; }

        // The select list: items between SELECT and FROM, split at the top level's commas.
        var items = new List<SqlItem>();
        var part = new List<(Kind Kind, string Text)>();
        void Item()
        {
            if (part.Count == 0) return;
            bool Name(int n) => n < part.Count && part[n].Kind is Kind.Word or Kind.Quoted;
            bool Is(int n, string v) => n < part.Count && part[n].Text == v;
            if (part.Count == 1 && Is(0, "*")) items.Add(new SqlItem(true, null, null, null));
            else if (part.Count >= 3 && Is(part.Count - 1, "*") && Is(part.Count - 2, ".") && Name(part.Count - 3)) items.Add(new SqlItem(true, part[^3].Text, null, null));
            else
            {
                // name, or ref.name, or [schema.]ref.name, then [AS] alias.
                var n = 0;
                var names = new List<string>();
                if (Name(n)) { names.Add(part[n].Text); n++; while (Is(n, ".") && Name(n + 1)) { names.Add(part[n + 1].Text); n += 2; } }
                string? shown = null;
                if (n < part.Count && part[n].Text.Equals("AS", StringComparison.OrdinalIgnoreCase)) n++;
                if (n == part.Count - 1 && Name(n)) { shown = part[n].Text; n++; }
                if (names.Count > 0 && n == part.Count && !(part.Count > names.Count * 2 - 1 && part[names.Count * 2 - 1].Text == "("))
                    items.Add(new SqlItem(false, names.Count > 1 ? names[^2] : null, names[^1], shown ?? names[^1]));
                else
                    items.Add(new SqlItem(false, null, null, shown));
            }
            part.Clear();
        }
        depth = 0;
        for (var i = 1; i < from; i++)
        {
            var x = t[i].Text;
            if (x == "(") depth++;
            else if (x == ")") depth--;
            if (depth == 0 && x == ",") { Item(); continue; }
            if (i == 1 && t[i].Kind == Kind.Word && t[i].Text.Equals("ALL", StringComparison.OrdinalIgnoreCase)) continue;
            if (i == 1 && t[i].Kind == Kind.Word && t[i].Text.Equals("TOP", StringComparison.OrdinalIgnoreCase)) { i++; continue; }
            part.Add(t[i]);
        }
        Item();

        // FROM: table [AS] alias, then JOINs (their ON / USING skipped) and commas, up to WHERE / ORDER / LIMIT …
        var refs = new List<SqlRef>();
        var p = from + 1;
        while (p < t.Count)
        {
            if (t[p].Kind == Kind.Word && AfterTables.Contains(t[p].Text)) break;
            if (t[p].Text == "," || t[p].Kind == Kind.Word && JoinWords.Contains(t[p].Text)) { p++; continue; }
            if (t[p].Kind == Kind.Word && (t[p].Text.Equals("ON", StringComparison.OrdinalIgnoreCase) || t[p].Text.Equals("USING", StringComparison.OrdinalIgnoreCase)))
            {
                // The join's condition: up to the next JOIN, comma or the clause after the tables.
                depth = 0;
                p++;
                while (p < t.Count)
                {
                    var x = t[p].Text;
                    if (x == "(") depth++;
                    else if (x == ")") depth--;
                    else if (depth == 0 && (x == "," || t[p].Kind == Kind.Word && (JoinWords.Contains(x) || AfterTables.Contains(x)))) break;
                    p++;
                }
                continue;
            }
            if (t[p].Text == "(")
            {
                // A subquery: its rows aren't a table's; it keeps its alias so its columns are known to be no table's.
                depth = 0;
                do { if (t[p].Text == "(") depth++; else if (t[p].Text == ")") depth--; p++; } while (p < t.Count && depth > 0);
                if (p < t.Count && t[p].Text.Equals("AS", StringComparison.OrdinalIgnoreCase)) p++;
                var alias = p < t.Count && t[p].Kind is Kind.Word or Kind.Quoted && !IsClauseWord(t[p]) ? t[p++].Text : "";
                refs.Add(new SqlRef("", "", alias, Derived: true));
                continue;
            }
            if (t[p].Kind is not (Kind.Word or Kind.Quoted)) { p++; continue; }
            var parts = new List<string> { t[p].Text };
            p++;
            while (p + 1 < t.Count && t[p].Text == "." && t[p + 1].Kind is Kind.Word or Kind.Quoted) { parts.Add(t[p + 1].Text); p += 2; }
            if (p < t.Count && t[p].Text == "(") { why = "A result from a function can't be edited here."; return null; }
            if (p < t.Count && t[p].Text.Equals("AS", StringComparison.OrdinalIgnoreCase)) p++;
            var name = parts[^1];
            if (p < t.Count && t[p].Kind is Kind.Word or Kind.Quoted && !IsClauseWord(t[p])) name = t[p++].Text;
            // SQL Server's table hints: WITH (NOLOCK).
            if (p + 1 < t.Count && t[p].Text.Equals("WITH", StringComparison.OrdinalIgnoreCase) && t[p + 1].Text == "(")
                while (p < t.Count && t[p++].Text != ")") { }
            refs.Add(new SqlRef(parts.Count > 1 ? parts[^2] : "", parts[^1], name));
        }
        if (refs.Count == 0) { why = "A SELECT without a table has nothing to edit."; return null; }
        return (refs, items);
    }

    private static bool IsClauseWord((Kind Kind, string Text) x) =>
        x.Kind == Kind.Word && (AfterTables.Contains(x.Text) || JoinWords.Contains(x.Text) || NotRows.Contains(x.Text)
            || x.Text.Equals("ON", StringComparison.OrdinalIgnoreCase) || x.Text.Equals("USING", StringComparison.OrdinalIgnoreCase) || x.Text.Equals("WITH", StringComparison.OrdinalIgnoreCase));

    /// <summary>The one table a SELECT reads (it reads one, joins none), or null.</summary>
    public static (string Schema, string Table)? TableOf(string sql, SqlEngine e, out string why)
    {
        if (Read(sql, e, out why) is not var (refs, _)) return null;
        if (refs.Count != 1 || refs[0].Derived) { why = "That SELECT reads more than one table."; return null; }
        return (refs[0].Schema, refs[0].Table);
    }

    /// <summary>
    /// What a result can be edited as, or why not (null source): of the tables its statement reads (joins too), the
    /// one whose whole primary key the result shows, with the most columns in it (DataGrip's rule). Each result column
    /// is matched to its table by the select list (<c>t.*</c>, <c>t.col AS x</c>, <c>*</c>) in order, else by a name only
    /// one of the tables has; the other tables' columns stay read only.
    /// </summary>
    public static (SqlResultSource? Source, string? Why) SourceOf(string sql, SqlEngine e, IReadOnlyList<SqlColumn> columns, SqlSchemaInfo? schema)
    {
        if (Read(sql, e, out var why) is not var (refs, items)) return (null, why);
        if (schema is null) return (null, "The database's tables couldn't be read.");
        SqlTable? TableFor(SqlRef r) => r.Derived ? null : schema.Tables.Where(x => x.Name.Equals(r.Table, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => r.Schema.Length > 0 && x.Schema.Equals(r.Schema, StringComparison.OrdinalIgnoreCase))
            .ThenBy(x => x.Name.Equals(r.Table, StringComparison.Ordinal) ? 0 : 1).FirstOrDefault();
        var tables = refs.Select(TableFor).ToList();
        List<string> Own(int i) => tables[i] is { } tb ? tb.Detail?.Select(c => c.Name).ToList() ?? tb.Columns.ToList() : [];
        int RefIndex(string? name) => name is null ? -1 : refs.ToList().FindIndex(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        // Each result column's (table, column): from the select list in order when it lines up with the result.
        var expected = new List<(int Ref, string? Column)>();
        foreach (var it in items)
        {
            if (it.Star && it.Ref is null) { for (var i = 0; i < refs.Count; i++) foreach (var c in Own(i)) expected.Add((i, c)); }
            else if (it.Star) { var i = RefIndex(it.Ref); foreach (var c in i >= 0 ? Own(i) : []) expected.Add((i, c)); }
            else if (it.Column is null) expected.Add((-1, null));
            else
            {
                var holders = Enumerable.Range(0, refs.Count).Where(k => Own(k).Contains(it.Column, StringComparer.OrdinalIgnoreCase)).ToList();
                var i = it.Ref is not null ? RefIndex(it.Ref) : holders.Count == 1 ? holders[0] : -1;
                expected.Add(i >= 0 ? (i, Own(i).FirstOrDefault(c => c.Equals(it.Column, StringComparison.OrdinalIgnoreCase))) : (-1, null));
            }
        }
        var map = new (int Ref, string? Column)[columns.Count];
        if (expected.Count == columns.Count) for (var c = 0; c < columns.Count; c++) map[c] = expected[c];
        else
            for (var c = 0; c < columns.Count; c++)
            {
                var holders = Enumerable.Range(0, refs.Count).Where(k => Own(k).Contains(columns[c].Name, StringComparer.OrdinalIgnoreCase)).ToList();
                var once = columns.Count(x => x.Name.Equals(columns[c].Name, StringComparison.OrdinalIgnoreCase)) == 1;
                map[c] = holders.Count == 1 && once ? (holders[0], Own(holders[0]).First(x => x.Equals(columns[c].Name, StringComparison.OrdinalIgnoreCase))) : (-1, null);
            }

        // The table to edit: whole key shown, most columns in the result.
        string? closest = null;
        var best = -1;
        var bestCount = 0;
        for (var i = 0; i < refs.Count; i++)
        {
            if (tables[i] is not { View: false } tb) continue;
            var count = map.Count(m => m.Ref == i);
            if (count == 0) continue;
            if (tb.Key.Count == 0) { closest ??= $"{tb.Name} has no primary key: its rows can't be told apart."; continue; }
            var missing = tb.Key.FirstOrDefault(k => !map.Any(m => m.Ref == i && k.Equals(m.Column, StringComparison.OrdinalIgnoreCase)));
            if (missing is not null) { closest ??= $"Add {(refs.Count > 1 ? refs[i].Name + "." : "")}{missing} to the SELECT to edit its rows (it's {tb.Name}'s key)."; continue; }
            if (count > bestCount) (best, bestCount) = (i, count);
        }
        if (best < 0)
        {
            if (closest is not null) return (null, closest);
            if (refs.Count == 1 && tables[0] is null) return (null, refs[0].Derived ? "A result from a subquery can't be edited here." : $"{refs[0].Table} isn't one of the database's tables.");
            if (refs.Count == 1 && tables[0] is { View: true } v) return (null, $"{v.Name} is a view.");
            return (null, "None of its columns is a table's column.");
        }
        var table = tables[best]!;
        var shown = map.Select(m => m.Ref == best ? m.Column : null).ToList();
        var key = table.Key.Select(k => shown.FindIndex(x => x is not null && x.Equals(k, StringComparison.OrdinalIgnoreCase))).ToList();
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
