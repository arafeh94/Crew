namespace Crew.Core.Sql;

/// <summary>A piece of a script that runs on its own: its text, where it starts in the script, and that place's line (1 = the first).</summary>
public sealed record SqlStatement(string Text, int Start, int Line)
{
    public int End => Start + Text.Length;

    /// <summary>Its first line, spaces collapsed, cut to <paramref name="max"/>: how the Messages tab names it.</summary>
    public string Summary(int max = 80)
    {
        var first = string.Join(' ', Text.Split((char[])['\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));
        return first.Length <= max ? first : first[..(max - 1)] + "…";
    }
}

/// <summary>
/// Splits a .sql script into the statements that run one after another, as each engine's own client does: never inside
/// a quoted string or name, a comment, or PostgreSQL's $tag$ … $tag$ bodies; SQL Server runs batches between GO lines
/// (a procedure's body or DECLARE'd variables stay whole), MySQL takes DELIMITER lines; a trigger's BEGIN … END stays
/// whole. Also says which statement the cursor is in, and whether a script changes anything (Prod asks first).
/// </summary>
public static class SqlScript
{
    /// <summary>What runs, in order: statements (SQL Server: the batches between GO lines). Empty ones (only comments) are left out.</summary>
    public static IReadOnlyList<SqlStatement> Split(string script, SqlEngine engine) => Scan(script, engine, fine: engine != SqlEngine.SqlServer);

    /// <summary>
    /// The statement the cursor is in (at <paramref name="offset"/>, or the one just before it on blank lines and after
    /// its ";"); for SQL Server one statement of its batch when it can be told apart, else the batch. Null: an empty script.
    /// </summary>
    public static SqlStatement? At(string script, SqlEngine engine, int offset)
    {
        var all = Scan(script, engine, fine: true);
        if (all.Count == 0) return null;
        offset = Math.Clamp(offset, 0, script.Length);
        var inside = all.FirstOrDefault(s => offset >= s.Start && offset <= s.End);
        if (inside is not null) return inside;
        // Between two: the one ending on the cursor's line (just after its ";"), else the next one, else the last.
        var line = LineAt(script, offset);
        return all.LastOrDefault(s => s.End <= offset && LineAt(script, s.End) == line)
            ?? all.FirstOrDefault(s => s.Start >= offset)
            ?? all[^1];
    }

    /// <summary>The selection as its own script (each statement's line counted in the file, from <paramref name="start"/>).</summary>
    public static IReadOnlyList<SqlStatement> SplitPart(string script, SqlEngine engine, int start, int end)
    {
        start = Math.Clamp(start, 0, script.Length);
        end = Math.Clamp(end, start, script.Length);
        var line = LineAt(script, start) - 1;
        var col = start;
        return Split(script[start..end], engine).Select(s => s with { Start = s.Start + col, Line = s.Line + line }).ToList();
    }

    public static int LineAt(string text, int offset)
    {
        var line = 1;
        for (var i = 0; i < offset && i < text.Length; i++) if (text[i] == '\n') line++;
        return line;
    }

    // ---- The scanner --------------------------------------------------------------------------------------------

    private static IReadOnlyList<SqlStatement> Scan(string s, SqlEngine engine, bool fine)
    {
        var list = new List<SqlStatement>();
        var n = s.Length;
        var start = 0;
        var delimiter = ";";
        var depth = 0;
        var words = new List<string>(); // the statement's first words (what it is: CREATE TRIGGER …)
        var module = false; // T-SQL CREATE PROCEDURE …: the rest of its batch
        string? last = null; // the word before (BEGIN TRAN isn't a block)

        void Emit(int end)
        {
            var piece = s[start..end];
            var lead = piece.Length - piece.TrimStart().Length;
            var text = piece.Trim();
            if (HasCode(text, engine)) list.Add(new SqlStatement(text, start + lead, LineAt(s, start + lead)));
            depth = 0;
            words.Clear();
            module = false;
            last = null;
        }

        var i = 0;
        while (i < n)
        {
            // A line of its own: SQL Server's GO, MySQL's DELIMITER.
            if (i == 0 || s[i - 1] == '\n')
            {
                var eol = s.IndexOf('\n', i);
                var lineEnd = eol < 0 ? n : eol;
                var line = s[i..lineEnd].Trim();
                if (engine == SqlEngine.SqlServer && IsGo(line))
                {
                    Emit(i);
                    i = start = eol < 0 ? n : eol + 1;
                    continue;
                }
                if (engine == SqlEngine.MySql && line.StartsWith("DELIMITER ", StringComparison.OrdinalIgnoreCase) && line.Length > 10)
                {
                    Emit(i);
                    delimiter = line[10..].Trim();
                    i = start = eol < 0 ? n : eol + 1;
                    continue;
                }
            }
            var c = s[i];
            var next = i + 1 < n ? s[i + 1] : '\0';
            if (c == '-' && next == '-') { i = LineEnd(s, i); continue; }
            if (c == '#' && engine == SqlEngine.MySql) { i = LineEnd(s, i); continue; }
            if (c == '/' && next == '*') { i = BlockEnd(s, i, nested: engine == SqlEngine.PostgreSql); continue; }
            if (c == '\'')
            {
                var backslash = engine == SqlEngine.MySql || (engine == SqlEngine.PostgreSql && i > 0 && (s[i - 1] is 'E' or 'e') && (i < 2 || !IsWord(s[i - 2])));
                i = QuoteEnd(s, i, '\'', backslash);
                continue;
            }
            if (c == '"') { i = QuoteEnd(s, i, '"', engine == SqlEngine.MySql); continue; }
            if (c == '`' && engine is SqlEngine.MySql or SqlEngine.Sqlite) { i = QuoteEnd(s, i, '`', false); continue; }
            if (c == '[' && engine is SqlEngine.SqlServer or SqlEngine.Sqlite) { i = QuoteEnd(s, i, ']', false); continue; }
            if (c == '$' && engine == SqlEngine.PostgreSql && (i == 0 || !IsWord(s[i - 1])) && DollarTag(s, i) is { } tag)
            {
                var close = s.IndexOf(tag, i + tag.Length, StringComparison.Ordinal);
                i = close < 0 ? n : close + tag.Length;
                continue;
            }
            if (IsWordStart(c) && (i == 0 || !IsWord(s[i - 1])))
            {
                var w = i;
                while (w < n && IsWord(s[w])) w++;
                var word = s[i..w].ToUpperInvariant();
                if (words.Count < 4) words.Add(word);
                if (words.Count is >= 2 and <= 4 && engine == SqlEngine.SqlServer && fine && !module && IsModule(words)) module = true;
                if (Blocks(engine, fine, words))
                {
                    if (word == "CASE") depth++;
                    else if (word == "END") depth = Math.Max(0, depth - 1);
                    else if (word == "BEGIN" && !NotABlock(s, w, engine)) depth++;
                    else if (word == "ATOMIC" && last == "BEGIN" && engine == SqlEngine.PostgreSql) depth++;
                }
                last = word;
                i = w;
                continue;
            }
            var splits = engine != SqlEngine.SqlServer || fine;
            if (splits && depth == 0 && !module && string.CompareOrdinal(s, i, delimiter, 0, delimiter.Length) == 0)
            {
                Emit(i);
                i += delimiter.Length;
                start = i;
                continue;
            }
            i++;
        }
        Emit(n);
        return list;
    }

    private static bool IsGo(string line)
    {
        if (line.Length < 2 || !line.StartsWith("GO", StringComparison.OrdinalIgnoreCase)) return false;
        var rest = line[2..];
        var dash = rest.IndexOf("--", StringComparison.Ordinal);
        if (dash >= 0) rest = rest[..dash];
        rest = rest.Trim();
        return rest.Length == 0 || rest.All(char.IsDigit) && rest.Length > 0 && char.IsWhiteSpace(line[2]);
    }

    /// <summary>Whether BEGIN … END and CASE … END are counted in this statement, so a ";" inside them doesn't end it.</summary>
    private static bool Blocks(SqlEngine engine, bool fine, List<string> words) => engine switch
    {
        SqlEngine.SqlServer => fine,
        // CREATE [TEMP] TRIGGER … BEGIN …; …; END
        SqlEngine.Sqlite => words.Count >= 2 && words[0] == "CREATE" && (words[1] == "TRIGGER" || words.Count >= 3 && words[1] is "TEMP" or "TEMPORARY" && words[2] == "TRIGGER"),
        // CREATE [OR REPLACE] FUNCTION … BEGIN ATOMIC …; END (only ATOMIC opens one: plain BEGIN is a transaction)
        SqlEngine.PostgreSql => words.Count >= 2 && words[0] == "CREATE" && (words[1] is "FUNCTION" or "PROCEDURE" || words.Count >= 4 && words[1] == "OR" && words[3] is "FUNCTION" or "PROCEDURE"),
        _ => false,
    };

    /// <summary>A T-SQL CREATE/ALTER PROCEDURE, FUNCTION, TRIGGER or VIEW: its body is the rest of the batch.</summary>
    private static bool IsModule(List<string> w)
    {
        static bool Kind(string k) => k is "PROC" or "PROCEDURE" or "FUNCTION" or "TRIGGER" or "VIEW";
        if (w[0] is not ("CREATE" or "ALTER")) return false;
        return Kind(w[1]) || w.Count >= 3 && w[1] == "OR" && w[2] == "ALTER" && w.Count >= 4 && Kind(w[3]);
    }

    /// <summary>BEGIN that isn't a block: BEGIN TRAN[SACTION], DISTRIBUTED, DIALOG, CONVERSATION, a bare BEGIN; (SQLite's transaction), PostgreSQL's BEGIN.</summary>
    private static bool NotABlock(string s, int after, SqlEngine engine)
    {
        if (engine == SqlEngine.PostgreSql) return true; // only BEGIN ATOMIC counts there
        var i = after;
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        if (i >= s.Length || s[i] == ';') return engine == SqlEngine.SqlServer ? false : true;
        var w = i;
        while (w < s.Length && IsWord(s[w])) w++;
        var next = s[i..w].ToUpperInvariant();
        return next is "TRAN" or "TRANSACTION" or "DISTRIBUTED" or "DIALOG" or "CONVERSATION" or "DEFERRED" or "IMMEDIATE" or "EXCLUSIVE";
    }

    private static string? DollarTag(string s, int i)
    {
        var j = i + 1;
        if (j < s.Length && s[j] == '$') return "$$";
        if (j >= s.Length || !(char.IsLetter(s[j]) || s[j] == '_')) return null;
        while (j < s.Length && (char.IsLetterOrDigit(s[j]) || s[j] == '_')) j++;
        return j < s.Length && s[j] == '$' ? s[i..(j + 1)] : null;
    }

    private static int LineEnd(string s, int i)
    {
        var eol = s.IndexOf('\n', i);
        return eol < 0 ? s.Length : eol; // the newline itself is read next (a GO or DELIMITER line can follow)
    }

    private static int BlockEnd(string s, int i, bool nested)
    {
        var depth = 0;
        for (var j = i; j < s.Length - 1; j++)
        {
            if (s[j] == '/' && s[j + 1] == '*') { depth++; j++; if (!nested && depth > 1) depth = 1; continue; }
            if (s[j] == '*' && s[j + 1] == '/') { depth--; j++; if (depth == 0) return j + 1; }
        }
        return s.Length;
    }

    private static int QuoteEnd(string s, int i, char close, bool backslash)
    {
        for (var j = i + 1; j < s.Length; j++)
        {
            if (backslash && s[j] == '\\') { j++; continue; }
            if (s[j] != close) continue;
            if (j + 1 < s.Length && s[j + 1] == close && close != ']') { j++; continue; } // '' doubled
            if (close == ']' && j + 1 < s.Length && s[j + 1] == ']') { j++; continue; }
            return j + 1;
        }
        return s.Length;
    }

    private static bool IsWordStart(char c) => char.IsLetter(c) || c == '_';
    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '@' or '#';

    /// <summary>Whether the piece has anything but comments and blanks.</summary>
    private static bool HasCode(string text, SqlEngine engine) => Words(text, engine).Any() || text.Any(c => !char.IsWhiteSpace(c)) && Strip(text, engine).Trim().Length > 0;

    /// <summary>A SQL Server batch's statements (others: the statement itself), as the statement at the cursor tells them apart.</summary>
    internal static IEnumerable<string> Pieces(string statement, SqlEngine engine) => Scan(statement, engine, fine: true).Select(x => x.Text);

    /// <summary>The text without comments (strings kept).</summary>
    internal static string Strip(string s, SqlEngine engine)
    {
        var sb = new System.Text.StringBuilder();
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            var next = i + 1 < s.Length ? s[i + 1] : '\0';
            if (c == '-' && next == '-') { i = LineEnd(s, i); continue; }
            if (c == '#' && engine == SqlEngine.MySql) { i = LineEnd(s, i); continue; }
            if (c == '/' && next == '*') { i = BlockEnd(s, i, engine == SqlEngine.PostgreSql); continue; }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    /// <summary>The statement's words in order, upper-cased, outside strings, quoted names and comments.</summary>
    public static IEnumerable<string> Words(string s, SqlEngine engine)
    {
        var i = 0;
        var n = s.Length;
        while (i < n)
        {
            var c = s[i];
            var next = i + 1 < n ? s[i + 1] : '\0';
            if (c == '-' && next == '-') { i = LineEnd(s, i); continue; }
            if (c == '#' && engine == SqlEngine.MySql) { i = LineEnd(s, i); continue; }
            if (c == '/' && next == '*') { i = BlockEnd(s, i, engine == SqlEngine.PostgreSql); continue; }
            if (c == '\'') { i = QuoteEnd(s, i, '\'', engine == SqlEngine.MySql); continue; }
            if (c == '"') { i = QuoteEnd(s, i, '"', engine == SqlEngine.MySql); continue; }
            if (c == '`' && engine is SqlEngine.MySql or SqlEngine.Sqlite) { i = QuoteEnd(s, i, '`', false); continue; }
            if (c == '[' && engine is SqlEngine.SqlServer or SqlEngine.Sqlite) { i = QuoteEnd(s, i, ']', false); continue; }
            if (c == '$' && engine == SqlEngine.PostgreSql && (i == 0 || !IsWord(s[i - 1])) && DollarTag(s, i) is { } tag)
            {
                var close = s.IndexOf(tag, i + tag.Length, StringComparison.Ordinal);
                i = close < 0 ? n : close + tag.Length;
                continue;
            }
            if (IsWordStart(c) && (i == 0 || !IsWord(s[i - 1])))
            {
                var w = i;
                while (w < n && IsWord(s[w])) w++;
                yield return s[i..w].ToUpperInvariant();
                i = w;
                continue;
            }
            i++;
        }
    }

    private static readonly HashSet<string> Reads = ["SELECT", "WITH", "SHOW", "EXPLAIN", "DESCRIBE", "DESC", "VALUES", "TABLE", "USE", "SET", "DECLARE", "PRINT", "PRAGMA", "BEGIN", "COMMIT", "ROLLBACK", "START", "END", "HELP", "ANALYZE"];
    private static readonly HashSet<string> Changes = ["INSERT", "UPDATE", "DELETE", "MERGE", "UPSERT", "TRUNCATE", "DROP", "CREATE", "ALTER", "GRANT", "REVOKE", "EXEC", "EXECUTE", "CALL", "COPY", "RENAME", "REINDEX", "VACUUM", "CLUSTER", "LOCK", "LOAD", "IMPORT", "ATTACH", "DETACH", "BACKUP", "RESTORE", "DBCC", "KILL", "SHUTDOWN"];

    /// <summary>
    /// Whether the statement can change something: anything that isn't a plain read (SELECT, WITH, SHOW, EXPLAIN …)
    /// or that names a change anywhere (a data-changing CTE, SELECT … INTO, EXPLAIN ANALYZE DELETE). When in doubt, yes.
    /// </summary>
    public static bool Writes(string statement, SqlEngine engine)
    {
        var words = Words(statement, engine).ToList();
        if (words.Count == 0) return false;
        var first = words[0];
        if (!Reads.Contains(first)) return true;
        if (first is "SHOW" or "DESCRIBE" or "DESC" or "HELP") return false; // SHOW CREATE TABLE only reads
        if (first == "EXPLAIN" && !words.Contains("ANALYZE")) return false;
        if (first == "PRAGMA") return statement.Contains('=');
        if (first == "SET") return words.Count > 1 && words[1] is "GLOBAL" or "PERSIST" or "PASSWORD" or "ROLE";
        if (first == "ANALYZE") return true;
        for (var i = 1; i < words.Count; i++)
        {
            if (Changes.Contains(words[i])) return true;
            if (words[i] == "INTO" && first is "SELECT" or "WITH") return true; // SELECT … INTO a new table (or a file)
            if (words[i] == "REPLACE" && i == 1) return true;
        }
        return false;
    }

    /// <summary>Whether any statement of the script (each of a SQL Server batch's) can change something.</summary>
    public static bool AnyWrites(IEnumerable<SqlStatement> statements, SqlEngine engine) =>
        statements.Any(s => engine == SqlEngine.SqlServer ? Scan(s.Text, engine, fine: true).Any(x => Writes(x.Text, engine)) : Writes(s.Text, engine));
}
