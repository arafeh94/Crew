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
        TeamsChatAllowedFor = "ME@x.com",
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
        Assert.Equal([Onboarding.Teams, Onboarding.Chat, Onboarding.Jira, Onboarding.Team, Onboarding.Projects, Onboarding.Ai, Onboarding.Widgets],
            Onboarding.Missing(new CrewSettings(), false, false));
    }

    [Fact]
    public void Teams_chat_is_required_and_asked_again_for_another_account()
    {
        Assert.Contains(Onboarding.Chat, Onboarding.Required);
        var s = Ready();
        s.TeamsChatAllowedFor = "";
        Assert.Equal([Onboarding.Chat], Onboarding.RequiredMissing(s, true, true));
        Assert.Equal([Onboarding.Chat], Onboarding.AtStart(s, true, true)); // at every start until allowed
        s.TeamsChatAllowedFor = "me@x.com";
        Assert.Empty(Onboarding.RequiredMissing(s, true, true));
        s.TeamsAccount = "other@x.com"; // switched account: allowed again for that one
        Assert.Equal([Onboarding.Chat], Onboarding.RequiredMissing(s, true, true));
        s.TeamsAccount = ""; // no Microsoft account: both Teams steps are missing
        Assert.Equal([Onboarding.Teams, Onboarding.Chat], Onboarding.RequiredMissing(s, true, true));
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
    public void At_start_a_shown_setup_with_everything_required_is_not_opened()
    {
        var s = Ready();
        s.OnboardingShown = true;
        s.OnboardedSteps = [];
        s.ProjectPaths = [];
        Assert.Empty(Onboarding.AtStart(s, true, true));
    }

    [Fact]
    public void At_start_an_updated_install_is_not_forced_into_new_optional_steps()
    {
        var s = Ready();
        s.OnboardedSteps = [];
        Assert.Empty(Onboarding.AtStart(s, true, true));
    }

    [Fact]
    public void At_start_a_missing_required_step_is_forced_every_time_until_done()
    {
        var s = Ready();
        s.OnboardingShown = true;
        s.OnboardedSteps = [];
        s.ProjectPaths = [];
        s.AiChain = [];
        Assert.Equal([Onboarding.Ai], Onboarding.AtStart(s, true, true));
        Assert.Equal([Onboarding.Jira, Onboarding.Ai], Onboarding.AtStart(s, false, true));
        s.Team = [];
        Assert.Equal([Onboarding.Jira, Onboarding.Team, Onboarding.Ai], Onboarding.AtStart(s, false, true));
    }

    [Fact]
    public void At_start_a_new_version_asks_only_for_steps_not_done_once()
    {
        var s = Ready();
        s.OnboardingShown = true;
        Assert.Empty(Onboarding.AtStart(s, true, true, "1.0.336.0")); // all set up: an update asks nothing
        s.OnboardedSteps = [.. s.OnboardedSteps.Where(x => x != Onboarding.Widgets)]; // a step an update added
        Assert.Equal([Onboarding.Widgets], Onboarding.AtStart(s, true, true, "1.0.337.0"));
        s.OnboardedVersion = "1.0.337.0";
        Assert.Empty(Onboarding.AtStart(s, true, true, "1.0.337.0")); // optional: asked once, not at every start
        Assert.Empty(Onboarding.AtStart(s, true, true, "1.0.337.0"));
        Assert.Empty(Onboarding.AtStart(s, true, true)); // run unpackaged: no version, no forced setup
        s.SetupAfterUpdates = false;
        Assert.Empty(Onboarding.AtStart(s, true, true, "1.0.338.0"));
    }

    [Fact]
    public void Finishing_needs_every_required_step_and_no_optional_one()
    {
        var s = Ready();
        s.OnboardedSteps = []; // widgets and project folders skipped: still finished
        s.ProjectPaths = [];
        Assert.Empty(Onboarding.RequiredMissing(s, true, true));
        s.Team = [];
        s.AiChain = [];
        Assert.Equal([Onboarding.Jira, Onboarding.Team, Onboarding.Ai], Onboarding.RequiredMissing(s, false, true));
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
    public void Ai_needs_a_model_chain_and_vision_uses_relays_default_until_one_is_picked()
    {
        var s = Ready();
        s.ImageModel = null;
        Assert.Empty(Onboarding.Missing(s, true, true));
        s.AiChain = [];
        Assert.Equal([Onboarding.Ai], Onboarding.Missing(s, true, true));
    }
}
