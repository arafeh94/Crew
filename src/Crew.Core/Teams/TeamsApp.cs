namespace Crew.Core.Teams;

/// <summary>
/// The Microsoft Teams app on this PC, which Crew can do without. Join (chats, the calendar, a meeting's reminder) and
/// Open in Teams open it through msteams: links; without it they open the same meeting or chat on the web. Crew asks
/// Windows whether an app takes msteams: links (new Teams and classic both do), never starting one; this says what the
/// answer means. <c>found</c> is that answer: true, false, or null when Windows couldn't say.
/// </summary>
public static class TeamsApp
{
    public const string Name = "Microsoft Teams";

    /// <summary>Microsoft's download page for the Teams app, opened in the browser by Get Teams.</summary>
    public const string Download = "https://www.microsoft.com/microsoft-teams/download-app";

    /// <summary>What goes without it, for the missing-tools notification.</summary>
    public const string Why = "without it, meetings and chats open in the browser";

    /// <summary>
    /// Whether to say Teams is missing (setup's Teams step, the missing-tools notification): only when Windows said no
    /// app takes msteams: links. When it couldn't say, nothing is said: Join opens the web link, which works either way.
    /// </summary>
    public static bool Missing(bool? found) => found == false;

    /// <summary>Setup's words when Teams is missing; null when there's nothing to say.</summary>
    public static string? Note(bool? found) => Missing(found) ? "Teams app not found: meetings and chats open in the browser." : null;

    /// <summary>The toast after Retry asked Windows again.</summary>
    public static string Checked(bool? found) => found switch
    {
        true => "Teams found",
        false => "Teams still not found",
        null => "Couldn't check for Teams",
    };

    /// <summary>
    /// The link Join or Open in Teams opens. <see cref="ChatText.SafeJoinLink"/>'s rules first: anything else is "", so
    /// nothing opens. Then the msteams:// form (<see cref="ChatText.AppLink"/>) only when Windows said an app takes it;
    /// else the same meeting or chat on the web, an msteams:// link given back in its https form
    /// (<see cref="ChatText.WebLink"/>), as it would open nothing without the app.
    /// </summary>
    public static string Link(string? url, bool? found)
    {
        var web = ChatText.SafeJoinLink(ChatText.WebLink(ChatText.SafeJoinLink(url)));
        if (web.Length == 0) return "";
        return found == true && ChatText.AppLink(web) is { } app ? ChatText.SafeJoinLink(app) : web;
    }
}
