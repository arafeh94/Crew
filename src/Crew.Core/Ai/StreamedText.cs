using System.Text;
using System.Text.Json;

namespace Crew.Core.Ai;

/// <summary>
/// An answer put together while it is written. Relay sends its text in pieces, each with the position it ends at (bytes
/// of the whole text so far); the MCP client may hand them over out of order, so a piece waits here until the ones
/// before it are in. <paramref name="onText"/> gets all the text so far, each time more of it is known. A piece that
/// starts with U+001E is a step instead ("Reading src/app.rs": what the model started doing), for <paramref name="onStep"/>;
/// one that starts with U+001D is an event (JSON), for <paramref name="onEvent"/>.
/// </summary>
public sealed class StreamedText(Action<string> onText, Action<string>? onStep = null, Action<RelayEvent>? onEvent = null)
{
    public const char StepMark = '\u001e', EventMark = '\u001d';

    private readonly object _gate = new();
    private readonly Dictionary<long, string> _waiting = [];
    private readonly StringBuilder _text = new();
    private long _end;

    /// <param name="end">Where the piece ends, in UTF-8 bytes from the start of the text.</param>
    public void Add(long end, string? piece)
    {
        if (string.IsNullOrEmpty(piece)) return;
        if (piece[0] == StepMark)
        {
            if (piece.Length > 1) onStep?.Invoke(piece[1..]);
            return;
        }
        if (piece[0] == EventMark)
        {
            if (Event(piece[1..]) is { } happened) onEvent?.Invoke(happened);
            return;
        }
        lock (_gate)
        {
            _waiting[end - Encoding.UTF8.GetByteCount(piece)] = piece;
            var more = false;
            while (_waiting.Remove(_end, out var next))
            {
                _text.Append(next);
                _end += Encoding.UTF8.GetByteCount(next);
                more = true;
            }
            if (more) onText(_text.ToString());
        }
    }

    /// <summary>An event's JSON; null when it isn't one Crew knows.</summary>
    public static RelayEvent? Event(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var e = doc.RootElement;
            if (e.ValueKind != JsonValueKind.Object) return null;
            string? Str(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            long Num(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
            var happened = new RelayEvent(Str("session"), Str("said"), Str("agent"), Str("state"), Str("title"), Str("step"), Str("report"), Num("ms"), Num("tokens"), Str("stop") is not null)
                { Command = Str("command"), Log = Str("log"), Name = Str("name"), Role = Str("role"), Model = Str("model") ?? Str("provider"), Job = Str("job"),
                    Task = Str("task"), Turn = Num("turn"), LastTurn = Num("last"), Answered = e.TryGetProperty("question", out var q) && q.ValueKind == JsonValueKind.Null,
                    Asks = q.ValueKind == JsonValueKind.Object && q.TryGetProperty("tool", out var tool) ? RelayQuestion.Of(tool.GetString() ?? "", q.TryGetProperty("input", out var input) ? input : default) : null };
            return happened is { Session: null, Said: null, Agent: null, Job: null, Task: null, Command: null } ? null : happened;
        }
        catch (JsonException) { return null; }
    }
}
