using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Npgsql;

namespace Crew.Core.Sql;

/// <summary>
/// Each engine's driver: its connection string from a connection's fields (the password only in memory, never logged),
/// its read-only mode, its server messages (PostgreSQL's NOTICE, SQL Server's PRINT, MySQL's warnings), and how a
/// running statement is stopped.
/// </summary>
public static class SqlEngines
{
    /// <summary>Seconds to wait for the server to answer a connect.</summary>
    public const int ConnectTimeout = 15;

    /// <summary>The SQLite file a connection names, made full from the repo's top; ":memory:" stays.</summary>
    public static string SqliteFile(SqlConnectionInfo c, string repo)
    {
        var db = c.Database.Trim();
        if (db.Length == 0 || db == ":memory:") return ":memory:";
        return Path.IsPathRooted(db) ? db : Path.GetFullPath(Path.Combine(repo, db.Replace('/', Path.DirectorySeparatorChar)));
    }

    /// <summary>
    /// The connection string for <paramref name="c"/>. Read only: SQLite opens the file read-only, SQL Server says so
    /// (ApplicationIntent); PostgreSQL and MySQL are set read-only once connected (<see cref="ReadOnlyAsync"/>).
    /// A SQLite file that isn't there is an error, not a new empty database.
    /// </summary>
    public static string ConnectionString(SqlConnectionInfo c, string? password, string repo, bool readOnly)
    {
        var port = c.Port > 0 ? c.Port : SqlConnectionInfo.DefaultPort(c.Engine);
        var host = c.Host.Trim().Length > 0 ? c.Host.Trim() : "localhost";
        switch (c.Engine)
        {
            case SqlEngine.PostgreSql:
                var pg = new NpgsqlConnectionStringBuilder
                {
                    Host = host,
                    Port = port,
                    Username = c.User,
                    ApplicationName = "Crew",
                    Timeout = ConnectTimeout,
                    CommandTimeout = 0, // Crew's own timeout stops it (SqlRunOptions.TimeoutSeconds)
                    Pooling = false,
                    SslMode = c.Ssl switch
                    {
                        SqlSsl.Disable => SslMode.Disable,
                        SqlSsl.Require => SslMode.Require,
                        SqlSsl.VerifyFull => SslMode.VerifyFull,
                        _ => SslMode.Prefer,
                    },
                };
                if (c.Database.Length > 0) pg.Database = c.Database;
                if (!string.IsNullOrEmpty(password)) pg.Password = password;
                return pg.ConnectionString;
            case SqlEngine.MySql:
                var my = new MySqlConnectionStringBuilder
                {
                    Server = host,
                    Port = (uint)port,
                    UserID = c.User,
                    ApplicationName = "Crew",
                    ConnectionTimeout = ConnectTimeout,
                    DefaultCommandTimeout = 0,
                    Pooling = false,
                    AllowUserVariables = true, // scripts that SET @x
                    ConvertZeroDateTime = true,
                    SslMode = c.Ssl switch
                    {
                        SqlSsl.Disable => MySqlSslMode.None,
                        SqlSsl.Require => MySqlSslMode.Required,
                        SqlSsl.VerifyFull => MySqlSslMode.VerifyFull,
                        _ => MySqlSslMode.Preferred,
                    },
                };
                if (c.Database.Length > 0) my.Database = c.Database;
                if (!string.IsNullOrEmpty(password)) my.Password = password;
                return my.ConnectionString;
            case SqlEngine.SqlServer:
                var ms = new SqlConnectionStringBuilder
                {
                    DataSource = c.Port > 0 && c.Port != 1433 ? $"{host},{c.Port}" : host,
                    ApplicationName = "Crew",
                    ConnectTimeout = ConnectTimeout,
                    CommandTimeout = 0,
                    Pooling = false,
                    // A dev server's certificate is its own: trusted unless Verify is picked.
                    Encrypt = c.Ssl == SqlSsl.Disable ? SqlConnectionEncryptOption.Optional : SqlConnectionEncryptOption.Mandatory,
                    TrustServerCertificate = c.Ssl != SqlSsl.VerifyFull,
                };
                if (c.Database.Length > 0) ms.InitialCatalog = c.Database;
                if (c.User.Length > 0)
                {
                    ms.UserID = c.User;
                    if (!string.IsNullOrEmpty(password)) ms.Password = password;
                }
                else ms.IntegratedSecurity = true; // no user: Windows sign-in
                if (readOnly) ms.ApplicationIntent = ApplicationIntent.ReadOnly;
                return ms.ConnectionString;
            default:
                var file = SqliteFile(c, repo);
                var lite = new SqliteConnectionStringBuilder
                {
                    DataSource = file,
                    Mode = file == ":memory:" ? SqliteOpenMode.Memory : readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite,
                    Pooling = false,
                };
                return lite.ConnectionString;
        }
    }

    /// <summary>A new, closed connection to <paramref name="c"/>.</summary>
    public static DbConnection Create(SqlConnectionInfo c, string? password, string repo, bool readOnly) => Create(c.Engine, ConnectionString(c, password, repo, readOnly));

    public static DbConnection Create(SqlEngine engine, string connectionString) => engine switch
    {
        SqlEngine.PostgreSql => new NpgsqlConnection(connectionString),
        SqlEngine.MySql => new MySqlConnection(connectionString),
        SqlEngine.SqlServer => new SqlConnection(connectionString),
        _ => new SqliteConnection(connectionString),
    };

    /// <summary>The session can't write from here on (PostgreSQL, MySQL; the others at connect).</summary>
    public static async Task ReadOnlyAsync(DbConnection connection, SqlEngine engine, CancellationToken ct)
    {
        var sql = engine switch
        {
            SqlEngine.PostgreSql => "SET SESSION CHARACTERISTICS AS TRANSACTION READ ONLY",
            SqlEngine.MySql => "SET SESSION TRANSACTION READ ONLY",
            _ => null,
        };
        if (sql is null) return;
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The server's own messages (NOTICE, PRINT, warnings) as they come.</summary>
    public static void Listen(DbConnection connection, Action<string> said)
    {
        switch (connection)
        {
            case NpgsqlConnection pg:
                pg.Notice += (_, e) => said(e.Notice.MessageText);
                break;
            case SqlConnection ms:
                ms.InfoMessage += (_, e) => said(e.Message);
                break;
            case MySqlConnection my:
                my.InfoMessage += (_, e) => { foreach (var w in e.Errors) said(w.Message); };
                break;
        }
    }

    /// <summary>
    /// Stops what's running on a SQLite connection (its driver doesn't stop on a cancelled token once a statement
    /// runs). The other drivers stop on the token themselves.
    /// </summary>
    public static void Interrupt(DbConnection connection)
    {
        if (connection is SqliteConnection { Handle: { } handle })
            SQLitePCL.raw.sqlite3_interrupt(handle);
    }

    /// <summary>The server's line for an error inside <paramref name="statement"/>, as a line of the file (null: it doesn't say).</summary>
    public static int? ErrorLine(Exception e, SqlStatement statement)
    {
        switch (e)
        {
            case PostgresException { Position: > 0 } pg:
                var at = Math.Min(pg.Position - 1, statement.Text.Length);
                return statement.Line + statement.Text[..at].Count(c => c == '\n');
            case SqlException { LineNumber: > 0 } ms:
                return statement.Line + ms.LineNumber - 1;
            default:
                return null;
        }
    }

    /// <summary>An error's text for people: PostgreSQL's with its detail and hint.</summary>
    public static string Describe(Exception e) => e switch
    {
        PostgresException pg => pg.MessageText + (pg.Detail is { Length: > 0 } d ? " · " + d : "") + (pg.Hint is { Length: > 0 } h ? " · Hint: " + h : ""),
        _ => e.Message.Trim(),
    };

    /// <summary>Connects and asks the server who it is (Test in the connection form). The version, or the error.</summary>
    public static async Task<(bool Ok, string Text)> TestAsync(SqlConnectionInfo c, string? password, string repo, CancellationToken ct)
    {
        try
        {
            await using var conn = Create(c, password, repo, readOnly: true);
            await conn.OpenAsync(ct);
            var version = conn.ServerVersion;
            return (true, $"{SqlConnectionInfo.EngineName(c.Engine)} {version}".Trim());
        }
        catch (Exception e) when (e is DbException or InvalidOperationException or IOException or TimeoutException or ArgumentException or System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException)
        {
            return (false, Describe(e));
        }
    }
}
