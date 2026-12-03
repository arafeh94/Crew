using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Crew.Core.Ai;

/// <summary>One thing an agent did, for a progress timeline: "Writing a file" · "index.html".</summary>
public record AgentStep(int Id, string Title, string Detail);

/// <summary>
/// Turns an agent's live event stream (Relay's task_log "events": the CLI's JSON lines, fed in pieces as they arrive)
/// into steps people can read: each tool the agent uses and each note it writes. A tool shows as soon as the agent
/// starts writing its call, and the same step (same Id) comes again with its detail once that has streamed in, so a
/// long file write or a long think doesn't look frozen. Tool results and lines that aren't JSON are skipped; a line
/// cut between two pieces is kept until its end arrives.
/// </summary>
public sealed class AgentSteps
{
    private readonly StringBuilder _partial = new();
    private readonly Dictionary<int, Open> _open = [];
    private readonly HashSet<string> _streamed = [];
    private int _next;
    private (string Title, string Detail)? _last;

    /// <summary>A tool call still streaming: its step and the input so far.</summary>
    private sealed class Open(string name, int step)
    {
        public readonly string Name = name;
        public readonly int Step = step;
        public readonly StringBuilder Json = new();
        public string Detail = "";
    }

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
        {
            try { Read(line.Trim(), steps); }
            catch (JsonException) { }
            catch (InvalidOperationException) { }
            catch (KeyNotFoundException) { }
        }
        return steps;
    }

    private void Add(List<AgentStep> steps, string title, string detail)
    {
        if (_last == (title, detail)) return;
        _last = (title, detail);
        // A note right after a think is what the think was about: it fills that step in rather than adding one.
        if (title == "Thinking" && detail.Length > 0 && _thinking == _next && _next > 0)
        {
            _thinking = -1;
            steps.Add(new AgentStep(_next, title, detail));
            return;
        }
        steps.Add(new AgentStep(++_next, title, detail));
        _thinking = title == "Thinking" && detail.Length == 0 ? _next : -1;
        _thinkTokens = 0;
        _thinkShown = "";
    }

    // The think in progress (its step, or -1) and how much it has reasoned: its words aren't sent, only a count.
    private int _thinking = -1;
    private long _thinkTokens;
    private string _thinkShown = "";

    private void Thought(long tokens, List<AgentStep> steps)
    {
        if (_thinking != _next || _next == 0)
        {
            if (_open.Count > 0) return;
            Add(steps, "Thinking", "");
        }
        _thinkTokens += tokens;
        var shown = Tokens(_thinkTokens) + " so far";
        if (shown == _thinkShown) return;
        _thinkShown = shown;
        steps.Add(new AgentStep(_next, "Thinking", shown));
    }

    /// <summary>"850 tokens", "24.9k tokens".</summary>
    public static string Tokens(long n) =>
        n < 1000 ? $"{n} tokens" : (n / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "k tokens";

    private void Read(string line, List<AgentStep> steps)
    {
        if (line.StartsWith("{\"type\":\"system\",\"subtype\":\"thinking_tokens\"", StringComparison.Ordinal))
        {
            using var t = JsonDocument.Parse(line);
            if (t.RootElement.TryGetProperty("estimated_tokens_delta", out var d) && d.ValueKind == JsonValueKind.Number)
                Thought(d.GetInt64(), steps);
            return;
        }
        if (line.StartsWith("{\"type\":\"stream_event\"", StringComparison.Ordinal))
        {
            // Most streaming lines are pieces of text; only tool calls and thinking are followed.
            if (!line.Contains("\"content_block_", StringComparison.Ordinal)) return;
            if (line.Contains("\"content_block_delta\"", StringComparison.Ordinal) && !line.Contains("input_json_delta", StringComparison.Ordinal)) return;
            using var doc = JsonDocument.Parse(line);
            Stream(doc.RootElement.GetProperty("event"), steps);
            return;
        }
        if (!line.StartsWith("{\"type\":\"assistant\"", StringComparison.Ordinal) && !line.StartsWith("{\"type\":\"result\"", StringComparison.Ordinal))
            return;
        using var whole = JsonDocument.Parse(line);
        var e = whole.RootElement;
        if (Str(e, "type") == "result") { Add(steps, "Wrapping up", ""); return; }
        if (!e.TryGetProperty("message", out var msg) || !msg.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
            return;
        foreach (var block in content.EnumerateArray())
        {
            var kind = Str(block, "type");
            if (kind == "tool_use")
            {
                // Already shown while it streamed.
                if (Str(block, "id") is { } id && _streamed.Contains(id)) continue;
                var (title, detail) = Tool(Str(block, "name") ?? "", block.TryGetProperty("input", out var input) ? input : default);
                Add(steps, title, detail);
            }
            else if (kind == "text" && FirstLine(Str(block, "text")) is { Length: > 0 } said) Add(steps, "Thinking", said);
        }
    }

    private void Stream(JsonElement ev, List<AgentStep> steps)
    {
        var index = ev.TryGetProperty("index", out var i) && i.ValueKind == JsonValueKind.Number ? i.GetInt32() : -1;
        switch (Str(ev, "type"))
        {
            case "content_block_start":
                var block = ev.GetProperty("content_block");
                var kind = Str(block, "type");
                if (kind == "thinking") Add(steps, "Thinking", "");
                if (kind != "tool_use") return;
                if (Str(block, "id") is { } id) _streamed.Add(id);
                var name = Str(block, "name") ?? "";
                _last = null; // two calls of the same tool in a row are two steps
                Add(steps, Tool(name, default).Title, "");
                _open[index] = new Open(name, _next);
                break;
            case "content_block_delta" when _open.TryGetValue(index, out var open):
                if (ev.TryGetProperty("delta", out var delta) && Str(delta, "partial_json") is { } piece)
                {
                    open.Json.Append(piece);
                    // The file name or command comes first in a call: show it before the (long) rest streams in.
                    if (open.Detail.Length == 0) Detail(open, Fields(open.Json.ToString()), steps);
                }
                break;
            case "content_block_stop" when _open.Remove(index, out var done):
                try
                {
                    using var input = JsonDocument.Parse(done.Json.Length > 0 ? done.Json.ToString() : "{}");
                    Detail(done, input.RootElement, steps);
                }
                catch (JsonException) { }
                break;
        }
    }

    /// <summary>Shows a streaming call's detail on its step (same Id) once there is one, or when it changes.</summary>
    private void Detail(Open open, JsonElement input, List<AgentStep> steps)
    {
        var (title, detail) = Tool(open.Name, input);
        if (detail.Length == 0 || detail == open.Detail) return;
        open.Detail = detail;
        if (open.Step == _next) _last = (title, detail);
        steps.Add(new AgentStep(open.Step, title, detail));
    }

    private static readonly Regex Field = new("\"(file_path|description|command|pattern|query|url|skill)\"\\s*:\\s*(\"(?:[^\"\\\\]|\\\\.)*\")", RegexOptions.CultureInvariant);

    /// <summary>The fields whose values have fully arrived in a half-streamed call, as a small JSON object.</summary>
    private static JsonElement Fields(string partial)
    {
        var parts = Field.Matches(partial).Select(m => $"\"{m.Groups[1].Value}\":{m.Groups[2].Value}").Distinct();
        try
        {
            using var doc = JsonDocument.Parse("{" + string.Join(",", parts) + "}");
            return doc.RootElement.Clone();
        }
        catch (JsonException) { return default; }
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
