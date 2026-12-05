using System.Globalization;
using System.Text.Json;
using Crew.Core.Jira;
using Microsoft.Data.Sqlite;

namespace Crew.Core.State;

/// <summary>Crew's persistent state in SQLite. One open connection, calls serialized with a lock.</summary>
public sealed class StateStore : IDisposable
{
    public const int FeedLimit = 500;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SqliteConnection _db;
    private readonly object _lock = new();

    public StateStore(string connectionString)
    {
        _db = new SqliteConnection(connectionString);
        _db.Open();
        Exec("""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS kv(k TEXT PRIMARY KEY, v TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS seen(history_id TEXT PRIMARY KEY, at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS events(id INTEGER PRIMARY KEY AUTOINCREMENT, history_id TEXT NOT NULL,
                kind TEXT NOT NULL, at TEXT NOT NULL, json TEXT NOT NULL, UNIQUE(history_id, kind, json));
            CREATE INDEX IF NOT EXISTS events_at ON events(at);
            CREATE TABLE IF NOT EXISTS board(id INTEGER PRIMARY KEY CHECK (id = 1), json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS brief(id INTEGER PRIMARY KEY CHECK (id = 1), json TEXT NOT NULL,
                provider TEXT NOT NULL, model TEXT NOT NULL, at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS actions_taken(id INTEGER PRIMARY KEY AUTOINCREMENT, target TEXT NOT NULL,
                kind TEXT NOT NULL, note TEXT NOT NULL, url TEXT, at TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS actions_taken_target ON actions_taken(target, at);
            CREATE TABLE IF NOT EXISTS ai_cache(k TEXT PRIMARY KEY, fingerprint TEXT NOT NULL, json TEXT NOT NULL, at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS model_health(model TEXT PRIMARY KEY, state TEXT NOT NULL, until TEXT, reason TEXT NOT NULL, at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS notifications(id INTEGER PRIMARY KEY AUTOINCREMENT, title TEXT NOT NULL, body TEXT NOT NULL,
                model TEXT, at TEXT NOT NULL, dismissed INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS toasts(id INTEGER PRIMARY KEY AUTOINCREMENT, title TEXT NOT NULL, body TEXT NOT NULL,
                issue_key TEXT, at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS decisions(id INTEGER PRIMARY KEY AUTOINCREMENT, toast_id INTEGER, kind TEXT NOT NULL,
                title TEXT NOT NULL, issue_key TEXT, model TEXT NOT NULL, answer TEXT, confidence REAL, action TEXT, error TEXT, at TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS decisions_toast ON decisions(toast_id);
            """);
        // Inbox read marks (added later): what was already seen before this column existed counts as read.
        try
        {
            Exec("ALTER TABLE toasts ADD COLUMN read INTEGER NOT NULL DEFAULT 0");
            using var cmd = Cmd("UPDATE toasts SET read = 1 WHERE id <= $seen", ("$seen", InboxSeen()));
            cmd.ExecuteNonQuery();
        }
        catch (SqliteException) { } // already there
    }

    public record SentToast(long Id, string Title, string Body, string? IssueKey, DateTimeOffset At, bool Read = false);

    /// <summary>Marks one Inbox notification read (opened), or all of them when <paramref name="id"/> is null.</summary>
    public void MarkToastRead(long? id)
    {
        lock (_lock)
        {
            using var cmd = id is { } one ? Cmd("UPDATE toasts SET read = 1 WHERE id = $id", ("$id", one)) : Cmd("UPDATE toasts SET read = 1 WHERE read = 0");
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Keeps a Windows notification Crew showed, for the Inbox (the last 30 days are kept).</summary>
    /// <returns>The kept notification's id, so a click on its Windows toast can mark this one read.</returns>
    public long AddToast(string title, string body, string? issueKey, DateTimeOffset at)
    {
        lock (_lock)
        {
            using var cmd = Cmd("INSERT INTO toasts(title, body, issue_key, at) VALUES ($t, $b, $k, $at) RETURNING id",
                ("$t", title), ("$b", body), ("$k", string.IsNullOrWhiteSpace(issueKey) ? DBNull.Value : issueKey), ("$at", Time(at)));
            var id = Convert.ToInt64(cmd.ExecuteScalar());
            using var prune = Cmd("DELETE FROM toasts WHERE at < $cut", ("$cut", Time(at.AddDays(-30))));
            prune.ExecuteNonQuery();
            return id;
        }
    }

    /// <summary>The notifications Crew showed, newest first.</summary>
    public IReadOnlyList<SentToast> Toasts(int limit = 300)
    {
        lock (_lock)
        {
            using var cmd = Cmd("SELECT id, title, body, issue_key, at, read FROM toasts ORDER BY id DESC LIMIT $n", ("$n", limit));
            using var r = cmd.ExecuteReader();
            var list = new List<SentToast>();
            while (r.Read()) list.Add(new SentToast(r.GetInt64(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), ParseTime(r.GetString(4)), r.GetInt64(5) != 0));
            return list;
        }
    }

    /// <summary>
    /// One decision the decision model made about a broadcast signal (or tried to: <see cref="Error"/>). Action is
    /// what Crew did (null: nothing, e.g. not sure enough); ToastId the Inbox notification it applied to.
    /// </summary>
    public record Decision(long Id, long? ToastId, string Kind, string Title, string? IssueKey, string Model, string? Answer,
        double? Confidence, string? Action, string? Error, DateTimeOffset At);

    /// <summary>Logs a decision (the last 30 days are kept).</summary>
    public long AddDecision(Decision d)
    {
        lock (_lock)
        {
            using var cmd = Cmd("""
                INSERT INTO decisions(toast_id, kind, title, issue_key, model, answer, confidence, action, error, at)
                VALUES ($toast, $kind, $title, $key, $model, $answer, $conf, $action, $error, $at) RETURNING id
                """,
                ("$toast", (object?)d.ToastId ?? DBNull.Value), ("$kind", d.Kind), ("$title", d.Title),
                ("$key", string.IsNullOrWhiteSpace(d.IssueKey) ? DBNull.Value : d.IssueKey), ("$model", d.Model),
                ("$answer", (object?)d.Answer ?? DBNull.Value), ("$conf", (object?)d.Confidence ?? DBNull.Value),
                ("$action", (object?)d.Action ?? DBNull.Value), ("$error", (object?)d.Error ?? DBNull.Value), ("$at", Time(d.At)));
            var id = Convert.ToInt64(cmd.ExecuteScalar());
            using var prune = Cmd("DELETE FROM decisions WHERE at < $cut", ("$cut", Time(d.At.AddDays(-30))));
            prune.ExecuteNonQuery();
            return id;
        }
    }

    /// <summary>The decisions logged, newest first.</summary>
    public IReadOnlyList<Decision> Decisions(int limit = 100)
    {
        lock (_lock)
        {
            using var cmd = Cmd("SELECT id, toast_id, kind, title, issue_key, model, answer, confidence, action, error, at FROM decisions ORDER BY id DESC LIMIT $n", ("$n", limit));
            using var r = cmd.ExecuteReader();
            var list = new List<Decision>();
            while (r.Read())
                list.Add(new Decision(r.GetInt64(0), r.IsDBNull(1) ? null : r.GetInt64(1), r.GetString(2), r.GetString(3),
                    r.IsDBNull(4) ? null : r.GetString(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6),
                    r.IsDBNull(7) ? null : r.GetDouble(7), r.IsDBNull(8) ? null : r.GetString(8), r.IsDBNull(9) ? null : r.GetString(9),
                    ParseTime(r.GetString(10))));
            return list;
        }
    }

    /// <summary>The action decided for each Inbox notification a decision applied to (notification id → action key).</summary>
    public IReadOnlyDictionary<long, string> DecidedToasts()
    {
        lock (_lock)
        {
            using var cmd = Cmd("SELECT toast_id, action FROM decisions WHERE toast_id IS NOT NULL AND action IS NOT NULL ORDER BY id");
            using var r = cmd.ExecuteReader();
            var map = new Dictionary<long, string>();
            while (r.Read()) map[r.GetInt64(0)] = r.GetString(1);
            return map;
        }
    }

    /// <summary>
    /// Records that the lead acted on an action card. <paramref name="target"/> is an issue key ("PROJ-24")
    /// or "person:{name}" for cards about a person. Kind: "comment" or "done".
    /// </summary>
    public void RecordAction(string target, string kind, string note, string? url, DateTimeOffset at)
    {
        lock (_lock)
        {
            using var cmd = Cmd("INSERT INTO actions_taken(target, kind, note, url, at) VALUES ($t, $k, $n, $u, $at)",
                ("$t", target.ToUpperInvariant()), ("$k", kind), ("$n", note), ("$u", (object?)url ?? DBNull.Value), ("$at", Time(at)));
            cmd.ExecuteNonQuery();
            using var prune = Cmd("DELETE FROM actions_taken WHERE at < $cut", ("$cut", Time(at.AddDays(-90))));
            prune.ExecuteNonQuery();
        }
    }

    public Crew.Core.Ai.ModelState? GetModelState(string modelId)
    {
        lock (_lock)
        {
            using var cmd = Cmd("SELECT model, state, until, reason, at FROM model_health WHERE model = $m", ("$m", modelId));
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadModelState(r) : null;
        }
    }

    public IReadOnlyList<Crew.Core.Ai.ModelState> ModelStates()
    {
        lock (_lock)
        {
            using var cmd = Cmd("SELECT model, state, until, reason, at FROM model_health ORDER BY model");
            using var r = cmd.ExecuteReader();
            var list = new List<Crew.Core.Ai.ModelState>();
            while (r.Read()) list.Add(ReadModelState(r));
            return list;
        }
    }

    public void SetModelState(Crew.Core.Ai.ModelState s)
    {
        lock (_lock)
        {
            using var cmd = Cmd("INSERT OR REPLACE INTO model_health(model, state, until, reason, at) VALUES ($m, $s, $u, $r, $at)",
                ("$m", s.ModelId), ("$s", s.State), ("$u", s.Until is { } u ? Time(u) : DBNull.Value), ("$r", s.Reason), ("$at", Time(s.At)));
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Re-enables a model (clears its lock or disabled state).</summary>
    public void ClearModelState(string modelId)
    {
        lock (_lock)
        {
            using var cmd = Cmd("DELETE FROM model_health WHERE model = $m", ("$m", modelId));
            cmd.ExecuteNonQuery();
        }
    }

    private static Crew.Core.Ai.ModelState ReadModelState(SqliteDataReader r) =>
        new(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : ParseTime(r.GetString(2)), r.GetString(3), ParseTime(r.GetString(4)));

    public record Notification(long Id, string Title, string Body, string? Model, DateTimeOffset At);

    public long AddNotification(string title, string body, string? model, DateTimeOffset at)
    {
        lock (_lock)
        {
            using var cmd = Cmd("INSERT INTO notifications(title, body, model, at) VALUES ($t, $b, $m, $at); SELECT last_insert_rowid();",
                ("$t", title), ("$b", body), ("$m", (object?)model ?? DBNull.Value), ("$at", Time(at)));
            var id = (long)cmd.ExecuteScalar()!;
            using var prune = Cmd("DELETE FROM notifications WHERE dismissed = 1 AND at < $cut", ("$cut", Time(at.AddDays(-30))));
            prune.ExecuteNonQuery();
            return id;
        }
    }

    /// <summary>Open (not dismissed) notifications, newest first.</summary>
    public IReadOnlyList<Notification> OpenNotifications()
    {
        lock (_lock)
        {
            using var cmd = Cmd("SELECT id, title, body, model, at FROM notifications WHERE dismissed = 0 ORDER BY id DESC");
            using var r = cmd.ExecuteReader();
            var list = new List<Notification>();
            while (r.Read()) list.Add(new Notification(r.GetInt64(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), ParseTime(r.GetString(4))));
            return list;
        }
    }

    public void DismissNotification(long id)
    {
        lock (_lock)
        {
            using var cmd = Cmd("UPDATE notifications SET dismissed = 1 WHERE id = $id", ("$id", id));
            cmd.ExecuteNonQuery();
        }
    }

    public void DismissAllNotifications()
    {
        lock (_lock)
        {
            using var cmd = Cmd("UPDATE notifications SET dismissed = 1 WHERE dismissed = 0");
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Forgets all saved AI answers (action cards and issue insights) so the next request asks the AI.</summary>
    public void ClearAiCache()
    {
        lock (_lock)
        {
            using var a = Cmd("DELETE FROM ai_cache");
            a.ExecuteNonQuery();
            using var b = Cmd("DELETE FROM brief");
            b.ExecuteNonQuery();
        }
    }

    /// <summary>Saves an AI answer under <paramref name="key"/> with the fingerprint of the request that produced it.</summary>
    public void SetCached(string key, string fingerprint, string json, DateTimeOffset at)
    {
        lock (_lock)
        {
            using var cmd = Cmd("INSERT OR REPLACE INTO ai_cache(k, fingerprint, json, at) VALUES ($k, $f, $j, $at)",
                ("$k", key), ("$f", fingerprint), ("$j", json), ("$at", Time(at)));
            cmd.ExecuteNonQuery();
            using var prune = Cmd("DELETE FROM ai_cache WHERE at < $cut", ("$cut", Time(at.AddDays(-14))));
            prune.ExecuteNonQuery();
        }
    }

    /// <summary>The saved answer for <paramref name="key"/> if its request fingerprint matches; else null.</summary>
    public (string Json, DateTimeOffset At)? GetCached(string key, string fingerprint)
    {
        lock (_lock)
        {
            using var cmd = Cmd("SELECT json, at FROM ai_cache WHERE k = $k AND fingerprint = $f", ("$k", key), ("$f", fingerprint));
            using var r = cmd.ExecuteReader();
            return r.Read() ? (r.GetString(0), ParseTime(r.GetString(1))) : null;
        }
    }

    /// <summary>The latest action taken on <paramref name="target"/> since <paramref name="since"/>, or null.</summary>
    public ActionTaken? LastAction(string target, DateTimeOffset since)
    {
        lock (_lock)
        {
            using var cmd = Cmd("SELECT target, kind, note, url, at FROM actions_taken WHERE target = $t AND at >= $s ORDER BY at DESC, id DESC LIMIT 1",
                ("$t", target.ToUpperInvariant()), ("$s", Time(since)));
            using var r = cmd.ExecuteReader();
            return r.Read() ? new ActionTaken(r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), ParseTime(r.GetString(4))) : null;
        }
    }

    /// <summary>All actions taken on <paramref name="target"/> since <paramref name="since"/>, newest first.</summary>
    public IReadOnlyList<ActionTaken> Actions(string target, DateTimeOffset since)
    {
        lock (_lock)
        {
            using var cmd = Cmd("SELECT target, kind, note, url, at FROM actions_taken WHERE target = $t AND at >= $s ORDER BY at DESC, id DESC",
                ("$t", target.ToUpperInvariant()), ("$s", Time(since)));
            using var r = cmd.ExecuteReader();
            var list = new List<ActionTaken>();
            while (r.Read()) list.Add(new ActionTaken(r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), ParseTime(r.GetString(4))));
            return list;
        }
    }

    public static StateStore OpenFile(string path) => new($"Data Source={path}");

    /// <summary>The newest Inbox notification the lead has seen (the bell's badge counts newer ones).</summary>
    public long InboxSeen() => GetKv("inboxSeen") is { } v && long.TryParse(v, out var id) ? id : 0;
    public void SetInboxSeen(long id) => SetKv("inboxSeen", id.ToString(CultureInfo.InvariantCulture));

    public DateTimeOffset? GetCursor() => GetKv("cursor") is { } v ? ParseTime(v) : null;
    public void SetCursor(DateTimeOffset at) => SetKv("cursor", Time(at));

    public DateOnly? LastDailyBrief() =>
        GetKv("lastDailyBrief") is { } v ? DateOnly.ParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
    public void SetLastDailyBrief(DateOnly d) => SetKv("lastDailyBrief", d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    public bool IsSeen(string historyId)
    {
        lock (_lock)
        {
            using var cmd = Cmd("SELECT 1 FROM seen WHERE history_id = $id", ("$id", historyId));
            return cmd.ExecuteScalar() != null;
        }
    }

    public void MarkSeen(IEnumerable<string> historyIds)
    {
        lock (_lock)
        {
            using var tx = _db.BeginTransaction();
            var now = Time(DateTimeOffset.UtcNow);
            foreach (var id in historyIds)
            {
                using var cmd = Cmd("INSERT OR REPLACE INTO seen(history_id, at) VALUES ($id, $at)", ("$id", id), ("$at", now));
                cmd.Transaction = tx;
                cmd.ExecuteNonQuery();
            }
            using (var prune = Cmd("DELETE FROM seen WHERE at < $cut", ("$cut", Time(DateTimeOffset.UtcNow.AddDays(-30)))))
            {
                prune.Transaction = tx;
                prune.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void AddEvents(IEnumerable<CrewEvent> events)
    {
        lock (_lock)
        {
            using var tx = _db.BeginTransaction();
            foreach (var e in events)
            {
                using var cmd = Cmd("INSERT OR IGNORE INTO events(history_id, kind, at, json) VALUES ($h, $k, $at, $j)",
                    ("$h", e.HistoryId), ("$k", e.Kind.ToString()), ("$at", Time(e.At)), ("$j", JsonSerializer.Serialize(e, Json)));
                cmd.Transaction = tx;
                cmd.ExecuteNonQuery();
            }
            using (var trim = Cmd($"DELETE FROM events WHERE id NOT IN (SELECT id FROM events ORDER BY at DESC, id DESC LIMIT {FeedLimit})"))
            {
                trim.Transaction = tx;
                trim.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<CrewEvent> RecentEvents(int limit, DateTimeOffset? since = null)
    {
        lock (_lock)
        {
            using var cmd = since is null
                ? Cmd("SELECT json FROM events ORDER BY at DESC, id DESC LIMIT $n", ("$n", limit))
                : Cmd("SELECT json FROM events WHERE at >= $s ORDER BY at DESC, id DESC LIMIT $n", ("$n", limit), ("$s", Time(since.Value)));
            using var r = cmd.ExecuteReader();
            var list = new List<CrewEvent>();
            while (r.Read()) list.Add(JsonSerializer.Deserialize<CrewEvent>(r.GetString(0), Json)!);
            return list;
        }
    }

    public void SaveBoard(IReadOnlyList<JiraIssue> board)
    {
        lock (_lock)
        {
            using var cmd = Cmd("INSERT OR REPLACE INTO board(id, json) VALUES (1, $j)", ("$j", JsonSerializer.Serialize(board, Json)));
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<JiraIssue> LoadBoard()
    {
        lock (_lock)
        {
            using var cmd = Cmd("SELECT json FROM board WHERE id = 1");
            return cmd.ExecuteScalar() is string j ? JsonSerializer.Deserialize<List<JiraIssue>>(j, Json)! : [];
        }
    }

    public void SaveBrief(string json, string provider, string model, DateTimeOffset at)
    {
        lock (_lock)
        {
            using var cmd = Cmd("INSERT OR REPLACE INTO brief(id, json, provider, model, at) VALUES (1, $j, $p, $m, $at)",
                ("$j", json), ("$p", provider), ("$m", model), ("$at", Time(at)));
            cmd.ExecuteNonQuery();
        }
    }

    public (string Json, string Provider, string Model, DateTimeOffset At)? LoadBrief()
    {
        lock (_lock)
        {
            using var cmd = Cmd("SELECT json, provider, model, at FROM brief WHERE id = 1");
            using var r = cmd.ExecuteReader();
            return r.Read() ? (r.GetString(0), r.GetString(1), r.GetString(2), ParseTime(r.GetString(3))) : null;
        }
    }

    public void Dispose() => _db.Dispose();

    private string? GetKv(string k)
    {
        lock (_lock)
        {
            using var cmd = Cmd("SELECT v FROM kv WHERE k = $k", ("$k", k));
            return cmd.ExecuteScalar() as string;
        }
    }

    private void SetKv(string k, string v)
    {
        lock (_lock)
        {
            using var cmd = Cmd("INSERT OR REPLACE INTO kv(k, v) VALUES ($k, $v)", ("$k", k), ("$v", v));
            cmd.ExecuteNonQuery();
        }
    }

    private void Exec(string sql)
    {
        using var cmd = Cmd(sql);
        cmd.ExecuteNonQuery();
    }

    private SqliteCommand Cmd(string sql, params (string Name, object Value)[] args)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        return cmd;
    }

    // Fixed-width UTC ISO-8601 so string comparison orders correctly.
    private static string Time(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
    private static DateTimeOffset ParseTime(string s) =>
        DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
}
