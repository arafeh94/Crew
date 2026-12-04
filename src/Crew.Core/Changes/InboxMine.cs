namespace Crew.Core.Changes;

/// <summary>
/// The Inbox's "Mine" filter, read from a notification's title (EventText): yours when it's about your own task
/// (started, moved, assigned to you, unassigned) or a comment answering or @mentioning you ("replied on"). Others'
/// comments and changes to teammates' tasks aren't. Works on old notifications too: only the title is stored.
/// </summary>
public static class InboxMine
{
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
