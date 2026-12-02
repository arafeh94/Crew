using System.Net;
using System.Text.Json.Nodes;
using Crew.Core.Reports;
using Crew.Core.Teams;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class WorkHoursTests
{
    private static readonly DateTimeOffset From = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset To = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static JsonObject At(string t) => new() { ["dateTime"] = t };

    private static JsonNode Card(string id, string user, string start, string? end, params (string S, string? E)[] breaks) => new JsonObject
    {
        ["id"] = id,
        ["userId"] = user,
        ["clockInEvent"] = At(start),
        ["clockOutEvent"] = end is null ? null : At(end),
        ["breaks"] = new JsonArray(breaks.Select(b => (JsonNode)new JsonObject { ["start"] = At(b.S), ["end"] = b.E is null ? null : At(b.E) }).ToArray()),
    };

    [Fact]
    public void Tally_counts_clocked_time_minus_breaks_per_person_and_days()
    {
        var cards = new[]
        {
            Card("1", "u1", "2026-11-03T08:00:00Z", "2026-11-03T17:00:00Z", ("2026-11-03T12:00:00Z", "2026-11-03T13:00:00Z")),
            Card("2", "u1", "2026-11-04T08:00:00Z", "2026-11-04T12:30:00Z"),
            Card("2", "u1", "2026-11-04T08:00:00Z", "2026-11-04T12:30:00Z"), // same card twice: counted once
            Card("3", "u2", "2026-11-05T09:00:00Z", "2026-11-05T10:00:00Z"),
        };
        var work = WorkHours.Tally(cards, From, To, To);
        Assert.Equal(12.5, work.Single(w => w.UserId == "u1").Hours);
        Assert.Equal(2, work.Single(w => w.UserId == "u1").Days);
        Assert.Equal(1, work.Single(w => w.UserId == "u2").Hours);
    }

    [Fact]
    public void Tally_clips_to_the_month_and_counts_an_open_card_up_to_now()
    {
        var now = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
        var cards = new[]
        {
            Card("1", "u1", "2026-10-31T22:00:00Z", "2026-11-01T02:00:00Z"), // night shift over the month start: 2h in November
            Card("2", "u1", "2026-11-20T08:00:00Z", null, ("2026-11-20T11:00:00Z", null)), // in, on a break since 11:00
        };
        Assert.Equal(5, WorkHours.Tally(cards, From, To, now).Single().Hours);
    }

    [Theory]
    [InlineData("Mohammad Ahmad", "a")]
    [InlineData("mohammad.ahmad", "a")]
    [InlineData("Souheir Jammal", "s")]
    [InlineData("Söuheir JAMMAL", "s")]
    [InlineData("Mohammad Yehya Hassan", "y")]
    [InlineData("Souheir", "s")]
    [InlineData("Mohammad", null)] // two Mohammads: unsure
    [InlineData("Nobody Here", null)]
    public void Match_finds_the_teams_person_by_name(string jira, string? expected)
    {
        var members = new[] { new Member("a", "Mohammad Ahmad"), new Member("s", "Souheir Jammal"), new Member("y", "Mohammad Hassan") };
        Assert.Equal(expected, WorkHours.Match(jira, members));
    }

    [Fact]
    public void Describe_says_hours_and_days_or_why_there_are_none()
    {
        Assert.Equal("86.5 hours clocked in over 12 days (Teams time clock, breaks excluded)",
            WorkHours.Describe(new WorkTime("u", TimeSpan.FromHours(86.5), 12), true));
        Assert.StartsWith("none", WorkHours.Describe(null, true));
        Assert.StartsWith("unknown", WorkHours.Describe(null, false));
    }

    [Fact]
    public void Prompt_fills_the_hours_placeholder()
    {
        var p = MonthReports.Prompt("{member} worked {hours}. {tasks}", "Aya", "November 2026", [], [], "40 hours clocked in over 5 days");
        Assert.StartsWith("Aya worked 40 hours clocked in over 5 days.", p);
    }

    [Fact]
    public async Task WorkAsync_asks_for_the_month_and_reads_all_cards_when_the_filter_is_refused()
    {
        var http = new FakeHttpHandler()
            .Respond("""{"error":{"code":"BadRequest","message":"filter not supported"}}""", HttpStatusCode.BadRequest)
            .Respond(new JsonObject { ["value"] = new JsonArray(
                Card("1", "u1", "2026-11-03T08:00:00Z", "2026-11-03T10:00:00Z"),
                Card("2", "u1", "2026-09-03T08:00:00Z", "2026-09-03T10:00:00Z")) }.ToJsonString());
        var client = new ShiftsClient(new HttpClient(http), _ => Task.FromResult("tok"));
        var work = await client.WorkAsync("t", From, To, To, CancellationToken.None);
        Assert.Contains("clockInEvent/dateTime%20ge%202026-10-31T00:00:00Z", http.Requests[0].RequestUri!.AbsoluteUri);
        Assert.DoesNotContain("filter", http.Requests[1].RequestUri!.Query);
        Assert.Equal(2, Assert.Single(work).Hours); // September's card is outside the month
    }
}
