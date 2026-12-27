using System.Globalization;
using System.Text;

namespace Crew.Core.Phone;

/// <summary>
/// A terminal's output as the lines a person sees: the cursor's moves are followed, because Windows draws the whole screen
/// again when a view opens or changes its size, and taking only the codes out would show those lines twice.
/// </summary>
public static class PhoneTerminal
{
    private const int Kept = 3000;

    public static IReadOnlyList<string> Lines(string output, int cols, int rows)
    {
        cols = Math.Clamp(cols, 1, 2000); rows = Math.Clamp(rows, 1, 1000);
        var lines = new List<StringBuilder>();
        int top = 0, row = 0, col = 0; // top: the line that is the screen's first
        StringBuilder Line(int at) { while (lines.Count <= at) lines.Add(new()); return lines[at]; }
        void Down()
        {
            if (++row < rows) return;
            row = rows - 1; top++;
            if (lines.Count <= Kept * 2) return;
            var gone = Math.Min(top, lines.Count - Kept); lines.RemoveRange(0, gone); top -= gone;
        }
        void Wipe(int line, int from, int to) // to: not wiped itself
        {
            if (line >= lines.Count) return;
            var l = lines[line];
            if (to >= l.Length) { if (from < l.Length) l.Length = from; return; }
            for (var i = from; i < to; i++) l[i] = ' ';
        }

        for (var i = 0; i < output.Length; i++)
        {
            var c = output[i];
            if (c == '\r') { col = 0; continue; }
            if (c == '\n') { Down(); continue; }
            if (c == '\b') { col = Math.Max(0, col - 1); continue; }
            if (c == '\t') { col = Math.Min(cols - 1, (col / 8 + 1) * 8); continue; }
            if (c == '\x1b')
            {
                if (++i >= output.Length) break;
                if (output[i] == 'c') { lines.Clear(); top = row = col = 0; continue; }
                if (output[i] == ']') { while (++i < output.Length && output[i] != '\a' && output[i] != '\x1b') { } if (i < output.Length && output[i] == '\x1b') i++; continue; }
                if (output[i] is '(' or ')') { i++; continue; }
                if (output[i] != '[') continue;
                var from = i + 1;
                while (++i < output.Length && output[i] is < '@' or > '~') { }
                if (i >= output.Length) break;
                var args = output[from..i];
                if (args.StartsWith('?')) continue;
                var n = args.Split(';').Select(a => int.TryParse(a, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? Math.Min(v, 100_000) : 0).ToArray();
                int N(int at, int none = 1) => at < n.Length && n[at] > 0 ? n[at] : none;
                switch (output[i])
                {
                    case 'H' or 'f': row = Math.Min(rows, N(0)) - 1; col = Math.Min(cols, N(1)) - 1; break;
                    case 'A': row = Math.Max(0, row - N(0)); break;
                    case 'B': row = Math.Min(rows - 1, row + N(0)); break;
                    case 'C': col = Math.Min(cols - 1, col + N(0)); break;
                    case 'D': col = Math.Max(0, col - N(0)); break;
                    case 'G': col = Math.Min(cols, N(0)) - 1; break;
                    case 'd': row = Math.Min(rows, N(0)) - 1; break;
                    case 'X': Wipe(top + row, col, col + N(0)); break;
                    case 'K': Wipe(top + row, n[0] == 0 ? col : 0, n[0] == 1 ? col + 1 : int.MaxValue); break;
                    case 'J':
                        if (n[0] == 0) Wipe(top + row, col, int.MaxValue); else if (n[0] == 1) Wipe(top + row, 0, col + 1);
                        for (var r = 0; r < rows; r++) if (n[0] >= 2 || (n[0] == 0 ? r > row : r < row)) Wipe(top + r, 0, int.MaxValue);
                        break;
                    case 't' when N(0) == 8:
                        rows = Math.Clamp(N(1), 1, 1000); cols = Math.Clamp(N(2), 1, 2000);
                        if (row >= rows) { top += row - rows + 1; row = rows - 1; }
                        break;
                }
                continue;
            }
            if (char.IsControl(c)) continue;
            if (col >= cols) { col = 0; Down(); }
            var line = Line(top + row);
            while (line.Length <= col) line.Append(' ');
            line[col++] = c;
        }
        var end = lines.Count;
        while (end > 0 && string.IsNullOrWhiteSpace(lines[end - 1].ToString())) end--;
        return [.. lines.Take(end).Select(l => l.ToString().TrimEnd())];
    }
}
