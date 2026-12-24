namespace Crew.Core.Jira;

/// <summary>
/// The ``` lines around a code block. A block closes at a line of backticks alone, at least as many as opened it, so a
/// ```` block can show a ``` one inside it (as Claude writes a markdown example).
/// </summary>
public static class Fence
{
    /// <summary>How many backticks open a code block on this line, or 0 when it isn't an opening line.</summary>
    public static int Opens(string line)
    {
        var n = Ticks(line.AsSpan().Trim());
        return n >= 3 ? n : 0;
    }

    /// <summary>Whether this line closes a block that <paramref name="opened"/> backticks opened.</summary>
    public static bool Closes(string line, int opened)
    {
        var t = line.AsSpan().Trim();
        return t.Length >= opened && Ticks(t) == t.Length;
    }

    /// <summary>The backticks to put around <paramref name="code"/>: three, or one more than the longest line of them in it.</summary>
    public static string Around(string code) =>
        new('`', Math.Max(3, code.Split('\n').Select(l => Opens(l) + 1).Max()));

    /// <summary>The backticks of the block still open after these lines, or 0.</summary>
    public static int Open(IEnumerable<string> lines)
    {
        var open = 0;
        foreach (var line in lines) open = Next(open, line);
        return open;
    }

    /// <summary>The backticks of the block open after this line, when <paramref name="open"/> was before it.</summary>
    public static int Next(int open, string line) => open == 0 ? Opens(line) : Closes(line, open) ? 0 : open;

    private static int Ticks(ReadOnlySpan<char> t)
    {
        var n = 0;
        while (n < t.Length && t[n] == '`') n++;
        return n;
    }
}
