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
    /// The connection string for <paramref name="c"/>. Read only: SQLite opens the file read-only; PostgreSQL and MySQL
    /// are set read-only once connected (<see cref="ReadOnlyAsync"/>, <see cref="BeginAsync"/>). SQL Server has no
    /// read-only session: its Read only is the run's transaction, rolled back (<see cref="SqlGuard"/>). A SQLite file
    /// that isn't there is an error, not a new empty database. A Prod connection left on Default SSL verifies the
    /// server's certificate (<see cref="SslOf"/>).
    /// </summary>
    public static string ConnectionString(SqlConnectionInfo c, string? password, string repo, bool readOnly)
    {
        var port = c.Port > 0 ? c.Port : SqlConnectionInfo.DefaultPort(c.Engine);
        var host = c.Host.Trim().Length > 0 ? c.Host.Trim() : "localhost";
        var ssl = SslOf(c);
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
                    SslMode = ssl switch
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
                    SslMode = ssl switch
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
                    // A dev server's certificate is its own: trusted unless Verify is picked (or it's Prod).
                    Encrypt = ssl == SqlSsl.Disable ? SqlConnectionEncryptOption.Optional : SqlConnectionEncryptOption.Mandatory,
                    TrustServerCertificate = ssl != SqlSsl.VerifyFull,
                };
                if (c.Database.Length > 0) ms.InitialCatalog = c.Database;
                if (c.User.Length > 0)
                {
                    ms.UserID = c.User;
                    if (!string.IsNullOrEmpty(password)) ms.Password = password;
                }
                else ms.IntegratedSecurity = true; // no user: Windows sign-in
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

    /// <summary>The SSL a connection uses: its own, but Default on a Prod connection verifies the server (Dev keeps the engine's own).</summary>
    public static SqlSsl SslOf(SqlConnectionInfo c) => c.Ssl == SqlSsl.Default && c.IsProd ? SqlSsl.VerifyFull : c.Ssl;

    /// <summary>A new, closed connection to <paramref name="c"/>.</summary>
    public static DbConnection Create(SqlConnectionInfo c, string? password, string repo, bool readOnly) => Create(c.Engine, ConnectionString(c, password, repo, readOnly));

    public static DbConnection Create(SqlEngine engine, string connectionString) => engine switch
    {
        SqlEngine.PostgreSql => new NpgsqlConnection(connectionString),
        SqlEngine.MySql => new MySqlConnection(connectionString),
        SqlEngine.SqlServer => new SqlConnection(connectionString),
        _ => new SqliteConnection(connectionString),
    };

    /// <summary>
    /// The run's transaction (Roll back, Read only). Read only: MySQL's is START TRANSACTION READ ONLY; PostgreSQL's
    /// runs SET TRANSACTION READ ONLY first, then a query, which takes the transaction's snapshot: from then on
    /// PostgreSQL refuses SET TRANSACTION READ WRITE ("must be set before any query").
    /// </summary>
    public static async Task<DbTransaction> BeginAsync(DbConnection connection, SqlEngine engine, bool readOnly, CancellationToken ct)
    {
        if (readOnly && connection is MySqlConnection my) return await my.BeginTransactionAsync(System.Data.IsolationLevel.Unspecified, isReadOnly: true, ct);
        var tx = await connection.BeginTransactionAsync(ct);
        if (readOnly && engine == SqlEngine.PostgreSql)
        {
            await using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SET TRANSACTION READ ONLY";
            await cmd.ExecuteNonQueryAsync(ct);
            cmd.CommandText = "SELECT 1";
            await cmd.ExecuteScalarAsync(ct);
        }
        return tx;
    }

    /// <summary>
    /// Whether the run's transaction is still open after a statement (false: the script ended it, by a COMMIT or
    /// ROLLBACK the guard couldn't see, in a procedure or dynamic SQL); null: this engine can't tell. SQL Server:
    /// @@TRANCOUNT; MySQL (MariaDB): @@in_transaction; SQLite: its autocommit flag. PostgreSQL can't end it from a
    /// procedure inside a transaction block, and its own COMMIT, END … are skipped.
    /// </summary>
    public static async Task<bool?> InTransactionAsync(DbConnection connection, DbTransaction tx, SqlEngine engine, CancellationToken ct)
    {
        if (tx.Connection is null) return false; // the driver saw it end (SqlClient)
        if (engine == SqlEngine.Sqlite) return connection is SqliteConnection { Handle: { } handle } ? SQLitePCL.raw.sqlite3_get_autocommit(handle) == 0 : null;
        var sql = engine switch
        {
            SqlEngine.SqlServer => "SELECT @@TRANCOUNT",
            SqlEngine.MySql => "SELECT @@in_transaction",
            _ => null,
        };
        if (sql is null) return null;
        try
        {
            await using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            return await cmd.ExecuteScalarAsync(ct) is { } value and not DBNull ? Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture) > 0 : null;
        }
        catch (DbException) when (engine == SqlEngine.MySql) { return null; } // MySQL itself has no @@in_transaction (MariaDB has)
    }

    /// <summary>
    /// SQL Server, after an error in <paramref name="batch"/>: how the run's transaction ended, or null while it's still
    /// open (the run rolls it back itself) or SQL Server can't be asked for another reason. The connection broke
    /// (<see cref="Broke"/>): it can't be asked; else @@TRANCOUNT and XACT_ABORT say (<see cref="HowItEnded"/>).
    /// </summary>
    public static async Task<SqlServerEnd?> EndedWithErrorAsync(DbConnection connection, DbTransaction tx, SqlEngine engine, Exception error, string batch)
    {
        if (engine != SqlEngine.SqlServer) return null;
        if (Broke(connection.State, (error as SqlException)?.Class)) return SqlServerEnd.Broken;
        if (tx.Connection is not null) return null; // SqlClient lets go of a transaction the server ended
        try
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT @@TRANCOUNT, CASE WHEN @@OPTIONS & 16384 <> 0 THEN 1 ELSE 0 END"; // 16384: XACT_ABORT
            await using var reader = await cmd.ExecuteReaderAsync(CancellationToken.None);
            if (!await reader.ReadAsync(CancellationToken.None)) return null;
            return HowItEnded((error as SqlException)?.Number, reader.GetInt32(1) == 1, reader.GetInt32(0), batch);
        }
        catch (Exception e) when (e is DbException or InvalidOperationException)
        {
            return Broke(connection.State, (e as SqlException)?.Class) ? SqlServerEnd.Broken : null; // can't say
        }
    }

    /// <summary>
    /// How SQL Server's run transaction ended with an error in <paramref name="batch"/>, null when it's still open
    /// (@@TRANCOUNT above 0). The deadlock's victim (1205): the server rolled it back, and a CATCH block that writes ran
    /// outside it after (<see cref="SqlGuard.CatchWrites"/>). An error under XACT_ABORT ON: the server rolled it back,
    /// unless the batch can end it itself (<see cref="SqlGuard.EndsItself"/>: its own ROLLBACK, as the CATCH template has,
    /// or an EXEC). Anything else: the script ended it.
    /// </summary>
    public static SqlServerEnd? HowItEnded(int? error, bool xactAbort, long tranCount, string batch)
    {
        if (tranCount > 0) return null;
        if (error == 1205) return SqlGuard.CatchWrites(batch) ? SqlServerEnd.ServerThenCatch : SqlServerEnd.Server;
        if (error is not null && xactAbort && !SqlGuard.EndsItself(batch)) return SqlServerEnd.Server;
        return SqlServerEnd.Script;
    }

    /// <summary>Whether a SQL Server connection broke with <paramref name="error"/> (<see cref="Broke(System.Data.ConnectionState, byte?)"/>).</summary>
    public static bool Broke(DbConnection connection, Exception error) => Broke(connection.State, (error as SqlException)?.Class);

    /// <summary>Whether a SQL Server connection broke with an error: closed or broken, or an error of class 20 or more (which closes it).</summary>
    public static bool Broke(System.Data.ConnectionState state, byte? errorClass) =>
        state is System.Data.ConnectionState.Broken or System.Data.ConnectionState.Closed || errorClass >= 20;

    /// <summary>
    /// After a rollback that failed because the script ended the transaction: SQLite's driver still holds it and
    /// won't close the connection (the file stays open), so it's given an empty one to roll back.
    /// </summary>
    public static void Release(DbConnection connection, DbTransaction tx)
    {
        if (connection is not SqliteConnection { Handle: { } handle } || SQLitePCL.raw.sqlite3_get_autocommit(handle) == 0) return;
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = (SqliteTransaction)tx;
            cmd.CommandText = "BEGIN";
            cmd.ExecuteNonQuery();
            tx.Rollback();
        }
        catch (Exception e) when (e is SqliteException or InvalidOperationException) { /* closed already */ }
    }

    /// <summary>The session can't write from here on (PostgreSQL, MySQL; SQLite at connect; SQL Server has no such mode).</summary>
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

    /// <summary>
    /// Whether the rest of a result the row limit cut is stopped on the server rather than read to the end to close
    /// it: MySQL (KILL QUERY, which MySqlConnector guards); SQL Server (an attention) and PostgreSQL only outside a
    /// transaction (there a cancel aborts PostgreSQL's, and an attention under XACT_ABORT ON rolls SQL Server's back).
    /// Only for a plain read whose only query is its last statement (<see cref="SqlScript.EndsWithItsOnlyQuery"/>).
    /// </summary>
    public static bool StopsTheRest(SqlEngine engine, bool inTransaction) => engine switch
    {
        SqlEngine.MySql => true,
        // In a transaction, a cancel aborts it on PostgreSQL; on SQL Server an attention under XACT_ABORT ON rolls it back.
        SqlEngine.SqlServer or SqlEngine.PostgreSql => !inTransaction,
        _ => false, // SQLite reads rows only as they're asked for
    };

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
    /// <summary>
    /// What lists a server's databases (the connection form's Database suggestions): null for SQLite, a file. Only those
    /// the user can open, without the server's own (<see cref="SystemDatabase"/>).
    /// </summary>
    public static string? DatabasesQuery(SqlEngine e) => e switch
    {
        SqlEngine.PostgreSql => "SELECT datname FROM pg_database WHERE NOT datistemplate AND datallowconn ORDER BY datname",
        SqlEngine.MySql => "SHOW DATABASES",
        SqlEngine.SqlServer => "SELECT name FROM sys.databases WHERE HAS_DBACCESS(name) = 1 ORDER BY name",
        _ => null,
    };

    /// <summary>The database a listing connects to (one every server has), so a wrong or empty Database doesn't stop it.</summary>
    public static string ServerDatabase(SqlEngine e) => e switch
    {
        SqlEngine.PostgreSql => "postgres",
        SqlEngine.SqlServer => "master",
        _ => "",
    };

    private static readonly HashSet<string> MySqlOwn = new(StringComparer.OrdinalIgnoreCase) { "information_schema", "performance_schema", "mysql", "sys" };
    private static readonly HashSet<string> SqlServerOwn = new(StringComparer.OrdinalIgnoreCase) { "master", "tempdb", "model", "msdb" };

    /// <summary>The server's own bookkeeping databases, left out of the suggestions.</summary>
    public static bool SystemDatabase(SqlEngine e, string name) => e switch
    {
        SqlEngine.MySql => MySqlOwn.Contains(name),
        SqlEngine.SqlServer => SqlServerOwn.Contains(name),
        _ => false,
    };

    /// <summary>
    /// The databases on <paramref name="c"/>'s server, read-only, connecting to <see cref="ServerDatabase"/>: the names,
    /// or why it couldn't (one line).
    /// </summary>
    public static async Task<(IReadOnlyList<string> Names, string? Error)> DatabasesAsync(SqlConnectionInfo c, string? password, string repo, CancellationToken ct)
    {
        if (DatabasesQuery(c.Engine) is not { } query) return ([], null);
        var server = c.Copy();
        server.Database = ServerDatabase(c.Engine);
        try
        {
            await using var conn = Create(server, password, repo, readOnly: true);
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = query;
            var names = new List<string>();
            await using (var reader = await cmd.ExecuteReaderAsync(ct))
                while (await reader.ReadAsync(ct))
                    if (!reader.IsDBNull(0) && reader.GetValue(0)?.ToString() is { Length: > 0 } name && !SystemDatabase(c.Engine, name)) names.Add(name);
            return (names.Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(), null);
        }
        catch (Exception e) when (e is DbException or InvalidOperationException or IOException or TimeoutException or ArgumentException or System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException)
        {
            return ([], Describe(e));
        }
    }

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
