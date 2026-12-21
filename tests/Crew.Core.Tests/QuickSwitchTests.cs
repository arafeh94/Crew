using Crew.Core.Git;

namespace Crew.Core.Tests;

public class QuickSwitchTests
{
    [Theory]
    [InlineData("schools_backend", "SB")]
    [InlineData(@"C:\Users\me\PycharmProjects\schools_web", "SW")]
    [InlineData("Notes", "No")]
    [InlineData("dev", "De")]
    [InlineData("x", "X")]
    [InlineData("INSTRUCT-988-InstrucTwin", "88")]
    [InlineData("feature/INSTRUCT-978-graded-quiz", "78")]
    [InlineData("fix/tamm-cookies", "TC")]
    [InlineData("myRepo", "MR")]
    public void Initials_are_two_letters_that_tell_names_apart(string name, string initials) =>
        Assert.Equal(initials, QuickSwitch.Initials(name));

    [Fact]
    public void Used_often_lately_ranks_first()
    {
        var ranked = QuickSwitch.Rank(["dev", "app", "dev", "uat", "dev", "main", "app"]);
        Assert.Equal(["dev", "app", "uat", "main"], ranked);
    }

    [Fact]
    public void The_grid_keeps_four_that_exist_and_always_the_current_one()
    {
        var names = new HashSet<string> { "dev", "app", "uat", "main", "hotfix" };
        Func<string, bool> exists = names.Contains;
        Assert.Equal(["dev", "app", "uat", "main"], QuickSwitch.Grid(["dev", "gone", "app", "uat", "main", "hotfix"], "dev", exists));
        Assert.Equal(["dev", "app", "uat", "hotfix"], QuickSwitch.Grid(["dev", "app", "uat", "main"], "hotfix", exists));
        Assert.Equal(["dev", "main", "app"], QuickSwitch.Grid(["dev"], "app", exists, ["main"]));
    }

    [Fact]
    public void The_use_log_keeps_the_newest_first()
    {
        var file = Path.Combine(Path.GetTempPath(), "crew-uses-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            var log = new QuickSwitch.UseLog(file);
            log.Add("a");
            log.Add("b");
            log.Add("a");
            Assert.Equal(["a", "b", "a"], log.Read());
            Assert.Equal(["a", "b"], QuickSwitch.Rank(log.Read()));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void A_reflog_gives_each_switch_newest_first()
    {
        const string reflog = "checkout: moving from dev to app\ncommit: x\ncheckout: moving from main to dev\ncheckout: moving from dev to 1a2b3c4d\n";
        Assert.Equal(["app", "dev"], QuickSwitch.BranchUses(reflog));
    }
}
