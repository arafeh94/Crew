using System.Text.RegularExpressions;

namespace Crew.Core.Teams;

/// <summary>
/// The words an invitation's sender wrote, without the block Teams, Zoom or Google Meet adds under them: the line of
/// underscores, "Microsoft Teams meeting", "Join: https://…", the meeting ID and passcode, dial-in numbers, "Need help?",
/// "Join Zoom Meeting", "Join with Google Meet" and the rest. Join has its own button, so the details show none of it.
/// </summary>
public static partial class MeetingInvite
{
    /// <summary>Where a generated block starts: everything from the first of these on is the service's, not the sender's.</summary>
    [GeneratedRegex(
        @"_{8,}"                                              // Teams' and Outlook's rule over the block
        + @"|-::~:~::"                                        // Google Calendar's
        + @"|Microsoft Teams (?:meeting|Need help\?)"
        + @"|\bJoin:\s*https?://"
        + @"|Join the meeting now|Join on your computer|Join on the web|Join with a video conferencing device"
        + @"|\bMeeting ID:|\bDial in by phone|For organizers: Meeting options"
        + @"|[^\n]*is inviting you to a scheduled Zoom meeting|Join Zoom Meeting|https?://[\w.-]*zoom\.us/j/"
        + @"|Join with Google Meet|https?://meet\.google\.com/|Join by phone",
        RegexOptions.IgnoreCase)]
    private static partial Regex BlockStart();

    /// <summary>
    /// <paramref name="body"/> (Graph's plain-text bodyPreview) up to the generated block, trimmed; "" when nothing of
    /// the sender's is left.
    /// </summary>
    public static string Strip(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "";
        var m = BlockStart().Match(body);
        var kept = m.Success ? body[..m.Index] : body;
        return kept.Trim();
    }
}
