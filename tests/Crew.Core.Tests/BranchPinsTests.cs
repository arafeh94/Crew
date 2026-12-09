using Crew.Core.Git;
using Crew.Core.Settings;

namespace Crew.Core.Tests;

public class BranchPinsTests
{
    private static LocalBranch B(string name, bool current = false) =>
        new(name, null, 0, 0, false, "", DateTimeOffset.UnixEpoch, current, "");

    [Fact]
    public void Order_puts_the_pinned_first_in_pin_order_above_the_current_one()
    {
        var branches = new[] { B("dev", current: true), B("a"), B("b"), B("c") };
        var ordered = BranchPins.Order(branches, ["c", "gone", "a"]).Select(b => b.Name);
        Assert.Equal(["c", "a", "dev", "b"], ordered);
    }

    [Fact]
    public void Order_without_pins_keeps_the_list()
    {
        var branches = new[] { B("dev", current: true), B("a") };
        Assert.Same(branches, BranchPins.Order(branches, []));
    }

    [Fact]
    public void Set_pins_per_repo_and_unpinning_the_last_drops_the_repo()
    {
        var s = new CrewSettings();
        var repo = Path.Combine(Path.GetTempPath(), "Repo");
        BranchPins.Set(s, repo, ["a", "b"], pin: true);
        BranchPins.Set(s, repo + Path.DirectorySeparatorChar, ["a"], pin: true); // the same repo; pinned again goes last
        Assert.Equal(["b", "a"], BranchPins.Of(s, repo.ToUpperInvariant()));
        Assert.Empty(BranchPins.Of(s, Path.Combine(Path.GetTempPath(), "Other")));

        BranchPins.Set(s, repo, ["a", "b"], pin: false);
        Assert.Empty(BranchPins.Of(s, repo));
        Assert.Empty(s.PinnedBranches);
    }
}
