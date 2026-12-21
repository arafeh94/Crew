using System.Net;
using Crew.Core.Teams;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class ShiftsClientTests
{
    private static (ShiftsClient Client, FakeHttpHandler Http) Make()
    {
        var http = new FakeHttpHandler();
        return (new ShiftsClient(new HttpClient(http), _ => Task.FromResult("tok")), http);
    }

    [Fact]
    public async Task Profile_reads_my_name_as_first_and_last()
    {
        var (client, http) = Make();
        http.Respond("""{"id":"u1","givenName":"Mohamad","surname":"Arafeh","displayName":"Arafeh, Mohamad (IT)"}""");
        Assert.Equal(new Profile("u1", "Mohamad Arafeh"), await client.ProfileAsync(CancellationToken.None));
        Assert.Contains("$select=id,givenName,surname,displayName", Uri.UnescapeDataString(http.Requests[0].RequestUri!.AbsoluteUri));
    }

    [Fact]
    public async Task A_widget_graph_call_goes_as_the_user_and_returns_what_graph_says_errors_included()
    {
        var (client, http) = Make();
        http.Respond("""{"value":[]}""").Respond("""{"error":{"code":"Forbidden","message":"No access"}}""", HttpStatusCode.Forbidden);
        var (status, body) = await client.RawAsync("get", "/v1.0/teams/t1/schedule/timeCards", null, CancellationToken.None);
        Assert.Equal((200, """{"value":[]}"""), (status, body));
        Assert.Equal("https://graph.microsoft.com/v1.0/teams/t1/schedule/timeCards", http.Requests[0].RequestUri!.AbsoluteUri);
        Assert.Equal(HttpMethod.Get, http.Requests[0].Method);
        Assert.Equal("Bearer tok", http.Requests[0].Headers.Authorization!.ToString());

        (status, body) = await client.RawAsync("POST", "/beta/me/x", """{"a":1}""", CancellationToken.None);
        Assert.Equal(403, status); // passed on, not thrown: the widget shows Graph's error
        Assert.Contains("No access", body);
        Assert.Equal("""{"a":1}""", http.Bodies[1]);

        await Assert.ThrowsAsync<ArgumentException>(() => client.RawAsync("GET", "https://evil.example/v1.0/me", null, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => client.RawAsync("GET", "/me", null, CancellationToken.None));
    }

    [Theory]
    [InlineData(" Rana ", "Khalil", "x", "Rana Khalil")]
    [InlineData("Rana", null, "Rana K.", "Rana K.")]
    [InlineData(null, null, "Service Desk", "Service Desk")]
    [InlineData("Rana", "", null, "Rana")]
    [InlineData(null, null, null, "")]
    public void Full_name_falls_back_to_the_display_name(string? given, string? surname, string? display, string expected) =>
        Assert.Equal(expected, ShiftsClient.FullName(given, surname, display));

    [Fact]
    public async Task Time_off_reasons_are_the_active_ones_with_their_icons()
    {
        var (client, http) = Make();
        http.Respond("""{"value":[{"id":"TOR_1","displayName":"Vacation","iconType":"plane","isActive":true},{"id":"TOR_2","displayName":"Old","iconType":"cake","isActive":false},{"id":"TOR_3","displayName":"Sick"}]}""");
        var reasons = await client.TimeOffReasonsAsync("team 1", CancellationToken.None);
        Assert.Equal([new TimeOffReason("TOR_1", "Vacation", "plane"), new TimeOffReason("TOR_3", "Sick", "none")], reasons);
        Assert.EndsWith("/teams/team%201/schedule/timeOffReasons", http.Requests[0].RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task Time_off_request_posts_the_reason_the_days_in_utc_and_the_note()
    {
        var (client, http) = Make();
        http.Respond("""{"id":"TOR_req","state":"pending"}""");
        var start = new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.FromHours(2));
        await client.RequestTimeOffAsync("t1", "u1", "TOR_1", start, start.AddDays(2), "  Family trip ", CancellationToken.None);
        Assert.Equal(HttpMethod.Post, http.Requests[0].Method);
        Assert.EndsWith("/teams/t1/schedule/timeOffRequests", http.Requests[0].RequestUri!.AbsoluteUri);
        Assert.Equal("""{"senderUserId":"u1","timeOffReasonId":"TOR_1","startDateTime":"2026-12-23T22:00:00Z","endDateTime":"2026-12-25T22:00:00Z","senderMessage":"Family trip"}""", http.Bodies[0]);
    }

    [Fact]
    public void Time_off_without_a_note_has_no_message_and_must_end_after_it_starts()
    {
        var start = DateTimeOffset.UtcNow;
        Assert.False(ShiftsClient.TimeOffBody("u", "r", start, start.AddHours(1), " ").ContainsKey("senderMessage"));
        Assert.Throws<ArgumentException>(() => ShiftsClient.TimeOffBody("u", "r", start, start, null));
    }

    [Fact]
    public void Whole_days_run_from_the_first_midnight_to_the_midnight_after_the_last_day()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("plus2", TimeSpan.FromHours(2), "plus2", "plus2");
        var (start, end) = ShiftsClient.WholeDays(new DateOnly(2026, 12, 25), new DateOnly(2026, 12, 24), zone);
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.FromHours(2)), start);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 0, 0, 0, TimeSpan.FromHours(2)), end);
    }

    [Fact]
    public async Task Clock_in_sends_the_place_as_its_note_and_reads_it_back()
    {
        var (client, http) = Make();
        http.Respond("""{"id":"tc1","state":"clockedIn","clockInEvent":{"dateTime":"2026-12-02T08:00:00Z","notes":{"contentType":"text","content":"Remote"}},"breaks":[]}""");
        var card = await client.ClockInAsync("t1", CancellationToken.None, ClockPlace.Remote);
        Assert.Equal("""{"notes":{"contentType":"text","content":"Remote"}}""", http.Bodies[0]);
        Assert.Equal(ClockPlace.Remote, card.Place);
    }

    [Theory]
    [InlineData("Remote", "Remote")]
    [InlineData(" <p>office</p> ", "Office")]
    [InlineData("Working from the train", null)]
    [InlineData(null, null)]
    public void A_clock_in_note_names_a_place_only_when_it_is_one(string? note, string? place) =>
        Assert.Equal(place, ClockPlace.Of(note));

    [Fact]
    public void An_unknown_saved_place_is_office() =>
        Assert.Equal(ClockPlace.Office, ClockPlace.Normal("garden"));

    [Fact]
    public async Task Clock_in_posts_to_the_team_schedule_with_the_token()
    {
        var (client, http) = Make();
        http.Respond("""{"id":"tc1","state":"clockedIn","clockInEvent":{"dateTime":"2026-12-02T08:00:00Z"},"breaks":[]}""");
        var card = await client.ClockInAsync("team 1", CancellationToken.None);
        Assert.Equal("tc1", card.Id);
        Assert.False(card.OnBreak);
        var req = Assert.Single(http.Requests);
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.Equal("https://graph.microsoft.com/v1.0/teams/team%201/schedule/timeCards/clockIn", req.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer tok", req.Headers.Authorization!.ToString());
        Assert.Equal("{}", http.Bodies[0]);
    }

    [Fact]
    public async Task Current_finds_only_my_open_card_and_an_open_break()
    {
        var (client, http) = Make();
        http.Respond("""{"value":[{"id":"other","userId":"u2","state":"clockedIn","clockInEvent":{"dateTime":"2026-12-02T07:00:00Z"}}]}""")
            .Respond("""{"value":[{"id":"mine","userId":"u1","state":"onBreak","clockInEvent":{"dateTime":"2026-12-02T08:00:00Z"},"breaks":[{"start":{"dateTime":"2026-12-02T12:00:00Z"}}]}]}""");
        var card = await client.CurrentAsync("t", "u1", CancellationToken.None);
        Assert.NotNull(card);
        Assert.Equal("mine", card.Id);
        Assert.True(card.OnBreak);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero), card.BreakSince);
        Assert.Contains("state%20eq%20%27clockedIn%27", http.Requests[0].RequestUri!.AbsoluteUri.Replace("'", "%27"));
    }

    [Fact]
    public async Task Clocked_out_means_no_open_card()
    {
        var (client, http) = Make();
        http.Respond("""{"value":[]}""").Respond("""{"value":[]}""");
        Assert.Null(await client.CurrentAsync("t", "u1", CancellationToken.None));
    }

    [Fact]
    public async Task Current_reads_every_page_and_ignores_cards_that_are_not_open()
    {
        var (client, http) = Make();
        http.Respond("""{"value":[{"id":"old","userId":"u1","state":"clockedOut","clockInEvent":{"dateTime":"2026-12-01T08:00:00Z"}}],"@odata.nextLink":"https://graph.microsoft.com/v1.0/teams/t/schedule/timeCards?$skiptoken=2"}""")
            .Respond("""{"value":[{"id":"mine","userId":"u1","state":"clockedIn","clockInEvent":{"dateTime":"2026-12-02T08:00:00Z"}}]}""");
        var card = await client.CurrentAsync("t", "u1", CancellationToken.None);
        Assert.Equal("mine", card!.Id);
        Assert.Equal("t", card.TeamId);
        Assert.Equal("https://graph.microsoft.com/v1.0/teams/t/schedule/timeCards?$skiptoken=2", http.Requests[1].RequestUri!.OriginalString);
    }

    [Fact]
    public async Task Find_open_looks_in_the_other_teams_and_skips_one_without_a_schedule()
    {
        var (client, http) = Make();
        http.Respond("""{"value":[]}""").Respond("""{"value":[]}""") // picked team: nothing open
            .Respond("""{"error":{"code":"NotFound","message":"No schedule."}}""", HttpStatusCode.NotFound) // a team without Shifts
            .Respond("""{"value":[{"id":"there","userId":"u1","state":"clockedIn","clockInEvent":{"dateTime":"2026-12-02T08:00:00Z"}}]}""");
        var card = await client.FindOpenAsync(["picked", "noshifts", "picked", "other"], "u1", CancellationToken.None);
        Assert.Equal("there", card!.Id);
        Assert.Equal("other", card.TeamId);
        Assert.Equal(4, http.Requests.Count); // "picked" is asked once
    }

    [Fact]
    public async Task Already_clocked_in_is_recognised_and_its_wrapped_message_unwrapped()
    {
        var (client, http) = Make();
        var inner = """{"error":{"code":"PreconditionFailed","message":"Clock in failed. User has not clocked out from another shift.","details":[],"innererror":{"code":"TimeClockStateInvalid"}}}""";
        var outer = new System.Text.Json.Nodes.JsonObject { ["error"] = new System.Text.Json.Nodes.JsonObject { ["code"] = "PreconditionFailed", ["message"] = inner } };
        http.Respond(outer.ToJsonString(), HttpStatusCode.PreconditionFailed);
        var ex = await Assert.ThrowsAsync<ShiftsException>(() => client.ClockInAsync("t", CancellationToken.None));
        Assert.True(ex.AlreadyClockedIn);
        Assert.Equal("TimeClockStateInvalid", ex.Code);
        Assert.DoesNotContain("{", ex.Message);
        Assert.Contains("User has not clocked out from another shift.", ex.Message);
    }

    private static string Card(string id, string user, string name, string state, string inAt, string? outAt = null, string? breakAt = null)
    {
        var card = new System.Text.Json.Nodes.JsonObject
        {
            ["id"] = id, ["userId"] = user, ["state"] = state,
            ["createdBy"] = new System.Text.Json.Nodes.JsonObject { ["user"] = new System.Text.Json.Nodes.JsonObject { ["displayName"] = name } },
            ["clockInEvent"] = new System.Text.Json.Nodes.JsonObject { ["dateTime"] = inAt },
        };
        if (outAt is not null) card["clockOutEvent"] = new System.Text.Json.Nodes.JsonObject { ["dateTime"] = outAt };
        if (breakAt is not null)
            card["breaks"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["start"] = new System.Text.Json.Nodes.JsonObject { ["dateTime"] = breakAt } });
        return card.ToJsonString();
    }

    [Fact]
    public async Task Team_today_lists_who_is_in_on_a_break_and_out_without_me()
    {
        var (client, http) = Make();
        http.Respond($$"""{"value":[{{Card("a", "u2", "Aya", "clockedIn", "2026-12-02T06:00:00Z")}},{{Card("m", "me", "Me", "clockedIn", "2026-12-02T07:00:00Z")}},{{Card("b", "u3", "Bo", "clockedIn", "2026-12-02T08:00:00Z")}}]}""")
            .Respond($$"""{"value":[{{Card("c", "u4", "Cy", "onBreak", "2026-12-02T05:00:00Z", breakAt: "2026-12-02T10:00:00Z")}}]}""")
            .Respond($$"""{"value":[{{Card("d1", "u5", "Di", "clockedOut", "2026-12-02T05:00:00Z", "2026-12-02T09:00:00Z")}},{{Card("d2", "u5", "Di", "clockedOut", "2026-12-02T10:00:00Z", "2026-12-02T11:00:00Z")}},{{Card("x", "u2", "Aya", "clockedOut", "2026-12-02T01:00:00Z", "2026-12-02T03:00:00Z")}}]}""");
        var day = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
        var team = await client.TeamTodayAsync("t", day, "me", CancellationToken.None);

        Assert.Equal(["Aya", "Bo", "Cy", "Di"], team.Select(p => p.Name));
        Assert.Equal([ClockState.In, ClockState.In, ClockState.Break, ClockState.Out], team.Select(p => p.State));
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero), team[2].Since); // break since it started
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 11, 0, 0, TimeSpan.Zero), team[3].Since); // latest clock-out
        Assert.Contains("clockInEvent/dateTime%20ge%202026-12-02T00:00:00Z", http.Requests[2].RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task Team_today_leaves_out_clocked_out_people_when_graph_cannot_filter_by_date()
    {
        var (client, http) = Make();
        http.Respond($$"""{"value":[{{Card("a", "u2", "Aya", "clockedIn", "2026-12-02T06:00:00Z")}}]}""")
            .Respond("""{"value":[]}""")
            .Respond("""{"error":{"code":"BadRequest","message":"Filter not supported."}}""", HttpStatusCode.BadRequest);
        var team = await client.TeamTodayAsync("t", DateTimeOffset.UtcNow.Date, "me", CancellationToken.None);
        Assert.Equal("Aya", Assert.Single(team).Name);
    }

    [Fact]
    public async Task Members_are_read_with_their_own_token_page_after_page()
    {
        var http = new FakeHttpHandler();
        var client = new ShiftsClient(new HttpClient(http), _ => Task.FromResult("tok"), _ => Task.FromResult("members-tok"));
        http.Respond("""{"value":[{"userId":"u2","displayName":"Aya Shahal"}],"@odata.nextLink":"https://graph.microsoft.com/v1.0/teams/t/members?$skiptoken=2"}""")
            .Respond("""{"value":[{"userId":"u3","displayName":"Bo Li"},{"displayName":"no user id"}]}""");
        var members = await client.MembersAsync("t", CancellationToken.None);
        Assert.Equal(["Aya Shahal", "Bo Li"], members.Select(m => m.Name));
        Assert.Equal("https://graph.microsoft.com/v1.0/teams/t/members", http.Requests[0].RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer members-tok", http.Requests[0].Headers.Authorization!.ToString());
    }

    [Fact]
    public void The_roster_names_the_cards_and_adds_who_is_not_in_today()
    {
        var at = new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero);
        var today = new List<TeamClock> { new("u2", "", ClockState.In, at), new("u4", "Kept", ClockState.Out, at) };
        var members = new List<Member> { new("me", "Me"), new("u5", "Zed"), new("u2", "Aya Shahal"), new("u3", "Bo Li"), new("u4", "Other name") };
        var team = ShiftsClient.WithRoster(today, members, "me");

        Assert.Equal(["Aya Shahal", "Kept", "Bo Li", "Zed"], team.Select(p => p.Name));
        Assert.Equal(DateTimeOffset.MinValue, team[2].Since);
        Assert.Equal(ClockState.Out, team[3].State);
    }

    [Fact]
    public async Task A_refusal_explains_the_usual_cause()
    {
        var (client, http) = Make();
        http.Respond("""{"error":{"code":"Forbidden","message":"Missing scope."}}""", HttpStatusCode.Forbidden);
        var ex = await Assert.ThrowsAsync<ShiftsException>(() => client.ClockOutAsync("t", "tc1", CancellationToken.None));
        Assert.Equal(403, ex.Status);
        Assert.Contains("Schedule.ReadWrite.All", ex.Message);
        Assert.Contains("Missing scope.", ex.Message);
    }

    [Fact]
    public async Task FindUser_LooksTheEmailUpInTheDirectory_WithTheNamesToken()
    {
        var http = new FakeHttpHandler();
        var client = new ShiftsClient(new HttpClient(http), _ => Task.FromResult("tok"), _ => Task.FromResult("members-tok"), _ => Task.FromResult("names-tok"));
        http.Respond("""
            {"@odata.context":"https://graph.microsoft.com/v1.0/$metadata#users(id,displayName,givenName,surname,mail,userPrincipalName)",
             "value":[{"id":"u7","displayName":"O'Neil, Rana","givenName":"Rana","surname":"O'Neil","mail":"rana.oneil@corp.com","userPrincipalName":"roneil@corp.onmicrosoft.com"}]}
            """)
            .Respond("""{"value":[]}""");

        var rana = await client.FindUserAsync(" rana.o'neil@corp.com ", CancellationToken.None);

        Assert.Equal("Bearer names-tok", http.Requests[0].Headers.Authorization!.ToString());
        Assert.Equal("https://graph.microsoft.com/v1.0/users?$filter=mail eq 'rana.o''neil@corp.com' or userPrincipalName eq 'rana.o''neil@corp.com'&$select=id,displayName,givenName,surname,mail,userPrincipalName",
            Uri.UnescapeDataString(http.Requests[0].RequestUri!.AbsoluteUri));
        Assert.Equal("u7", rana!.UserId);
        Assert.Equal(["rana.oneil@corp.com", "roneil@corp.onmicrosoft.com"], rana.Emails);
        Assert.Equal("Rana O'N.", TeamsNames.Label(rana));

        Assert.Null(await client.FindUserAsync("nobody@corp.com", CancellationToken.None));
        Assert.Null(await client.FindUserAsync("not an email", CancellationToken.None));
        Assert.Equal(2, http.Requests.Count);
    }
}
