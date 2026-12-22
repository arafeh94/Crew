namespace Crew.Core.Git;

/// <summary>
/// One change in a file's diff as the diff view draws it (Monaco's line change): lines
/// <see cref="OldStart"/>..<see cref="OldEnd"/> before became <see cref="NewStart"/>..<see cref="NewEnd"/> after. An end of
/// 0 means that side has no lines: an insertion goes after old line <see cref="OldStart"/>, a deletion was after new line
/// <see cref="NewStart"/>.
/// </summary>
public sealed record Hunk(int OldStart, int OldEnd, int NewStart, int NewEnd)
{
    /// <summary>How the hunk shows in a commit message and the log: "12–19", or "after 41" for lines that went.</summary>
    public string Lines => NewEnd == 0 ? $"after {NewStart}" : NewStart == NewEnd ? $"{NewStart}" : $"{NewStart}\u2013{NewEnd}";
}

/// <summary>A file of a commit and the hunks of it to take back.</summary>
public sealed record FileDrop(string Path, string? OldPath, IReadOnlyList<Hunk> Hunks);

/// <summary>Takes some hunks of a change back, leaving the rest: the file as it would be had those hunks not been made.</summary>
public static class HunkDrop
{
    /// <summary>
    /// <paramref name="after"/> (the file the change made) with each dropped hunk's lines put back as they were in
    /// <paramref name="before"/>. Line endings are kept as each line had them; a line that ends up followed by another
    /// gets the file's own line ending.
    /// </summary>
    public static string Apply(string before, string after, IReadOnlyList<Hunk> drops)
    {
        var old = SplitLines(before);
        var now = SplitLines(after);
        var eol = after.Contains("\r\n", StringComparison.Ordinal) || (!after.Contains('\n') && before.Contains("\r\n", StringComparison.Ordinal)) ? "\r\n" : "\n";
        // From the bottom up, so each hunk's line numbers still hold when it's put back.
        foreach (var h in drops.OrderByDescending(h => h.NewStart).ThenByDescending(h => h.NewEnd))
        {
            var back = h.OldEnd == 0 ? [] : old.Skip(h.OldStart - 1).Take(h.OldEnd - h.OldStart + 1).ToList();
            int at, count;
            if (h.NewEnd == 0) (at, count) = (Math.Min(h.NewStart, now.Count), 0); // lines that went: back after NewStart
            else (at, count) = (h.NewStart - 1, h.NewEnd - h.NewStart + 1);
            if (at < 0 || at > now.Count) throw new ArgumentOutOfRangeException(nameof(drops), $"Lines {h.Lines} aren't in the file.");
            count = Math.Min(count, now.Count - at);
            now.RemoveRange(at, count);
            now.InsertRange(at, back);
        }
        for (var i = 0; i < now.Count - 1; i++)
            if (!now[i].EndsWith('\n')) now[i] += eol; // was the last line of one side, now has a line after it
        return string.Concat(now);
    }

    /// <summary>The lines with their endings ("a\r\n", "b\n", "c").</summary>
    public static List<string> SplitLines(string text)
    {
        var lines = new List<string>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n') continue;
            lines.Add(text[start..(i + 1)]);
            start = i + 1;
        }
        if (start < text.Length) lines.Add(text[start..]);
        return lines;
    }

    /// <summary>"Drop 2 hunks of \"Route attached files\"".</summary>
    public static string Subject(int count, string of) => $"Drop {count} hunk{(count == 1 ? "" : "s")} of \"{of}\"";
}
