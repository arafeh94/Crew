namespace Crew.Core.Changes;

/// <summary>
/// What an Inbox notification opens besides an issue (its key) or a pull request ("pr:repo#n"): a Settings section,
/// as "settings:General". Kept in the notification's issue-key column, like the pull request targets.
/// </summary>
public static class InboxTarget
{
    public const string SettingsPrefix = "settings:";

    /// <summary>The title of the "new Crew commits on GitHub" notification (it opens Settings at General, by Update).</summary>
    public const string UpdateTitle = "Crew update ready";

    public static string Settings(string section) => SettingsPrefix + section;

    /// <summary>Home's Actions panel: where the daily brief's cards are (its "N things need you" notification).</summary>
    public const string Actions = "home:actions";

    public const string ThreadPrefix = "thread:";

    /// <summary>An Ask Claude thread in the Git tab (spec 7: it finished, waits or failed while Crew was behind): "thread:id|repo".</summary>
    public static string Thread(string repo, string id) => ThreadPrefix + id + "|" + repo;

    /// <summary>The repo and thread a target opens; null for anything else.</summary>
    public static (string Repo, string Id)? ParseThread(string? target)
    {
        if (target is null || !target.StartsWith(ThreadPrefix, StringComparison.Ordinal)) return null;
        var bar = target.IndexOf('|', ThreadPrefix.Length);
        return bar > ThreadPrefix.Length && bar < target.Length - 1 ? (target[(bar + 1)..], target[ThreadPrefix.Length..bar]) : null;
    }

    /// <summary>The Settings section a target opens ("General"); null for anything else (an issue key, a PR).</summary>
    public static string? SettingsSection(string? target) =>
        target is not null && target.StartsWith(SettingsPrefix, StringComparison.Ordinal) && target.Length > SettingsPrefix.Length
            ? target[SettingsPrefix.Length..]
            : null;
}
