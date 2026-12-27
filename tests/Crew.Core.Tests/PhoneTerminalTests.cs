using Crew.Core.Phone;

namespace Crew.Core.Tests;

public class PhoneTerminalTests
{
    [Fact]
    public void A_screen_drawn_again_shows_its_lines_once()
    {
        const string screen = "\x1b[HServing\x1b[K\x1b[32m\r\nrequest 1 \x1b[mok\x1b[K\r\n\x1b[K\r\n\x1b[K\x1b[3;1H\x1b[?25h";
        Assert.Equal(["Serving", "request 1 ok", "request 2 ok", "request 3 ok", "request 4 ok"],
            PhoneTerminal.Lines("\x1b[2J\x1b[m\x1b[HServing\r\nrequest 1 ok\r\n\x1b]0;C:\\cmd.exe\a\x1b[8;4;80t" + screen + screen + "request 2 ok\r\nrequest 3 ok\r\nrequest 4 ok\r\n", 120, 30));
    }

    [Fact]
    public void A_bar_that_moves_is_one_line_and_long_lines_go_on_below()
    {
        Assert.Equal(["100%", "abcde", "fg"], PhoneTerminal.Lines("10%\r50%\r100%\r\nabcdefg", 5, 10));
        Assert.Equal(["new"], PhoneTerminal.Lines("old\r\nlines\u001bcnew", 80, 24));
        Assert.Equal(["a  d"], PhoneTerminal.Lines("abcd\x1b[1;2H\x1b[2X", 80, 24));
        Assert.Empty(PhoneTerminal.Lines("\x1b[?25l\x1b[2", 80, 24));
    }

    [Fact]
    public void What_scrolled_off_stays_above()
    {
        var all = Enumerable.Range(1, 50).Select(n => "line " + n).ToList();
        Assert.Equal(all, PhoneTerminal.Lines(string.Join("\r\n", all), 80, 5));
    }
}
