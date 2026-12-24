namespace Crew.Core.Sql;

/// <summary>The databases a .sql file can run on: one driver each (Npgsql, MySqlConnector, SqlClient, Sqlite).</summary>
public enum SqlEngine { PostgreSql, MySql, SqlServer, Sqlite }

/// <summary>How the connection is encrypted; <see cref="Default"/> is the engine's own default (prefer, or trust a dev server's certificate).</summary>
public enum SqlSsl { Default, Disable, Prefer, Require, VerifyFull }

/// <summary>
/// A database a repo's .sql files run on, defined once per repo (Crew's local state, never the repo) and picked by
/// any number of run configurations. Its password is never here: it's in Windows' credential locker, keyed by
/// <see cref="Id"/> (<see cref="Runs.RunConfigStore.SecretName"/>).
/// </summary>
public sealed class SqlConnectionInfo
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "";
    public SqlEngine Engine { get; set; }
    public string Host { get; set; } = "";
    /// <summary>0: the engine's own (<see cref="DefaultPort"/>).</summary>
    public int Port { get; set; }
    /// <summary>The database; for SQLite the file (from the repo's top, or a full path) or ":memory:".</summary>
    public string Database { get; set; } = "";
    public string User { get; set; } = "";
    public SqlSsl Ssl { get; set; }
    /// <summary>"Dev", "Staging", "Prod" or "" (none): Prod is drawn red and asks before a script that writes.</summary>
    public string Environment { get; set; } = "";
    /// <summary>The engine's read-only mode where it has one, and every run rolled back at the end.</summary>
    public bool ReadOnly { get; set; }

    public const string Dev = "Dev", Staging = "Staging", Prod = "Prod";

    public bool IsProd => string.Equals(Environment, Prod, StringComparison.OrdinalIgnoreCase);

    public SqlConnectionInfo Copy() => (SqlConnectionInfo)MemberwiseClone();

    public static int DefaultPort(SqlEngine engine) => engine switch
    {
        SqlEngine.PostgreSql => 5432,
        SqlEngine.MySql => 3306,
        SqlEngine.SqlServer => 1433,
        _ => 0,
    };

    public static string EngineName(SqlEngine engine) => engine switch
    {
        SqlEngine.PostgreSql => "PostgreSQL",
        SqlEngine.MySql => "MySQL / MariaDB",
        SqlEngine.SqlServer => "SQL Server",
        _ => "SQLite",
    };

    /// <summary>Where it points, for a picker's second line: "localhost:5433 / shop" or the SQLite file.</summary>
    public string Where()
    {
        if (Engine == SqlEngine.Sqlite) return Database.Length > 0 ? Database : "(no file)";
        var host = Host.Length > 0 ? Host : "localhost";
        var port = Port > 0 && Port != DefaultPort(Engine) ? ":" + Port : "";
        return Database.Length > 0 ? $"{host}{port} / {Database}" : host + port;
    }

    /// <summary>The database for an agent: engine, place, user and run configuration, never the password.</summary>
    public string Describe(string config)
    {
        var host = Engine == SqlEngine.Sqlite ? "" : $" on {(Host.Length > 0 ? Host : "localhost")}:{(Port > 0 ? Port : DefaultPort(Engine))}";
        var notes = new[]
        {
            $"run configuration \"{config}\"", User.Length > 0 && Engine != SqlEngine.Sqlite ? $"user {User}" : null,
            Environment.Length > 0 ? Environment + " environment" : null, ReadOnly ? "read only" : null,
        }.OfType<string>();
        return $"{EngineName(Engine)}, {(Engine == SqlEngine.Sqlite ? "file" : "database")} \"{Database}\"{host} ({string.Join(", ", notes)}). Crew keeps its password.";
    }

    /// <summary>Same database, user and engine (a found connection already defined).</summary>
    public bool SameAs(SqlConnectionInfo o) =>
        Engine == o.Engine
        && string.Equals(Host, o.Host, StringComparison.OrdinalIgnoreCase)
        && (Port == 0 ? DefaultPort(Engine) : Port) == (o.Port == 0 ? DefaultPort(o.Engine) : o.Port)
        && string.Equals(Database, o.Database, StringComparison.Ordinal)
        && string.Equals(User, o.User, StringComparison.Ordinal);
}

/// <summary>A database named in the project's own files (.env, docker-compose, appsettings …), offered to define.</summary>
/// <param name="Source">Where it was found: "docker-compose.yml · db".</param>
/// <param name="Password">The password written there, if any (put in the locker only if the connection is saved).</param>
public sealed record FoundConnection(string Source, SqlConnectionInfo Connection, string? Password);
