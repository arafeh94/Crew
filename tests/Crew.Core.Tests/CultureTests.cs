using System.Globalization;
using Crew.Core.Issues;
using Crew.Core.Reports;
using Crew.Core.Teams;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

/// <summary>
/// Dates sent to Jira and Graph, or read back from them, don't depend on the PC's culture: th-TH counts years in the
/// Buddhist era (2026 is 2569) and fi-FI writes times with '.' instead of ':'.
/// </summary>
public class CultureTests
{
    public static readonly TheoryData<string> Cultures = new() { "th-TH", "fi-FI", "ar-SA", "da-DK" };

    private static async Task Under(string culture, Func<Task> test)
    {
        var (was, wasUi) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo(culture);
        try { await test(); }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (was, wasUi); }
    }

    [Theory, MemberData(nameof(Cultures))]
    public Task TaskPlan_due_date_is_iso(string culture) => Under(culture, async () =>
    {
        var jira = new FakeJira();
        await TaskPlans.ApplyAsync(jira, "PROJ-5", new TaskPlan(3, new DateOnly(2026, 12, 12)), CancellationToken.None);
        Assert.Equal("2026-12-12", jira.Updated[0].Fields["duedate"]);
    });

    [Theory, MemberData(nameof(Cultures))]
    public Task MonthReport_jql_dates_are_iso(string culture) => Under(culture, () =>
    {
        var jql = MonthReports.Jql(["PROJ"], ["a1"], 2026, 12);
        Assert.Contains("statusCategoryChangedDate >= \"2026-12-01\" AND statusCategoryChangedDate < \"2027-01-01\"", jql);
        return Task.CompletedTask;
    });

    [Theory, MemberData(nameof(Cultures))]
    public Task Shifts_filter_times_are_iso(string culture) => Under(culture, async () =>
    {
        var http = new FakeHttpHandler().Respond("""{"value":[]}""");
        var client = new ShiftsClient(new HttpClient(http), _ => Task.FromResult("tok"));
        var from = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        await client.WorkAsync("t", from, from.AddMonths(1), from, CancellationToken.None);
        var url = Uri.UnescapeDataString(http.Requests[0].RequestUri!.AbsoluteUri);
        Assert.Contains("clockInEvent/dateTime ge 2026-11-30T00:00:00Z and clockInEvent/dateTime lt 2027-01-01T00:00:00Z", url);
    });

    [Theory, MemberData(nameof(Cultures))]
    public Task Shifts_card_times_are_read_as_iso(string culture) => Under(culture, () =>
    {
        var card = ShiftsClient.Parse(System.Text.Json.Nodes.JsonNode.Parse(
            """{"id":"c","state":"onBreak","clockInEvent":{"dateTime":"2026-12-02T08:00:00Z"},"breaks":[{"start":{"dateTime":"2026-12-02T12:30:00Z"}}]}"""));
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero), card!.ClockedInAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 12, 30, 0, TimeSpan.Zero), card.BreakSince);
        return Task.CompletedTask;
    });
}
