using Crew.Core.Git;
using Crew.Core.Settings;
using Xunit;

namespace Crew.Core.Tests;

public class MergeMethodsTests
{
    private static PullRequest Pr(string title = "Fix login", string url = "https://github.com/acme/api/pull/861") =>
        new(861, title, "INSTRUCT-12-fix", "dev", url, "sam", false);

    [Fact]
    public void For_TakesTheProjectsAndAnyProjectCommandsTickedMerge_SetToRunInIt()
    {
        List<ProjectCommand> saved =
        [
            new ProjectCommand { Project = @"c:\repo\", Title = "Skill", Command = "/merge {pr}", Merge = true },
            new ProjectCommand { Project = ProjectCommand.CurrentProject, Title = "Any", Command = "/merge {pr}", Merge = true },
            new ProjectCommand { Project = @"C:\Other", Title = "Other", Command = "/merge {pr}", Merge = true },
            new ProjectCommand { Project = @"C:\Repo", Title = "Tests", Command = "pytest", Merge = false },
            new ProjectCommand { Project = @"C:\Repo", Title = "Empty", Command = " ", Merge = true },
        ];
        var found = MergeMethods.For(saved, @"C:\Repo");
        Assert.Equal(["Skill", "Any"], found.Select(c => c.Title));
        Assert.All(found, c => Assert.Equal(@"C:\Repo", c.Project));
        Assert.Equal(saved[0].Id, found[0].Id);
    }

    [Fact]
    public void Options_OfSeveralProjects_OfferACommandOfTheSameNameOnce()
    {
        var a = MergeMethods.For([new ProjectCommand { Project = @"C:\A", Title = "Deploy", Command = "x {pr}", Merge = true }], @"C:\A");
        var b = MergeMethods.For([new ProjectCommand { Project = @"C:\B", Title = "Deploy", Command = "y {pr}", Merge = true }], @"C:\B");
        var options = MergeMethods.Options(new HashSet<string>(), [.. a, .. b]);
        Assert.Equal(["cmd:Deploy"], options.Select(o => o.Id));
    }

    [Fact]
    public void Runnable_AgentWithTitleNeedsNoCommand_ShellDoes()
    {
        Assert.True(new ProjectCommand { Program = "claude", Title = "Open with Claude", Command = "" }.Runnable);
        Assert.False(new ProjectCommand { Program = "claude", Title = " ", Command = "" }.Runnable);
        Assert.False(new ProjectCommand { Program = "powershell", Title = "Tests", Command = " " }.Runnable);
        Assert.False(new ProjectCommand { Program = "terminal", Title = "Tests", Command = "" }.Runnable);
        Assert.True(new ProjectCommand { Program = "terminal", Command = "pytest -q" }.Runnable);
    }

    [Fact]
    public void A_command_runs_in_its_project_with_its_text_filled()
    {
        var s = new CrewSettings
        {
            ProjectCommands =
            [
                new ProjectCommand { Project = ProjectCommand.CurrentProject, Title = "Merge", Command = "/merge {pr}", Merge = true },
            ],
        };
        var run = s.ProjectCommands[0].In(@"C:\Repo", "/merge 7");
        Assert.Equal((@"C:\Repo", "/merge 7", "Merge", true), (run.Project, run.Command, run.Title, run.Merge));
    }

    [Fact]
    public void Options_ListAllowedGitHubMethods_ThenCommands()
    {
        var command = new ProjectCommand { Project = @"C:\Repo", Title = "Skill", Command = "/merge", Merge = true };
        var untitled = new ProjectCommand { Project = @"C:\Repo", Title = "", Command = "/merge {pr}", Merge = true };
        var options = MergeMethods.Options(new HashSet<string> { "squash", "merge" }, [command, untitled]);
        Assert.Equal(["merge", "squash", "cmd:Skill", "cmd:/merge {pr}"], options.Select(o => o.Id));
        Assert.Equal(["Merge", "Squash and merge", "Skill", "/merge {pr}"], options.Select(o => o.Label));
        Assert.Null(options[0].Command);
        Assert.Same(command, options[2].Command);
    }

    [Fact]
    public void Chosen_IsTheRememberedOne_WhenOffered_ElseTheFirst()
    {
        var options = MergeMethods.Options(new HashSet<string> { "merge", "squash" }, []);
        Assert.Equal("squash", MergeMethods.Chosen("squash", options));
        Assert.Equal("merge", MergeMethods.Chosen(@"cmd:C:\Gone|x", options));
        Assert.Equal("merge", MergeMethods.Chosen("squash", []));
    }

    [Fact]
    public void Fill_PutsInThePullRequest_AnyCase()
    {
        var text = MergeMethods.Fill("/merge {pr} {BASE} {head} {repo} {issue} {Url}", Pr(), new Dictionary<string, string>());
        Assert.Equal("/merge 861 dev INSTRUCT-12-fix acme/api INSTRUCT-12 https://github.com/acme/api/pull/861", text);
    }

    [Fact]
    public void Fill_DoesNotRereadATitleWithBraces()
    {
        var text = MergeMethods.Fill("{title} {ticket} {unknown}", Pr(title: "Fix {x}"), new Dictionary<string, string> { ["{ticket}"] = "T-1" });
        Assert.Equal("Fix {x} T-1 {unknown}", text);
    }

    [Fact]
    public void Inputs_SkipPullRequestPlaceholders()
    {
        var inputs = MergeMethods.Inputs("/merge {pr} {Base} {branch:Target} {note}");
        Assert.Equal(["{branch:Target}", "{note}"], inputs.Select(i => i.Token));
    }

    [Fact]
    public void Repo_IsEmpty_ForANonGitHubUrl_AndIssue_WhenNoKey()
    {
        var pr = new PullRequest(3, "No key here", "feature", "dev", "https://example.com/x", "sam", false);
        Assert.Equal("[] []", MergeMethods.Fill("[{repo}] [{issue}]", pr, new Dictionary<string, string>()));
    }
}
