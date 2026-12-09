using System.Net;
using System.Text;
using Crew.Core.Jira;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class JiraLoginTests
{
    private const string Me = """{"accountId":"a1","displayName":"Sam"}""";

    [Fact]
    public async Task A_token_pasted_with_spaces_or_a_line_break_is_sent_without_them()
    {
        var http = new FakeHttpHandler().Respond(Me);
        var jira = new JiraClient(new HttpClient(http), " https://x.atlassian.net/ ", " sam@x.com ", " tok123\r\n");
        await jira.MyselfAsync(CancellationToken.None);
        var sent = http.Requests[0];
        Assert.Equal("https://x.atlassian.net/rest/api/3/myself", sent.RequestUri!.ToString());
        Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes("sam@x.com:tok123")), sent.Headers.Authorization!.Parameter);
    }

    [Fact]
    public async Task After_a_rejected_login_it_stops_asking_Jira_for_a_while()
    {
        var http = new FakeHttpHandler()
            .Respond("""{"errorMessages":["Client must be authenticated to access this resource."]}""", HttpStatusCode.Unauthorized,
                ("X-Seraph-LoginReason", "AUTHENTICATED_FAILED"))
            .Respond(Me);
        var now = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        var jira = new JiraClient(new HttpClient(http), "https://x.atlassian.net", "sam@x.com", "bad") { Now = () => now };

        var first = await Assert.ThrowsAsync<JiraException>(() => jira.MyselfAsync(CancellationToken.None));
        Assert.Equal(401, first.Status);
        Assert.Contains("Jira said: Client must be authenticated to access this resource., AUTHENTICATED_FAILED", first.Message);

        // A poll and an issue's check a moment later get the same answer without another failed login.
        now += TimeSpan.FromMinutes(1);
        var again = await Assert.ThrowsAsync<JiraException>(() => jira.MyselfAsync(CancellationToken.None));
        Assert.Same(first, again);
        Assert.Single(http.Requests);

        // After the pause it asks again (the token may have been fixed in Jira, or the 401 was Jira's hiccup).
        now += JiraClient.RejectedPause;
        Assert.Equal("a1", (await jira.MyselfAsync(CancellationToken.None)).AccountId);
        Assert.Equal(2, http.Requests.Count);
    }

    [Fact]
    public void The_message_keeps_Jiras_words_short_and_reads_plain_text_too()
    {
        Assert.StartsWith("Jira rejected the API token (401): it has probably expired.", JiraClient.LoginRejected("", ""));
        Assert.EndsWith("your Atlassian account's", JiraClient.LoginRejected("", ""));
        Assert.EndsWith("Jira said: Unauthorized", JiraClient.LoginRejected("Unauthorized", ""));
        var longText = new string('x', 400);
        Assert.EndsWith("…", JiraClient.LoginRejected($$"""{"message":"{{longText}}"}""", ""));
    }
}
