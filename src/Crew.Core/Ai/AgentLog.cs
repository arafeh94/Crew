using System.Text;
using System.Text.Json;

namespace Crew.Core.Ai;

/// <summary>A permission an agent waits for: the tool it wants to use, and on what.</summary>
/// <param name="What">In plain words: "Wants to run a command".</param>
/// <param name="On">The command, the file or the address; "" when Relay didn't say.</param>
public sealed record RelayQuestion(string Tool, string What, string On)
{
    public static RelayQuestion Of(string tool, JsonElement input)
    {
        string? Str(string name) => input.ValueKind == JsonValueKind.Object && input.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var on = Str("command") ?? Str("file_path") ?? Str("path") ?? Str("notebook_path") ?? Str("url") ?? Str("query") ?? Str("pattern");
        var what = tool switch
        {
            "Bash" or "PowerShell" or "shell" => "Wants to run a command",
            "Edit" or "Write" or "MultiEdit" or "NotebookEdit" or "edit" or "write" => "Wants to change a file",
            "Read" or "Glob" or "Grep" or "read" => "Wants to read outside the folder",
            "WebFetch" or "WebSearch" => "Wants to use the web",
            _ => "Wants to use " + (tool.StartsWith("mcp__", StringComparison.Ordinal) ? tool[5..].Replace("__", ": ") : tool),
        };
        if (on is null && input.ValueKind == JsonValueKind.Object && input.EnumerateObject().Any()) on = input.GetRawText();
        return new RelayQuestion(tool, what, on is { Length: > 2000 } ? on[..2000] + "…" : on ?? "");
    }
}

/// <summary>A file an agent changed. <paramref name="Status"/>: A, M or D. The line counts are null for a binary file.</summary>
public sealed record AgentFile(string Path, string Status, int? Added, int? Removed);

/// <summary>What an agent changed, and the git trees of <paramref name="Root"/> both sides are read from.</summary>
public sealed record AgentChanges(string Root, string Before, string After, IReadOnlyList<AgentFile> Files)
{
    /// <summary>Relay's task_changes with files = true; null when the folder is no git repository.</summary>
    public static AgentChanges? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (!r.TryGetProperty("files", out var f) || f.ValueKind != JsonValueKind.Object) return null;
        var status = new Dictionary<string, string>();
        foreach (var (name, letter) in new[] { ("added", "A"), ("modified", "M"), ("deleted", "D") })
            if (r.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var p in list.EnumerateArray()) status[p.GetString() ?? ""] = letter;
        static int? Count(JsonElement e) => e.ValueKind == JsonValueKind.Number ? e.GetInt32() : null;
        return new AgentChanges(f.GetProperty("root").GetString() ?? "", f.GetProperty("before").GetString() ?? "", f.GetProperty("after").GetString() ?? "",
            [.. f.GetProperty("lines").EnumerateArray().Select(l => (Path: l[0].GetString() ?? "", Line: l)).Select(x => new AgentFile(x.Path, status.GetValueOrDefault(x.Path, "M"), Count(x.Line[1]), Count(x.Line[2])))]);
    }
}

/// <summary>A line of an agent's log: what it wrote, or a step it took (as <see cref="WorkStep"/> takes it).</summary>
public sealed class AgentLine(bool said, string text)
{
    public bool Said { get; } = said;
    public string Text { get; internal set; } = text;
}

/// <summary>
/// An agent's log put together from Relay's (task_log with stream "work"), read piece by piece: a line each, [kind, text].
/// The task goes on in the conversation's next questions, so only the turns of this one are kept.
/// </summary>
public sealed class AgentLog(long firstTurn = 0, long lastTurn = 0)
{
    private readonly List<AgentLine> _lines = [];
    private readonly StringBuilder _cut = new();
    private bool _mine = firstTurn <= 1;

    public IReadOnlyList<AgentLine> Lines => _lines;
    /// <summary>Where to read on from.</summary>
    public long Next { get; private set; }
    public long LastTurn { get; set; } = lastTurn;

    public void Add(string text, long next)
    {
        Next = next;
        _cut.Append(text);
        var all = _cut.ToString();
        var end = all.LastIndexOf('\n') + 1;
        _cut.Clear().Append(all, end, all.Length - end);
        foreach (var line in all[..end].Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                if (JsonSerializer.Deserialize<string[]>(line) is [var kind, var what]) Take(kind, what);
            }
            catch (JsonException) { }
        }
    }

    private void Take(string kind, string what)
    {
        if (kind == "turn")
        {
            _mine = long.TryParse(what, out var n) && n >= firstTurn && (LastTurn == 0 || n <= LastTurn);
            return;
        }
        if (!_mine || what.Length == 0) return;
        if (kind == "step") _lines.Add(new AgentLine(false, what));
        else if (kind == "text" && _lines is [.., { Said: true } last]) last.Text += what;
        else if (kind == "text" || (kind == "said" && !_lines.Any(l => l.Said && l.Text.Contains(what, StringComparison.Ordinal)))) _lines.Add(new AgentLine(true, what));
    }
}
