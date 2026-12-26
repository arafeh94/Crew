using System.Net;
using System.Text.Json.Nodes;
using Crew.Core.Teams;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class ChatMessagesTests
{
    private const string Me = "me-id";
    private static readonly DateTimeOffset At = new(2026, 12, 25, 11, 9, 0, 500, TimeSpan.Zero);

    private static (ChatClient Client, FakeHttpHandler Http) Make()
    {
        var http = new FakeHttpHandler();
        return (new ChatClient(new HttpClient(http), _ => Task.FromResult("tok"), Me), http);
    }

    private static string Url(FakeHttpHandler http) => Uri.UnescapeDataString(http.Requests[0].RequestUri!.AbsoluteUri);

    private static ChatPost Post(string id, string from, string text, double minutes = 0, bool mine = false) =>
        new(id, "19:a", from, from, At.AddMinutes(minutes), text, mine, At, [], []);

    [Fact]
    public async Task A_reply_quotes_the_message_and_shows_its_quote()
    {
        var (client, http) = Make();
        http.Respond("""
            {"id":"9","messageType":"message","createdDateTime":"2026-12-25T11:10:00Z","from":{"user":{"id":"me-id","displayName":"Mona"}},
             "body":{"contentType":"html","content":"<attachment id=\"7\"></attachment><p>On it</p>"},
             "attachments":[{"id":"7","contentType":"messageReference","content":"{\"messageId\":\"7\",\"messagePreview\":\"Still fails\",\"messageSender\":{\"user\":{\"displayName\":\"Layla\"}}}"}]}
            """, HttpStatusCode.Created);
        var sent = await client.ReplyAsync("19:a", "7", "On it", CancellationToken.None);
        Assert.Equal("https://graph.microsoft.com/v1.0/chats/19:a/messages/replyWithQuote", Url(http));
        var body = JsonNode.Parse(http.Bodies[0]!)!;
        Assert.Equal("7", body["messageIds"]![0]!.GetValue<string>());
        Assert.Contains("On it", body["replyMessage"]!["body"]!["content"]!.GetValue<string>());
        Assert.Equal("On it", sent.Value!.Text); // Copy takes the reply, not the quote
        Assert.Equal("> **Layla**\n> Still fails\n\nOn it", sent.Value.Body);
    }

    [Fact]
    public async Task Pin_and_unread_say_which_message()
    {
        var (client, http) = Make();
        http.Respond("{}", HttpStatusCode.Created).Respond("", HttpStatusCode.NoContent);
        Assert.True((await client.PinMessageAsync("19:a", "7", CancellationToken.None)).Ok);
        Assert.Equal("https://graph.microsoft.com/v1.0/chats/19:a/messages/7", JsonNode.Parse(http.Bodies[0]!)!["message@odata.bind"]!.GetValue<string>());
        Assert.True((await client.MarkUnreadAsync("19:a", "ten-1", At, CancellationToken.None)).Ok);
        Assert.Equal("2026-12-25T11:09:00.499Z", JsonNode.Parse(http.Bodies[1]!)!["lastMessageReadDateTime"]!.GetValue<string>()); // just before it
    }

    [Fact]
    public void Remind_me_offers_nine_tomorrow_and_the_monday_after()
    {
        var friday = new DateTimeOffset(new DateTime(2026, 12, 25, 15, 0, 0), TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 25, 15, 0, 0)));
        var times = ChatMessages.Times(friday);
        Assert.Equal(new DateTime(2026, 12, 26, 9, 0, 0), times.Single(t => t.Label.StartsWith("Tomorrow")).At.DateTime);
        Assert.Equal(new DateTime(2026, 12, 28, 9, 0, 0), times.Single(t => t.Label == "Next week").At.DateTime);
        Assert.Equal(new DateTime(2027, 1, 4, 9, 0, 0), ChatMessages.Times(friday.AddDays(3)).Single(t => t.Label == "Next week").At.DateTime); // on a Monday: the next one
        Assert.Equal("tomorrow 09:00", ChatMessages.When(times[3].At, friday));
    }

    [Fact]
    public void Saved_messages_are_kept_and_taken_away()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var m = new SavedMessage("19:a", "7", "Layla", "Still fails", At);
            Assert.True(new SavedMessages(path).Toggle(m));
            var again = new SavedMessages(path);
            Assert.Equal(m, Assert.Single(again.All));
            Assert.False(again.Toggle(m));
            Assert.Empty(new SavedMessages(path).All);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void A_drafted_reply_reads_the_chat_up_to_that_message_only()
    {
        var to = Post("2", "Layla", "Can you look before the release?");
        var p = ChatWriter.ReplyPrompt(to, [Post("1", "Mona", "Morning", -5, mine: true), to, Post("3", "Layla", "Never mind", 5)], "Mona");
        Assert.Contains("Mona: Morning", p);
        Assert.EndsWith("Layla: Can you look before the release?", p.TrimEnd());
        Assert.DoesNotContain("Never mind", p);
    }

    [Fact]
    public void Carried_elsewhere_it_says_who_wrote_it() =>
        Assert.Equal("Layla in Teams:\n\n> One\n> Two", ChatMessages.Carried(Post("1", "Layla", "One\nTwo")));
}
