namespace Crew.Core.Settings;

/// <summary>
/// The setup steps, in order. On a first run Crew asks for every step that isn't set up before it shows the home page;
/// after that only for missing required ones (<see cref="AtStart"/>). Settings → Run setup shows them all.
/// </summary>
public static class Onboarding
{
    public const string Jira = "jira", Team = "team", Teams = "teams", Projects = "projects", Branches = "branches", Ai = "ai", Widgets = "widgets";

    public static readonly IReadOnlyList<string> Order = [Jira, Team, Teams, Projects, Branches, Ai, Widgets];

    /// <summary>The steps still to do, in order.</summary>
    public static IReadOnlyList<string> Missing(CrewSettings s, bool hasJiraToken, bool hasRelayKey) =>
        Order.Where(step => !Done(step, s, hasJiraToken, hasRelayKey)).ToList();

    /// <summary>The steps Crew can't work without: setup opens at every start until they are done.</summary>
    public static readonly IReadOnlySet<string> Required = new HashSet<string> { Jira, Team, Teams, Ai };

    /// <summary>
    /// The steps Crew opens setup with on its own at start. A new Crew version (<paramref name="version"/> isn't the
    /// one that last opened setup): every step, like Settings → Run setup, so each update walks through what's new.
    /// A first run: every missing step, optional ones included. After that: only missing required steps.
    /// </summary>
    public static IReadOnlyList<string> AtStart(CrewSettings s, bool hasJiraToken, bool hasRelayKey, string? version = null)
    {
        if (!string.IsNullOrEmpty(version) && s.SetupAfterUpdates && s.OnboardedVersion != version) return Order;
        var missing = Missing(s, hasJiraToken, hasRelayKey);
        return s.OnboardingShown || SetUpBefore(s, hasJiraToken) ? missing.Where(Required.Contains).ToList() : missing;
    }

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
