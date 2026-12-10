using System.Text;

namespace Crew.Core.Ai;

/// <summary>
/// An answer put together while it is written. Relay sends its text in pieces, each with the position it ends at (bytes
/// of the whole text so far); the MCP client may hand them over out of order, so a piece waits here until the ones
/// before it are in. <paramref name="onText"/> gets all the text so far, each time more of it is known.
/// </summary>
public sealed class StreamedText(Action<string> onText)
{
    private readonly object _gate = new();
    private readonly Dictionary<long, string> _waiting = [];
    private readonly StringBuilder _text = new();
    private long _end;

    /// <param name="end">Where the piece ends, in UTF-8 bytes from the start of the text.</param>
    public void Add(long end, string? piece)
    {
        if (string.IsNullOrEmpty(piece)) return;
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
}
