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
        // An app form SafeJoinLink refuses (it never should) leaves the web link, never "".
        return found == true && ChatText.AppLink(web) is { } app && ChatText.SafeJoinLink(app) is { Length: > 0 } safe ? safe : web;
    }

    /// <summary>
    /// Whether Join asks Windows again before it picks the link: whenever the last answer wasn't yes, so Teams installed
    /// since then opens in the app. The question is cheap and starts nothing. A yes is kept: if Teams went since, its
    /// msteams: link fails to open and <see cref="AfterFailedLaunch"/> opens the web instead.
    /// </summary>
    public static bool AskAgain(bool? last) => last != true;

    /// <summary>
    /// What to open when Windows couldn't open <paramref name="link"/>: for an msteams: link (the Teams app gone since
    /// Windows was asked), the same meeting or chat on the web; for any other, nothing ("").
    /// </summary>
    public static string AfterFailedLaunch(string? link) =>
        link is not null && link.TrimStart().StartsWith("msteams:", StringComparison.OrdinalIgnoreCase)
            ? ChatText.SafeJoinLink(ChatText.WebLink(link))
            : "";

    /// <summary>
    /// The few words a Join button shows on a long hover for a meeting that isn't on Teams ("Join on zoom.us"): Join
    /// opens any https link an invitation carries, so the host it goes to is said, in its ASCII form, so a lookalike
    /// name shows for what it is. Teams links, and links Join won't open, get none ("").
    /// </summary>
    public static string JoinHint(string? url) => JoinHost(url) is { Length: > 0 } host ? "Join on " + host : "";

    /// <summary>
    /// The host a meeting's link goes to when it isn't on Teams ("zoom.us"), in its ASCII form; "" for Teams links and
    /// links Join won't open. A notification has no hover, so a meeting's reminder says it on its line instead of
    /// <see cref="JoinHint"/>.
    /// </summary>
    public static string JoinHost(string? url)
    {
        if (!Uri.TryCreate(ChatText.SafeJoinLink(url), UriKind.Absolute, out var uri)) return "";
        return uri.Scheme == "msteams" || uri.IdnHost.Equals("teams.microsoft.com", StringComparison.OrdinalIgnoreCase) ? "" : uri.IdnHost;
    }

    /// <summary>A link Join opens that is Teams' own (teams.microsoft.com, or its msteams:// form).</summary>
    public static bool IsTeamsLink(string? url) => ChatText.SafeJoinLink(url).Length > 0 && JoinHost(url).Length == 0;
}
