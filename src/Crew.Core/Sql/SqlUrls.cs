namespace Crew.Core.Sql;

/// <summary>
/// Database addresses as projects write them, turned into a connection's fields: URLs (DATABASE_URL, SQLAlchemy's
/// "postgresql+psycopg2://…", JDBC's "jdbc:mysql://…", "sqlite:///app.db") and ADO.NET connection strings
/// ("Host=…;Database=…", "Server=…;Initial Catalog=…", "Data Source=app.db"). Nothing connects.
/// </summary>
public static partial class SqlUrls
{
    /// <summary>A URL's engine from its scheme (the driver after "+" left out), or null when it isn't a database's.</summary>
    public static SqlEngine? EngineOf(string scheme) => scheme.ToLowerInvariant().Split('+')[0] switch
    {
        "postgres" or "postgresql" or "pgsql" or "psql" or "postgis" or "timescaledb" => SqlEngine.PostgreSql,
        "mysql" or "mariadb" or "mysqlx" => SqlEngine.MySql,
        "mssql" or "sqlserver" or "sqlsrv" => SqlEngine.SqlServer,
        "sqlite" or "sqlite3" => SqlEngine.Sqlite,
        _ => null,
    };

    /// <summary>A database URL's fields and password, or null when it isn't one.</summary>
    public static (SqlConnectionInfo Info, string? Password)? Parse(string url)
    {
        url = url.Trim().Trim('"', '\'');
        if (url.StartsWith("jdbc:", StringComparison.OrdinalIgnoreCase)) url = url[5..];
        var colon = url.IndexOf("://", StringComparison.Ordinal);
        if (colon <= 0 || EngineOf(url[..colon]) is not { } engine) return null;
        var rest = url[(colon + 3)..];
        var info = new SqlConnectionInfo { Engine = engine };
        string? password = null;
        // The user and password first, up to the last "@" that isn't in the options: a password's "?", ";" or "/" is
        // its own, never the host's (the host is saved; a password never is).
        var at = engine == SqlEngine.Sqlite ? -1 : UserInfoEnd(rest);
        if (at >= 0)
        {
            var user = rest[..at];
            rest = rest[(at + 1)..];
            var split = user.IndexOf(':');
            info.User = Unescape(split >= 0 ? user[..split] : user);
            if (split >= 0) password = Unescape(user[(split + 1)..]);
        }
        var query = "";
        var q = rest.IndexOf('?');
        if (q >= 0) (rest, query) = (rest[..q], rest[(q + 1)..]);
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in query.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)))
            options[Unescape(p[0])] = p.Length > 1 ? Unescape(p[1]) : "";

        if (engine == SqlEngine.Sqlite)
        {
            // sqlite:///relative.db, sqlite:////abs/x.db, sqlite:///C:/x.db, sqlite:// or sqlite:///:memory: (memory).
            var path = Unescape(rest.StartsWith('/') ? rest[1..] : rest);
            info.Database = path.Length == 0 || path == ":memory:" ? ":memory:" : path;
            return (info, null);
        }

        // jdbc:sqlserver://host:1433;databaseName=x;user=y — its options after ";"
        var semi = engine == SqlEngine.SqlServer ? rest.IndexOf(';') : -1;
        var extra = "";
        if (semi >= 0) (rest, extra) = (rest[..semi], rest[(semi + 1)..]);

        var hostPart = rest;
        var slash = hostPart.IndexOf('/');
        var hostPort = slash >= 0 ? hostPart[..slash] : hostPart;
        info.Database = slash >= 0 ? Unescape(hostPart[(slash + 1)..].TrimEnd('/')) : "";
        (info.Host, info.Port) = HostPort(hostPort);

        foreach (var kv in extra.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)).Where(p => p.Length == 2))
            options[kv[0].Trim()] = kv[1].Trim();
        string? Opt(params string[] keys) => keys.Select(k => options.GetValueOrDefault(k)).FirstOrDefault(v => !string.IsNullOrEmpty(v));
        if (info.User.Length == 0 && Opt("user", "username", "uid") is { } u) info.User = u;
        if (password is null && Opt("password", "pwd") is { } pw) password = pw;
        if (info.Database.Length == 0 && Opt("database", "databaseName", "dbname") is { } db) info.Database = db;
        info.Ssl = SslOf(options);
        return (info, string.IsNullOrEmpty(password) ? null : password);
    }

    /// <summary>
    /// Where a URL's user and password end: its last "@", unless that one is in the options after it ("?a=b@c",
    /// ";password=a@b"), then the one before. -1: none.
    /// </summary>
    private static int UserInfoEnd(string rest)
    {
        var at = rest.LastIndexOf('@');
        while (at >= 0 && OptionBefore().IsMatch(rest[..at])) at = at == 0 ? -1 : rest.LastIndexOf('@', at - 1);
        return at;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"[?&;][A-Za-z_][A-Za-z0-9_.\-]*=")]
    private static partial System.Text.RegularExpressions.Regex OptionBefore();

    private static (string Host, int Port) HostPort(string hostPort)
    {
        hostPort = Unescape(hostPort.Trim());
        if (hostPort.StartsWith('['))
        {
            var end = hostPort.IndexOf(']');
            if (end > 0)
                return (hostPort[1..end], hostPort.Length > end + 2 && hostPort[end + 1] == ':' && int.TryParse(hostPort[(end + 2)..], out var p6) ? p6 : 0);
        }
        var colon = hostPort.LastIndexOf(':');
        if (colon > 0 && int.TryParse(hostPort[(colon + 1)..], out var port)) return (hostPort[..colon], port);
        var comma = hostPort.LastIndexOf(','); // SQL Server's "host,1433"
        if (comma > 0 && int.TryParse(hostPort[(comma + 1)..], out var p2)) return (hostPort[..comma], p2);
        return (hostPort, 0);
    }

    private static SqlSsl SslOf(IReadOnlyDictionary<string, string> o)
    {
        var mode = (o.GetValueOrDefault("sslmode") ?? o.GetValueOrDefault("ssl-mode") ?? o.GetValueOrDefault("ssl_mode") ?? "").ToLowerInvariant().Replace('_', '-');
        if (mode.Length > 0)
            return mode switch
            {
                "disable" or "disabled" or "none" => SqlSsl.Disable,
                "allow" or "prefer" or "preferred" => SqlSsl.Prefer,
                "require" or "required" => SqlSsl.Require,
                "verify-ca" or "verify-full" or "verify-identity" or "verifyca" or "verifyfull" => SqlSsl.VerifyFull,
                _ => SqlSsl.Default,
            };
        var flag = (o.GetValueOrDefault("ssl") ?? o.GetValueOrDefault("encrypt") ?? "").ToLowerInvariant();
        return flag is "true" or "1" or "yes" or "require" or "mandatory" or "strict" ? SqlSsl.Require
            : flag is "false" or "0" or "no" or "optional" ? SqlSsl.Disable : SqlSsl.Default;
    }

    private static string Unescape(string s)
    {
        try { return Uri.UnescapeDataString(s); }
        catch (UriFormatException) { return s; }
    }

    /// <summary>
    /// An ADO.NET connection string's fields ("Host=db;Database=shop;Username=app;Password=…", quoted values as
    /// ADO.NET reads them), or null when it names no database. Which engine: <paramref name="hint"/> (the setting's
    /// name: "Postgres", "MySqlConnection"), then the port, then its own keys (Host → PostgreSQL, Uid → MySQL,
    /// Initial Catalog → SQL Server; a .db Data Source → SQLite), then what the text says.
    /// </summary>
    public static (SqlConnectionInfo Info, string? Password)? ParseConnectionString(string text, string? hint = null)
    {
        if (Parse(text) is { } url) return url;
        var pairs = Pairs(text);
        if (pairs.Count == 0) return null;
        string? Get(params string[] keys) => keys.Select(k => pairs.GetValueOrDefault(k)).FirstOrDefault(v => !string.IsNullOrEmpty(v));
        var host = Get("Host", "Server", "Address", "Addr", "NetworkAddress");
        var source = Get("DataSource", "Filename");
        var database = Get("Database", "InitialCatalog", "DbName");
        var user = Get("Username", "UserId", "UserName", "Uid", "User");
        var password = Get("Password", "Pwd");
        var port = int.TryParse(Get("Port"), out var p) ? p : 0;
        var named = (hint ?? "").ToLowerInvariant();
        var said = text.ToLowerInvariant();

        SqlEngine? engine = null;
        if (source is not null && host is null && database is null
            && (source == ":memory:" || source.EndsWith(".db", StringComparison.OrdinalIgnoreCase) || source.Contains(".sqlite", StringComparison.OrdinalIgnoreCase)
                || named.Contains("sqlite") || said.Contains("sqlite")))
            engine = SqlEngine.Sqlite;
        engine ??= EngineIn(named) ?? (port switch
        {
            5432 => SqlEngine.PostgreSql,
            3306 => SqlEngine.MySql,
            1433 => SqlEngine.SqlServer,
            _ => null,
        });
        if (engine is null && pairs.ContainsKey("Host")) engine = SqlEngine.PostgreSql;
        else if (engine is null && pairs.ContainsKey("Uid")) engine = SqlEngine.MySql;
        else if (engine is null && pairs.ContainsKey("InitialCatalog")) engine = SqlEngine.SqlServer;
        engine ??= EngineIn(said) ?? (host is not null || source is not null ? SqlEngine.SqlServer : null);
        if (engine is not { } e) return null;

        var info = new SqlConnectionInfo { Engine = e, Database = database ?? "", User = user ?? "", Port = port };
        if (e == SqlEngine.Sqlite)
        {
            info.Database = source ?? "";
            return (info, null);
        }
        var (h, inHost) = HostPort((host ?? source ?? "").Replace("tcp:", "", StringComparison.OrdinalIgnoreCase));
        info.Host = h;
        if (info.Port == 0) info.Port = inHost;
        if (Get("SslMode") is { } mode) info.Ssl = SslOf(new Dictionary<string, string> { ["sslmode"] = mode });
        else if (Get("Encrypt") is { } encrypt) info.Ssl = SslOf(new Dictionary<string, string> { ["encrypt"] = encrypt });
        if (info.Host.Length == 0 && info.Database.Length == 0) return null;
        return (info, string.IsNullOrEmpty(password) ? null : password);
    }

    /// <summary>The engine a name or text speaks of ("Postgres", "Npgsql", "MySqlConnection", "SqlServer"), or null.</summary>
    private static SqlEngine? EngineIn(string lower) =>
        lower.Contains("postgres") || lower.Contains("npgsql") || lower.Contains("pgsql") ? SqlEngine.PostgreSql
        : lower.Contains("mysql") || lower.Contains("maria") ? SqlEngine.MySql
        : lower.Contains("sqlserver") || lower.Contains("mssql") || lower.Contains("sqlclient") ? SqlEngine.SqlServer
        : null;

    /// <summary>A connection string's keys (spaces and "_" left out) and values, quoted ones as ADO.NET reads them ("Password=\"a;b\"").</summary>
    private static Dictionary<string, string> Pairs(string text)
    {
        var pairs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static string Key(string k) => k.Trim().Replace(" ", "").Replace("_", "");
        try
        {
            var builder = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = text };
            foreach (string key in builder.Keys) pairs[Key(key)] = Convert.ToString(builder[key], System.Globalization.CultureInfo.InvariantCulture) ?? "";
            return pairs;
        }
        catch (ArgumentException) { /* not one ADO.NET reads: split it by hand */ }
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            pairs[Key(part[..eq])] = part[(eq + 1)..].Trim().Trim('"', '\'');
        }
        return pairs;
    }
}
