using Crew.Core.Git;

namespace Crew.Core.Tests;

public class BranchIdeasTests
{
    private static readonly WorkChange[] None = [];
    private static WorkChange[] Files(params string[] paths) => [.. paths.Select(p => new WorkChange(p, "M"))];
    private static string[] Names(IReadOnlyList<BranchIdea> ideas) => [.. ideas.Select(i => i.Name)];

    [Fact]
    public void The_issue_comes_first_then_the_changes_then_the_chat()
    {
        var ideas = BranchIdeas.For(("instruct-1401", "Tunnel login", "Task"), "Backend rejecting the tunnel origin", "Several frontend URLs", None, ["dev", "feat/a", "feat/b", "feature/c"]);
        Assert.Equal(
            [new("feat/INSTRUCT-1401-tunnel-login", BranchIdeas.FromIssue), new("feat/several-frontend-urls", BranchIdeas.FromChanges), new("fix/backend-rejecting-tunnel-origin", BranchIdeas.FromChat)],
            ideas);
    }

    [Fact]
    public void Follows_the_repositories_own_prefix()
    {
        Assert.Equal(["feature/dark-mode"], Names(BranchIdeas.For(null, "Dark mode", null, None, ["dev"])));
        Assert.Equal(["bugfix/A-1-login"], Names(BranchIdeas.For(("A-1", "Login", "Bug"), null, null, None, ["bugfix/x"])));
    }

    [Theory]
    [InlineData("Fix the login", "fix/login")]
    [InlineData("fix(auth): login isn't kept", "fix/login-isnt-kept")]
    [InlineData("Add a dark mode", "feature/dark-mode")]
    [InlineData("Address the review", "feature/address-review")]
    [InlineData("Résumé für später", "feature/resume-fur-spater")]
    [InlineData("دخول", null)]
    public void Names_a_title(string title, string? name) =>
        Assert.Equal(name is null ? [] : [name], Names(BranchIdeas.For(null, title, null, None, [])));

    [Fact]
    public void Changed_files_give_a_name()
    {
        Assert.Equal(["feature/cors-platform-origins"], Names(BranchIdeas.For(null, null, " ",
            Files("app/auth/auth.py", "app/tenancy/README.md", "settings.py", "tests/test_cors_platform_origins.py", "tests/test_reset_link_origin.py"), [])));
        Assert.Equal(["feature/update-auth"], Names(BranchIdeas.For(null, null, null, Files("app/auth/auth.py", "app/auth/keys.py", "settings.py"), [])));
        Assert.Empty(BranchIdeas.For(null, null, null, Files("src/index.ts"), []));
    }

    [Fact]
    public void A_name_that_exists_or_was_offered_is_left_out() =>
        Assert.Equal(["feature/dark-mode-two"], Names(BranchIdeas.For(null, "Dark mode two", "Dark mode", None, ["Feature/dark-mode"])));

    [Fact]
    public void Long_titles_are_cut_at_a_word()
    {
        var name = BranchIdeas.For(("INSTRUCT-1339", "Show hint button appears for questions with no hint content", null), null, null, None, [])[0].Name;
        Assert.Equal("feature/INSTRUCT-1339-show-hint-button-appears", name);
    }
}
