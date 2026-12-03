namespace Crew.Core.Settings;

/// <summary>
/// The setup steps, in order. On a first run Crew asks for every step that isn't set up before it shows the home page
/// (<see cref="AtStart"/>); after that, only Settings → Run setup opens them.
/// </summary>
public static class Onboarding
{
    public const string Jira = "jira", Team = "team", Teams = "teams", Projects = "projects", Branches = "branches", Ai = "ai", Widgets = "widgets";

    public static readonly IReadOnlyList<string> Order = [Jira, Team, Teams, Projects, Branches, Ai, Widgets];

    /// <summary>The steps still to do, in order.</summary>
    public static IReadOnlyList<string> Missing(CrewSettings s, bool hasJiraToken, bool hasRelayKey) =>
        Order.Where(step => !Done(step, s, hasJiraToken, hasRelayKey)).ToList();

    /// <summary>
    /// The steps Crew opens setup with on its own at start: the missing ones on a first run only. Never once setup has
    /// been shown, and never for an install that was set up before (an update adding a step doesn't force it).
    /// </summary>
    public static IReadOnlyList<string> AtStart(CrewSettings s, bool hasJiraToken, bool hasRelayKey) =>
        s.OnboardingShown || SetUpBefore(s, hasJiraToken) ? [] : Missing(s, hasJiraToken, hasRelayKey);

    private static bool SetUpBefore(CrewSettings s, bool hasJiraToken) =>
        hasJiraToken || s.JiraEmail.Trim().Length > 0 || s.OnboardedSteps.Count > 0;

    public static bool Done(string step, CrewSettings s, bool hasJiraToken, bool hasRelayKey) => step switch
    {
        Jira => hasJiraToken && s.JiraEmail.Trim().Length > 0 && s.JiraBaseUrl.Trim().Length > 0 && s.ProjectKeys.Count > 0,
        Team => s.Team.Count > 0,
        Teams => s.TeamsAccount.Length > 0 && s.TeamsTeamId.Length > 0,
        // Optional: done with a folder, or once skipped.
        Projects => s.ProjectPaths.Any(p => !string.IsNullOrWhiteSpace(p)) || s.OnboardedSteps.Contains(Projects),
        // Only with project folders; done once confirmed, or when the list isn't the untouched default.
        Branches => !s.ProjectPaths.Any(p => !string.IsNullOrWhiteSpace(p)) || s.OnboardedSteps.Contains(Branches)
                    || !(s.BaseBranches.Count == 1 && s.BaseBranches[0] == "main"),
        Ai => hasRelayKey && s.AiChain.Count > 0 && s.ImageModel is not null,
        // Optional: done once finished or skipped.
        Widgets => s.OnboardedSteps.Contains(Widgets),
        _ => true,
    };
}
