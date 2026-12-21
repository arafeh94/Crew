using System.Text.Json;
using System.Text.RegularExpressions;
using Crew.Core.Runs;

namespace Crew.Core.Sql;

/// <summary>
/// The databases a project names in its own files, offered in the connection picker ("Found in this project"): read
/// only, nothing connects. .env files (DATABASE_URL and other URLs, DB_HOST/DB_USER… as Laravel writes them,
/// POSTGRES_*/MYSQL_*), docker-compose database services (image, published port, their environment), appsettings*.json
/// ConnectionStrings, alembic.ini's sqlalchemy.url, and Django settings' DATABASES when it's written out plainly.
/// </summary>
public static partial class SqlDiscovery
{
    private static readonly string[] Skip = ["node_modules", ".git", "bin", "obj", ".venv", "venv", "env", "__pycache__", "dist", "build", ".idea", ".vs", "target", "vendor"];
    private const long MaxBytes = 256 * 1024;
    private const int MaxDepth = 3;

    /// <summary>Everything found in the repo's files (a few folders deep), one per database.</summary>
    public static IReadOnlyList<FoundConnection> Find(string repo)
    {
        var found = new List<FoundConnection>();
        var rootEnv = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (full, rel) in Files(repo))
        {
            var name = Path.GetFileName(full).ToLowerInvariant();
            string text;
            try
            {
                if (new FileInfo(full).Length > MaxBytes) continue;
                text = File.ReadAllText(full);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            if (name == ".env" || name.StartsWith(".env.", StringComparison.Ordinal))
            {
                found.AddRange(FromEnv(rel, text));
                if (name == ".env" && !rel.Contains('/'))
                    foreach (var (k, v) in EnvFile.Parse(text)) rootEnv[k] = v;
            }
            else if (name.EndsWith(".yml") || name.EndsWith(".yaml")) found.AddRange(FromCompose(rel, text, rootEnv));
            else if (name.StartsWith("appsettings", StringComparison.Ordinal) && name.EndsWith(".json")) found.AddRange(FromAppSettings(rel, text));
            else if (name == "alembic.ini") found.AddRange(FromAlembic(rel, text));
            else if (name == "settings.py" || rel.Contains("/settings/", StringComparison.OrdinalIgnoreCase)) found.AddRange(FromDjango(rel, text));
        }
        // One per database: the first place that names it (its password from wherever one is written).
        var kept = new List<FoundConnection>();
        foreach (var f in found)
        {
            var at = kept.FindIndex(k => k.Connection.SameAs(f.Connection));
            if (at < 0) kept.Add(f);
            else if (kept[at].Password is null && f.Password is not null) kept[at] = kept[at] with { Password = f.Password };
        }
        return kept;
    }

    /// <summary>The files worth reading: .env*, compose files, appsettings*.json, alembic.ini, settings.py, a few folders deep.</summary>
    private static IEnumerable<(string Full, string Rel)> Files(string repo)
    {
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((repo, 0));
        var root = repo.TrimEnd('\\', '/').Length + 1;
        // .env first, so a compose file can use its variables.
        var all = new List<(string, string)>();
        while (queue.Count > 0)
        {
            var (dir, depth) = queue.Dequeue();
            string[] files, dirs;
            try
            {
                files = Directory.GetFiles(dir);
                dirs = depth < MaxDepth ? Directory.GetDirectories(dir) : [];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var f in files)
            {
                var n = Path.GetFileName(f).ToLowerInvariant();
                var wanted = n == ".env" || n.StartsWith(".env.", StringComparison.Ordinal)
                    || (depth <= 1 && (n.StartsWith("docker-compose", StringComparison.Ordinal) || n.StartsWith("compose.", StringComparison.Ordinal)) && (n.EndsWith(".yml") || n.EndsWith(".yaml")))
                    || (n.StartsWith("appsettings", StringComparison.Ordinal) && n.EndsWith(".json"))
                    || n == "alembic.ini" || n == "settings.py"
                    || (n.EndsWith(".py") && Path.GetFileName(dir).Equals("settings", StringComparison.OrdinalIgnoreCase));
                if (wanted) all.Add((f, f.Length > root ? f[root..].Replace('\\', '/') : Path.GetFileName(f)));
            }
            foreach (var d in dirs)
                if (!Skip.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)) queue.Enqueue((d, depth + 1));
        }
        return all.OrderBy(f => Path.GetFileName(f.Item1).StartsWith(".env", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(f => f.Item2.Count(c => c == '/'));
    }

    // ---- .env ----------------------------------------------------------------------------------------------------

    /// <summary>A .env file's databases: every value that's a database URL, then the split-out DB_*, POSTGRES_*, MYSQL_* variables.</summary>
    public static IReadOnlyList<FoundConnection> FromEnv(string source, string text)
    {
        var vars = EnvFile.Parse(text);
        var found = new List<FoundConnection>();
        foreach (var (key, value) in vars)
            if (SqlUrls.Parse(value) is { } url)
                found.Add(Named($"{source} · {key}", url.Info, url.Password));

        string? V(params string[] keys) => keys.Select(k => vars.GetValueOrDefault(k)).FirstOrDefault(v => !string.IsNullOrEmpty(v));
        // Laravel and many others: DB_CONNECTION, DB_HOST, DB_PORT, DB_DATABASE, DB_USERNAME, DB_PASSWORD.
        if (V("DB_HOST", "DB_DATABASE", "DB_NAME") is not null)
        {
            var engine = (V("DB_CONNECTION", "DB_ENGINE", "DB_DRIVER", "DB_TYPE", "DB_DIALECT") ?? "").ToLowerInvariant() switch
            {
                var d when d.Contains("pg") || d.Contains("postgres") => SqlEngine.PostgreSql,
                var d when d.Contains("mysql") || d.Contains("maria") => SqlEngine.MySql,
                var d when d.Contains("sqlsrv") || d.Contains("mssql") || d.Contains("sqlserver") => SqlEngine.SqlServer,
                var d when d.Contains("sqlite") => SqlEngine.Sqlite,
                _ => PortEngine(V("DB_PORT")),
            };
            if (engine is { } e)
            {
                var info = new SqlConnectionInfo
                {
                    Engine = e,
                    Host = e == SqlEngine.Sqlite ? "" : V("DB_HOST") ?? "localhost",
                    Port = int.TryParse(V("DB_PORT"), out var p) ? p : 0,
                    Database = V("DB_DATABASE", "DB_NAME") ?? "",
                    User = V("DB_USERNAME", "DB_USER") ?? "",
                };
                found.Add(Named($"{source} · DB_HOST", info, V("DB_PASSWORD", "DB_PASS")));
            }
        }
        if (V("POSTGRES_HOST", "POSTGRES_DB", "POSTGRES_USER", "PGHOST", "PGDATABASE") is not null)
            found.Add(Named($"{source} · POSTGRES", new SqlConnectionInfo
            {
                Engine = SqlEngine.PostgreSql,
                Host = V("POSTGRES_HOST", "PGHOST") ?? "localhost",
                Port = int.TryParse(V("POSTGRES_PORT", "PGPORT"), out var pp) ? pp : 0,
                Database = V("POSTGRES_DB", "PGDATABASE") ?? V("POSTGRES_USER", "PGUSER") ?? "postgres",
                User = V("POSTGRES_USER", "PGUSER") ?? "postgres",
            }, V("POSTGRES_PASSWORD", "PGPASSWORD")));
        if (V("MYSQL_HOST", "MYSQL_DATABASE", "MARIADB_DATABASE") is not null)
        {
            var (user, password) = MySqlUser(V);
            found.Add(Named($"{source} · MYSQL", new SqlConnectionInfo
            {
                Engine = SqlEngine.MySql,
                Host = V("MYSQL_HOST", "MARIADB_HOST") ?? "localhost",
                Port = int.TryParse(V("MYSQL_PORT", "MARIADB_PORT"), out var mp) ? mp : 0,
                Database = V("MYSQL_DATABASE", "MARIADB_DATABASE") ?? "",
                User = user,
            }, password));
        }
        return found;
    }

    /// <summary>
    /// MySQL's user and its own password, as the mysql and mariadb images pair them: MYSQL_USER with MYSQL_PASSWORD,
    /// else root with MYSQL_ROOT_PASSWORD (never one's user with the other's password).
    /// </summary>
    private static (string User, string? Password) MySqlUser(Func<string[], string?> v)
    {
        var user = v(["MYSQL_USER", "MARIADB_USER"]);
        return user is null || user == "root"
            ? ("root", v(["MYSQL_ROOT_PASSWORD", "MARIADB_ROOT_PASSWORD"]))
            : (user, v(["MYSQL_PASSWORD", "MARIADB_PASSWORD"]));
    }

    private static SqlEngine? PortEngine(string? port) => port switch
    {
        "5432" => SqlEngine.PostgreSql,
        "3306" => SqlEngine.MySql,
        "1433" => SqlEngine.SqlServer,
        _ => null,
    };

    private static FoundConnection Named(string source, SqlConnectionInfo info, string? password)
    {
        if (info.Name.Length == 0) info.Name = DefaultName(info);
        return new FoundConnection(source, info, string.IsNullOrEmpty(password) ? null : password);
    }

    /// <summary>"shop on localhost", "app.db".</summary>
    public static string DefaultName(SqlConnectionInfo c) =>
        c.Engine == SqlEngine.Sqlite ? Path.GetFileName(c.Database.Replace('/', '\\')) is { Length: > 0 } f ? f : "SQLite"
        : c.Database.Length > 0 ? $"{c.Database} on {(c.Host.Length > 0 ? c.Host : "localhost")}"
        : c.Host.Length > 0 ? c.Host : SqlConnectionInfo.EngineName(c.Engine);

    // ---- docker-compose -----------------------------------------------------------------------------------------

    /// <summary>
    /// A compose file's database services: a postgres, mysql/mariadb or SQL Server image, on localhost at the port it
    /// publishes for the database's own port, with the user, password and database its environment sets
    /// (${VAR:-default} filled from the repo's .env, <paramref name="vars"/>).
    /// </summary>
    public static IReadOnlyList<FoundConnection> FromCompose(string source, string text, IReadOnlyDictionary<string, string>? vars = null)
    {
        var found = new List<FoundConnection>();
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(StripComment).ToList();
        var services = lines.FindIndex(l => l.TrimEnd() == "services:");
        if (services < 0) return found;
        var serviceIndent = -1;
        for (var i = services + 1; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Trim().Length == 0) continue;
            var indent = Indent(line);
            if (indent == 0) break; // the next top-level section
            if (serviceIndent < 0) serviceIndent = indent;
            if (indent != serviceIndent || !line.TrimEnd().EndsWith(':')) continue;
            var name = Unquote(line.Trim().TrimEnd(':'));
            var end = i + 1;
            while (end < lines.Count && (lines[end].Trim().Length == 0 || Indent(lines[end]) > serviceIndent)) end++;
            if (Service(source, name, lines.GetRange(i + 1, end - i - 1), vars) is { } f) found.Add(f);
            i = end - 1;
        }
        return found;
    }

    private static FoundConnection? Service(string source, string name, List<string> body, IReadOnlyDictionary<string, string>? vars)
    {
        var keyIndent = body.Where(l => l.Trim().Length > 0).Select(Indent).DefaultIfEmpty(0).Min();
        string? Scalar(string key) => body.Where(l => Indent(l) == keyIndent && l.TrimStart().StartsWith(key + ":", StringComparison.Ordinal))
            .Select(l => Unquote(l.Trim()[(key.Length + 1)..].Trim())).FirstOrDefault();
        List<string> Block(string key)
        {
            var at = body.FindIndex(l => Indent(l) == keyIndent && l.TrimStart().StartsWith(key + ":", StringComparison.Ordinal));
            if (at < 0) return [];
            var inline = body[at].Trim()[(key.Length + 1)..].Trim();
            if (inline.StartsWith('[') || inline.StartsWith('{'))
                return inline.Trim('[', ']', '{', '}').Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            var items = new List<string>();
            for (var i = at + 1; i < body.Count && (body[i].Trim().Length == 0 || Indent(body[i]) > keyIndent); i++)
                if (body[i].Trim().Length > 0) items.Add(body[i].Trim());
            return items;
        }
        var image = (Scalar("image") ?? "").ToLowerInvariant();
        SqlEngine? engine = image.Contains("postgres") || image.Contains("postgis") || image.Contains("timescale") ? SqlEngine.PostgreSql
            : image.Contains("mysql") || image.Contains("mariadb") || image.Contains("percona") ? SqlEngine.MySql
            : image.Contains("mssql") || image.Contains("sql-server") || image.Contains("azure-sql-edge") ? SqlEngine.SqlServer
            : null;
        if (engine is not { } e) return null;

        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in Block("environment"))
        {
            var entry = item.StartsWith("- ") ? item[2..].Trim() : item;
            entry = Unquote(entry);
            var eq = item.StartsWith("- ") || !entry.Contains(':') ? entry.IndexOf('=') : -1;
            var colon = eq < 0 ? entry.IndexOf(':') : -1;
            var split = eq >= 0 ? eq : colon;
            if (split <= 0) continue;
            env[entry[..split].Trim()] = EnvFile.Fill(Unquote(entry[(split + 1)..].Trim()), env, vars);
        }
        string? V(params string[] keys) => keys.Select(k => env.GetValueOrDefault(k)).FirstOrDefault(v => !string.IsNullOrEmpty(v));

        var inner = SqlConnectionInfo.DefaultPort(e);
        var port = 0;
        foreach (var item in Block("ports"))
        {
            // Filled first: "${PGPORT:-5433}:5432" has ":" of its own.
            var spec = EnvFile.Fill(Unquote(item.StartsWith("- ") ? item[2..].Trim() : item), env, vars);
            if (spec.StartsWith("published:", StringComparison.Ordinal)) { if (int.TryParse(Unquote(spec[10..].Trim()), out var pub)) port = pub; continue; }
            var parts = spec.Split('/')[0].Split(':');
            if (parts.Length >= 2 && int.TryParse(parts[^1], out var target) && target == inner && int.TryParse(parts[^2], out var host))
                port = host;
        }
        var info = new SqlConnectionInfo { Engine = e, Host = "localhost", Port = port == inner ? 0 : port, Name = name };
        string? password;
        switch (e)
        {
            case SqlEngine.PostgreSql:
                info.User = V("POSTGRES_USER") ?? "postgres";
                info.Database = V("POSTGRES_DB") ?? info.User;
                password = V("POSTGRES_PASSWORD");
                break;
            case SqlEngine.MySql:
                (info.User, password) = MySqlUser(V);
                info.Database = V("MYSQL_DATABASE", "MARIADB_DATABASE") ?? "";
                break;
            default:
                info.User = "sa";
                info.Database = "master";
                password = V("MSSQL_SA_PASSWORD", "SA_PASSWORD");
                break;
        }
        return Named($"{source} · {name}", info, password);
    }

    private static int Indent(string line) => line.Length - line.TrimStart(' ').Length;

    private static string StripComment(string line)
    {
        var quote = '\0';
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '"' or '\'') quote = c;
            else if (c == '#' && (i == 0 || char.IsWhiteSpace(line[i - 1]))) return line[..i].TrimEnd();
        }
        return line.TrimEnd();
    }

    private static string Unquote(string s) =>
        s.Length >= 2 && (s[0] == '"' && s[^1] == '"' || s[0] == '\'' && s[^1] == '\'') ? s[1..^1] : s;

    // ---- appsettings.json -----------------------------------------------------------------------------------------

    /// <summary>appsettings*.json's ConnectionStrings: each a connection string (or URL), named by its key.</summary>
    public static IReadOnlyList<FoundConnection> FromAppSettings(string source, string json)
    {
        var found = new List<FoundConnection>();
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return found;
            var strings = doc.RootElement.EnumerateObject().FirstOrDefault(p => p.Name.Equals("ConnectionStrings", StringComparison.OrdinalIgnoreCase)).Value;
            if (strings.ValueKind != JsonValueKind.Object) return found;
            foreach (var p in strings.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String && SqlUrls.ParseConnectionString(p.Value.GetString()!, p.Name) is { } c)
                {
                    c.Info.Name = p.Name;
                    found.Add(Named($"{source} · {p.Name}", c.Info, c.Password));
                }
        }
        catch (JsonException) { }
        return found;
    }

    // ---- alembic.ini, Django ---------------------------------------------------------------------------------------

    [GeneratedRegex(@"^\s*sqlalchemy\.url\s*=\s*(?<url>\S+)", RegexOptions.Multiline)]
    private static partial Regex AlembicUrl();

    public static IReadOnlyList<FoundConnection> FromAlembic(string source, string text)
    {
        var found = new List<FoundConnection>();
        foreach (Match m in AlembicUrl().Matches(text))
            if (SqlUrls.Parse(m.Groups["url"].Value) is { } url) found.Add(Named(source, url.Info, url.Password));
        return found;
    }

    [GeneratedRegex(@"['""](?<key>ENGINE|NAME|USER|PASSWORD|HOST|PORT)['""]\s*:\s*(?<value>'[^'\n]*'|""[^""\n]*""|\d+|[^,\n}]+)")]
    private static partial Regex DjangoField();

    [GeneratedRegex(@"['""](?<url>[a-z0-9+]+://[^'""\s]+)['""]")]
    private static partial Regex QuotedUrl();

    /// <summary>
    /// Django settings: DATABASES' "default" when its ENGINE and fields are written as plain strings (one read from the
    /// environment is left out), and any database URL written in the file (dj_database_url's default=…).
    /// </summary>
    public static IReadOnlyList<FoundConnection> FromDjango(string source, string text)
    {
        var found = new List<FoundConnection>();
        text = text.Replace("\r\n", "\n");
        if (DjangoDefault(text) is { } block)
        {
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match m in DjangoField().Matches(block))
            {
                var key = m.Groups["key"].Value;
                if (fields.ContainsKey(key)) continue;
                var raw = m.Groups["value"].Value.Trim();
                var literal = raw.Length >= 2 && (raw[0] == '\'' || raw[0] == '"') ? raw[1..^1] : int.TryParse(raw, out _) ? raw : null;
                if (key == "NAME" && literal is null && Regex.Match(raw, @"['""](?<f>[^'""]+\.(?:sqlite3|db))['""]") is { Success: true } file) literal = file.Groups["f"].Value;
                if (literal is not null) fields[key] = literal;
            }
            var engine = fields.GetValueOrDefault("ENGINE", "") switch
            {
                var e when e.Contains("postgres") || e.Contains("postgis") => SqlEngine.PostgreSql,
                var e when e.Contains("mysql") => SqlEngine.MySql,
                var e when e.Contains("sqlite") => SqlEngine.Sqlite,
                var e when e.Contains("mssql") || e.Contains("sql_server") => SqlEngine.SqlServer,
                _ => (SqlEngine?)null,
            };
            if (engine is { } en && fields.ContainsKey("NAME"))
                found.Add(Named(source + " · DATABASES", new SqlConnectionInfo
                {
                    Engine = en,
                    Database = fields["NAME"],
                    Host = en == SqlEngine.Sqlite ? "" : fields.GetValueOrDefault("HOST") is { Length: > 0 } h ? h : "localhost",
                    Port = int.TryParse(fields.GetValueOrDefault("PORT"), out var p) ? p : 0,
                    User = fields.GetValueOrDefault("USER", ""),
                }, fields.GetValueOrDefault("PASSWORD")));
        }
        foreach (Match m in QuotedUrl().Matches(text))
            if (SqlUrls.Parse(m.Groups["url"].Value) is { } url) found.Add(Named(source, url.Info, url.Password));
        return found;
    }

    [GeneratedRegex(@"['""]default['""]\s*:\s*\{")]
    private static partial Regex DjangoDefaultKey();

    /// <summary>
    /// DATABASES' "default" dict, from its "{" to the "}" that closes it (counted, strings and comments skipped), or the
    /// first dict in DATABASES when none is named so; null when there's no DATABASES.
    /// </summary>
    private static string? DjangoDefault(string text)
    {
        var at = text.IndexOf("DATABASES", StringComparison.Ordinal);
        if (at < 0) return null;
        var open = text.IndexOf('{', at);
        if (open < 0) return null;
        var all = Dict(text, open);
        var named = DjangoDefaultKey().Match(all);
        var inner = named.Success ? open + named.Index + named.Length - 1 : text.IndexOf('{', open + 1);
        return inner > open && inner < open + all.Length ? Dict(text, inner) : all;
    }

    /// <summary>The Python dict that starts at <paramref name="open"/> ("{"), through the "}" that closes it.</summary>
    private static string Dict(string text, int open)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '\'' or '"')
            {
                var end = text.IndexOf(c, i + 1);
                while (end > 0 && text[end - 1] == '\\') end = text.IndexOf(c, end + 1);
                if (end < 0) break;
                i = end;
            }
            else if (c == '#') { var eol = text.IndexOf('\n', i); if (eol < 0) break; i = eol; }
            else if (c == '{') depth++;
            else if (c == '}' && --depth == 0) return text[open..(i + 1)];
        }
        return text[open..];
    }
}
