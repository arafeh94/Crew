using System.Net;
using System.Text.Json.Nodes;
using Crew.Core.Teams;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class ChatClientTests
{
    private const string Me = "8ea0e38b-efb3-4757-924a-5f94061cf8c2";
    private const string Layla = "d74fc2ed-cb0e-4288-a219-b5c71abaf2aa";
    private const string Tarek = "4595d2f2-7b31-446c-84fd-9b795e63114b";
    private const string Aya = "976f4b31-fd01-4e0b-9178-29cc40c14438";
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    private static (ChatClient Client, FakeHttpHandler Http) Make(List<string>? tokens = null)
    {
        var http = new FakeHttpHandler();
        return (new ChatClient(new HttpClient(http), _ => { tokens?.Add("chat"); return Task.FromResult("tok"); }, Me,
            _ => { tokens?.Add("meeting"); return Task.FromResult("meet-tok"); }), http);
    }

    private static string Url(FakeHttpHandler http, int i) => Uri.UnescapeDataString(http.Requests[i].RequestUri!.AbsoluteUri);

    // The shapes of GET /me/chats?$expand=members,lastMessagePreview (Graph's docs, List chats examples 2 and 4).
    private static string Member(string id, string name, string email) =>
        $$"""{"@odata.type":"#microsoft.graph.aadUserConversationMember","id":"MCMj{{id}}","roles":["owner"],"displayName":"{{name}}","userId":"{{id}}","email":"{{email}}","tenantId":"ten-1","visibleHistoryStartDateTime":"0001-01-01T00:00:00Z"}""";

    private static readonly string MeMember = Member(Me, "Mohamad Arafeh", "me@corp.com");

    private static string Chat(string id, string type, string members, string? preview, string read, bool hidden = false, string updated = "2026-12-20T09:00:00Z", string? topic = null) =>
        $$"""
        {"id":"{{id}}","topic":{{(topic is null ? "null" : "\"" + topic + "\"")}},"createdDateTime":"2026-01-04T23:10:28.51Z","lastUpdatedDateTime":"{{updated}}","chatType":"{{type}}",
         "webUrl":"https://teams.microsoft.com/l/chat/{{id}}/0","tenantId":"ten-1","isHiddenForAllMembers":false,
         "viewpoint":{"isHidden":{{(hidden ? "true" : "false")}},"lastMessageReadDateTime":"{{read}}"},
         "members":[{{members}}]{{(preview is null ? "" : ",\"lastMessagePreview\":" + preview)}}}
        """;

    private static string Preview(string id, string at, string fromId, string fromName, string content, string type = "html") =>
        $$"""{"id":"{{id}}","createdDateTime":"{{at}}","isDeleted":false,"messageType":"message","eventDetail":null,"body":{"contentType":"{{type}}","content":"{{content}}"},"from":{"application":null,"device":null,"user":{"@odata.type":"#microsoft.graph.teamworkUserIdentity","id":"{{fromId}}","displayName":"{{fromName}}","userIdentityType":"aadUser","tenantId":"ten-1"} } }""";

    // A "call started" system message, as Graph sends it with Prefer: include-unknown-enum-members (systemEventMessage).
    private static string CallEvent(string id, string at, bool started, string callId, string kind = "meeting") =>
        $$"""
        {"id":"{{id}}","messageType":"systemEventMessage","createdDateTime":"{{at}}","lastModifiedDateTime":"{{at}}","deletedDateTime":null,"isDeleted":false,"chatId":"19:a",
         "from":null,"body":{"contentType":"html","content":"<systemEventMessage/>"},"attachments":[],
         "eventDetail":{"@odata.type":"#microsoft.graph.{{(started ? "callStartedEventMessageDetail" : "callEndedEventMessageDetail")}}","callId":"{{callId}}","callEventType":"{{kind}}",
           "initiator":{"application":null,"device":null,"user":{"id":"{{Layla}}","displayName":"Layla Hammoud","userIdentityType":"aadUser"} } } }
        """;

    [Fact]
    public async Task Chats_are_the_one_to_one_and_group_ones_with_their_people_last_message_as_text_and_unread_newest_first()
    {
        var (client, http) = Make();
        var layla = Member(Layla, "Layla Hammoud", "layla@corp.com");
        http.Respond($$"""
        {"@odata.context":"https://graph.microsoft.com/v1.0/$metadata#chats(members(),lastMessagePreview())","value":[
          {{Chat("19:a@unq.gbl.spaces", "oneOnOne", MeMember + "," + layla,
              Preview("1", "2026-12-20T10:00:00Z", Layla, "Layla Hammoud", "<p>Can you look at <b>PROJ-12</b>?</p><p>Thanks &amp; bye</p>"), "2026-12-20T09:59:00Z")}},
          {{Chat("19:b@unq.gbl.spaces", "oneOnOne", MeMember + "," + Member(Tarek, "Tarek Saleh", "tarek@corp.com"),
              Preview("2", "2026-12-21T08:00:00Z", Me, "Mohamad Arafeh", "On it", type: "text"), "2026-12-20T00:00:00Z")}},
          {{Chat("19:g@thread.v2", "group", MeMember + "," + layla + "," + Member(Aya, "Aya Shahal", "aya@corp.com"),
              Preview("3", "2026-12-20T12:00:00Z", Aya, "Aya Shahal", "Standup moved"), "2026-12-20T13:00:00Z", topic: "Release crew")}},
          {{Chat("19:meeting_x@thread.v2", "meeting", MeMember + "," + layla, null, "2026-12-20T00:00:00Z")}},
          {{Chat("19:hidden@unq.gbl.spaces", "oneOnOne", MeMember + "," + Member("u9", "Old Friend", "old@corp.com"),
              Preview("4", "2025-01-01T08:00:00Z", "u9", "Old Friend", "hi"), "2025-02-01T00:00:00Z", hidden: true)}},
          {{Chat("19:self@unq.gbl.spaces", "oneOnOne", MeMember, null, "0001-01-01T00:00:00Z")}}
        ]}
        """);

        var result = await client.ChatsAsync(CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Contains("/me/chats?$expand=members,lastMessagePreview&$orderby=lastMessagePreview/createdDateTime desc&$top=50", Url(http, 0));
        Assert.Equal("Bearer tok", http.Requests[0].Headers.Authorization!.ToString());
        var chats = result.Value!;
        Assert.Equal(["19:b@unq.gbl.spaces", "19:g@thread.v2", "19:a@unq.gbl.spaces"], chats.Select(c => c.Id));

        var tarek = chats[0];
        Assert.Equal(ChatKind.OneOnOne, tarek.Kind);
        Assert.Equal(new ChatPerson(Tarek, "Tarek Saleh", "tarek@corp.com"), tarek.With);
        Assert.Equal("Tarek Saleh", tarek.Title);
        Assert.True(tarek.Last!.Mine);
        Assert.False(tarek.Unread); // the last word is mine

        var group = chats[1];
        Assert.Equal(ChatKind.Group, group.Kind);
        Assert.Null(group.With);
        Assert.Equal("Release crew", group.Title);
        Assert.Equal([Layla, Aya], group.Members.Select(m => m.UserId)); // the user left out
        Assert.Equal(("Aya Shahal", "Standup moved"), (group.Last!.FromName, group.Last.Text));
        Assert.False(group.Unread); // read at 13:00, after Aya's 12:00

        var laylaChat = chats[2];
        Assert.Equal(new ChatPerson(Layla, "Layla Hammoud", "layla@corp.com"), laylaChat.With);
        Assert.Equal("Can you look at PROJ-12?\nThanks & bye", laylaChat.Last!.Text);
        Assert.Equal((Layla, "Layla Hammoud"), (laylaChat.Last.FromId, laylaChat.Last.FromName));
        Assert.True(laylaChat.Unread); // read up to 09:59, her message came at 10:00
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 9, 59, 0, TimeSpan.Zero), laylaChat.ReadUntil);
        Assert.Equal("ten-1", laylaChat.TenantId);
    }

    [Fact]
    public void A_group_without_a_topic_is_named_by_its_people_and_a_never_read_chat_is_unread()
    {
        var members = MeMember + "," + Member(Layla, "Layla Hammoud", "l@x") + "," + Member(Tarek, "Tarek Saleh", "t@x") + "," + Member(Aya, "Aya Shahal", "a@x") + "," + Member("u5", "Rana Khalil", "r@x");
        var json = JsonNode.Parse(Chat("19:g", "group", members, Preview("1", "2026-12-20T10:00:00Z", Layla, "Layla", "hi"), "0001-01-01T00:00:00Z"));
        var chat = ChatClient.ParseChat(json, Me, Now)!;
        Assert.Equal("Layla, Tarek, Aya +1", chat.Title);
        Assert.True(chat.Unread);
        Assert.Equal(DateTimeOffset.MinValue, chat.ReadUntil);

        json!.AsObject().Remove("viewpoint");
        Assert.False(ChatClient.ParseChat(json, Me, Now)!.Unread); // no read time from Graph: not guessed
    }

    [Fact]
    public void A_chat_whose_newest_item_is_a_call_starting_has_a_live_meeting_until_it_ends_or_goes_stale()
    {
        var started = JsonNode.Parse(Chat("19:g", "group", MeMember + "," + Member(Layla, "Layla", "l@x"),
            CallEvent("9", "2026-12-21T08:30:00Z", true, "call-1"), "2026-12-21T08:00:00Z"));
        var live = ChatClient.ParseChat(started, Me, Now)!.LiveMeeting;
        Assert.Equal(new ChatCall("call-1", "meeting", Layla, "Layla Hammoud", new DateTimeOffset(2026, 12, 21, 8, 30, 0, TimeSpan.Zero)), live);
        Assert.Null(ChatClient.ParseChat(started, Me, Now.AddHours(9))!.LiveMeeting); // no end seen in 8 hours: over

        var ended = JsonNode.Parse(Chat("19:g", "group", MeMember + "," + Member(Layla, "Layla", "l@x"),
            CallEvent("10", "2026-12-21T08:50:00Z", false, "call-1"), "2026-12-21T08:00:00Z"));
        Assert.Null(ChatClient.ParseChat(ended, Me, Now)!.LiveMeeting);
    }

    // Teams' own event as Graph sends it: an eventDetail of the given type, with its own fields (written with ' for ").
    private static JsonNode Event(string detail, string fields = "", string initiator = Layla, string name = "Layla Hammoud") => JsonNode.Parse($$"""
        {"id":"e1","messageType":"systemEventMessage","createdDateTime":"2026-12-21T08:30:00Z","from":null,"body":{"contentType":"html","content":"<systemEventMessage/>"},
         "eventDetail":{"@odata.type":"#microsoft.graph.{{detail}}"{{fields.Replace('\'', '"')}},"initiator":{"user":{"id":"{{initiator}}","displayName":"{{name}}"} } } }
        """)!;

    [Fact]
    public void Teams_events_read_as_short_lines_and_a_persons_message_is_no_event()
    {
        string? Text(JsonNode e) => ChatClient.ParseEvent(e, Me)?.Text;
        Assert.Equal("Call · 12 min", Text(Event("callEndedEventMessageDetail", ",'callEventType':'call','callDuration':'PT12M3S'")));
        Assert.Equal("Meeting ended · 1 h 5 min", Text(Event("callEndedEventMessageDetail", ",'callEventType':'meeting','callDuration':'PT1H5M'")));
        Assert.Equal("Call · 45 s", Text(Event("callEndedEventMessageDetail", ",'callEventType':'call','callDuration':'PT45S'")));
        Assert.Equal("Call ended", Text(Event("callEndedEventMessageDetail", ",'callEventType':'call'")));
        Assert.Equal("Layla Hammoud started a meeting", Text(Event("callStartedEventMessageDetail", ",'callEventType':'meeting'")));
        Assert.Equal("You started a call", Text(Event("callStartedEventMessageDetail", ",'callEventType':'call'", initiator: Me)));
        Assert.Equal("Layla Hammoud added Tarek Saleh and you", Text(Event("membersAddedEventMessageDetail",
            $",'members':[{{'id':'{Tarek}','displayName':'Tarek Saleh'}},{{'id':'{Me}','displayName':null}}]")));
        Assert.Equal("Layla Hammoud added 3 people", Text(Event("membersAddedEventMessageDetail", ",'members':[{'id':'a'},{'id':'b'},{'id':'c'}]")));
        Assert.Equal("Layla Hammoud renamed the chat to “Release”", Text(Event("chatRenamedEventMessageDetail", ",'chatDisplayName':'Release'")));
        Assert.Null(Text(Event("teamDescriptionUpdatedEventMessageDetail")));
        Assert.Null(ChatClient.ParseEvent(JsonNode.Parse(Preview("1", "2026-12-20T10:00:00Z", Layla, "Layla", "hi")), Me));
    }

    [Fact]
    public void A_chat_whose_newest_item_is_a_call_that_ended_says_so_in_the_list_and_isnt_unread()
    {
        var json = JsonNode.Parse(Chat("19:n", "oneOnOne", MeMember + "," + Member(Layla, "Layla Hammoud", "l@x"),
            """
            {"id":"9","createdDateTime":"2026-12-21T08:30:00Z","isDeleted":false,"messageType":"systemEventMessage","body":{"contentType":"html","content":"<systemEventMessage/>"},"from":null,
             "eventDetail":{"@odata.type":"#microsoft.graph.callEndedEventMessageDetail","callId":"c","callEventType":"call","callDuration":"PT3M"}}
            """,
            "2026-12-01T00:00:00Z"));
        var chat = ChatClient.ParseChat(json, Me, Now)!;
        Assert.Null(chat.Last);
        Assert.False(chat.Unread);
        Assert.Equal("Call · 3 min", chat.LastEvent?.Text);
        Assert.Equal("Call · 3 min", ChatView.Preview(chat));
        Assert.Equal("No messages yet", ChatView.Preview(chat with { LastEvent = null }));
    }

    [Fact]
    public async Task Chats_follow_the_next_link_for_as_many_pages_as_asked()
    {
        var (client, http) = Make();
        http.Respond($$"""{"@odata.nextLink":"https://graph.microsoft.com/v1.0/me/chats?$skiptoken=abc","value":[{{Chat("19:1", "oneOnOne", MeMember + "," + Member(Layla, "Layla", "l@x"), null, "2026-12-01T00:00:00Z", updated: "2026-12-10T00:00:00Z")}}]}""")
            .Respond($$"""{"value":[{{Chat("19:2", "oneOnOne", MeMember + "," + Member(Tarek, "Tarek", "t@x"), null, "2026-12-01T00:00:00Z", updated: "2026-12-11T00:00:00Z")}}]}""");

        var chats = (await client.ChatsAsync(CancellationToken.None, pages: 3)).Value!;

        Assert.Equal(2, http.Requests.Count);
        Assert.Equal("https://graph.microsoft.com/v1.0/me/chats?$skiptoken=abc", Url(http, 1));
        Assert.Equal(["19:2", "19:1"], chats.Select(c => c.Id)); // newest first across pages

        var (one, oneHttp) = Make();
        oneHttp.Respond("""{"@odata.nextLink":"https://graph.microsoft.com/v1.0/me/chats?$skiptoken=abc","value":[]}""");
        await one.ChatsAsync(CancellationToken.None);
        Assert.Single(oneHttp.Requests); // one page unless asked
    }

    [Fact]
    public async Task When_graph_refuses_the_order_the_list_is_asked_without_it_and_sorted_here()
    {
        var (client, http) = Make();
        http.Respond("""{"error":{"code":"BadRequest","message":"Invalid orderby clause"}}""", HttpStatusCode.BadRequest)
            .Respond($$"""{"value":[{{Chat("19:old", "oneOnOne", MeMember + "," + Member(Layla, "Layla", "l@x"), null, "2026-12-01T00:00:00Z", updated: "2026-12-01T00:00:00Z")}},{{Chat("19:new", "oneOnOne", MeMember + "," + Member(Tarek, "Tarek", "t@x"), null, "2026-12-01T00:00:00Z", updated: "2026-12-05T00:00:00Z")}}]}""")
            .Respond("""{"value":[]}""");

        var chats = (await client.ChatsAsync(CancellationToken.None)).Value!;
        Assert.Equal(["19:new", "19:old"], chats.Select(c => c.Id));
        Assert.DoesNotContain("$orderby", Url(http, 1));

        await client.ChatsAsync(CancellationToken.None); // remembered: no second refusal
        Assert.DoesNotContain("$orderby", Url(http, 2));
    }

    [Fact]
    public void A_one_on_one_chats_id_is_both_people_in_order_whoever_asks()
    {
        const string a = "8F3B2C1A-1111-2222-3333-444455556666", b = "aaaabbbb-cccc-dddd-eeee-ffff00001111";
        const string id = "19:8f3b2c1a-1111-2222-3333-444455556666_aaaabbbb-cccc-dddd-eeee-ffff00001111@unq.gbl.spaces";
        Assert.Equal(id, ChatClient.OneOnOneId(a, b));
        Assert.Equal(id, ChatClient.OneOnOneId(b, a));
        Assert.Null(ChatClient.OneOnOneId(a, a.ToLowerInvariant()));
        Assert.Null(ChatClient.OneOnOneId(a, ""));
    }

    [Fact]
    public async Task A_one_on_one_chat_is_made_with_both_people_as_owners_and_comes_back_for_that_person()
    {
        var (client, http) = Make();
        http.Respond("""{"@odata.context":"https://graph.microsoft.com/v1.0/$metadata#chats/$entity","id":"19:x@unq.gbl.spaces","topic":null,"createdDateTime":"2026-12-04T23:10:28.51Z","lastUpdatedDateTime":"2026-12-04T23:10:28.51Z","chatType":"oneOnOne"}""",
            HttpStatusCode.Created);

        var result = await client.OneOnOneAsync(new ChatPerson(Layla, "Layla Hammoud"), CancellationToken.None);

        Assert.Equal(HttpMethod.Post, http.Requests[0].Method);
        Assert.Equal("https://graph.microsoft.com/v1.0/chats", http.Requests[0].RequestUri!.AbsoluteUri);
        Assert.Equal(
            $$"""{"chatType":"oneOnOne","members":[{"@odata.type":"#microsoft.graph.aadUserConversationMember","roles":["owner"],"user@odata.bind":"https://graph.microsoft.com/v1.0/users('{{Me}}')"},{"@odata.type":"#microsoft.graph.aadUserConversationMember","roles":["owner"],"user@odata.bind":"https://graph.microsoft.com/v1.0/users('{{Layla}}')"}]}""",
            http.Bodies[0]);
        Assert.True(result.Ok);
        Assert.Equal("19:x@unq.gbl.spaces", result.Value!.Id);
        Assert.Equal(new ChatPerson(Layla, "Layla Hammoud"), result.Value.With);
        Assert.Null(result.Value.Last);
    }

    [Fact]
    public async Task A_group_is_made_with_its_topic_the_user_and_the_others_as_owners()
    {
        var (client, http) = Make();
        http.Respond("""{"id":"19:new@thread.v2","topic":"Release crew","createdDateTime":"2026-12-21T09:00:00Z","lastUpdatedDateTime":"2026-12-21T09:00:00Z","chatType":"group"}""", HttpStatusCode.Created);

        var people = new[] { new ChatPerson(Layla, "Layla Hammoud"), new ChatPerson(Tarek, "Tarek Saleh"), new ChatPerson(Layla, "Layla again"), new ChatPerson(Me, "Me") };
        var result = await client.CreateGroupAsync(people, "  Release crew ", CancellationToken.None);

        var body = JsonNode.Parse(http.Bodies[0]!)!;
        Assert.Equal("group", (string?)body["chatType"]);
        Assert.Equal("Release crew", (string?)body["topic"]);
        Assert.Equal([$"https://graph.microsoft.com/v1.0/users('{Me}')", $"https://graph.microsoft.com/v1.0/users('{Layla}')", $"https://graph.microsoft.com/v1.0/users('{Tarek}')"],
            body["members"]!.AsArray().Select(m => (string?)m!["user@odata.bind"]));
        Assert.All(body["members"]!.AsArray(), m => Assert.Equal("owner", (string?)m!["roles"]![0]));
        Assert.True(result.Ok);
        Assert.Equal(ChatKind.Group, result.Value!.Kind);
        Assert.Equal("Release crew", result.Value.Title);
        Assert.Equal([Layla, Tarek], result.Value.Members.Select(m => m.UserId));
    }

    [Fact]
    public async Task A_group_needs_two_other_people_and_a_topic_graph_takes_and_asks_nothing_otherwise()
    {
        var (client, http) = Make();
        Assert.Equal(ChatProblem.Failed, (await client.CreateGroupAsync([new ChatPerson(Layla, "Layla")], null, CancellationToken.None)).Problem);
        Assert.Equal(ChatProblem.Failed, (await client.CreateGroupAsync([new ChatPerson(Layla, "L"), new ChatPerson(Tarek, "T")], "Q4: plans", CancellationToken.None)).Problem);
        Assert.Equal(ChatProblem.Failed, (await client.RenameAsync("19:g", new string('x', 251), CancellationToken.None)).Problem);
        Assert.Equal(ChatProblem.Failed, (await client.RenameAsync("19:g", "  ", CancellationToken.None)).Problem);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task Renaming_patches_the_topic()
    {
        var (client, http) = Make();
        http.Respond("""{"id":"19:g@thread.v2","topic":"Release crew","chatType":"group"}""");
        var done = await client.RenameAsync("19:g@thread.v2", " Release crew ", CancellationToken.None);
        Assert.True(done.Ok);
        Assert.Equal(HttpMethod.Patch, http.Requests[0].Method);
        Assert.Equal("https://graph.microsoft.com/v1.0/chats/19:g@thread.v2", Url(http, 0));
        Assert.Equal("""{"topic":"Release crew"}""", http.Bodies[0]);
    }

    [Fact]
    public async Task Adding_someone_posts_them_as_an_owner_with_or_without_the_history()
    {
        var (client, http) = Make();
        http.Respond("", HttpStatusCode.Created).Respond("", HttpStatusCode.Created);

        Assert.True((await client.AddMemberAsync("19:g@thread.v2", Aya, CancellationToken.None)).Ok);
        Assert.Equal("https://graph.microsoft.com/v1.0/chats/19:g@thread.v2/members", Url(http, 0));
        Assert.Equal($$"""{"@odata.type":"#microsoft.graph.aadUserConversationMember","user@odata.bind":"https://graph.microsoft.com/v1.0/users/{{Aya}}","visibleHistoryStartDateTime":"0001-01-01T00:00:00Z","roles":["owner"]}""", http.Bodies[0]);

        await client.AddMemberAsync("19:g@thread.v2", Aya, CancellationToken.None, shareHistory: false);
        Assert.DoesNotContain("visibleHistoryStartDateTime", http.Bodies[1]);
    }

    // The shape of GET /chats/{id}/messages (Graph's docs, List messages in a chat).
    private static readonly string Messages = $$"""
    {"@odata.context":"https://graph.microsoft.com/v1.0/$metadata#chats('19%3Aa')/messages",
     "@odata.nextLink":"https://graph.microsoft.com/v1.0/chats/19:a/messages?$top=4&$skiptoken=xyz",
     "value":[
      {"id":"1700000004000","replyToId":null,"etag":"1","messageType":"message","createdDateTime":"2026-12-20T10:04:00Z","lastModifiedDateTime":"2026-12-20T10:05:00Z",
       "lastEditedDateTime":"2026-12-20T10:05:00Z","deletedDateTime":null,"subject":null,"summary":null,"chatId":"19:a","importance":"normal","locale":"en-us",
       "from":{"application":null,"device":null,"user":{"@odata.type":"#microsoft.graph.teamworkUserIdentity","id":"{{Me}}","displayName":"Mohamad Arafeh","userIdentityType":"aadUser"} },
       "body":{"contentType":"html","content":"<p>See <a href=\"https://corp.atlassian.net/browse/PROJ-7\" title=\"x\">the ticket</a></p><p>and https://example.com</p>"},
       "attachments":[],"mentions":[],"reactions":[]},
      {"id":"1700000003000","messageType":"message","createdDateTime":"2026-12-20T10:03:00Z","lastModifiedDateTime":"2026-12-20T10:03:00Z","deletedDateTime":null,"chatId":"19:a",
       "from":{"application":null,"device":null,"user":{"id":"{{Layla}}","displayName":"Layla Hammoud","userIdentityType":"aadUser"} },
       "body":{"contentType":"html","content":"<attachment id=\"abc\"></attachment><at id=\"0\">Mohamad Arafeh</at> here it is <emoji id=\"1f600_grinningface\" alt=\"😀\" title=\"Grinning face\"></emoji>"},
       "attachments":[{"id":"abc","contentType":"reference","contentUrl":"https://corp.sharepoint.com/personal/l/Documents/spec.pdf","content":null,"name":"spec.pdf","thumbnailUrl":null}],
       "mentions":[{"id":0,"mentionText":"Mohamad Arafeh","mentioned":{"application":null,"device":null,"conversation":null,"user":{"id":"{{Me}}","displayName":"Mohamad Arafeh","userIdentityType":"aadUser"} } }]},
      {"id":"1700000002500","messageType":"message","createdDateTime":"2026-12-20T10:02:40Z","lastModifiedDateTime":"2026-12-20T10:02:40Z","deletedDateTime":null,"chatId":"19:a",
       "from":{"user":{"id":"{{Tarek}}","displayName":"Tarek Saleh"} },
       "body":{"contentType":"html","content":"<p>Join: <a href=\"https://teams.microsoft.com/l/meetup-join/19%3ameeting_M2Iz%40thread.v2/0?context=%7b%22Tid%22%3a%22t%22%7d&amp;x=1\">Click here</a></p>"},"attachments":[]},
      {"id":"1700000002000","messageType":"message","createdDateTime":"2026-12-20T10:02:00Z","lastModifiedDateTime":"2026-12-20T10:02:30Z","deletedDateTime":"2026-12-20T10:02:30Z","chatId":"19:a",
       "from":{"user":{"id":"{{Layla}}","displayName":"Layla Hammoud"} },"body":{"contentType":"html","content":""},"attachments":[]},
      {{CallEvent("1700000001500", "2026-12-20T10:01:30Z", true, "call-9")}},
      {"id":"1700000001000","messageType":"systemEventMessage","createdDateTime":"2026-12-20T10:01:00Z","lastModifiedDateTime":"2026-12-20T10:01:00Z","deletedDateTime":null,"chatId":"19:a",
       "from":null,"body":{"contentType":"html","content":"<systemEventMessage/>"},"attachments":[],
       "eventDetail":{"@odata.type":"#microsoft.graph.chatRenamedEventMessageDetail","chatDisplayName":"x"} }
     ]}
    """;

    [Fact]
    public async Task Messages_are_newest_first_as_plain_text_with_sender_mentions_files_and_meetings_without_events_or_deleted_ones()
    {
        var (client, http) = Make();
        http.Respond(Messages);

        var page = (await client.MessagesAsync("19:a", 6, CancellationToken.None)).Value!;

        Assert.Equal("https://graph.microsoft.com/v1.0/chats/19:a/messages?$top=6&$orderby=createdDateTime desc", Url(http, 0));
        Assert.Equal(["1700000004000", "1700000003000", "1700000002500"], page.Messages.Select(m => m.Id));

        var mine = page.Messages[0];
        Assert.True(mine.Mine);
        Assert.True(mine.Edited);
        Assert.Equal("See the ticket (https://corp.atlassian.net/browse/PROJ-7)\nand https://example.com", mine.Text);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 10, 5, 0, TimeSpan.Zero), mine.Modified);
        Assert.Null(mine.Meeting);

        var hers = page.Messages[1];
        Assert.False(hers.Mine);
        Assert.Equal((Layla, "Layla Hammoud"), (hers.FromId, hers.FromName));
        Assert.Equal("@Mohamad Arafeh here it is 😀", hers.Text);
        Assert.Equal([new ChatFile("spec.pdf", "https://corp.sharepoint.com/personal/l/Documents/spec.pdf")], hers.Files);
        Assert.Equal([new ChatMention(Me, "Mohamad Arafeh")], hers.Mentions);
        Assert.True(hers.MentionsMe);

        var invite = page.Messages[2];
        Assert.Equal(new ChatMeeting("https://teams.microsoft.com/l/meetup-join/19%3ameeting_M2Iz%40thread.v2/0?context=%7b%22Tid%22%3a%22t%22%7d&x=1", Tarek, "Tarek Saleh",
            new DateTimeOffset(2026, 12, 20, 10, 2, 40, TimeSpan.Zero)), invite.Meeting);

        // Teams' call events come apart, for the call going on.
        Assert.Equal([new ChatCallEvent("call-9", "meeting", true, Layla, "Layla Hammoud", new DateTimeOffset(2026, 12, 20, 10, 1, 30, TimeSpan.Zero))], page.Calls);

        // The page before starts at the oldest item read, the events included.
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 10, 1, 0, TimeSpan.Zero), page.Earlier);
    }

    [Fact]
    public async Task Earlier_messages_are_asked_before_a_time_and_the_last_page_has_no_earlier()
    {
        var (client, http) = Make();
        http.Respond("""{"value":[]}""");
        var page = (await client.MessagesAsync("19:a b", 500, CancellationToken.None, new DateTimeOffset(2026, 12, 20, 12, 1, 0, TimeSpan.FromHours(2)))).Value!;
        Assert.Equal("https://graph.microsoft.com/v1.0/chats/19:a b/messages?$top=50&$orderby=createdDateTime desc&$filter=createdDateTime lt 2026-12-20T10:01:00.000Z", Url(http, 0));
        Assert.Contains("/chats/19%3Aa%20b/messages", http.Requests[0].RequestUri!.AbsoluteUri);
        Assert.Empty(page.Messages);
        Assert.Null(page.Earlier);
    }

    [Fact]
    public async Task Changes_ask_only_since_the_last_check_and_include_deletions_oldest_first()
    {
        var (client, http) = Make();
        http.Respond(Messages);
        var since = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

        var changes = (await client.ChangesAsync("19:a", since, CancellationToken.None)).Value!;

        Assert.Equal("https://graph.microsoft.com/v1.0/chats/19:a/messages?$top=50&$orderby=lastModifiedDateTime desc&$filter=lastModifiedDateTime gt 2026-12-20T10:00:00.000Z", Url(http, 0));
        Assert.Equal(["1700000002000", "1700000002500", "1700000003000", "1700000004000"], changes.Messages.Select(m => m.Id));
        Assert.True(changes.Messages[0].Deleted);
        Assert.Equal("", changes.Messages[0].Text);
        Assert.Single(changes.Calls);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 10, 5, 0, TimeSpan.Zero), changes.Until);
    }

    [Fact]
    public async Task Sending_posts_the_text_as_escaped_html_and_returns_the_message_teams_made()
    {
        var (client, http) = Make();
        http.Respond($$"""
            {"id":"1616991463150","messageType":"message","createdDateTime":"2026-12-21T04:17:43.15Z","lastModifiedDateTime":"2026-12-21T04:17:43.15Z","chatId":"19:a",
             "from":{"application":null,"device":null,"user":{"id":"{{Me}}","displayName":"Mohamad Arafeh","userIdentityType":"aadUser"} },
             "body":{"contentType":"html","content":"a &lt; b &amp; c<br>line 2"},"attachments":[]}
            """, HttpStatusCode.Created);

        var sent = await client.SendAsync("19:a", "a < b & c\nline 2", CancellationToken.None);

        Assert.Equal(HttpMethod.Post, http.Requests[0].Method);
        Assert.Equal("https://graph.microsoft.com/v1.0/chats/19:a/messages", Url(http, 0));
        Assert.Equal("""{"body":{"contentType":"html","content":"a &lt; b &amp; c<br>line 2"}}""", http.Bodies[0]);
        Assert.True(sent.Ok);
        Assert.Equal("1616991463150", sent.Value!.Id);
        Assert.True(sent.Value.Mine);
        Assert.Equal("a < b & c\nline 2", sent.Value.Text);
    }

    [Fact]
    public void Mentions_become_at_tags_with_graphs_mentions_list()
    {
        var people = new[] { new ChatPerson(Layla, "Layla Hammoud"), new ChatPerson(Tarek, "Tarek"), new ChatPerson(Aya, "Aya Shahal") };
        var body = ChatClient.SendBody("@Layla Hammoud and @tarek, look at PROJ-3 <now>. @Tarekx isn't anyone", people);

        Assert.Equal("<at id=\"0\">Layla Hammoud</at> and <at id=\"1\">Tarek</at>, look at PROJ-3 &lt;now&gt;. @Tarekx isn&#39;t anyone", (string?)body["body"]!["content"]);
        Assert.Equal(
            """[{"id":0,"mentionText":"Layla Hammoud","mentioned":{"user":{"displayName":"Layla Hammoud","id":"@layla","userIdentityType":"aadUser"}}},{"id":1,"mentionText":"Tarek","mentioned":{"user":{"displayName":"Tarek","id":"@tarek","userIdentityType":"aadUser"}}}]"""
                .Replace("@layla", Layla).Replace("@tarek", Tarek),
            body["mentions"]!.ToJsonString());
        Assert.False(ChatClient.SendBody("no one here", people).ContainsKey("mentions"));
    }

    [Fact]
    public async Task Sending_nothing_asks_nothing()
    {
        var (client, http) = Make();
        var sent = await client.SendAsync("19:a", "  \n ", CancellationToken.None);
        Assert.Equal(ChatProblem.Failed, sent.Problem);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task Marking_read_posts_the_user_and_tenant()
    {
        var (client, http) = Make();
        http.Respond("", HttpStatusCode.NoContent);
        var done = await client.MarkReadAsync("19:a", "ten-1", CancellationToken.None);
        Assert.True(done.Ok);
        Assert.Equal("https://graph.microsoft.com/v1.0/chats/19:a/markChatReadForUser", Url(http, 0));
        Assert.Equal("""{"user":{"id":"@me","tenantId":"ten-1"}}""".Replace("@me", Me), http.Bodies[0]);
    }

    private static ChatThread Direct => new("19:a", ChatKind.OneOnOne, null, [new ChatPerson(Layla, "Layla Hammoud")], null, false, null, Now);

    // POST /me/onlineMeetings answers with the meeting (Graph's docs, Create onlineMeeting).
    private const string Meeting = """
        {"@odata.context":"https://graph.microsoft.com/v1.0/$metadata#users('x')/onlineMeetings/$entity","id":"MSpkYzE3NjctYmZiMi04ZdFpHRTNaR1F6WGhyZWFkLnYy",
         "creationDateTime":"2026-12-21T09:00:00.0000000Z","startDateTime":"2026-12-21T09:00:00Z","endDateTime":"2026-12-21T10:00:00Z",
         "joinWebUrl":"https://teams.microsoft.com/l/meetup-join/19%3ameeting_M2IzYzcz%40thread.v2/0?context=%7b%22Tid%22%3a%22t%22%7d",
         "subject":"Mohamad Arafeh and Layla Hammoud","participants":{"organizer":{"identity":{"user":{"id":"8ea0e38b","displayName":"Mohamad Arafeh"}},"upn":"me@corp.com"}}}
        """;

    private static string Posted(string id) => $$"""
        {"id":"{{id}}","messageType":"message","createdDateTime":"2026-12-21T09:00:01Z","lastModifiedDateTime":"2026-12-21T09:00:01Z","chatId":"19:a",
         "from":{"user":{"id":"{{Me}}","displayName":"Mohamad Arafeh"} },
         "body":{"contentType":"html","content":"<p><b>Mohamad Arafeh and Layla Hammoud</b></p><p><a href=\"https://teams.microsoft.com/l/meetup-join/19%3ameeting_M2IzYzcz%40thread.v2/0?context=%7b%22Tid%22%3a%22t%22%7d\">Join the meeting</a></p>"},"attachments":[]}
        """;

    [Fact]
    public async Task Starting_a_meeting_makes_it_now_for_an_hour_with_its_own_token_and_posts_it_with_a_card()
    {
        var tokens = new List<string>();
        var (client, http) = Make(tokens);
        http.Respond(Meeting, HttpStatusCode.Created).Respond(Posted("m1"), HttpStatusCode.Created);

        var started = await client.StartMeetingAsync(Direct, "Mohamad Arafeh", Now, CancellationToken.None);

        Assert.True(started.Ok);
        Assert.Equal("https://graph.microsoft.com/v1.0/me/onlineMeetings", Url(http, 0));
        Assert.Equal("Bearer meet-tok", http.Requests[0].Headers.Authorization!.ToString());
        Assert.Equal("""{"startDateTime":"2026-12-21T09:00:00.000Z","endDateTime":"2026-12-21T10:00:00.000Z","subject":"Mohamad Arafeh and Layla Hammoud"}""", http.Bodies[0]);
        Assert.Equal(["meeting", "chat"], tokens);

        var post = JsonNode.Parse(http.Bodies[1]!)!;
        Assert.Equal("https://graph.microsoft.com/v1.0/chats/19:a/messages", Url(http, 1));
        var card = post["attachments"]![0]!;
        Assert.Equal("application/vnd.microsoft.card.adaptive", (string?)card["contentType"]);
        Assert.Contains($"<attachment id=\"{(string?)card["id"]}\"></attachment>", (string?)post["body"]!["content"]);
        var adaptive = JsonNode.Parse((string)card["content"]!)!;
        Assert.Equal("Action.OpenUrl", (string?)adaptive["actions"]![0]!["type"]);
        Assert.Equal(started.Value!.JoinUrl, (string?)adaptive["actions"]![0]!["url"]);

        Assert.Equal("https://teams.microsoft.com/l/meetup-join/19%3ameeting_M2IzYzcz%40thread.v2/0?context=%7b%22Tid%22%3a%22t%22%7d", started.Value.JoinUrl);
        Assert.Equal("Mohamad Arafeh and Layla Hammoud", started.Value.Subject);
        Assert.True(started.Value.WithCard);
        Assert.Equal(started.Value.JoinUrl, started.Value.Posted!.Meeting!.JoinUrl); // the post reads back as a meeting
    }

    [Fact]
    public async Task When_teams_wont_take_the_card_the_meeting_is_posted_as_a_link_and_a_failed_post_keeps_the_meeting()
    {
        var (client, http) = Make();
        http.Respond(Meeting, HttpStatusCode.Created)
            .Respond("""{"error":{"code":"BadRequest","message":"Attachment type not allowed"}}""", HttpStatusCode.BadRequest)
            .Respond(Posted("m2"), HttpStatusCode.Created);
        var started = (await client.StartMeetingAsync(Direct, "Mohamad Arafeh", Now, CancellationToken.None)).Value!;
        Assert.False(started.WithCard);
        Assert.Equal("m2", started.Posted!.Id);
        Assert.False(JsonNode.Parse(http.Bodies[2]!)!.AsObject().ContainsKey("attachments"));

        var (other, otherHttp) = Make();
        otherHttp.Respond(Meeting, HttpStatusCode.Created)
            .Respond("""{"error":{"code":"TooManyRequests","message":"slow down"}}""", (HttpStatusCode)429, ("Retry-After", "5"));
        var kept = (await other.StartMeetingAsync(Direct, "Mohamad Arafeh", Now, CancellationToken.None)).Value!;
        Assert.Null(kept.Posted);
        Assert.Contains("slow down", kept.PostError);
        Assert.StartsWith("https://teams.microsoft.com/l/meetup-join/", kept.JoinUrl);
        Assert.Equal(2, otherHttp.Requests.Count); // no retry straight after a 429
    }

    [Fact]
    public void A_meetings_subject_is_the_topic_else_me_and_the_other_person_else_the_members()
    {
        Assert.Equal("Mohamad Arafeh and Layla Hammoud", ChatClient.MeetingSubject(Direct, "Mohamad Arafeh"));
        Assert.Equal("Release crew", ChatClient.MeetingSubject(Direct with { Kind = ChatKind.Group, Topic = "Release crew" }, "Me"));
        var group = Direct with { Kind = ChatKind.Group, Members = [new ChatPerson(Layla, "Layla Hammoud"), new ChatPerson(Tarek, "Tarek Saleh")] };
        Assert.Equal("Layla, Tarek", ChatClient.MeetingSubject(group, "Me"));
    }

    [Fact]
    public async Task A_refusal_is_a_result_with_graphs_words_not_an_exception()
    {
        var (client, http) = Make();
        http.Respond("""{"error":{"code":"Forbidden","message":"Missing scope permissions on the request.","innerError":{"date":"2026-12-21T10:00:00"}}}""", HttpStatusCode.Forbidden)
            .Respond("""{"error":{"code":"NotFound","message":"Chat not found"}}""", HttpStatusCode.NotFound)
            .Respond("""{"error":{"code":"InvalidAuthenticationToken","message":"Access token has expired."}}""", HttpStatusCode.Unauthorized)
            .Respond("""{"error":{"code":"InternalServerError","message":"Boom"}}""", HttpStatusCode.InternalServerError);

        var forbidden = await client.ChatsAsync(CancellationToken.None);
        Assert.False(forbidden.Ok);
        Assert.Equal(ChatProblem.Forbidden, forbidden.Problem);
        Assert.Contains("Chat.ReadWrite", forbidden.Error);
        Assert.Contains("Missing scope permissions", forbidden.Error);
        Assert.Null(forbidden.Value);
        Assert.Single(http.Requests); // a 403 isn't a reason to ask another way

        Assert.Equal(ChatProblem.NotFound, (await client.MessagesAsync("19:gone", 20, CancellationToken.None)).Problem);
        Assert.Equal(ChatProblem.SignedOut, (await client.SendAsync("19:a", "hi", CancellationToken.None)).Problem);
        var failed = await client.MarkReadAsync("19:a", "t", CancellationToken.None);
        Assert.Equal(ChatProblem.Failed, failed.Problem);
        Assert.Contains("Boom", failed.Error);
    }

    [Fact]
    public async Task Too_many_requests_says_how_long_to_wait_from_retry_after_and_isnt_retried()
    {
        var (client, http) = Make();
        http.Respond("""{"error":{"code":"TooManyRequests","message":"Too many requests"}}""", (HttpStatusCode)429, ("Retry-After", "7"))
            .Respond("""{"error":{"code":"TooManyRequests","message":"Too many requests"}}""", (HttpStatusCode)429);

        var first = await client.ChangesAsync("19:a", DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Equal(ChatProblem.Throttled, first.Problem);
        Assert.Equal(TimeSpan.FromSeconds(7), first.RetryAfter);

        var second = await client.ChatsAsync(CancellationToken.None);
        Assert.Equal(ChatProblem.Throttled, second.Problem);
        Assert.Equal(ChatClient.DefaultRetry, second.RetryAfter);
        Assert.Equal(2, http.Requests.Count);
    }

    [Fact]
    public void Retry_after_as_a_date_is_the_time_left()
    {
        Assert.Equal(TimeSpan.FromSeconds(90), ChatClient.RetryAfter(new System.Net.Http.Headers.RetryConditionHeaderValue(Now.AddSeconds(90)), Now));
        Assert.Equal(ChatClient.DefaultRetry, ChatClient.RetryAfter(new System.Net.Http.Headers.RetryConditionHeaderValue(Now.AddSeconds(-5)), Now));
    }

    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("No such host is known.");
    }

    [Fact]
    public async Task No_connection_is_a_failed_result()
    {
        var client = new ChatClient(new HttpClient(new Offline()), _ => Task.FromResult("tok"), Me);
        var result = await client.ChatsAsync(CancellationToken.None);
        Assert.Equal(ChatProblem.Failed, result.Problem);
        Assert.Contains("No such host", result.Error);
    }
}
