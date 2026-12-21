using System.Text.Json;

namespace Crew.Core.Projects;

/// <summary>
/// A node project's scripts and package manager: the manager guessed from package.json's "packageManager" or the lock
/// file, a script as the command that runs it ("pnpm run dev"), and back (which script a command runs).
/// </summary>
public static class NodeProject
{
    public const string Npm = "npm", Pnpm = "pnpm", Yarn = "yarn", Bun = "bun";

    public static readonly IReadOnlyList<string> Managers = [Npm, Pnpm, Yarn, Bun];

    /// <summary>The lock file each manager writes, the guess's order (a repo with two takes the first).</summary>
    private static readonly (string File, string Manager)[] Locks =
    [
        ("pnpm-lock.yaml", Pnpm), ("yarn.lock", Yarn), ("bun.lockb", Bun), ("bun.lock", Bun), ("package-lock.json", Npm), ("npm-shrinkwrap.json", Npm),
    ];

    /// <summary>
    /// The package manager the project uses: package.json's "packageManager" ("pnpm@9.1.0") when it names one, else the
    /// lock file's, else npm. <paramref name="exists"/> says whether a file is there, <paramref name="packageJson"/> is
    /// package.json's text (null: none).
    /// </summary>
    public static string GuessManager(string folder, Func<string, bool> exists, string? packageJson)
    {
        if (Field(packageJson, "packageManager") is { } named)
        {
            var name = named.Split('@')[0].Trim().ToLowerInvariant();
            if (Managers.Contains(name)) return name;
        }
        foreach (var (file, manager) in Locks)
            if (exists(Path.Combine(folder, file))) return manager;
        return Npm;
    }

    /// <summary>package.json's scripts, in its order: (name, what it runs). None when it can't be read.</summary>
    public static IReadOnlyList<(string Name, string Command)> Scripts(string? packageJson)
    {
        if (string.IsNullOrWhiteSpace(packageJson)) return [];
        try
        {
            using var doc = JsonDocument.Parse(packageJson, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("scripts", out var scripts) || scripts.ValueKind != JsonValueKind.Object) return [];
            return scripts.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).Select(p => (p.Name, p.Value.GetString() ?? "")).ToList();
        }
        catch (JsonException) { return []; }
    }

    /// <summary>The command that runs a script with a manager: "pnpm run dev" (every manager takes "run").</summary>
    public static string ScriptCommand(string manager, string script) => $"{(Managers.Contains(manager) ? manager : Npm)} run {script}";

    /// <summary>
    /// The manager and script a command runs ("pnpm run dev", "npm start", "yarn dev", "npm test"), or null when it isn't
    /// a script's command (anything after the script name, a "&amp;&amp;" …).
    /// </summary>
    public static (string Manager, string Script)? ScriptOf(string command)
    {
        var words = command.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is < 2 or > 3 || !Managers.Contains(words[0])) return null;
        var manager = words[0];
        if (words.Length == 3) return words[1] is "run" or "run-script" ? (manager, words[2]) : null;
        // Two words: npm runs only start, test, stop and restart that way; yarn, pnpm and bun run a script by its name
        // unless it's one of their own commands (bun test is bun's test runner, not the script).
        var script = words[1];
        if (manager == Npm) return script is "start" or "test" or "stop" or "restart" ? (manager, script) : null;
        if (OwnCommands.Contains(script) || (manager == Bun && BunCommands.Contains(script))) return null;
        return (manager, script);
    }

    /// <summary>The managers' own commands that aren't scripts ("yarn install" isn't a script named install).</summary>
    private static readonly HashSet<string> OwnCommands = ["install", "i", "add", "remove", "rm", "update", "upgrade", "up", "dlx", "exec", "x", "create", "init", "link", "outdated", "why", "audit"];

    /// <summary>bun's own commands besides those: "bun test" and "bun build" don't run the scripts of those names.</summary>
    private static readonly HashSet<string> BunCommands = ["test", "build", "pm", "repl"];

    /// <summary>A script's command moved to another manager ("npm run dev" → "pnpm run dev"); any other command stays.</summary>
    public static string WithManager(string command, string manager) =>
        ScriptOf(command) is { } s ? ScriptCommand(manager, s.Script) : command;

    private static string? Field(string? json, string name)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch (JsonException) { return null; }
    }
}
