using Crew.Core.Git;
using Crew.Core.Settings;

namespace Crew.Core.Tests;

public class IssueWorkTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
    private static readonly IReadOnlyList<string> Repos = [@"C:\code\crew", @"C:\code\api\"];

    private static GitFacts Facts(params GitBranch[] branches) => new("CREW-7", branches, [], []);

    [Fact]
    public void The_branch_Crew_made_comes_first_in_its_project_as_settings_write_it()
    {
        var made = new IssueBranch(@"c:\code\API", "feature/CREW-7-login", "dev");
        var found = Facts(new GitBranch("crew", "fix/CREW-7-other", Now));
        Assert.Equal((@"C:\code\api\", "feature/CREW-7-login"), IssueWork.Where(made, found, Repos));
    }

    [Fact]
    public void Else_the_newest_unmerged_branch_the_git_card_found()
    {
        var found = Facts(
            new GitBranch("crew", "feature/CREW-7-old", Now.AddDays(-5)),
            new GitBranch("api", "feature/CREW-7-merged", Now, MergedInto: ["dev"]),
            new GitBranch("crew", "feature/CREW-7-new", Now.AddDays(-1)));
        Assert.Equal((@"C:\code\crew", "feature/CREW-7-new"), IssueWork.Where(null, found, Repos));
        // Crew's branch in a folder that isn't a project any more: the Git card's.
        Assert.Equal((@"C:\code\crew", "feature/CREW-7-new"), IssueWork.Where(new IssueBranch(@"C:\gone", "b", "dev"), found, Repos));
    }

    [Fact]
    public void Nothing_when_no_local_repo_has_a_branch_for_it()
    {
        Assert.Null(IssueWork.Where(null, null, Repos)); // the Git card still reading
        Assert.Null(IssueWork.Where(null, Facts(new GitBranch("crew", "feature/CREW-7", Now, MergedInto: ["dev"])), Repos)); // all merged
        Assert.Null(IssueWork.Where(null, Facts(new GitBranch("elsewhere", "feature/CREW-7", Now)), Repos)); // not a project here
        Assert.Null(IssueWork.Where(null, Facts(new GitBranch("crew", "feature/CREW-7", Now)) with { From = GitFacts.Jira }, Repos)); // Jira's: maybe not on this PC
    }
}
