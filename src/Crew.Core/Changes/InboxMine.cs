namespace Crew.Core.Changes;

/// <summary>
/// The Inbox's "Mine" filter, read from a notification's title (EventText): yours when it's about your own task
/// (started, moved, assigned to you, unassigned) or a comment answering or @mentioning you ("replied on"). Others'
/// comments and changes to teammates' tasks aren't. Works on old notifications too: only the title is stored.
/// </summary>
public static partial class InboxMine
{
    /// <summary>
    /// The rules' "about me": yours as the Mine filter reads it, or a notification with your name anywhere in it
    /// (a comment that names you, a change you made).
    /// </summary>
    public static bool IsAbout(string title, string body, string? myName) =>
        IsMine(title, myName) || !string.IsNullOrWhiteSpace(myName)
            && (title.Contains(myName.Trim(), StringComparison.OrdinalIgnoreCase) || (body ?? "").Contains(myName.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The rules' "not about me": a change to the team's issues that isn't about you. Never one of Crew's own messages
    /// (a merge that failed, an expired token, a widget's note): those are for you. False while your name isn't known.
    /// </summary>
    public static bool IsOthers(string title, string body, string? myName) =>
        !string.IsNullOrWhiteSpace(myName) && TeamChange().IsMatch(title) && !IsAbout(title, body, myName);

    /// <summary>A title <see cref="EventText"/> writes: a change to an issue, or a comment on one.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"^(.+ (started|unassigned from|commented on|replied on) [A-Za-z][A-Za-z0-9_]*-\d+|.+ moved (.+'s )?[A-Za-z][A-Za-z0-9_]*-\d+: .+ → .+|[A-Za-z][A-Za-z0-9_]*-\d+ assigned to .+|\d+ team updates)$")]
    private static partial System.Text.RegularExpressions.Regex TeamChange();

    public static bool IsMine(string title, string? myName)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;
        if (title.Contains(" replied on ", StringComparison.Ordinal)) return true;
        if (Git.ReviewNotice.IsReview(title)) return true; // a review you started
        if (title.StartsWith(InboxTarget.UpdateTitle, StringComparison.Ordinal)) return true; // your Crew's update
        if (string.IsNullOrWhiteSpace(myName)) return false;
        var me = myName.Trim();
        return title.StartsWith(me + " started ", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith(me + " moved ", StringComparison.OrdinalIgnoreCase) && !title.Contains("'s ", StringComparison.Ordinal)
            || title.Contains(" moved " + me + "'s ", StringComparison.OrdinalIgnoreCase)
            || title.EndsWith(" assigned to " + me, StringComparison.OrdinalIgnoreCase)
            || title.StartsWith(me + " unassigned from ", StringComparison.OrdinalIgnoreCase);
    }
}
