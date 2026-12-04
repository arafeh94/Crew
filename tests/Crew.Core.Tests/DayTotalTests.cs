using System.Net;
using Crew.Core.Teams;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class DayTotalTests
{
    private static readonly DateTimeOffset Day = new(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset T(double hour) => Day.AddHours(hour);
    private static TimeCard In(double hour) => new("c", T(hour), false, null);
    private static TimeCard Break(double since, double hour) => new("c", T(since), true, T(hour));

    [Fact]
    public void Counts_up_while_clocked_in_and_stops_on_a_break_or_clock_out()
    {
        var day = new DayTotal();
        var card = In(9);
        Assert.Equal(TimeSpan.FromHours(3), day.At(card, T(12)));

        day.Roll(card, T(12));                       // break at 12
        card = Break(9, 12);
        Assert.Equal(TimeSpan.FromHours(3), day.At(card, T(12.5)));

        day.Roll(card, T(12.5));                     // back at 12:30
        card = In(9);
        Assert.Equal(TimeSpan.FromHours(4.5), day.At(card, T(14)));

        day.Roll(card, T(17));                       // out at 17
        Assert.Equal(TimeSpan.FromHours(7.5), day.At(null, T(17)));
        Assert.Equal(TimeSpan.FromHours(7.5), day.At(null, T(20)));
    }

    [Fact]
    public void A_second_session_adds_to_the_first()
    {
        var day = new DayTotal();
        day.Roll(In(9), T(12));
        Assert.Equal(TimeSpan.FromHours(3), day.At(null, T(13)));
        day.Roll(null, T(13));
        Assert.Equal(TimeSpan.FromHours(4), day.At(In(13), T(14)));
    }

    [Fact]
    public void Teams_total_replaces_what_was_counted_here()
    {
        var day = new DayTotal();
        day.Set(TimeSpan.FromHours(5), T(15));       // Teams: 5h so far, still in
        Assert.Equal(TimeSpan.FromHours(6), day.At(In(13), T(16)));
        Assert.Equal(TimeSpan.FromHours(5), day.At(null, T(16)));
    }

    [Fact]
    public void A_new_day_starts_from_zero_and_a_night_shift_counts_from_midnight()
    {
        var day = new DayTotal();
        day.Set(TimeSpan.FromHours(8), T(-2));       // yesterday 22:00
        Assert.Equal(TimeSpan.Zero, day.At(null, T(9)));
        Assert.Equal(TimeSpan.FromHours(1), day.At(In(-1), T(1)));
    }

    [Fact]
    public async Task My_day_tallies_only_my_cards_since_midnight_without_breaks()
    {
        var http = new FakeHttpHandler();
        var client = new ShiftsClient(new HttpClient(http), _ => Task.FromResult("tok"));
        http.Respond("""
            {"value":[
              {"id":"1","userId":"me","clockInEvent":{"dateTime":"2026-12-02T22:00:00Z"},"clockOutEvent":{"dateTime":"2026-12-03T01:00:00Z"},"breaks":[]},
              {"id":"2","userId":"me","clockInEvent":{"dateTime":"2026-12-03T09:00:00Z"},"clockOutEvent":{"dateTime":"2026-12-03T12:00:00Z"},
                "breaks":[{"start":{"dateTime":"2026-12-03T10:00:00Z"},"end":{"dateTime":"2026-12-03T10:30:00Z"}}]},
              {"id":"3","userId":"me","clockInEvent":{"dateTime":"2026-12-03T13:00:00Z"},"breaks":[]},
              {"id":"4","userId":"someone","clockInEvent":{"dateTime":"2026-12-03T08:00:00Z"},"breaks":[]}
            ]}
            """)
            .Respond("""{"error":{"code":"Forbidden","message":"No."}}""", HttpStatusCode.Forbidden);
        var worked = await client.MyDayAsync(["t1", "t2", "t1"], "me", Day, T(14), CancellationToken.None);
        Assert.Equal(TimeSpan.FromHours(1 + 2.5 + 1), worked);
        Assert.Equal(2, http.Requests.Count);
        Assert.Contains("clockInEvent/dateTime%20ge%202026-12-02T00:00:00Z", http.Requests[0].RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task My_day_is_unknown_when_no_team_shows_its_cards()
    {
        var http = new FakeHttpHandler();
        var client = new ShiftsClient(new HttpClient(http), _ => Task.FromResult("tok"));
        http.Respond("""{"error":{"code":"NotFound","message":"No schedule."}}""", HttpStatusCode.NotFound);
        Assert.Null(await client.MyDayAsync(["t1"], "me", Day, T(14), CancellationToken.None));
    }

    [Fact]
    public void A_daylight_saving_day_starts_at_midnight_with_that_nights_offset()
    {
        // US Eastern springs forward on 8 March 2026: midnight is 00:00 -05:00, noon is 12:00 -04:00.
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        var day = new DayTotal(zone);
        var card = new TimeCard("c", new DateTimeOffset(2026, 3, 7, 23, 30, 0, TimeSpan.FromHours(-5)), false, null);
        var noon = new DateTimeOffset(2026, 3, 8, 12, 0, 0, TimeSpan.FromHours(-4));
        // 00:00 EST to 12:00 EDT is 11 hours (the clock skipped 02:00-03:00); yesterday's half hour isn't today's.
        Assert.Equal(TimeSpan.FromHours(11), day.At(card, noon));
    }
}
