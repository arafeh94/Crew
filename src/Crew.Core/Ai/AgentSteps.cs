using System.Text;
using System.Text.Json;

namespace Crew.Core.Ai;

/// <summary>One thing an agent did, for a progress timeline: "Writing a file" · "index.html".</summary>
public record AgentStep(int Id, string Title, string Detail);

/// <summary>
/// Turns an agent's live event stream (Relay's task_log "events": the CLI's JSON lines, fed in pieces as they arrive)
/// into steps people can read: each tool the agent uses and each note it writes. Streaming fragments, tool results
/// and lines that aren't JSON are skipped; a line cut between two pieces is kept until its end arrives.
/// </summary>
public sealed class AgentSteps
{
    private readonly StringBuilder _partial = new();
    private int _next;
    private (string Title, string Detail)? _last;

    public IReadOnlyList<AgentStep> Feed(string chunk)
    {
        var steps = new List<AgentStep>();
        if (string.IsNullOrEmpty(chunk)) return steps;
        _partial.Append(chunk);
        var text = _partial.ToString();
        var end = text.LastIndexOf('\n');
        if (end < 0) return steps;
        _partial.Clear().Append(text, end + 1, text.Length - end - 1);
        foreach (var line in text[..end].Split('\n'))
            foreach (var (title, detail) in Read(line))
            {
                if (_last == (title, detail)) continue;
                _last = (title, detail);
                steps.Add(new AgentStep(++_next, title, detail));
            }
        return steps;
    }

    private static IEnumerable<(string Title, string Detail)> Read(string line)
    {
        line = line.Trim();
        // Only whole messages matter; the many small streaming lines are skipped before parsing.
        if (!line.StartsWith("{\"type\":\"assistant\"", StringComparison.Ordinal) && !line.StartsWith("{\"type\":\"result\"", StringComparison.Ordinal))
            return [];
        try
        {
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            if (Str(e, "type") == "result") return [("Wrapping up", "")];
            if (!e.TryGetProperty("message", out var msg) || !msg.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
                return [];
            var found = new List<(string, string)>();
            foreach (var block in content.EnumerateArray())
            {
                var kind = Str(block, "type");
                if (kind == "tool_use") found.Add(Tool(Str(block, "name") ?? "", block.TryGetProperty("input", out var input) ? input : default));
                else if (kind == "text" && FirstLine(Str(block, "text")) is { Length: > 0 } said) found.Add(("Thinking", said));
            }
            return found;
        }
        catch (JsonException) { return []; }
    }

    /// <summary>A tool call in plain words: what kind of work, and on what.</summary>
    public static (string Title, string Detail) Tool(string name, JsonElement input)
    {
        string In(string key) => input.ValueKind == JsonValueKind.Object ? Str(input, key) ?? "" : "";
        var file = Path.GetFileName(In("file_path").Replace('\\', '/').TrimEnd('/'));
        return name switch
        {
            "Write" => ("Writing a file", file),
            "Edit" or "MultiEdit" or "NotebookEdit" => ("Editing a file", file),
            "Read" when IsImage(file) => ("Looking at a screenshot", file),
            "Read" => ("Reading a file", file),
            "Bash" or "PowerShell" => ("Running a command", In("description") is { Length: > 0 } d ? d : FirstLine(In("command"))),
            "Glob" => ("Finding files", In("pattern")),
            "Grep" => ("Searching the code", In("pattern")),
            "WebSearch" => ("Searching the web", In("query")),
            "WebFetch" => ("Reading a web page", In("url")),
            "Skill" => ("Using a skill", In("skill")),
            "Task" or "Agent" => ("Asking a helper agent", In("description")),
            "TodoWrite" => ("Planning", Todo(input)),
            "ToolSearch" => ("Getting tools ready", ""),
            _ when name.StartsWith("mcp__", StringComparison.Ordinal) => ("Using " + name[(name.LastIndexOf("__", StringComparison.Ordinal) + 2)..].Replace('_', ' '), ""),
            _ => (name.Length > 0 ? name : "Working", ""),
        };
    }

    private static bool IsImage(string file) =>
        Path.GetExtension(file).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp";

    private static string Todo(JsonElement input) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty("todos", out var todos) && todos.ValueKind == JsonValueKind.Array
            ? todos.EnumerateArray().Select(t => Str(t, "content")).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c)) ?? ""
            : "";

    /// <summary>The first non-empty line, at most 160 characters.</summary>
    private static string FirstLine(string? s)
    {
        var line = (s ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        return line.Length > 160 ? line[..159] + "…" : line;
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
