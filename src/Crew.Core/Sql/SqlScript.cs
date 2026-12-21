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
public static partial class SqlScript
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
        // Between two: the one ending on the cursor's line (just after its ";"), else the next one, else the last.
        var line = LineAt(script, offset);
        var at = all.FirstOrDefault(s => offset >= s.Start && offset <= s.End)
            ?? all.LastOrDefault(s => s.End <= offset && LineAt(script, s.End) == line)
            ?? all.FirstOrDefault(s => s.Start >= offset)
            ?? all[^1];
        return engine == SqlEngine.SqlServer ? WithItsVariables(script, at) : at;
    }

    /// <summary>
    /// A T-SQL statement that uses a variable DECLAREd earlier in its batch ("DECLARE @id int = 5; SELECT … WHERE id =
    /// @id"): its batch from the start through it, so the variable is there (alone, the server says "Must declare the
    /// scalar variable"). What comes after it in the batch doesn't run.
    /// </summary>
    private static SqlStatement WithItsVariables(string script, SqlStatement statement)
    {
        var used = Variables(statement.Text).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (used.Count == 0) return statement;
        var batch = Scan(script, SqlEngine.SqlServer, fine: false).FirstOrDefault(b => statement.Start >= b.Start && statement.Start < b.End);
        if (batch is null || batch.Start == statement.Start) return statement;
        var before = Scan(script[batch.Start..statement.Start], SqlEngine.SqlServer, fine: true);
        var declared = before.Where(s => Words(s.Text, SqlEngine.SqlServer).FirstOrDefault() == "DECLARE").SelectMany(s => Variables(s.Text));
        if (!declared.Any(used.Contains)) return statement;
        return new SqlStatement(script[batch.Start..statement.End], batch.Start, batch.Line);
    }

    /// <summary>The @variables a T-SQL text names (not @@functions), outside strings and comments.</summary>
    private static IEnumerable<string> Variables(string s)
    {
        var i = 0;
        while (i < s.Length)
        {
            var skip = SkipAt(s, i, SqlEngine.SqlServer);
            if (skip >= 0) { i = skip; continue; }
            if (s[i] == '@' && (i == 0 || !IsWord(s[i - 1])) && i + 1 < s.Length && s[i + 1] != '@' && IsWord(s[i + 1]))
            {
                var w = i + 1;
                while (w < s.Length && IsWord(s[w])) w++;
                yield return s[i..w];
                i = w;
                continue;
            }
            if (IsWord(s[i])) { while (i < s.Length && IsWord(s[i])) i++; continue; }
            i++;
        }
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
        var resumed = 0; // where the text goes on after a comment or a mark ("/*!50000DROP" starts a word)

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
                if (engine == SqlEngine.MySql && line.Length > 10 && line.StartsWith("DELIMITER", StringComparison.OrdinalIgnoreCase) && char.IsWhiteSpace(line[9]))
                {
                    Emit(i);
                    // Its first word, as the mysql client takes it ("DELIMITER $$ -- note" is "$$").
                    delimiter = line[10..].Trim().Split((char[])[' ', '\t'], 2)[0];
                    i = start = eol < 0 ? n : eol + 1;
                    continue;
                }
            }
            var skip = SkipAt(s, i, engine);
            if (skip >= 0) { i = resumed = skip; continue; }
            var c = s[i];
            if (IsWordStart(c) && (i == resumed || !IsWord(s[i - 1])))
            {
                var w = i;
                // MySQL: a DELIMITER glued to a word ends it ("END$$").
                while (w < n && IsWord(s[w]) && !(delimiter != ";" && string.CompareOrdinal(s, w, delimiter, 0, delimiter.Length) == 0)) w++;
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
    internal static IEnumerable<string> Pieces(string statement, SqlEngine engine) => PiecesOf(statement, engine).Select(x => x.Text);

    /// <summary>The <see cref="Pieces"/> with where each starts in the statement.</summary>
    internal static IReadOnlyList<SqlStatement> PiecesOf(string statement, SqlEngine engine) => Scan(statement, engine, fine: true);

    /// <summary>The text without comments (strings kept).</summary>
    internal static string Strip(string s, SqlEngine engine)
    {
        var sb = new System.Text.StringBuilder();
        var i = 0;
        while (i < s.Length)
        {
            var skip = SkipAt(s, i, engine);
            if (skip >= 0 && IsComment(s, i, engine)) { i = skip; continue; }
            if (skip >= 0) { sb.Append(s, i, skip - i); i = skip; continue; }
            sb.Append(s[i]);
            i++;
        }
        return sb.ToString();
    }

    /// <summary>
    /// Where a comment, string, quoted name or PostgreSQL $tag$ body that starts at <paramref name="i"/> ends (the index
    /// after it), or -1 when none starts there. One rule for the splitter and the word scan: MySQL's "--" is a comment
    /// only before a space; T-SQL and PostgreSQL nest /* */; MySQL strings and PostgreSQL's E'…' take \ escapes. MySQL's
    /// executable comment (<see cref="ExecutableMark"/>) skips only its marks: the SQL inside runs, so it's read.
    /// </summary>
    private static int SkipAt(string s, int i, SqlEngine engine)
    {
        var c = s[i];
        var next = i + 1 < s.Length ? s[i + 1] : '\0';
        if (engine == SqlEngine.MySql && ExecutableMark(s, i) is var mark and >= 0) return mark;
        if (IsComment(s, i, engine)) return c == '/' ? BlockEnd(s, i, nested: engine is SqlEngine.PostgreSql or SqlEngine.SqlServer) : LineEnd(s, i);
        if (c == '\'')
        {
            var backslash = engine == SqlEngine.MySql || (engine == SqlEngine.PostgreSql && i > 0 && (s[i - 1] is 'E' or 'e') && (i < 2 || !IsWord(s[i - 2])));
            return QuoteEnd(s, i, '\'', backslash);
        }
        if (c == '"') return QuoteEnd(s, i, '"', engine == SqlEngine.MySql);
        if (c == '`' && engine is SqlEngine.MySql or SqlEngine.Sqlite) return QuoteEnd(s, i, '`', false);
        if (c == '[' && engine is SqlEngine.SqlServer or SqlEngine.Sqlite) return QuoteEnd(s, i, ']', false);
        if (c == '$' && next != '\0' && engine == SqlEngine.PostgreSql && (i == 0 || !IsWord(s[i - 1])) && DollarTag(s, i) is { } tag)
        {
            var close = s.IndexOf(tag, i + tag.Length, StringComparison.Ordinal);
            return close < 0 ? s.Length : close + tag.Length;
        }
        return -1;
    }

    /// <summary>
    /// MySQL's executable comment, which the server runs: "/*!" (MariaDB's "/*M!") with an optional 5–6 digit version
    /// ("/*!50000 DROP TABLE t */"), or the "*/" that closes one. Where the mark ends (the SQL inside starts or goes on),
    /// or -1. An optimizer hint ("/*+ … */") and any other comment stay comments.
    /// </summary>
    private static int ExecutableMark(string s, int i)
    {
        if (i + 1 >= s.Length) return -1;
        if (s[i] == '*' && s[i + 1] == '/') return i + 2; // outside a comment, a "*/" can only close an executable one
        if (s[i] != '/' || s[i + 1] != '*' || i + 2 >= s.Length) return -1;
        var j = i + 2;
        if (s[j] == 'M' && j + 1 < s.Length && s[j + 1] == '!') j++;
        if (s[j] != '!') return -1;
        j++;
        var digits = j;
        while (digits < s.Length && digits - j < 6 && char.IsDigit(s[digits])) digits++;
        return digits - j >= 5 ? digits : j;
    }

    private static bool IsComment(string s, int i, SqlEngine engine)
    {
        var c = s[i];
        var next = i + 1 < s.Length ? s[i + 1] : '\0';
        if (engine == SqlEngine.MySql && ExecutableMark(s, i) >= 0) return true; // its marks: the SQL inside isn't one
        if (c == '-' && next == '-')
            // MySQL: "--" starts a comment only before a space or a control character ("1--1" is 1 - -1).
            return engine != SqlEngine.MySql || i + 2 >= s.Length || char.IsWhiteSpace(s[i + 2]) || char.IsControl(s[i + 2]);
        return c == '#' && engine == SqlEngine.MySql || c == '/' && next == '*';
    }

    /// <summary>
    /// The statement's words in order, upper-cased, outside strings, quoted names and comments. With
    /// <paramref name="variables"/>, its variables too, as written (@X, @@AUTOCOMMIT); else they're left out.
    /// </summary>
    public static IEnumerable<string> Words(string s, SqlEngine engine, bool variables = false) => Spans(s, engine, variables).Select(w => w.Word);

    /// <summary>The <see cref="Words"/> with where each is in the text (its start, and the index after it).</summary>
    internal static IEnumerable<(string Word, int Start, int End)> Spans(string s, SqlEngine engine, bool variables = false)
    {
        var i = 0;
        var n = s.Length;
        var resumed = 0; // where the text goes on after a comment or a mark ("/*!50000DROP" starts a word)
        while (i < n)
        {
            var skip = SkipAt(s, i, engine);
            if (skip >= 0) { i = resumed = skip; continue; }
            var c = s[i];
            if ((IsWordStart(c) || variables && c == '@') && (i == resumed || !IsWord(s[i - 1])))
            {
                var w = i;
                while (w < n && IsWord(s[w])) w++;
                yield return (s[i..w].ToUpperInvariant(), i, w);
                i = w;
                continue;
            }
            i++;
        }
    }

    private static readonly HashSet<string> Reads = ["SELECT", "WITH", "SHOW", "EXPLAIN", "DESCRIBE", "DESC", "VALUES", "TABLE", "USE", "SET", "DECLARE", "PRINT", "PRAGMA", "BEGIN", "COMMIT", "ROLLBACK", "START", "END", "HELP", "ANALYZE"];
    private static readonly HashSet<string> Changes = ["INSERT", "UPDATE", "DELETE", "MERGE", "UPSERT", "TRUNCATE", "DROP", "CREATE", "ALTER", "GRANT", "REVOKE", "EXEC", "EXECUTE", "CALL", "COPY", "RENAME", "REINDEX", "VACUUM", "CLUSTER", "LOCK", "LOAD", "IMPORT", "ATTACH", "DETACH", "BACKUP", "RESTORE", "DBCC", "KILL", "SHUTDOWN",
        // Functions that change something from inside a SELECT (PostgreSQL's sequences, sessions, large objects, settings).
        "NEXTVAL", "SETVAL", "PG_TERMINATE_BACKEND", "PG_CANCEL_BACKEND", "DBLINK_EXEC", "LO_UNLINK", "LO_IMPORT", "LO_EXPORT", "LO_CREAT", "LO_CREATE", "LO_PUT", "LO_FROM_BYTEA",
        "PG_RELOAD_CONF", "PG_ROTATE_LOGFILE", "PG_SWITCH_WAL", "PG_CREATE_RESTORE_POINT", "PG_PROMOTE", "SET_CONFIG"];
    /// <summary>SQLite pragmas that take an argument and only read (any other with "=" or "(" sets something).</summary>
    private static readonly HashSet<string> ReadPragmas = ["TABLE_INFO", "TABLE_XINFO", "TABLE_LIST", "INDEX_INFO", "INDEX_XINFO", "INDEX_LIST", "FOREIGN_KEY_LIST", "FOREIGN_KEY_CHECK", "INTEGRITY_CHECK", "QUICK_CHECK"];
    /// <summary>A statement that only reads begins with one of these (what running it again can't change).</summary>
    private static readonly HashSet<string> Queries = ["SELECT", "WITH", "SHOW", "VALUES", "TABLE", "PRAGMA", "EXPLAIN", "DESCRIBE", "DESC"];

    /// <summary>
    /// Whether the statement can change something: anything that isn't a plain read (SELECT, WITH, SHOW, EXPLAIN …)
    /// or that names a change anywhere (a data-changing CTE, SELECT … INTO, EXPLAIN ANALYZE DELETE, nextval()). A SQL
    /// Server batch: any of its statements. When in doubt, yes.
    /// </summary>
    public static bool Writes(string statement, SqlEngine engine) =>
        engine == SqlEngine.SqlServer ? Scan(statement, engine, fine: true).Any(x => WritesOne(x.Text, engine)) : WritesOne(statement, engine);

    private static bool WritesOne(string statement, SqlEngine engine)
    {
        var words = Words(statement, engine).ToList();
        if (words.Count == 0) return false;
        var first = words[0];
        if (!Reads.Contains(first)) return true;
        if (first is "SHOW" or "DESCRIBE" or "DESC" or "HELP") return false; // SHOW CREATE TABLE only reads
        if (first == "EXPLAIN" && !words.Contains("ANALYZE")) return false;
        if (first == "PRAGMA")
        {
            // PRAGMA x = 1 and PRAGMA user_version(5) set; PRAGMA table_info(t) reads; PRAGMA optimize changes statistics.
            if (words.Any(ReadPragmas.Contains)) return false;
            return words.Count > 1 && words[^1] is "OPTIMIZE" or "INCREMENTAL_VACUUM" || Strip(statement, engine).IndexOfAny(['=', '(']) >= 0;
        }
        if (first == "SET")
            return words.Count > 1 && words[1] is "GLOBAL" or "PERSIST" or "PERSIST_ONLY" or "PASSWORD" or "ROLE"
                || GlobalVariable().IsMatch(Strip(statement, engine)); // SET @@GLOBAL.x = 1
        if (first == "START") return !(words.Count > 1 && words[1] == "TRANSACTION"); // START REPLICA, START SLAVE
        if (first == "ANALYZE") return true;
        for (var i = 1; i < words.Count; i++)
        {
            if (Changes.Contains(words[i])) return true;
            if (words[i] == "INTO" && first is "SELECT" or "WITH") return true; // SELECT … INTO a new table (or a file)
            if (words[i] == "REPLACE" && i == 1) return true;
            if (words[i] == "NEXT" && i + 2 < words.Count && words[i + 1] == "VALUE" && words[i + 2] == "FOR") return true; // T-SQL's sequences
        }
        return false;
    }

    /// <summary>T-SQL words that steer what runs (a block, a branch, an error): a statement that starts with one is looked through.</summary>
    private static readonly HashSet<string> Control = ["THROW", "RAISERROR", "RETURN", "PRINT", "END", "ELSE", "BEGIN", "IF", "WHILE", "BREAK", "CONTINUE", "GOTO"];

    /// <summary>
    /// Whether anything in a piece of T-SQL can change something, in a block or a branch too ("END CATCH", "IF x
    /// UPDATE …", "BEGIN CATCH INSERT …"): <see cref="Writes"/> for each statement, with THROW, RAISERROR, PRINT and the
    /// block and branch words looked through for a change (INSERT, EXEC, SELECT … INTO …).
    /// </summary>
    internal static bool WritesAnywhere(string text, SqlEngine engine) => Scan(text, engine, fine: true).Any(piece =>
    {
        var words = Words(piece.Text, engine).ToList();
        if (words.Count == 0) return false;
        return Control.Contains(words[0]) ? words.Any(w => Changes.Contains(w) || w == "INTO") : WritesOne(piece.Text, engine);
    });

    [System.Text.RegularExpressions.GeneratedRegex(@"@@(GLOBAL|PERSIST|PERSIST_ONLY)\.", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex GlobalVariable();

    /// <summary>Whether any statement of the script (each of a SQL Server batch's) can change something.</summary>
    public static bool AnyWrites(IEnumerable<SqlStatement> statements, SqlEngine engine) => statements.Any(s => Writes(s.Text, engine));

    /// <summary>
    /// A plain read: a query (SELECT, WITH, SHOW, VALUES, TABLE, a reading PRAGMA …) that changes nothing, so running
    /// it again is harmless (Load more) and the rest of its rows can be dropped (the row limit). A SQL Server batch:
    /// each of its statements is one, or only declares and sets the batch's own variables. A function of the
    /// database's own that writes can't be told from here.
    /// </summary>
    public static bool PlainRead(string statement, SqlEngine engine) => Plain(statement, engine, needsQuery: true);

    /// <summary>
    /// Whether a statement before a Load more leaves nothing it would need (Load more runs alone, on a new connection):
    /// a plain read, or a SQL Server batch of its own variables, PRINTs and session settings Load more sets again first
    /// (<see cref="Replay"/>: SET NOCOUNT, DATEFORMAT, LANGUAGE, ANSI_NULLS …).
    /// </summary>
    public static bool LeavesNothing(string statement, SqlEngine engine) => Plain(statement, engine, needsQuery: false);

    /// <summary>
    /// What Load more runs before its statement on its new connection: the session settings the statements before it
    /// made (SQL Server's SET NOCOUNT, DATEFORMAT, LANGUAGE, ANSI_NULLS OFF …), in order, as one batch, so the rows come
    /// out as they did (DATEFORMAT and LANGUAGE change how dates are read, ANSI_NULLS which rows match). Null: none.
    /// </summary>
    public static SqlStatement? Replay(IEnumerable<SqlStatement> before, SqlEngine engine)
    {
        if (engine != SqlEngine.SqlServer) return null;
        var sets = before.SelectMany(s => Scan(s.Text, engine, fine: true))
            .Where(p => Words(p.Text, engine).FirstOrDefault() == "SET" && HarmlessSet(p.Text)).Select(p => p.Text).ToList();
        return sets.Count == 0 ? null : new SqlStatement(string.Join(";\n", sets), 0, 1);
    }

    private static bool Plain(string statement, SqlEngine engine, bool needsQuery)
    {
        var pieces = engine == SqlEngine.SqlServer ? Scan(statement, engine, fine: true).Select(x => x.Text).ToList() : [statement];
        if (pieces.Count == 0) return false;
        var queries = 0;
        foreach (var piece in pieces)
        {
            var first = Words(piece, engine).FirstOrDefault();
            if (first is null || WritesOne(piece, engine)) return false;
            if (Queries.Contains(first)) queries++;
            // T-SQL: DECLARE @x …, SET @x = …, PRINT: the batch's own, run again with it; session settings that change
            // no data and not what comes back (SET NOCOUNT ON, ANSI_NULLS, TRANSACTION ISOLATION LEVEL …).
            else if (!(engine == SqlEngine.SqlServer && (first is "DECLARE" or "PRINT" || first == "SET" && (SetsVariable(piece) || HarmlessSet(piece))))) return false;
        }
        return queries > 0 || !needsQuery;
    }

    /// <summary>T-SQL's SET @x = …: a variable of the batch, not a session option (SET NOCOUNT ON, SET ANSI_NULLS OFF).</summary>
    private static bool SetsVariable(string piece)
    {
        var text = Strip(piece, SqlEngine.SqlServer).TrimStart();
        if (text.Length < 4) return false;
        var rest = text[3..].TrimStart();
        return rest.StartsWith('@') && !rest.StartsWith("@@", StringComparison.Ordinal);
    }

    /// <summary>
    /// T-SQL session settings a script starts with that change no data: with the query in its batch they run again with
    /// it, and from a batch before it Load more sets them again (<see cref="Replay"/>), so the rows come out the same.
    /// </summary>
    private static readonly HashSet<string> HarmlessSettings = ["NOCOUNT", "ANSI_NULLS", "ANSI_PADDING", "ANSI_WARNINGS", "ANSI_NULL_DFLT_ON",
        "ANSI_NULL_DFLT_OFF", "ANSI_DEFAULTS", "ARITHABORT", "ARITHIGNORE", "CONCAT_NULL_YIELDS_NULL", "NUMERIC_ROUNDABORT", "QUOTED_IDENTIFIER",
        "DATEFORMAT", "DATEFIRST", "LANGUAGE", "LOCK_TIMEOUT", "DEADLOCK_PRIORITY", "XACT_ABORT"];

    /// <summary>SET NOCOUNT ON, SET ANSI_NULLS, QUOTED_IDENTIFIER ON (one or several), SET TRANSACTION ISOLATION LEVEL ….</summary>
    private static bool HarmlessSet(string piece)
    {
        var words = Words(piece, SqlEngine.SqlServer).ToList();
        if (words.Count < 2) return false;
        if (words[1] == "TRANSACTION") return words.Count > 2 && words[2] == "ISOLATION";
        return HarmlessSettings.Contains(words[1]);
    }

    /// <summary>
    /// Whether dropping the rest of a result the row limit cut can't skip anything: a plain read whose only query
    /// is its last statement (a SQL Server batch's later statements would be skipped with it).
    /// </summary>
    public static bool EndsWithItsOnlyQuery(string statement, SqlEngine engine)
    {
        if (!PlainRead(statement, engine)) return false;
        if (engine != SqlEngine.SqlServer) return true;
        var pieces = Scan(statement, engine, fine: true);
        var queries = pieces.Select((p, i) => (First: Words(p.Text, engine).FirstOrDefault(), i)).Where(x => x.First is { } f && Queries.Contains(f)).ToList();
        return queries.Count == 1 && queries[0].i == pieces.Count - 1;
    }
}
