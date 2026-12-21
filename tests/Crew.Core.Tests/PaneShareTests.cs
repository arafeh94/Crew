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
        Assert.True(double.IsFinite(PaneShare.Weight(1)));
    }

    [Fact]
    public void Format_round_trips()
    {
        Assert.Equal("31.5%", PaneShare.Format(0.315));
        Assert.Equal("33.33%", PaneShare.Format(1.0 / 3));
        Assert.Equal(1.0 / 3, PaneShare.Parse(PaneShare.Format(1.0 / 3)).Share!.Value, 3);
    }

    [Theory]
    [InlineData(320, 960)]  // the Git tab's branches beside the middle, on a laptop
    [InlineData(440, 1480)] // Ask Claude, maximized on a big screen
    [InlineData(300, 300)]
    public void The_weight_gives_back_the_share_at_any_size(double size, double other)
    {
        var weight = PaneShare.Weight(PaneShare.Of(size, other));
        // Star sizing: the pane gets weight / (weight + 1) of the two, whatever the window: maximized it doubles,
        // and so does the pane beside it.
        foreach (var scale in new[] { 0.5, 1, 2.5 })
        {
            var pair = (size + other) * scale;
            Assert.Equal(size * scale, pair * weight / (weight + 1), 6);
        }
    }

    [Fact]
    public void The_weight_follows_a_heavier_pane_beside()
    {
        // A pane at a third beside one weighing 2: weight 1, so it gets 1 / (1 + 2).
        Assert.Equal(1, PaneShare.Weight(1.0 / 3, beside: 2), 9);
    }

    [Fact]
    public void Of_handles_panes_not_laid_out_yet()
    {
        Assert.Equal(0.5, PaneShare.Of(0, 0));
        Assert.Equal(0.25, PaneShare.Of(100, 300));
    }

    [Fact]
    public void A_drag_keeps_its_limits()
    {
        // 1000 px between the two panes: at least 200, at most 600, leaving the other 300.
        Assert.Equal(450, PaneShare.Dragged(400, 50, 1000, 200, 600, 300));
        Assert.Equal(200, PaneShare.Dragged(400, -300, 1000, 200, 600, 300));
        Assert.Equal(600, PaneShare.Dragged(400, 400, 1000, 200, 600, 300));
        Assert.Equal(700, PaneShare.Dragged(400, 400, 1000, 200, 900, 300)); // the other pane keeps its 300
    }

    [Fact]
    public void A_pane_past_its_most_after_a_bigger_window_doesnt_jump_back()
    {
        // Maximized, the share made it 800 px, over the 600 a drag gives: a small drag moves from 800, not from 600.
        Assert.Equal(790, PaneShare.Dragged(800, -10, 2400, 200, 600, 300));
        Assert.Equal(800, PaneShare.Dragged(800, 50, 2400, 200, 600, 300)); // and grows no further
    }

    [Fact]
    public void A_window_too_small_for_both_limits_keeps_the_least()
    {
        Assert.Equal(200, PaneShare.Dragged(250, 100, 400, 200, 600, 300));
    }
}
