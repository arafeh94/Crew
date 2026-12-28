namespace Crew.Core.Ai;

/// <summary>
/// One-shot answers: the prompt holds every fact, so the model needs no tools. Crew asks Relay for none ("tools": []); a
/// Relay from before it could be asked that, or a provider file that names Crew's servers itself, gets the same another way: it's asked
/// from a folder of its own whose Claude Code settings turn every tool off, its own and the MCP servers' (a comment went
/// from 7.7k tokens to 1.6k). Both of Crew's servers are denied: "crew" and the read-only modes' "crew_read" (~0.8k
/// tokens of tool definitions on every ask). Other CLIs don't read that file and answer as they did.
/// </summary>
public static class NoTools
{
    /// <summary>By name, never "*": that also takes away StructuredOutput, the tool Claude Code answers a schema with, and
    /// every ask with a schema then fails.</summary>
    private static readonly string[] Denied =
    [
        "Bash", "PowerShell", "Read", "Grep", "Glob", "Edit", "Write", "NotebookEdit", "WebSearch", "WebFetch",
        "ToolSearch", "Skill", "Task", "Agent", "mcp__crew", "mcp__crew_read",
    ];

    public static readonly string Settings = System.Text.Json.JsonSerializer.Serialize(new { permissions = new { deny = Denied } });

    /// <summary>Makes the folder (or puts its settings right) and returns it; null when it can't be written: the ask then runs as before.</summary>
    public static string? Folder(string folder)
    {
        try
        {
            var file = Path.Combine(folder, ".claude", "settings.json");
            if (!File.Exists(file) || File.ReadAllText(file) != Settings)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, Settings);
            }
            return folder;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
