using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Crew.Core.Teams;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

/// <summary>The calendar's Graph client, against a fake HTTP handler: nothing here reaches Microsoft Graph.</summary>
public class CalendarClientTests
{
    /// <summary>
    /// A made-up zone with a clock change at midnight both ways: +02:00, summer +03:00 from the last Sunday of March at
    /// 00:00 (that midnight doesn't exist) to the last Sunday of October at 01:00 summer time (its midnight happens twice).
    /// </summary>
    internal static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("Test Standard Time", TimeSpan.FromHours(2), "Test", "Test Standard Time", "Test Daylight Time",
    [
        TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2000, 1, 1), new DateTime(2099, 12, 31), TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 0, 0, 0), 3, 5, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 1, 0, 0), 10, 5, DayOfWeek.Sunday)),
    ]);

    private static readonly TimeSpan Winter = TimeSpan.FromHours(2);

    private static (CalendarClient Client, FakeHttpHandler Http, List<string> Tokens) Make()
    {
        var http = new FakeHttpHandler();
        var tokens = new List<string>();
        var client = new CalendarClient(new HttpClient(http),
            _ => { tokens.Add("read"); return Task.FromResult("read-tok"); },
            _ => { tokens.Add("answer"); return Task.FromResult("answer-tok"); },
            Zone);
        return (client, http, tokens);
    }

    private static string Url(FakeHttpHandler http, int i) => Uri.UnescapeDataString(http.Requests[i].RequestUri!.AbsoluteUri);

    // The shape of GET /me/calendarView with Prefer: outlook.timezone (Graph's docs, List calendarView).
    internal static string Event(string id, string subject, string start, string end, string zone = "Test Standard Time",
        bool allDay = false, string? join = null, string response = "notResponded", bool organizer = false, bool cancelled = false,
        string preview = "", string location = "", string attendees = "", string type = "singleInstance", string? series = null) =>
        $$"""
        {"id":"{{id}}","subject":"{{subject}}","bodyPreview":"{{preview}}","isAllDay":{{(allDay ? "true" : "false")}},"isCancelled":{{(cancelled ? "true" : "false")}},
         "isOrganizer":{{(organizer ? "true" : "false")}},"responseRequested":true,"showAs":"busy","type":"{{type}}","seriesMasterId":{{(series is null ? "null" : "\"" + series + "\"")}},
         "webLink":"https://outlook.office365.com/owa/?itemid={{id}}","isOnlineMeeting":{{(join is null ? "false" : "true")}},
         "onlineMeeting":{{(join is null ? "null" : "{\"joinUrl\":\"" + join + "\"}")}},
         "responseStatus":{"response":"{{response}}","time":"0001-01-01T00:00:00Z"},
         "start":{"dateTime":"{{start}}","timeZone":"{{zone}}"},"end":{"dateTime":"{{end}}","timeZone":"{{zone}}"},
         "location":{"displayName":"{{location}}","locationType":"default"},
         "organizer":{"emailAddress":{"name":"Layla Hammoud","address":"layla@corp.com"} },
         "attendees":[{{attendees}}]}
        """;

    internal static string Attendee(string name, string email, string response, string type = "required") =>
        $$"""{"type":"{{type}}","status":{"response":"{{response}}","time":"2026-12-20T10:00:00Z"},"emailAddress":{"name":"{{name}}","address":"{{email}}"} }""";

    private const string Join = "https://teams.microsoft.com/l/meetup-join/19%3ameeting_abc%40thread.v2/0?context=%7b%7d";

    [Fact]
    public async Task A_range_is_read_from_calendarView_with_only_the_fields_shown_in_the_users_time_zone()
    {
        var (client, http, tokens) = Make();
        http.Respond("""{"value":[]}""");
        var range = CalendarRange.Day(new DateOnly(2026, 12, 21), Zone);

        var result = await client.EventsAsync(range, CancellationToken.None);

        Assert.True(result.Ok);
        var url = Url(http, 0);
        Assert.StartsWith("https://graph.microsoft.com/v1.0/me/calendarView?", url);
        Assert.Contains("startDateTime=2026-12-20T22:00:00Z&endDateTime=2026-12-21T22:00:00Z", url); // local midnights, as UTC
        Assert.Contains("$select=subject,start,end,isAllDay,location,organizer,attendees,isOnlineMeeting,onlineMeeting,responseStatus,responseRequested,isOrganizer,showAs,isCancelled,bodyPreview,webLink,seriesMasterId,type", url);
        Assert.Contains("$orderby=start/dateTime&$top=50", url);
        Assert.DoesNotContain("body,", url); // the preview only, never the whole body
        Assert.Equal("Bearer read-tok", http.Requests[0].Headers.Authorization!.ToString());
        Assert.Equal("outlook.timezone=\"Test Standard Time\"", string.Join(";", http.Requests[0].Headers.GetValues("Prefer")));
        Assert.Equal(HttpMethod.Get, http.Requests[0].Method);
        Assert.Equal(["read"], tokens);
    }

    [Fact]
    public async Task An_event_has_its_times_people_answers_join_link_and_the_rest_and_the_list_comes_all_day_first_then_by_start()
    {
        var (client, http, _) = Make();
        var people = Attendee("Tarek Saleh", "tarek@corp.com", "accepted") + "," + Attendee("Aya Shahal", "aya@corp.com", "tentativelyAccepted", "optional")
            + "," + Attendee("Room 4", "room4@corp.com", "none", "resource");
        http.Respond($$"""
        {"value":[
          {{Event("e2", "Planning PROJ-7", "2026-12-21T14:00:00.0000000", "2026-12-21T15:00:00.0000000", location: "Room 4", attendees: people, response: "accepted")}},
          {{Event("e1", "Standup", "2026-12-21T09:00:00.0000000", "2026-12-21T09:15:00.0000000", join: Join, preview: "Daily sync, see PROJ-12 and UTF-8", type: "occurrence", series: "s1")}},
          {{Event("e0", "Leave", "2026-12-21T00:00:00.0000000", "2026-12-22T00:00:00.0000000", allDay: true, response: "organizer", organizer: true)}}
        ]}
        """);

        var events = (await client.EventsAsync(CalendarRange.Day(new DateOnly(2026, 12, 21), Zone), CancellationToken.None)).Value!;

        Assert.Equal(["e0", "e1", "e2"], events.Select(e => e.Id));
        var standup = events[1];
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 9, 0, 0, Winter), standup.Start);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 9, 15, 0, Winter), standup.End);
        Assert.Equal(Join, standup.JoinUrl);
        Assert.True(standup.IsOnlineMeeting);
        Assert.Equal("Teams meeting", standup.Where); // no location: online
        Assert.Equal(MeetingResponse.NotAnswered, standup.MyResponse);
        Assert.True(standup.IsInvitation);
        Assert.True(standup.Recurring);
        Assert.Equal("s1", standup.SeriesMasterId);
        Assert.Equal(new CalendarPerson("Layla Hammoud", "layla@corp.com"), standup.Organizer);
        Assert.Equal("https://outlook.office365.com/owa/?itemid=e1", standup.WebLink);
        Assert.Equal("Daily sync, see PROJ-12 and UTF-8", standup.BodyPreview);

        var planning = events[2];
        Assert.Equal("Room 4", planning.Where);
        Assert.Null(planning.JoinUrl);
        Assert.Equal(MeetingResponse.Accepted, planning.MyResponse);
        Assert.Equal(
            [new CalendarAttendee("Tarek Saleh", "tarek@corp.com", "required", MeetingResponse.Accepted),
             new CalendarAttendee("Aya Shahal", "aya@corp.com", "optional", MeetingResponse.Tentative),
             new CalendarAttendee("Room 4", "room4@corp.com", "resource", MeetingResponse.None)],
            planning.Attendees);

        var leave = events[0];
        Assert.True(leave.IsAllDay);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 0, 0, 0, Winter), leave.Start);
        Assert.Equal(new DateTimeOffset(2026, 12, 22, 0, 0, 0, Winter), leave.End);
        Assert.False(leave.IsInvitation); // the user's own
        Assert.False(leave.IsMeeting);
    }

    [Fact]
    public async Task Pages_are_followed_and_an_event_on_two_pages_counts_once()
    {
        var (client, http, _) = Make();
        http.Respond($$"""{"@odata.nextLink":"https://graph.microsoft.com/v1.0/me/calendarView?$skiptoken=abc","value":[{{Event("a", "A", "2026-12-21T09:00:00", "2026-12-21T10:00:00")}}]}""")
            .Respond($$"""{"value":[{{Event("a", "A", "2026-12-21T09:00:00", "2026-12-21T10:00:00")}},{{Event("b", "B", "2026-12-21T08:00:00", "2026-12-21T08:30:00")}}]}""");

        var events = (await client.EventsAsync(CalendarRange.Day(new DateOnly(2026, 12, 21), Zone), CancellationToken.None)).Value!;

        Assert.Equal(2, http.Requests.Count);
        Assert.Equal("https://graph.microsoft.com/v1.0/me/calendarView?$skiptoken=abc", Url(http, 1));
        Assert.Contains("outlook.timezone", string.Join(";", http.Requests[1].Headers.GetValues("Prefer"))); // every page in the user's zone
        Assert.Equal(["b", "a"], events.Select(e => e.Id));
    }

    [Fact]
    public void Times_Graph_gives_in_another_zone_or_UTC_are_the_same_instants()
    {
        JsonNode Time(string at, string zone) => JsonNode.Parse($$"""{"dateTime":"{{at}}","timeZone":"{{zone}}"}""")!;

        Assert.Equal(new DateTimeOffset(2026, 12, 21, 7, 0, 0, TimeSpan.Zero), CalendarClient.Time(Time("2026-12-21T07:00:00.0000000", "UTC"), Zone));
        // Pacific Standard Time in December is UTC-8.
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.FromHours(-8)), CalendarClient.Time(Time("2026-12-21T09:00:00", "Pacific Standard Time"), Zone));
        // A zone name the system doesn't know: taken as the user's.
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 9, 0, 0, Winter), CalendarClient.Time(Time("2026-12-21T09:00:00", "Nowhere Standard Time"), Zone));
        // Summer in the user's zone: +03:00.
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.FromHours(3)), CalendarClient.Time(Time("2026-07-01T09:00:00", "Test Standard Time"), Zone));
        // An all-day event Outlook kept in UTC is still the user's local day.
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 0, 0, 0, Winter), CalendarClient.Time(Time("2026-12-24T00:00:00", "UTC"), Zone, allDay: true));
        Assert.Null(CalendarClient.Time(Time("not a time", "UTC"), Zone));
    }

    [Fact]
    public void The_zone_Graph_is_asked_for_is_the_Windows_name()
    {
        Assert.Equal("Test Standard Time", CalendarClient.WindowsZone(Zone));
        Assert.Equal("UTC", CalendarClient.WindowsZone(TimeZoneInfo.Utc));
        if (TimeZoneInfo.TryFindSystemTimeZoneById("America/New_York", out var iana) && iana.HasIanaId)
            Assert.Equal("Eastern Standard Time", CalendarClient.WindowsZone(iana));
    }

    [Theory]
    [InlineData(MeetingAnswer.Accept, "accept")]
    [InlineData(MeetingAnswer.Tentative, "tentativelyAccept")]
    [InlineData(MeetingAnswer.Decline, "decline")]
    public async Task An_answer_posts_to_its_action_with_the_message_and_tells_the_organizer(MeetingAnswer answer, string action)
    {
        var (client, http, tokens) = Make();
        http.Respond("", HttpStatusCode.Accepted);

        var done = await client.AnswerAsync("AAMk=a/b", answer, "  Running 5 min late  ", CancellationToken.None);

        Assert.True(done.Ok);
        Assert.Equal(HttpMethod.Post, http.Requests[0].Method);
        Assert.Equal($"https://graph.microsoft.com/v1.0/me/events/AAMk%3Da%2Fb/{action}", http.Requests[0].RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer answer-tok", http.Requests[0].Headers.Authorization!.ToString());
        Assert.Equal(["answer"], tokens); // Calendars.ReadWrite only for answers
        var body = JsonNode.Parse(http.Bodies[0]!)!;
        Assert.Equal("Running 5 min late", (string?)body["comment"]);
        Assert.True((bool)body["sendResponse"]!);
    }

    [Fact]
    public void An_answer_without_a_message_sends_none_and_a_long_one_is_cut()
    {
        Assert.Equal("""{"sendResponse":true}""", CalendarClient.AnswerBody("   ").ToJsonString());
        Assert.Equal(CalendarClient.CommentMax, ((string?)CalendarClient.AnswerBody(new string('x', 900))["comment"])!.Length);
    }

    [Fact]
    public async Task Graphs_refusals_come_back_as_problems_with_what_to_do()
    {
        var (client, http, _) = Make();
        http.Respond("""{"error":{"code":"ErrorAccessDenied","message":"Access is denied."}}""", HttpStatusCode.Forbidden)
            .Respond("""{"error":{"code":"TooManyRequests","message":"slow down"}}""", (HttpStatusCode)429, ("Retry-After", "12"))
            .Respond("""{"error":{"code":"ErrorItemNotFound","message":"The specified object was not found in the store."}}""", HttpStatusCode.NotFound);
        var range = CalendarRange.Day(new DateOnly(2026, 12, 21), Zone);

        var refused = await client.EventsAsync(range, CancellationToken.None);
        var slow = await client.EventsAsync(range, CancellationToken.None);
        var gone = await client.AnswerAsync("x", MeetingAnswer.Accept, null, CancellationToken.None);

        Assert.Equal(ChatProblem.Forbidden, refused.Problem);
        Assert.Contains("Calendars.Read", refused.Error);
        Assert.Contains("Access is denied.", refused.Error);
        Assert.Equal(ChatProblem.Throttled, slow.Problem);
        Assert.Equal(TimeSpan.FromSeconds(12), slow.RetryAfter);
        Assert.Equal(ChatProblem.NotFound, gone.Problem);
        Assert.False(gone.Value);
    }

    [Fact]
    public async Task Outlook_not_reached_is_a_failed_result_not_an_exception()
    {
        var client = new CalendarClient(new HttpClient(new Unreachable()), _ => Task.FromResult("t"), null, Zone);
        var result = await client.EventsAsync(CalendarRange.Day(new DateOnly(2026, 12, 21), Zone), CancellationToken.None);
        Assert.Equal(ChatProblem.Failed, result.Problem);
        Assert.Contains("Couldn't reach Outlook", result.Error);
    }

    private sealed class Unreachable : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("No such host is known.");
    }

    [Fact]
    public void A_meetings_issue_keys_come_from_its_subject_and_preview_of_the_projects_only()
    {
        var e = CalendarClient.Parse(JsonNode.Parse(Event("e", "Review PROJ-7 and OPS-2", "2026-12-21T09:00:00", "2026-12-21T10:00:00",
            preview: "Notes for PROJ-12, PROJ-7 again, ISO-8601 dates")), Zone)!;

        Assert.Equal(["PROJ-7", "OPS-2", "PROJ-12", "ISO-8601"], e.IssueKeys());
        Assert.Equal(["PROJ-7", "PROJ-12"], e.IssueKeys(["proj"]));
    }

    [Fact]
    public void A_join_link_pasted_in_the_location_or_preview_counts_when_Teams_gave_none()
    {
        var pasted = CalendarClient.Parse(JsonNode.Parse(Event("e", "Sync", "2026-12-21T09:00:00", "2026-12-21T10:00:00",
            preview: "Join: https://teams.microsoft.com/meet/123456789?p=abcDEF")), Zone)!;
        Assert.Equal("https://teams.microsoft.com/meet/123456789?p=abcDEF", pasted.JoinUrl);
        Assert.Equal("Teams meeting", pasted.Where);
        Assert.True(pasted.IsMeeting);
    }

    [Fact]
    public void The_organizers_own_meeting_says_organizer_and_isnt_an_invitation()
    {
        var mine = CalendarClient.Parse(JsonNode.Parse(Event("e", "1:1", "2026-12-21T09:00:00", "2026-12-21T09:30:00", response: "none", organizer: true,
            attendees: Attendee("Tarek Saleh", "t@x", "accepted"))), Zone)!;
        Assert.Equal(MeetingResponse.Organizer, mine.MyResponse);
        Assert.False(mine.IsInvitation);
        Assert.Equal("Organizer", MeetingResponses.Label(mine.MyResponse));
    }
}

public class CalendarRangeTests
{
    private static readonly TimeZoneInfo Zone = CalendarClientTests.Zone;

    [Fact]
    public void A_day_is_local_midnight_to_local_midnight()
    {
        var day = CalendarRange.Day(new DateOnly(2026, 12, 21), Zone);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 0, 0, 0, TimeSpan.FromHours(2)), day.Start);
        Assert.Equal(TimeSpan.FromHours(24), day.End - day.Start);
        Assert.Equal([new DateOnly(2026, 12, 21)], day.Days);
        Assert.Equal(day.Key, CalendarRange.Day(new DateOnly(2026, 12, 21), Zone).Key);
        Assert.NotEqual(day.Key, CalendarRange.Day(new DateOnly(2026, 12, 22), Zone).Key);
    }

    [Fact]
    public void A_week_starts_on_Monday_whatever_day_it_is_asked_for()
    {
        var fromSunday = CalendarRange.Week(new DateOnly(2026, 12, 27), Zone);
        var fromMonday = CalendarRange.Week(new DateOnly(2026, 12, 21), Zone);
        Assert.Equal(new DateOnly(2026, 12, 21), fromSunday.First);
        Assert.Equal(fromMonday.Key, fromSunday.Key);
        Assert.Equal(7, fromSunday.Days.Count);
        Assert.Equal(new DateOnly(2026, 12, 27), fromSunday.Days[^1]);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.FromHours(2)), fromSunday.End);
    }

    [Fact]
    public void The_day_the_clock_skips_midnight_has_23_hours_and_starts_at_the_first_moment_that_exists()
    {
        var day = CalendarRange.Day(new DateOnly(2026, 3, 29), Zone); // 00:00 doesn't exist: 00:00 +02:00 is 01:00 +03:00
        Assert.Equal(new DateTimeOffset(2026, 3, 28, 22, 0, 0, TimeSpan.Zero), day.Start.ToUniversalTime());
        Assert.Equal(TimeSpan.FromHours(23), day.End - day.Start);
    }

    [Fact]
    public void The_day_the_clock_falls_back_across_midnight_has_25_hours_from_the_first_midnight()
    {
        var day = CalendarRange.Day(new DateOnly(2026, 10, 25), Zone); // 00:00–01:00 happens twice
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 0, 0, 0, TimeSpan.FromHours(3)), day.Start);
        Assert.Equal(TimeSpan.FromHours(25), day.End - day.Start);
    }

    [Fact]
    public void The_next_hours_start_at_the_minute()
    {
        var now = new DateTimeOffset(2026, 12, 21, 9, 7, 42, TimeSpan.FromHours(2));
        var next = CalendarRange.Upcoming(now, TimeSpan.FromHours(4), Zone);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 9, 7, 0, TimeSpan.FromHours(2)), next.Start);
        Assert.Equal(TimeSpan.FromHours(4), next.End - next.Start);
        Assert.Equal(CalendarSpan.Upcoming, next.Span);
        Assert.Equal(new DateOnly(2026, 12, 21), next.First);
        Assert.Empty(next.Days);
    }

    [Fact]
    public void Today_is_the_users_date_not_UTCs()
    {
        var lateUtc = new DateTimeOffset(2026, 12, 21, 23, 30, 0, TimeSpan.Zero); // 01:30 on the 22nd in +02:00
        Assert.Equal(new DateOnly(2026, 12, 22), CalendarRange.Today(lateUtc, Zone));
    }
}

public class CalendarAgendaTests
{
    private static readonly TimeZoneInfo Zone = CalendarClientTests.Zone;
    private static readonly TimeSpan Plus2 = TimeSpan.FromHours(2);
    private static readonly DateTimeOffset Nine = new(2026, 12, 21, 9, 0, 0, Plus2);
    private const string Join = "https://teams.microsoft.com/l/meetup-join/x";

    private static CalendarEvent Meeting(string id, DateTimeOffset start, int minutes, string subject = "Standup", string? join = Join,
        MeetingResponse response = MeetingResponse.Accepted, bool cancelled = false, bool allDay = false, int attendees = 1) =>
        new(id, subject, start, start.AddMinutes(minutes), allDay, "", new CalendarPerson("Layla", "l@x"),
            Enumerable.Range(0, attendees).Select(i => new CalendarAttendee("P" + i, $"p{i}@x", "required", MeetingResponse.Accepted)).ToList(),
            join is not null, join, response, false, true, "busy", cancelled, "", null, null, "singleInstance");

    [Fact]
    public void The_header_marks_a_meeting_from_ten_minutes_before_until_it_ends()
    {
        var standup = Meeting("s", Nine, 15);
        Assert.Null(CalendarAgenda.Soon([standup], Nine.AddMinutes(-11)));
        Assert.Equal(standup, CalendarAgenda.Soon([standup], Nine.AddMinutes(-10)));
        Assert.Equal("Standup in 6 min", CalendarAgenda.Hint(standup, Nine.AddMinutes(-6)));
        Assert.Equal("Standup in 6 min", CalendarAgenda.Hint(standup, Nine.AddMinutes(-5.5))); // rounded up
        Assert.Equal("Standup in 1 min", CalendarAgenda.Hint(standup, Nine.AddSeconds(-20)));
        Assert.Equal("Standup now", CalendarAgenda.Hint(standup, Nine));
        Assert.Equal(standup, CalendarAgenda.Soon([standup], Nine.AddMinutes(14)));
        Assert.Equal("Standup now", CalendarAgenda.Hint(standup, Nine.AddMinutes(14)));
        Assert.Null(CalendarAgenda.Soon([standup], Nine.AddMinutes(15)));
    }

    [Fact]
    public void The_next_meeting_starting_soon_is_marked_over_one_going_on_and_declined_cancelled_all_day_and_own_time_arent()
    {
        var going = Meeting("going", Nine.AddMinutes(-30), 60, "Planning");
        var next = Meeting("next", Nine.AddMinutes(8), 30, "Review");
        Assert.Equal(next, CalendarAgenda.Soon([going, next], Nine));
        Assert.Equal(going, CalendarAgenda.Soon([going], Nine));

        Assert.Null(CalendarAgenda.Soon([Meeting("d", Nine.AddMinutes(5), 30, response: MeetingResponse.Declined)], Nine));
        Assert.Null(CalendarAgenda.Soon([Meeting("c", Nine.AddMinutes(5), 30, cancelled: true)], Nine));
        Assert.Null(CalendarAgenda.Soon([Meeting("a", Nine.AddMinutes(5), 30, allDay: true)], Nine));
        Assert.Null(CalendarAgenda.Soon([Meeting("own", Nine.AddMinutes(5), 30, join: null, attendees: 0)], Nine)); // focus time
        Assert.Equal("A very long meeting name that goes on a…", CalendarAgenda.Short("A very long meeting name that goes on and on forever"));
    }

    [Fact]
    public void Join_shows_from_ten_minutes_before_until_the_end_on_online_meetings_still_on()
    {
        var m = Meeting("m", Nine, 30);
        Assert.False(CalendarAgenda.CanJoin(m, Nine.AddMinutes(-11)));
        Assert.True(CalendarAgenda.CanJoin(m, Nine.AddMinutes(-10)));
        Assert.True(CalendarAgenda.CanJoin(m, Nine.AddMinutes(29)));
        Assert.False(CalendarAgenda.CanJoin(m, Nine.AddMinutes(30)));
        Assert.False(CalendarAgenda.CanJoin(Meeting("x", Nine, 30, join: null), Nine));
        Assert.False(CalendarAgenda.CanJoin(Meeting("c", Nine, 30, cancelled: true), Nine));
    }

    [Fact]
    public void A_reminder_comes_once_at_its_time_again_for_a_moved_meeting_never_after_the_start_or_when_off()
    {
        var told = new HashSet<string>();
        var m = Meeting("m", Nine, 30);
        Assert.Empty(CalendarAgenda.RemindersDue([m], Nine.AddMinutes(-6), TimeSpan.FromMinutes(5), told));
        Assert.Equal([m], CalendarAgenda.RemindersDue([m], Nine.AddMinutes(-5), TimeSpan.FromMinutes(5), told));
        Assert.Empty(CalendarAgenda.RemindersDue([m], Nine.AddMinutes(-4), TimeSpan.FromMinutes(5), told)); // once

        var moved = m with { Start = Nine.AddMinutes(30), End = Nine.AddMinutes(60) };
        Assert.Equal([moved], CalendarAgenda.RemindersDue([moved], Nine.AddMinutes(25), TimeSpan.FromMinutes(5), told));

        var late = new HashSet<string>();
        Assert.Empty(CalendarAgenda.RemindersDue([m], Nine.AddMinutes(-2), TimeSpan.FromMinutes(5), late)); // 3 min late: past the grace
        Assert.Equal([m], CalendarAgenda.RemindersDue([m], Nine.AddMinutes(-4), TimeSpan.FromMinutes(5), late)); // 1 min late: still
        Assert.Empty(CalendarAgenda.RemindersDue([Meeting("n", Nine, 30)], Nine, TimeSpan.FromMinutes(1), new HashSet<string>())); // started
        Assert.Empty(CalendarAgenda.RemindersDue([m], Nine.AddMinutes(-5), TimeSpan.Zero, new HashSet<string>())); // Off
        Assert.Empty(CalendarAgenda.RemindersDue([Meeting("room", Nine, 30, join: null)], Nine.AddMinutes(-5), TimeSpan.FromMinutes(5), new HashSet<string>())); // not online
    }

    [Fact]
    public void The_now_line_goes_between_the_meetings_that_ended_and_the_rest()
    {
        var list = CalendarAgenda.Ordered([
            Meeting("late", Nine.AddHours(3), 30),
            Meeting("going", Nine.AddMinutes(-15), 30),
            Meeting("past", Nine.AddHours(-2), 30),
            Meeting("allday", Nine.AddHours(-9), 24 * 60, allDay: true),
        ]);
        Assert.Equal(["allday", "past", "going", "late"], list.Select(e => e.Id));
        Assert.Equal(2, CalendarAgenda.NowIndex(list, Nine));
        Assert.Equal(1, CalendarAgenda.NowIndex(list, Nine.AddHours(-3)));
        Assert.Equal(4, CalendarAgenda.NowIndex(list, Nine.AddHours(5)));
    }

    [Fact]
    public void A_time_range_reads_as_the_clock_in_the_users_zone()
    {
        var en = CultureInfo.GetCultureInfo("en-GB");
        Assert.Equal("09:00–09:30", CalendarAgenda.TimeRange(Meeting("m", Nine.ToUniversalTime(), 30), Zone, en));
        Assert.Equal("23:00–00:00", CalendarAgenda.TimeRange(Meeting("m", Nine.AddHours(14), 60), Zone, en));
        Assert.Equal("Mon 23:00–Tue 01:00", CalendarAgenda.TimeRange(Meeting("m", Nine.AddHours(14), 120), Zone, en));
        var allDay = Meeting("a", new DateTimeOffset(2026, 12, 21, 0, 0, 0, Plus2), 24 * 60, allDay: true);
        Assert.Equal("All day", CalendarAgenda.TimeRange(allDay, Zone, en));
        Assert.Equal("All day · Mon 21–Wed 23", CalendarAgenda.TimeRange(allDay with { End = allDay.Start.AddDays(3) }, Zone, en));
    }

    [Fact]
    public void A_refresh_names_only_what_changed()
    {
        var a = Meeting("a", Nine, 30);
        var b = Meeting("b", Nine.AddHours(1), 30);
        var c = Meeting("c", Nine.AddHours(2), 30);
        var answered = b with { Attendees = [new CalendarAttendee("P0", "p0@x", "required", MeetingResponse.Declined)] };
        var d = Meeting("d", Nine.AddHours(3), 30);

        var same = CalendarAgenda.Diff([a, b, c], [Meeting("a", Nine, 30), Meeting("b", Nine.AddHours(1), 30), c]);
        Assert.False(same.Any); // equal values, new objects: nothing to redraw

        var changes = CalendarAgenda.Diff([a, b, c], [a, answered, d]);
        Assert.Equal(["d"], changes.Added.Select(e => e.Id));
        Assert.Equal(["b"], changes.Changed.Select(e => e.Id));
        Assert.Equal(["c"], changes.Removed);
    }
}

public class CalendarLayoutTests
{
    private static readonly TimeZoneInfo Zone = CalendarClientTests.Zone;
    private static readonly DateOnly Day = new(2026, 12, 21);
    private static readonly DateTimeOffset Midnight = new(2026, 12, 21, 0, 0, 0, TimeSpan.FromHours(2));

    private static CalendarEvent At(string id, double fromHours, double hours, bool allDay = false) =>
        new(id, id, Midnight.AddHours(fromHours), Midnight.AddHours(fromHours + hours), allDay, "", null, [], false, null,
            MeetingResponse.None, true, false, "busy", false, "", null, null, "singleInstance");

    [Fact]
    public void Overlapping_meetings_sit_side_by_side_and_ones_that_only_touch_dont()
    {
        var blocks = CalendarLayout.Blocks([At("a", 9, 1), At("b", 9.5, 1), At("c", 10, 0.5), At("d", 11, 1)], Day, Zone)
            .ToDictionary(b => b.Event.Id);

        Assert.Equal((0, 2), (blocks["a"].Column, blocks["a"].Columns));
        Assert.Equal((1, 2), (blocks["b"].Column, blocks["b"].Columns));
        Assert.Equal((0, 2), (blocks["c"].Column, blocks["c"].Columns)); // a's column is free again at 10:00
        Assert.Equal((0, 1), (blocks["d"].Column, blocks["d"].Columns)); // after the group: the whole width
        Assert.Equal((540.0, 600.0), (blocks["a"].From, blocks["a"].To));
    }

    [Fact]
    public void Three_at_once_take_a_third_each_and_short_ones_count_as_tall_as_they_are_drawn()
    {
        var placed = CalendarLayout.Columns([("a", 600, 660), ("b", 600, 630), ("c", 615, 645)]);
        Assert.Equal(3, placed["a"].Columns);
        Assert.Equal([0, 1, 2], new[] { placed["a"].Column, placed["b"].Column, placed["c"].Column });

        // A 5-minute meeting is drawn 20 minutes tall: the one starting 10 minutes later is beside it, not under it.
        var shortOnes = CalendarLayout.Columns([("x", 600, 605), ("y", 610, 640)]);
        Assert.Equal((0, 2), shortOnes["x"]);
        Assert.Equal((1, 2), shortOnes["y"]);
    }

    [Fact]
    public void A_meeting_across_midnight_has_a_block_on_each_day_cut_to_it_and_all_day_events_go_on_top()
    {
        var late = At("late", 23, 2);
        var today = CalendarLayout.Blocks([late], Day, Zone).Single();
        var tomorrow = CalendarLayout.Blocks([late], Day.AddDays(1), Zone).Single();
        Assert.Equal((1380.0, 1440.0), (today.From, today.To));
        Assert.Equal((0.0, 60.0), (tomorrow.From, tomorrow.To));
        Assert.NotEqual(today.Key, tomorrow.Key);

        Assert.Empty(CalendarLayout.Blocks([At("ends at midnight", 23, 1)], Day.AddDays(1), Zone));
        var trip = At("trip", 0, 72, allDay: true);
        Assert.Empty(CalendarLayout.Blocks([trip], Day, Zone));
        Assert.Equal([trip], CalendarLayout.AllDay([trip, late], Day.AddDays(2), Zone));
        Assert.Empty(CalendarLayout.AllDay([trip], Day.AddDays(3), Zone));
    }
}

public class CalendarPaceTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_range_is_read_on_open_unless_read_in_the_last_minute_and_again_every_five_minutes()
    {
        var pace = new CalendarPace();
        Assert.True(pace.DueOnOpen(null, T));
        Assert.False(pace.DueOnOpen(T, T.AddSeconds(50)));
        Assert.True(pace.DueOnOpen(T, T.AddSeconds(60)));
        Assert.False(pace.Due(T, T.AddMinutes(4), CalendarPace.Every));
        Assert.True(pace.Due(T, T.AddMinutes(5), CalendarPace.Every));
    }

    [Fact]
    public void A_429_waits_its_retry_after_then_reads_less_often_doubling_up_to_eight_times_for_a_while()
    {
        var pace = new CalendarPace();
        pace.Throttled(TimeSpan.FromSeconds(40), T);
        Assert.False(pace.MayAsk(T.AddSeconds(39)));
        Assert.False(pace.Due(null, T.AddSeconds(39), CalendarPace.Every)); // even a range never read waits
        Assert.True(pace.MayAsk(T.AddSeconds(40)));
        Assert.Equal(2, pace.Slow(T.AddMinutes(1)));
        Assert.False(pace.Due(T, T.AddMinutes(9), CalendarPace.Every)); // every 10 minutes now
        Assert.True(pace.Due(T, T.AddMinutes(10), CalendarPace.Every));

        for (var i = 0; i < 5; i++) pace.Throttled(null, T.AddMinutes(1));
        Assert.Equal(CalendarPace.SlowMax, pace.Slow(T.AddMinutes(2)));
        Assert.Equal(T.AddMinutes(1) + ChatClient.DefaultRetry, pace.QuietUntil); // no Retry-After: 30 s
        Assert.Equal(1, pace.Slow(T.AddMinutes(1) + CalendarPace.SlowFor)); // back to the usual pace

        pace.Throttled(null, T);
        pace.Reset();
        Assert.True(pace.MayAsk(T));
        Assert.Equal(1, pace.Slow(T));
    }
}
