using Crew.Core.Git;

namespace Crew.Core.Tests;

public class CommitGraphTests
{
    private static LogCommit C(string hash, params string[] parents) => new(hash, parents, "Sam", DateTimeOffset.UnixEpoch, hash);

    [Fact]
    public void A_straight_line_stays_in_one_lane()
    {
        var rows = CommitGraph.Lay([C("c", "b"), C("b", "a"), C("a")]);
        Assert.All(rows, r => Assert.Equal(0, r.Lane));
        Assert.All(rows, r => Assert.Equal(1, r.Lanes));
        Assert.DoesNotContain(rows[2].Lines, l => l.ToY == GraphY.Bottom); // the first commit ends the line
    }

    [Fact]
    public void A_merge_opens_a_lane_that_joins_back_at_the_common_parent()
    {
        // m merges f into the line: m(b, f), f(a), b(a), a.
        var rows = CommitGraph.Lay([C("m", "b", "f"), C("f", "a"), C("b", "a"), C("a")]);
        Assert.Equal(0, rows[0].Lane);
        Assert.Contains(rows[0].Lines, l => l is { FromLane: 0, FromY: GraphY.Middle, ToLane: 1, ToY: GraphY.Bottom });
        Assert.Equal(1, rows[1].Lane); // f in the lane the merge opened
        Assert.Equal(0, rows[2].Lane); // b carries on in lane 0, f's lane passes by
        Assert.Contains(rows[2].Lines, l => l is { FromLane: 1, ToLane: 1, ToY: GraphY.Bottom });
        Assert.Equal(0, rows[3].Lane); // both lanes wait for a: they join it
        Assert.Contains(rows[3].Lines, l => l is { FromLane: 1, FromY: GraphY.Top, ToLane: 0, ToY: GraphY.Middle });
        Assert.Equal(rows[0].Color, rows[2].Color); // a lane keeps its colour
    }

    [Fact]
    public void Two_branch_tips_take_two_lanes()
    {
        var rows = CommitGraph.Lay([C("x", "a"), C("y", "a"), C("a")]);
        Assert.Equal(0, rows[0].Lane);
        Assert.Equal(1, rows[1].Lane);
        Assert.Equal(2, rows[1].Lanes);
        Assert.Equal(0, rows[2].Lane);
    }
}
