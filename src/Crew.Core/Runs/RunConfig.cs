using System.Text.Json;
using System.Text.Json.Serialization;
using Crew.Core.Sql;

namespace Crew.Core.Runs;

/// <summary>What runs a file: its type's program (or a database, for .sql).</summary>
public static class RunKinds
{
    public const string Python = "python", Node = "node", PowerShell = "powershell", Cmd = "cmd", Shell = "shell", Go = "go", Rust = "rust", Sql = "sql";

    /// <summary>The kind a file runs as, by its extension (null: Crew doesn't run it).</summary>
    public static string? Of(string rel) => Path.GetExtension(rel).ToLowerInvariant() switch
    {
        ".py" => Python,
        ".js" or ".mjs" or ".cjs" or ".ts" or ".mts" or ".cts" => Node,
        ".ps1" => PowerShell,
        ".bat" or ".cmd" => Cmd,
        ".sh" => Shell,
        ".go" => Go,
        ".rs" => Rust,
        ".sql" => Sql,
        _ => null,
    };

    public static string Label(string kind) => kind switch
    {
        Python => "Python",
        Node => "Node",
        PowerShell => "PowerShell",
        Cmd => "Batch",
        Shell => "Shell",
        Go => "Go",
        Rust => "Rust",
        Sql => "SQL",
        _ => kind,
    };
}

/// <summary>How a .sql file runs from the editor: the selection, else the statement at the cursor (Auto); or the whole script.</summary>
public enum SqlRunMode { Auto, Script }

/// <summary>
/// One way to run a file of the repo (the Git tab's Run configuration tab): its program and what it's given, or for a
/// .sql file the database and how. A file can have several; the one used last is what plain Run uses. Kept in Crew's
/// local state (<see cref="RunConfigStore"/>), never in the repo; no secret is ever in it.
/// </summary>
public sealed class RunConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "";
    /// <summary>The file, from the repo's top with "/".</summary>
    public string File { get; set; } = "";
    public string Kind { get; set; } = "";

    // ---- A program's run ----
    /// <summary>
    /// What runs it: Python's interpreter (a full path, or "python" from PATH); Node's "node" or "tsx" (or a path);
    /// PowerShell's "powershell" or "pwsh"; Shell's bash. Empty: the kind's own.
    /// </summary>
    public string Interpreter { get; set; } = "";
    /// <summary>A Python test file: "pytest", "unittest" or "none" (run as a script).</summary>
    public string TestRunner { get; set; } = "";
    /// <summary>Arguments after the file, as typed (cmd syntax).</summary>
    public string Args { get; set; } = "";
    /// <summary>The folder it runs in, from the repo's top ("" the repo).</summary>
    public string WorkDir { get; set; } = "";
    /// <summary>.env files read into its environment, in order (from the repo's top).</summary>
    public List<string> EnvFiles { get; set; } = [];
    /// <summary>More environment variables (after the files: they win).</summary>
    public Dictionary<string, string> Env { get; set; } = new(StringComparer.Ordinal);

    // ---- A .sql file's run ----
    /// <summary>The repo's connection it runs on (<see cref="SqlConnectionInfo.Id"/>).</summary>
    public string Connection { get; set; } = "";
    public SqlRunMode Mode { get; set; }
    public int RowLimit { get; set; } = 500;
    /// <summary>Roll back at the end instead of committing each statement.</summary>
    public bool Rollback { get; set; }
    /// <summary>A statement running longer is stopped (0: no limit).</summary>
    public int TimeoutSeconds { get; set; }

    /// <summary>When it last ran: the file's newest is its default.</summary>
    public DateTimeOffset? LastUsed { get; set; }

    public RunConfig Copy()
    {
        var c = (RunConfig)MemberwiseClone();
        c.EnvFiles = [.. EnvFiles];
        c.Env = new Dictionary<string, string>(Env, StringComparer.Ordinal);
        return c;
    }
}

/// <summary>A repo's run configurations, database connections and Project settings.</summary>
public sealed class RepoRuns
{
    public List<RunConfig> Configs { get; set; } = [];
    public List<SqlConnectionInfo> Connections { get; set; } = [];
    /// <summary>The Git tab's Project settings for the repo (its runs' defaults, environment, formatter …).</summary>
    public Projects.ProjectSettings Project { get; set; } = new();
    /// <summary>
    /// A Project settings Save whose secrets aren't all where <see cref="Project"/> says yet (names only, never a value):
    /// runs read through it, and the tab finishes it when it opens (<see cref="Projects.ProjectSecrets"/>). Null: none.
    /// </summary>
    public Projects.SecretSave? SecretSave { get; set; }

    public SqlConnectionInfo? ConnectionOf(RunConfig c) => Connections.FirstOrDefault(x => x.Id == c.Connection);

    /// <summary>The file's configurations, the one used last first (never used: as made).</summary>
    public IReadOnlyList<RunConfig> For(string file) =>
        Configs.Where(c => string.Equals(c.File, file, StringComparison.OrdinalIgnoreCase))
            .Select((c, i) => (c, i))
            .OrderByDescending(x => x.c.LastUsed ?? DateTimeOffset.MinValue).ThenBy(x => x.i)
            .Select(x => x.c).ToList();

    /// <summary>
    /// The database a .sql file works on: its own SQL configuration used last, else the repository's SQL configuration
    /// used last (a new file has none of its own yet), with its connection. Null: no SQL configuration with a connection.
    /// </summary>
    public (RunConfig Config, SqlConnectionInfo Connection)? SqlFor(string file)
    {
        var own = For(file).Where(c => c.Kind == RunKinds.Sql).Select(c => (c, x: ConnectionOf(c))).FirstOrDefault(p => p.x is not null);
        if (own.x is { } mine) return (own.c, mine);
        var any = Configs.Where(c => c.Kind == RunKinds.Sql).Select((c, i) => (c, i, x: ConnectionOf(c))).Where(p => p.x is not null)
            .OrderByDescending(p => p.c.LastUsed ?? DateTimeOffset.MinValue).ThenBy(p => p.i).FirstOrDefault();
        return any.x is { } theirs ? (any.c, theirs) : null;
    }

    /// <summary>What plain Run uses for the file: its configuration used last, else its first (null: none yet).</summary>
    public RunConfig? Default(string file) => For(file).FirstOrDefault();

    /// <summary>A name not taken among the file's configurations: "seed.sql", then "seed.sql (2)" …</summary>
    public string FreeName(string file, string wanted)
    {
        var taken = For(file).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(wanted)) return wanted;
        for (var n = 2; ; n++)
            if (!taken.Contains($"{wanted} ({n})")) return $"{wanted} ({n})";
    }

    /// <summary>A file renamed or moved: its configurations follow it.</summary>
    public bool Moved(string from, string to)
    {
        var moved = false;
        foreach (var c in Configs)
        {
            if (string.Equals(c.File, from, StringComparison.OrdinalIgnoreCase)) { c.File = to; moved = true; }
            else if (c.File.StartsWith(from + "/", StringComparison.OrdinalIgnoreCase)) { c.File = to + c.File[from.Length..]; moved = true; }
        }
        return moved;
    }
}

/// <summary>The file Crew keeps them in (LocalState\run-configs.json): each repo's, by its folder.</summary>
public sealed class RunConfigFile
{
    public Dictionary<string, RepoRuns> Repos { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public RepoRuns For(string repo) => Repos.TryGetValue(repo, out var r) ? r : Repos[repo] = new RepoRuns();

    /// <summary>The configurations in a file's text; a missing or broken file is a fresh start.</summary>
    public static RunConfigFile Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new RunConfigFile();
        try
        {
            var f = JsonSerializer.Deserialize<RunConfigFile>(json, Options) ?? new RunConfigFile();
            f.Repos = new Dictionary<string, RepoRuns>(f.Repos ?? [], StringComparer.OrdinalIgnoreCase);
            foreach (var r in f.Repos.Values)
            {
                r.Configs = (r.Configs ?? []).Where(c => c is not null && c.File.Length > 0).ToList();
                r.Connections = (r.Connections ?? []).Where(c => c is not null).ToList();
                r.Project ??= new Projects.ProjectSettings();
                r.Project.Normalize();
                if (r.SecretSave is { } j)
                {
                    var kept = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                    foreach (var (k, v) in j.Kept ?? []) kept.TryAdd(k, v);
                    j.Kept = kept;
                    j.Gone = (j.Gone ?? []).Where(g => !string.IsNullOrWhiteSpace(g)).ToList();
                }
                foreach (var c in r.Configs)
                {
                    c.EnvFiles ??= [];
                    c.Env = new Dictionary<string, string>(c.Env ?? [], StringComparer.Ordinal);
                }
            }
            return f;
        }
        catch (JsonException) { return new RunConfigFile(); }
    }

    public string ToJson() => JsonSerializer.Serialize(this, Options);
}
