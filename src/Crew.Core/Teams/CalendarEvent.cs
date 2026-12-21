namespace Crew.Core.Teams;

/// <summary>
/// An answer to a meeting, the user's own or an attendee's, as Outlook keeps it (Graph's responseStatus.response):
/// none (nothing asked, e.g. the user's own appointment), organizer, accepted, tentative, declined, or not answered.
/// </summary>
public enum MeetingResponse { None, Organizer, Accepted, Tentative, Declined, NotAnswered }

/// <summary>What the user sends back to an invitation (Accept, Tentative, Decline).</summary>
public enum MeetingAnswer { Accept, Tentative, Decline }

/// <summary>Someone on a meeting: the organizer, or an attendee with their kind (required, optional, resource) and answer.</summary>
public record CalendarPerson(string Name, string Email);

/// <summary>An attendee: their name and address, required / optional / resource, and their answer so far.</summary>
public record CalendarAttendee(string Name, string Email, string Type, MeetingResponse Response);

/// <summary>
/// One event of the user's Outlook calendar (a Teams meeting or any other), as Graph's calendarView gives it, its times
/// as instants (an all-day event from that day's local midnight to the next one's, in the user's zone). <see cref="Id"/>
/// is the occurrence's own id: each occurrence of a series has one, and it keys the event's element in the views.
/// </summary>
public record CalendarEvent(
    string Id,
    string Subject,
    DateTimeOffset Start,
    DateTimeOffset End,
    bool IsAllDay,
    string Location,
    CalendarPerson? Organizer,
    IReadOnlyList<CalendarAttendee> Attendees,
    bool IsOnlineMeeting,
    string? JoinUrl,
    MeetingResponse MyResponse,
    bool IsOrganizer,
    bool ResponseRequested,
    string ShowAs,
    bool IsCancelled,
    string BodyPreview,
    string? WebLink,
    string? SeriesMasterId,
    string Type)
{
    /// <summary>The subject as shown: trimmed, "(No title)" for none.</summary>
    public string Title => Subject.Trim() is { Length: > 0 } s ? s : "(No title)";

    /// <summary>What the sender wrote, without the Teams / Zoom / Meet block Join stands for (<see cref="MeetingInvite.Strip"/>).</summary>
    public string Description => MeetingInvite.Strip(BodyPreview);

    /// <summary>A meeting (others on it, or online), not a block of the user's own time.</summary>
    public bool IsMeeting => IsOnlineMeeting || JoinUrl is not null || Attendees.Count > 0;

    /// <summary>An invitation the user can answer: someone else's meeting that asks for an answer and still stands.</summary>
    public bool IsInvitation => !IsOrganizer && ResponseRequested && !IsCancelled && IsMeeting;

    /// <summary>One of a series (an occurrence or a moved one), or the series itself.</summary>
    public bool Recurring => SeriesMasterId is not null || Type is "occurrence" or "exception" or "seriesMaster";

    /// <summary>
    /// Where, one rule for the calendar's rows, its details and the reminders: the room (the location); else the host
    /// of a meeting that isn't on Teams ("zoom.us", <see cref="TeamsApp.JoinHost"/>); else "Teams meeting" for a Teams
    /// link, or an online meeting with no link; else nothing (a link Join won't open names nothing).
    /// </summary>
    public string Where =>
        Location.Trim() is { Length: > 0 } l ? l
        : TeamsApp.JoinHost(JoinUrl) is { Length: > 0 } host ? host
        : TeamsApp.IsTeamsLink(JoinUrl) || (IsOnlineMeeting && string.IsNullOrEmpty(JoinUrl)) ? "Teams meeting"
        : "";

    /// <summary>Over: it ended at or before <paramref name="now"/>.</summary>
    public bool Ended(DateTimeOffset now) => End <= now;

    /// <summary>Going on at <paramref name="now"/>.</summary>
    public bool InProgress(DateTimeOffset now) => Start <= now && now < End;

    /// <summary>
    /// The Jira issue keys its subject and preview name ("PROJ-12"), each once, subject first: those projects' keys,
    /// or with none named only the keys Crew <paramref name="known"/> (<see cref="CalendarAgenda.IssueKeys"/>).
    /// </summary>
    public IReadOnlyList<string> IssueKeys(IEnumerable<string>? projects, Func<string, bool> known) =>
        CalendarAgenda.IssueKeys(Subject + "\n" + BodyPreview, projects, known);

    /// <summary>The same in every field the views show (a refresh leaves its element alone when it is).</summary>
    public bool SameAs(CalendarEvent? other) =>
        other is not null
        && this with { Attendees = Array.Empty<CalendarAttendee>() } == other with { Attendees = Array.Empty<CalendarAttendee>() }
        && Attendees.SequenceEqual(other.Attendees);
}

/// <summary>An answer to show: "Accepted", "Tentative", "Declined", "Not answered", "Organizer".</summary>
public static class MeetingResponses
{
    public static string Label(MeetingResponse r) => r switch
    {
        MeetingResponse.Accepted => "Accepted",
        MeetingResponse.Tentative => "Tentative",
        MeetingResponse.Declined => "Declined",
        MeetingResponse.Organizer => "Organizer",
        _ => "Not answered",
    };

    /// <summary>Graph's word for an answer (responseStatus.response) as Crew's.</summary>
    public static MeetingResponse Parse(string? graph) => graph switch
    {
        "organizer" => MeetingResponse.Organizer,
        "accepted" => MeetingResponse.Accepted,
        "tentativelyAccepted" => MeetingResponse.Tentative,
        "declined" => MeetingResponse.Declined,
        "notResponded" => MeetingResponse.NotAnswered,
        _ => MeetingResponse.None,
    };

    /// <summary>The answer an <see cref="MeetingAnswer"/> leaves on the event.</summary>
    public static MeetingResponse Of(MeetingAnswer a) => a switch
    {
        MeetingAnswer.Accept => MeetingResponse.Accepted,
        MeetingAnswer.Tentative => MeetingResponse.Tentative,
        _ => MeetingResponse.Declined,
    };
}
