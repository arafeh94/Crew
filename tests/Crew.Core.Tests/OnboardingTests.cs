using Crew.Core.Ai;
using Crew.Core.Settings;

namespace Crew.Core.Tests;

public class OnboardingTests
{
    private static CrewSettings Ready() => new()
    {
        JiraBaseUrl = "https://x.atlassian.net",
        JiraEmail = "me@x.com",
        ProjectKeys = ["P"],
        Team = [new TeamMember("a", "Aya")],
        TeamsAccount = "me@x.com",
        TeamsTeamId = "t",
        ProjectPaths = [@"C:\code\app"],
        BaseBranches = ["dev", "app"],
        AiChain = [new ModelRef("claude", "sonnet")],
        ImageModel = new ModelRef("gemini", "flash"),
        OnboardedSteps = [Onboarding.Widgets],
    };

    [Fact]
    public void A_fresh_install_asks_every_step_but_branches()
    {
        // No project folders yet: branches are asked only once there are some.
        Assert.Equal([Onboarding.Jira, Onboarding.Team, Onboarding.Teams, Onboarding.Projects, Onboarding.Ai, Onboarding.Widgets],
            Onboarding.Missing(new CrewSettings(), false, false));
    }

    [Fact]
    public void A_set_up_user_is_asked_nothing()
    {
        Assert.Empty(Onboarding.Missing(Ready(), true, true));
    }

    [Fact]
    public void Missing_secrets_bring_back_their_steps()
    {
        Assert.Equal([Onboarding.Jira, Onboarding.Ai], Onboarding.Missing(Ready(), false, false));
    }

    [Fact]
    public void At_start_a_first_run_gets_every_missing_step()
    {
        Assert.Equal(Onboarding.Missing(new CrewSettings(), false, false), Onboarding.AtStart(new CrewSettings(), false, false));
    }

    [Fact]
    public void At_start_setup_already_shown_is_never_forced_again()
    {
        var s = new CrewSettings { OnboardingShown = true };
        Assert.Empty(Onboarding.AtStart(s, false, false));
    }

    [Fact]
    public void At_start_an_updated_install_is_not_forced_into_new_steps()
    {
        var s = Ready();
        s.OnboardedSteps = [];
        s.AiChain = [];
        Assert.Empty(Onboarding.AtStart(s, true, false));
    }

    [Fact]
    public void Widgets_is_the_last_step_and_asked_once()
    {
        Assert.Equal(Onboarding.Widgets, Onboarding.Order[^1]);
        var s = Ready();
        s.OnboardedSteps = [];
        Assert.Equal([Onboarding.Widgets], Onboarding.Missing(s, true, true));
        s.OnboardedSteps = [Onboarding.Widgets];
        Assert.Empty(Onboarding.Missing(s, true, true));
    }

    [Fact]
    public void Skipped_projects_and_confirmed_branches_are_not_asked_again()
    {
        var s = Ready();
        s.ProjectPaths = [];
        Assert.Equal([Onboarding.Projects], Onboarding.Missing(s, true, true));
        s.OnboardedSteps = [Onboarding.Widgets, Onboarding.Projects];
        Assert.Empty(Onboarding.Missing(s, true, true));

        s.ProjectPaths = [@"C:\code\app"];
        s.BaseBranches = ["main"]; // the untouched default: asked once
        Assert.Equal([Onboarding.Branches], Onboarding.Missing(s, true, true));
        s.OnboardedSteps.Add(Onboarding.Branches);
        Assert.Empty(Onboarding.Missing(s, true, true));
    }

    [Fact]
    public void Ai_needs_a_model_chain_and_a_vision_model()
    {
        var s = Ready();
        s.ImageModel = null;
        Assert.Equal([Onboarding.Ai], Onboarding.Missing(s, true, true));
    }
}
