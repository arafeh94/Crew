using Crew.Core.Layout;

namespace Crew.Core.Tests;

public sealed class PaneShareTests
{
    [Fact]
    public void Parse_tells_a_share_from_old_pixels_and_flags()
    {
        Assert.Equal((0.315, (double?)null), PaneShare.Parse("31.5%"));
        Assert.Equal(((double?)null, 320.0), PaneShare.Parse("320")); // a width kept before shares
        Assert.Equal(((double?)null, 1.0), PaneShare.Parse("1\n")); // a fold flag, as the Git tab keeps
        Assert.Equal(((double?)null, (double?)null), PaneShare.Parse(""));
        Assert.Equal(((double?)null, (double?)null), PaneShare.Parse("wide%"));
        Assert.Equal(((double?)null, (double?)null), PaneShare.Parse(null));
    }

    [Fact]
    public void A_share_is_never_all_or_nothing()
    {
        Assert.Equal(PaneShare.Most, PaneShare.Parse("100%").Share);
        Assert.Equal(PaneShare.Least, PaneShare.Parse("0%").Share);
    }

    [Fact]
    public void Format_round_trips()
    {
        Assert.Equal("31.5%", PaneShare.Format(0.315));
        Assert.Equal("33.33%", PaneShare.Format(1.0 / 3));
        Assert.Equal(1.0 / 3, PaneShare.Parse(PaneShare.Format(1.0 / 3)).Share!.Value, 3);
    }

    [Theory]
    [InlineData(1200, 300)]
    [InlineData(2400, 600)] // maximized on a big screen: twice the window, twice the pane, past a drag's most
    [InlineData(1600, 400)]
    public void A_share_keeps_its_proportion_at_any_size(double total, double expected)
    {
        Assert.Equal(expected, PaneShare.Scaled(0.25, total, 220, 420), 6);
    }

    [Fact]
    public void A_share_keeps_the_pane_usable_and_leaves_the_rest_room()
    {
        Assert.Equal(220, PaneShare.Scaled(0.1, 1600, 220, 420)); // at least its least
        Assert.Equal(1600 - 420, PaneShare.Scaled(0.9, 1600, 220, 420)); // the rest keeps its room
    }

    [Fact]
    public void A_drag_keeps_its_limits()
    {
        // 1000 px in all: at least 200, at most 600, leaving the rest 300.
        Assert.Equal(450, PaneShare.Dragged(400, 50, 1000, 200, 600, 300));
        Assert.Equal(200, PaneShare.Dragged(400, -300, 1000, 200, 600, 300));
        Assert.Equal(600, PaneShare.Dragged(400, 400, 1000, 200, 600, 300));
        Assert.Equal(700, PaneShare.Dragged(400, 400, 1000, 200, 900, 300)); // the rest keeps its 300
    }

    [Fact]
    public void A_pane_past_its_most_after_a_bigger_window_doesnt_jump_back()
    {
        // Maximized, the share made it 800 px, over the 600 a drag gives: a small drag moves from 800, not from 600.
        Assert.Equal(790, PaneShare.Dragged(800, -10, 2400, 200, 600, 300));
        Assert.Equal(800, PaneShare.Dragged(800, 50, 2400, 200, 600, 300)); // and grows no further
    }

    [Fact]
    public void On_a_small_window_the_line_still_drags()
    {
        // Ask Claude on a 610 px Git tab: at least 280, leaving the rest 440, can't both hold. They give way, so the
        // panel moves both ways instead of sitting at 280.
        var wider = PaneShare.Dragged(300, 60, 610, 280, 760, 440);
        var narrower = PaneShare.Dragged(300, -60, 610, 280, 760, 440);
        Assert.Equal(360, wider);
        Assert.Equal(240, narrower);
        Assert.Equal(610 * (1 - PaneShare.Give), PaneShare.Dragged(300, 500, 610, 280, 760, 440), 6); // the rest keeps 30%
        Assert.Equal(610 * PaneShare.Give, PaneShare.Dragged(300, -500, 610, 280, 760, 440), 6); // the pane keeps 30%
    }
}
