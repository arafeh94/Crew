using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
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

    /// <summary>New York's rules, made here so the test doesn't hang on the PC's zones: UTC-5, UTC-4 from the second Sunday of March at 02:00 to the first Sunday of November at 02:00.</summary>
    internal static readonly TimeZoneInfo Eastern = TimeZoneInfo.CreateCustomTimeZone("Eastern Standard Time", TimeSpan.FromHours(-5), "Eastern", "Eastern Standard Time", "Eastern Daylight Time",
    [
        TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2007, 1, 1), new DateTime(2099, 12, 31), TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 2, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 11, 1, DayOfWeek.Sunday)),
    ]);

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
    public async Task A_range_is_read_from_calendarView_with_only_the_fields_shown_its_times_in_UTC()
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
        Assert.Equal("outlook.timezone=\"UTC\"", string.Join(";", http.Requests[0].Headers.GetValues("Prefer"))); // instants, not wall-clock times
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
        Assert.Contains("outlook.timezone=\"UTC\"", string.Join(";", http.Requests[1].Headers.GetValues("Prefer"))); // every page in UTC
        Assert.Equal(["b", "a"], events.Select(e => e.Id));
        Assert.False(Assert.IsType<CalendarEvents>(events).Cut);
    }

    [Fact]
    public async Task Past_the_most_pages_the_read_stops_and_says_it_was_cut()
    {
        var (client, http, _) = Make();
        for (var i = 0; i < CalendarClient.MaxPages; i++)
            http.Respond($$"""{"@odata.nextLink":"https://graph.microsoft.com/v1.0/me/calendarView?$skiptoken=p{{i}}","value":[{{Event("e" + i, "Room booking", "2026-12-21T09:00:00", "2026-12-21T10:00:00")}}]}""");

        var events = (await client.EventsAsync(CalendarRange.Week(new DateOnly(2026, 12, 21), Zone), CancellationToken.None)).Value!;

        Assert.Equal(CalendarClient.MaxPages, http.Requests.Count); // no page past the cap
        Assert.Equal(CalendarClient.MaxPages, events.Count);
        Assert.True(Assert.IsType<CalendarEvents>(events).Cut); // Outlook had more
    }

    /// <summary>
    /// Graph's calendarView for a few events kept as instants: each time written in the zone the request's
    /// Prefer: outlook.timezone names (UTC without one), as Graph does; an all-day event by its dates, whatever the zone.
    /// </summary>
    private sealed class ZonedGraph(TimeZoneInfo user, params (string Id, DateTimeOffset Start, DateTimeOffset End, bool AllDay)[] events) : HttpMessageHandler
    {
        public List<string> Prefer { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var prefer = request.Headers.TryGetValues("Prefer", out var values) ? string.Join(";", values) : "";
            Prefer.Add(prefer);
            var name = Regex.Match(prefer, "outlook\\.timezone=\"([^\"]+)\"") is { Success: true } m ? m.Groups[1].Value : "UTC";
            var zone = name == "UTC" ? TimeZoneInfo.Utc : name == user.Id ? user : TimeZoneInfo.FindSystemTimeZoneById(name);
            string Wall(DateTimeOffset t, bool allDay) => (allDay ? t.DateTime : TimeZoneInfo.ConvertTime(t, zone).DateTime)
                .ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture);
            var body = "{\"value\":[" + string.Join(",", events.Select(e =>
                Event(e.Id, e.Id, Wall(e.Start, e.AllDay), Wall(e.End, e.AllDay), zone: name, allDay: e.AllDay, join: e.AllDay ? null : Join))) + "]}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static DateTimeOffset Utc(int month, int day, int hour, int minute) => new(2026, month, day, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public async Task On_the_fall_back_night_two_meetings_at_01_30_on_the_clock_keep_their_own_instants_and_reminders()
    {
        // New York, 1 November 2026: 01:00–02:00 happens twice. 05:30Z is 01:30 summer time, 06:30Z 01:30 winter time.
        var graph = new ZonedGraph(Eastern, ("first", Utc(11, 1, 5, 30), Utc(11, 1, 6, 0), false), ("second", Utc(11, 1, 6, 30), Utc(11, 1, 7, 0), false));
        var client = new CalendarClient(new HttpClient(graph), _ => Task.FromResult("t"), null, Eastern);

        var events = (await client.EventsAsync(CalendarRange.Day(new DateOnly(2026, 11, 1), Eastern), CancellationToken.None)).Value!;

        Assert.Equal("outlook.timezone=\"UTC\"", graph.Prefer.Single());
        var first = events.Single(e => e.Id == "first");
        var second = events.Single(e => e.Id == "second");
        Assert.Equal(Utc(11, 1, 5, 30), first.Start);
        Assert.Equal(Utc(11, 1, 6, 30), second.Start); // not 05:30Z: the hour the clock repeats has two 01:30s
        Assert.Equal(Utc(11, 1, 7, 0), second.End);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 1, 30, 0, TimeSpan.FromHours(-4)), TimeZoneInfo.ConvertTime(first.Start, Eastern));
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 1, 30, 0, TimeSpan.FromHours(-5)), TimeZoneInfo.ConvertTime(second.Start, Eastern));

        // Each reminds 5 minutes before its own start, and the header marks the second only once the first is over.
        var told = new HashSet<string>();
        var five = TimeSpan.FromMinutes(5);
        Assert.Equal(["first"], CalendarAgenda.RemindersDue(events, Utc(11, 1, 5, 25), five, told).Select(e => e.Id));
        Assert.Empty(CalendarAgenda.RemindersDue(events, Utc(11, 1, 5, 40), five, told));
        Assert.Equal(["second"], CalendarAgenda.RemindersDue(events, Utc(11, 1, 6, 25), five, told).Select(e => e.Id));
        Assert.Equal(first, CalendarAgenda.Soon(events, Utc(11, 1, 5, 45)));
        Assert.Equal("second in 10 min", CalendarAgenda.Hint(CalendarAgenda.Soon(events, Utc(11, 1, 6, 20))!, Utc(11, 1, 6, 20)));
    }

    [Fact]
    public async Task On_the_spring_forward_day_meetings_keep_their_instants_and_an_all_day_event_its_23_hours()
    {
        // New York, 8 March 2026: 02:00 winter time is 03:00 summer time (07:00Z). 06:30Z is 01:30, 07:30Z is 03:30.
        var graph = new ZonedGraph(Eastern,
            ("before", Utc(3, 8, 6, 30), Utc(3, 8, 7, 30), false),
            ("after", Utc(3, 8, 7, 30), Utc(3, 8, 8, 0), false),
            ("holiday", Utc(3, 8, 0, 0), Utc(3, 9, 0, 0), true));
        var client = new CalendarClient(new HttpClient(graph), _ => Task.FromResult("t"), null, Eastern);
        var day = CalendarRange.Day(new DateOnly(2026, 3, 8), Eastern);

        var events = (await client.EventsAsync(day, CancellationToken.None)).Value!;

        Assert.Equal(TimeSpan.FromHours(23), day.End - day.Start);
        var before = events.Single(e => e.Id == "before");
        var after = events.Single(e => e.Id == "after");
        Assert.Equal(Utc(3, 8, 6, 30), before.Start);
        Assert.Equal(TimeSpan.FromHours(1), before.End - before.Start); // 01:30 to 03:30 on the clock: an hour
        Assert.Equal(Utc(3, 8, 7, 30), after.Start);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 3, 30, 0, TimeSpan.FromHours(-4)), TimeZoneInfo.ConvertTime(after.Start, Eastern));
        Assert.Equal("01:30–03:30", CalendarAgenda.TimeRange(before, Eastern));
        var holiday = events.Single(e => e.Id == "holiday"); // by its date, from local midnight to local midnight
        Assert.Equal("holiday", events[0].Id);
        Assert.Equal(day.Start, holiday.Start);
        Assert.Equal(day.End, holiday.End);
        Assert.Equal("All day", CalendarAgenda.TimeRange(holiday, Eastern));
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
    public void The_users_zone_is_known_by_its_Windows_name_when_Graph_names_it()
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

        Assert.Equal(["PROJ-7", "PROJ-12"], e.IssueKeys(["proj"], _ => false));
        Assert.Equal(["OPS-2", "PROJ-12"], e.IssueKeys([], k => k is "OPS-2" or "PROJ-12")); // no projects: the keys Crew knows
    }

    [Fact]
    public void With_no_projects_set_words_shaped_like_keys_in_a_title_link_nothing_unless_Crew_knows_the_issue()
    {
        const string title = "COVID-19 / UTF-8 / SHA-256 / Q4-2026 planning, see PROJ-12";
        var known = new HashSet<string> { "PROJ-12" };

        Assert.Equal(["PROJ-12"], CalendarAgenda.IssueKeys(title, [], known.Contains));
        Assert.Equal(["PROJ-12"], CalendarAgenda.IssueKeys(title, null, known.Contains));
        Assert.Equal(["PROJ-12"], CalendarAgenda.IssueKeys(title, ["  "], known.Contains)); // a blank entry names no project
        Assert.Empty(CalendarAgenda.IssueKeys("COVID-19 / UTF-8 / SHA-256 / Q4-2026 planning", [], known.Contains));
        // Projects set: their keys, known or not (Crew opens and reads them), and nothing else.
        Assert.Equal(["PROJ-12"], CalendarAgenda.IssueKeys(title, ["PROJ"], _ => false));
        Assert.Equal(["SHA-256"], CalendarAgenda.IssueKeys(title, ["sha"], _ => false));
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

    private static readonly Encoding Strict = new UTF8Encoding(false, throwOnInvalidBytes: true);

    [Fact]
    public void A_long_title_is_cut_between_letters_as_seen_never_inside_an_emoji()
    {
        var a38 = new string('a', 38);
        // 38 letters and two emoji are 40 as seen (42 UTF-16 chars): not cut, where cutting chars left half an emoji.
        Assert.Equal(a38 + "😀😀", CalendarAgenda.Short(a38 + "😀😀"));
        var cut = CalendarAgenda.Short(a38 + "😀😀😀");
        Assert.Equal(a38 + "😀…", cut);
        Assert.Null(Record.Exception(() => Strict.GetBytes(cut))); // no lone surrogate
        Assert.Equal(new string('a', 39) + "…", CalendarAgenda.Short(new string('a', 39) + "😀😀"));
        // A family emoji (people joined by zero-width joiners) is one: kept whole or left out whole.
        var family = "👨‍👩‍👧";
        Assert.Equal(a38 + family + "…", CalendarAgenda.Short(a38 + family + family + family));
        Assert.Equal(new string('a', 39) + "…", CalendarAgenda.Short(new string('a', 39) + family + family));
    }

    [Fact]
    public void A_reminder_is_Crews_toast_while_Crew_is_in_front_and_in_use_else_always_a_Windows_notification()
    {
        Assert.Equal(ChatNoticeWay.InWindow, CalendarAgenda.ReminderWay(crewInFront: true, idle: TimeSpan.FromSeconds(20)));
        Assert.Equal(ChatNoticeWay.InWindow, CalendarAgenda.ReminderWay(crewInFront: true, idle: TimeSpan.FromSeconds(59)));
        // In front, nobody at it for a minute: Windows', which stays in Action Center (and only that one).
        Assert.Equal(ChatNoticeWay.Windows, CalendarAgenda.ReminderWay(crewInFront: true, idle: CalendarAgenda.ReminderIdle));
        Assert.Equal(ChatNoticeWay.Windows, CalendarAgenda.ReminderWay(crewInFront: false, idle: TimeSpan.Zero));
        // Away for long (past the 15 minutes that drop passing notes): still shown, a meeting is about a time.
        Assert.Equal(ChatNoticeWay.Windows, CalendarAgenda.ReminderWay(crewInFront: false, idle: TimeSpan.FromHours(1)));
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
        Assert.Empty(CalendarAgenda.RemindersDue([Meeting("own", Nine, 30, join: null, attendees: 0)], Nine.AddMinutes(-5), TimeSpan.FromMinutes(5), new HashSet<string>())); // the user's own time
    }

    [Fact]
    public void A_meeting_in_a_room_reminds_once_the_same_way_as_an_online_one_without_Join()
    {
        var room = Meeting("room", Nine, 30, "Design review", join: null) with { Location = "Room 4" };
        var told = new HashSet<string>();
        Assert.False(room.IsOnlineMeeting);

        Assert.Equal([room], CalendarAgenda.RemindersDue([room], Nine.AddMinutes(-5), TimeSpan.FromMinutes(5), told));
        Assert.Empty(CalendarAgenda.RemindersDue([room], Nine.AddMinutes(-4), TimeSpan.FromMinutes(5), told)); // once
        Assert.Equal(["room|" + Nine.UtcTicks], told); // keyed by the occurrence and its start
        var moved = room with { Start = Nine.AddHours(1), End = Nine.AddHours(1.5) };
        Assert.Equal([moved], CalendarAgenda.RemindersDue([moved], Nine.AddMinutes(55), TimeSpan.FromMinutes(5), told)); // moved: again

        var at = Nine.AddMinutes(-5);
        Assert.Equal(new MeetingReminder(ChatNoticeWay.InWindow, "Design review in 5 min", "", null),
            CalendarAgenda.ReminderOf(room, at, Zone, crewInFront: true, idle: TimeSpan.FromSeconds(5)));
        Assert.Equal(new MeetingReminder(ChatNoticeWay.Windows, "Design review", "09:00–09:30 · Room 4", null),
            CalendarAgenda.ReminderOf(room, at, Zone, crewInFront: false, idle: TimeSpan.Zero));
        // In front, nobody at the PC: Windows' only, still no Join.
        Assert.Equal(new MeetingReminder(ChatNoticeWay.Windows, "Design review", "09:00–09:30 · Room 4", null),
            CalendarAgenda.ReminderOf(room, at, Zone, crewInFront: true, idle: TimeSpan.FromMinutes(3)));
    }

    [Fact]
    public void An_online_meetings_reminder_has_Join_with_its_link_either_way()
    {
        var online = Meeting("m", Nine, 15);
        var at = Nine.AddMinutes(-5);
        var windows = CalendarAgenda.ReminderOf(online, at, Zone, crewInFront: false, idle: TimeSpan.Zero);
        Assert.Equal(new MeetingReminder(ChatNoticeWay.Windows, "Standup", "09:00–09:15 · Teams meeting", Join), windows);
        Assert.Equal(Join, CalendarAgenda.ReminderOf(online, at, Zone, crewInFront: true, idle: TimeSpan.Zero).Join);
        Assert.Null(CalendarAgenda.ReminderOf(online with { JoinUrl = "" }, at, Zone, false, TimeSpan.Zero).Join); // an empty link: no Join
    }

    [Fact]
    public void A_reminder_for_a_meeting_not_on_Teams_says_its_host_on_its_line()
    {
        var zoom = Meeting("z", Nine, 15, join: "https://zoom.us/j/123?pwd=x");
        var at = Nine.AddMinutes(-5);
        Assert.Equal("zoom.us", zoom.Where); // the calendar's rows and details say the same as the reminder
        // No hover on a notification: the host goes in the words, Join stays Join; and it isn't a "Teams meeting".
        Assert.Equal(new MeetingReminder(ChatNoticeWay.Windows, "Standup", "09:00–09:15 · zoom.us", "https://zoom.us/j/123?pwd=x"),
            CalendarAgenda.ReminderOf(zoom, at, Zone, crewInFront: false, idle: TimeSpan.Zero));
        Assert.Equal(new MeetingReminder(ChatNoticeWay.InWindow, "Standup in 5 min · zoom.us", "", "https://zoom.us/j/123?pwd=x"),
            CalendarAgenda.ReminderOf(zoom, at, Zone, crewInFront: true, idle: TimeSpan.Zero));
        Assert.Equal("09:00–09:15 · Room 4 · acme.webex.com",
            CalendarAgenda.ReminderOf(zoom with { JoinUrl = "https://acme.webex.com/j.php?MTID=m1", Location = "Room 4" }, at, Zone, false, TimeSpan.Zero).Body);
        // A link Join won't open names nothing: no host, and it isn't a Teams meeting.
        Assert.Equal("09:00–09:15",
            CalendarAgenda.ReminderOf(zoom with { JoinUrl = "ms-settings:privacy" }, at, Zone, false, TimeSpan.Zero).Body);
    }

    [Fact]
    public void Where_is_the_room_else_a_non_Teams_host_else_Teams_meeting_for_Teams()
    {
        var teams = Meeting("t", Nine, 15);
        Assert.Equal("Teams meeting", teams.Where);
        Assert.Equal("Teams meeting", (teams with { JoinUrl = "https://teams.microsoft.com/meet/2915684371920?p=Zr8" }).Where);
        Assert.Equal("Teams meeting", (teams with { JoinUrl = null }).Where); // online, Graph sent no link
        Assert.Equal("zoom.us", (teams with { JoinUrl = "https://zoom.us/j/123" }).Where);
        Assert.Equal("Room 4", (teams with { JoinUrl = "https://zoom.us/j/123", Location = " Room 4 " }).Where);
        Assert.Equal("", (teams with { JoinUrl = "ms-settings:privacy" }).Where);
        Assert.Equal("", (teams with { JoinUrl = null, IsOnlineMeeting = false }).Where); // the user's own time
    }

    [Fact]
    public void Declined_cancelled_and_all_day_meetings_dont_remind_online_or_not_and_every_other_answer_does()
    {
        var at = Nine.AddMinutes(-5);
        var five = TimeSpan.FromMinutes(5);
        foreach (var join in new[] { Join, null })
        {
            var told = new HashSet<string>();
            Assert.Empty(CalendarAgenda.RemindersDue([Meeting("d", Nine, 30, join: join, response: MeetingResponse.Declined)], at, five, told));
            Assert.Empty(CalendarAgenda.RemindersDue([Meeting("c", Nine, 30, join: join, cancelled: true)], at, five, told));
            Assert.Empty(CalendarAgenda.RemindersDue([Meeting("a", Nine, 30, join: join, allDay: true)], at, five, told));
            Assert.Empty(told); // nothing marked told either
        }
        MeetingResponse[] answers = [MeetingResponse.Accepted, MeetingResponse.Tentative, MeetingResponse.NotAnswered, MeetingResponse.Organizer];
        var meetings = answers.SelectMany((a, i) => new[] { Meeting("online" + i, Nine, 30, response: a), Meeting("room" + i, Nine, 30, join: null, response: a) }).ToList();
        Assert.Equal(meetings.Count, CalendarAgenda.RemindersDue(meetings, at, five, new HashSet<string>()).Count);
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

public class CalendarFoldAndFreeTests
{
    private static readonly TimeZoneInfo Zone = CalendarClientTests.Zone;
    private static readonly DateOnly Day = new(2026, 12, 21);
    private static readonly DateTimeOffset Midnight = new(2026, 12, 21, 0, 0, 0, TimeSpan.FromHours(2));

    private static CalendarEvent At(string id, double fromHours, double hours, bool cancelled = false, bool allDay = false,
        MeetingResponse response = MeetingResponse.Accepted) =>
        new(id, id, Midnight.AddHours(fromHours), Midnight.AddHours(fromHours + hours), allDay, "", null, [], false, null,
            response, true, false, "busy", cancelled, "", null, null, "singleInstance");

    [Fact]
    public void The_week_shows_its_meetings_hours_the_working_day_and_now_with_an_hour_around()
    {
        var week = Enumerable.Range(0, 7).Select(i => Day.AddDays(i)).ToList();
        var lastWeek = Midnight.AddDays(-7);
        Assert.Equal((8, 18), CalendarLayout.Hours([], week, Zone, lastWeek));
        Assert.Equal((1, 18), CalendarLayout.Hours([At("early", 2, 1), At("mid", 9, 1)], week, Zone, lastWeek));
        Assert.Equal((8, 22), CalendarLayout.Hours([At("late", 19, 1.5)], week, Zone, lastWeek));
        // Today shown and it's 06:10: from 05:00.
        Assert.Equal((5, 18), CalendarLayout.Hours([], week, Zone, Midnight.AddHours(6).AddMinutes(10)));
        Assert.Equal((0, 24), CalendarLayout.Hours([At("night", 0.5, 23)], week, Zone, lastWeek));
    }

    [Fact]
    public void A_day_has_free_time_between_its_meetings_and_after_the_last()
    {
        var events = new[] { At("a", 9, 1), At("b", 9.5, 1), At("c", 11, 0.25), At("gone", 12, 2, cancelled: true), At("no", 13, 1, response: MeetingResponse.Declined),
            At("d", 15, 1), At("allday", 0, 24, allDay: true) };
        var yesterday = Midnight.AddDays(-1);
        var free = CalendarAgenda.FreeTimes(events, Day, Zone, yesterday);
        Assert.Equal(["Free 10:30–11:00 · 30 m", "Free 11:15–15:00 · 3 h 45 m", "Free after 16:00"], free.Select(f => CalendarAgenda.FreeLabel(f, Zone)));

        // Today at 08:00: the time before the first meeting too; at 12:00 only what's left, from now.
        Assert.Equal("Free now until 09:00", CalendarAgenda.FreeLabel(CalendarAgenda.FreeTimes(events, Day, Zone, Midnight.AddHours(8))[0], Zone));
        Assert.Equal(["Free now until 15:00", "Free after 16:00"], CalendarAgenda.FreeTimes(events, Day, Zone, Midnight.AddHours(12)).Select(f => CalendarAgenda.FreeLabel(f, Zone)));
        Assert.Equal(["Free for the rest of the day"], CalendarAgenda.FreeTimes(events, Day, Zone, Midnight.AddHours(17)).Select(f => CalendarAgenda.FreeLabel(f, Zone)));
        Assert.Empty(CalendarAgenda.FreeTimes([At("allday", 0, 24, allDay: true)], Day, Zone, yesterday));
        Assert.Equal("Free 10:00–12:00 · 2 h", CalendarAgenda.FreeLabel(new FreeTime(Midnight.AddHours(10), Midnight.AddHours(12), false, false), Zone));
    }
}
