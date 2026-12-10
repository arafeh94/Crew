using Crew.Core.Ai;

namespace Crew.Core.Tests;

public class StreamedTextTests
{
    [Fact]
    public void Pieces_join_in_order_even_when_they_arrive_out_of_it()
    {
        var seen = new List<string>();
        var text = new StreamedText(seen.Add);
        text.Add(3, "Hel");
        text.Add(11, " you"); // before the one it follows
        Assert.Equal(["Hel"], seen);
        text.Add(7, "lo, ");
        text.Add(11, " you"); // again: already in
        text.Add(11, "");
        Assert.Equal(["Hel", "Hello,  you"], seen);
    }

    [Fact]
    public void Positions_are_in_bytes()
    {
        var seen = new List<string>();
        var text = new StreamedText(seen.Add);
        text.Add(4, "→ "); // 3 + 1 bytes
        text.Add(6, "ok");
        Assert.Equal("→ ok", seen[^1]);
    }
}
