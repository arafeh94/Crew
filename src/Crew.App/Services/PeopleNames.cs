using Crew.Core.Teams;

namespace Crew.App.Services;

/// <summary>
/// The people dropdowns' names from Microsoft Teams, "Layla Ham." (<see cref="TeamsNames"/>), by Jira account id:
/// Teams' people matched to the Jira team by email (where Jira shows it), else by name. Read once Teams is connected,
/// again each hour; someone not found on the Teams team keeps their Jira name.
/// </summary>
public static class PeopleNames
{
    private static IReadOnlyDictionary<string, string> _labels = new Dictionary<string, string>();
    private static IReadOnlyDictionary<string, string> _emails = new Dictionary<string, string>();
    private static IReadOnlyDictionary<string, TeamsPerson> _people = new Dictionary<string, TeamsPerson>();

    /// <summary>The Teams person a Jira person's name came from (<see cref="Of(string, string)"/>), or null.</summary>
    public static TeamsPerson? TeamsPersonOf(string accountId) =>
        Volatile.Read(ref _people).TryGetValue(accountId, out var p) ? p : null;
    private static Task? _loading;
    private static DateTime _at = DateTime.MinValue;
    private static int _version;

    /// <summary>Goes up with each new set of names: a dropdown built with an older one builds its rows again.</summary>
    public static int Version => Volatile.Read(ref _version);

    /// <summary>The person's Teams name, or <paramref name="jiraName"/> when they weren't found.</summary>
    public static string Of(string accountId, string jiraName) =>
        Volatile.Read(ref _labels).TryGetValue(accountId, out var label) ? label : jiraName;

    /// <summary>A Jira user's Teams name, else their Jira name.</summary>
    public static string Of(Crew.Core.Jira.JiraUser user) => Of(user.AccountId, user.DisplayName);

    /// <summary>A Jira user's Teams name; <paramref name="none"/> when there's no user.</summary>
    public static string Of(Crew.Core.Jira.JiraUser? user, string none) => user is null ? none : Of(user);

    /// <summary>A team member's Teams name, else their Jira name.</summary>
    public static string Of(Crew.Core.Settings.TeamMember member) => Of(member.AccountId, member.DisplayName);

    /// <summary>A Jira person's email as Jira showed it at the last read (for finding them in Teams), or null.</summary>
    public static string? EmailOf(string accountId) =>
        Volatile.Read(ref _emails).TryGetValue(accountId, out var mail) && mail.Trim().Length > 0 ? mail.Trim() : null;

    /// <summary>Reads the names in the background when they're an hour old or not read yet. Cheap to call often.</summary>
    public static void RefreshSoon()
    {
        if (!TeamsClock.Configured || _loading is { IsCompleted: false } || DateTime.Now - _at < TimeSpan.FromHours(1)) return;
        _at = DateTime.Now;
        _loading = Task.Run(LoadAsync);
    }

    private static async Task LoadAsync()
    {
        var host = AppHost.Instance;
        try
        {
            if (await TeamsClock.Instance.PeopleAsync(CancellationToken.None) is not { Count: > 0 } people) return;
            var emails = new Dictionary<string, string>();
            if (host.IsConfigured)
                foreach (var project in host.Settings.ProjectKeys)
                {
                    try { foreach (var (id, mail) in await host.Jira.AssignableEmailsAsync(project, CancellationToken.None)) emails[id] = mail; }
                    catch (Exception ex) { Log.Write($"teams names: Jira emails for {project}: {ex.Message}"); }
                }
            var team = host.Settings.Team;
            var matched = TeamsNames.People(team, emails, people);
            var labels = matched.ToDictionary(kv => kv.Key, kv => TeamsNames.Label(kv.Value));
            Volatile.Write(ref _people, matched);
            Volatile.Write(ref _labels, labels);
            Volatile.Write(ref _emails, emails);
            Interlocked.Increment(ref _version);
            Log.Write($"teams names: {labels.Count} of {team.Count} people named from Teams ({emails.Count} Jira emails, {people.Count} on the Teams team)");
        }
        catch (Exception ex)
        {
            _at = DateTime.MinValue; // try again on the next call
            Log.Write("teams names: " + ex.Message);
        }
    }
}
