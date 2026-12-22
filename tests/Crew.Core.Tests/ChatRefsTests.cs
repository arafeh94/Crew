using Crew.Core.Teams;

namespace Crew.Core.Tests;

public class ChatRefsTests
{
    private static readonly string[] Repos = ["Crew", "relay", "crew-site"];

    private static IReadOnlyList<string>? Branches(string repo) => repo == "Crew" ? ["main", "dev", "release/1.2", "release"] : null;

    private static IReadOnlyList<string>? Files(string repo, string branch) =>
        repo == "Crew" && branch == "dev" ? ["README.md", "src/App.cs", "src/Views/ChatView.cs", "tests/ChatViewTests.cs"] : null;

    private static readonly (string, string, string?, string?)[] Issues =
    [
        ("CREW-12", "Chat shows tasks", "task", "In Progress"),
        ("CREW-120", "Login fails on VPN", "bug", "To Do"),
        ("OPS-7", "Chat relay deploy", "task", "Done"),
    ];

    [Fact]
    public void Hash_suggests_tasks_by_key_number_or_summary()
    {
        Assert.Equal(["CREW-12", "CREW-120", "OPS-7"], ChatRefs.Tasks("", Issues).Select(s => s.Insert));
        Assert.Equal(["CREW-12", "CREW-120"], ChatRefs.Tasks("crew-12", Issues).Select(s => s.Insert));
        Assert.Equal(["CREW-12", "CREW-120"], ChatRefs.Tasks("12", Issues).Select(s => s.Insert)); // the key's number
        Assert.Equal(["CREW-12", "OPS-7"], ChatRefs.Tasks("chat", Issues).Select(s => s.Insert));
        Assert.Equal(["CREW-120"], ChatRefs.Tasks("vpn", Issues).Select(s => s.Insert));
        var first = ChatRefs.Tasks("12", Issues)[0];
        Assert.Equal(("Chat shows tasks", "In Progress", RefKind.Task, false, "task"), (first.Name, first.Detail, first.Kind, first.Continue, first.IssueType));
    }

    [Fact]
    public void At_walks_from_repo_to_branch_to_file()
    {
        var repos = ChatRefs.Code("cr", Repos, Branches, Files);
        Assert.Equal(["Crew.", "crew-site."], repos.Select(s => s.Insert));
        Assert.All(repos, s => Assert.True(s.Continue));

        Assert.Equal(["Crew.release.", "Crew.release/1.2."], ChatRefs.Code("Crew.rel", Repos, Branches, Files).Select(s => s.Insert));
        Assert.Equal(["Crew.dev."], ChatRefs.Code("crew.de", Repos, Branches, Files).Select(s => s.Insert));

        // Nothing typed after the branch: top folders, then top files.
        Assert.Equal(["src/", "tests/", "README.md"], ChatRefs.Code("Crew.dev.", Repos, Branches, Files).Select(s => s.Name));
        var chat = ChatRefs.Code("Crew.dev.chatv", Repos, Branches, Files);
        Assert.Equal(["Crew.dev.src/Views/ChatView.cs", "Crew.dev.tests/ChatViewTests.cs"], chat.Select(s => s.Insert));
        Assert.Equal(RefKind.File, chat[0].Kind);

        // A whole file, or its line being typed: nothing more to offer (Enter sends).
        Assert.Empty(ChatRefs.Code("Crew.dev.src/App.cs", Repos, Branches, Files));
        Assert.Empty(ChatRefs.Code("Crew.dev.src/App.cs:4", Repos, Branches, Files));
        // Branches or files still being read: nothing yet.
        Assert.Empty(ChatRefs.Code("relay.", Repos, Branches, Files));
        Assert.Empty(ChatRefs.Code("Crew.main.", Repos, Branches, Files));
    }

    [Fact]
    public void A_place_in_code_is_read_back_with_its_branch_path_and_line()
    {
        Assert.Equal(new ChatCodeRef("Crew", "dev", "src/App.cs", 42), ChatRefs.Parse("crew.dev.src/App.cs:42", Repos, Branches));
        Assert.Equal(new ChatCodeRef("Crew", "release/1.2", "notes.v2.md", 0), ChatRefs.Parse("Crew.release/1.2.notes.v2.md", Repos, Branches));
        // Branches unknown here: the branch runs to the first dot.
        Assert.Equal(new ChatCodeRef("relay", "main", "src/a.rs", 3), ChatRefs.Parse("relay.main.src/a.rs:3", Repos, Branches));
        Assert.Null(ChatRefs.Parse("Crew.dev.", Repos, Branches));
        Assert.Null(ChatRefs.Parse("Crew.dev.src/", Repos, Branches));
        Assert.Null(ChatRefs.Parse("nobody.main.a.cs", Repos, Branches));
        Assert.Equal("@Crew.dev.src/App.cs:42", new ChatCodeRef("Crew", "dev", "src/App.cs", 42).Text);
    }

    [Fact]
    public void A_message_names_places_in_code_at_word_starts_without_their_punctuation()
    {
        const string text = "look at @Crew.dev.src/App.cs:42, and (@relay.main.a.rs). mail a@Crew.dev.x.cs @Layla";
        var spots = ChatRefs.Spots(text, Repos, Branches);
        Assert.Equal(2, spots.Count);
        Assert.Equal("@Crew.dev.src/App.cs:42", text.Substring(spots[0].Start, spots[0].Length));
        Assert.Equal(42, spots[0].Ref.Line);
        Assert.Equal("@relay.main.a.rs", text.Substring(spots[1].Start, spots[1].Length));
    }

    [Fact]
    public void A_message_draws_a_place_in_code_as_one_piece()
    {
        var spans = ChatView.Spans("see @Crew.dev.src/App.cs:42 for CREW-12", null, ["CREW"], Repos, Branches);
        Assert.Equal([ChatSpanKind.Text, ChatSpanKind.Code, ChatSpanKind.Text, ChatSpanKind.Issue], spans.Select(s => s.Kind));
        Assert.Equal(new ChatCodeRef("Crew", "dev", "src/App.cs", 42), spans[1].Code);
    }
}

public class ChatContextTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    private static CalendarEvent Meeting(string id, double fromHours, string? organizer, string[] attendees, bool cancelled = false,
        MeetingResponse response = MeetingResponse.Accepted, double hours = 0.5) =>
        new(id, id, Now.AddHours(fromHours), Now.AddHours(fromHours + hours), false, "", organizer is null ? null : new CalendarPerson("O", organizer),
            attendees.Select(a => new CalendarAttendee(a, a, "required", MeetingResponse.Accepted)).ToList(), true, null, response, false, true, "busy",
            cancelled, "", null, null, "singleInstance");

    [Fact]
    public void The_next_meeting_together_is_the_first_still_on_with_them_in_it()
    {
        var events = new[]
        {
            Meeting("ended", -2, "me@x", ["layla@x"]),
            Meeting("cancelled", 1, "me@x", ["layla@x"], cancelled: true),
            Meeting("declined", 2, "me@x", ["layla@x"], response: MeetingResponse.Declined),
            Meeting("without", 0.5, "me@x", ["omar@x"]),
            Meeting("standup", 20, "me@x", ["LAYLA@x", "omar@x"]),
            Meeting("hers", 3, "layla@x", []),
            Meeting("going", -0.25, "me@x", ["omar@x"]),
        };
        Assert.Equal("hers", CalendarAgenda.NextWith(events, "layla@x", Now)?.Id);
        Assert.Equal("going", CalendarAgenda.NextWith(events, "omar@x", Now)?.Id);
        Assert.Null(CalendarAgenda.NextWith(events, null, Now));
        Assert.Null(CalendarAgenda.NextWith(events, "nobody@x", Now));
    }

    [Fact]
    public void A_message_names_the_pull_requests_it_links_to_once_each()
    {
        var links = ChatText.PrLinks("here https://github.com/acme/schools_backend/pull/922/files and https://github.com/Acme/Schools_Backend/pull/922 "
            + "plus https://github.com/acme/web.site/pull/7. not https://github.com/acme/x/issues/3");
        Assert.Equal([("acme", "schools_backend", 922), ("acme", "web.site", 7)], links.Select(l => (l.Owner, l.Repo, l.Number)));
        Assert.Equal("https://github.com/acme/schools_backend/pull/922", links[0].Url);
        Assert.Empty(ChatText.PrLinks(null));
    }

    [Fact]
    public void A_call_link_names_the_person_and_passes_the_join_check()
    {
        Assert.Equal("https://teams.microsoft.com/l/call/0/0?users=layla%40corp.com", ChatView.CallLink("layla@corp.com", false));
        Assert.EndsWith("&withVideo=true", ChatView.CallLink("layla@corp.com", true));
        Assert.NotEqual("", ChatText.SafeJoinLink(ChatView.CallLink("layla@corp.com", true)));
    }

    [Fact]
    public void A_github_login_is_someones_when_it_holds_their_first_and_last_names()
    {
        Assert.True(ChatView.IsLoginOf("aya-shabal", "Aya Shabal"));
        Assert.True(ChatView.IsLoginOf("mohammad-md-ahmad", "Mohammad Ahmad"));
        Assert.True(ChatView.IsLoginOf("Tarek_Saleh", "Tarek Saleh"));
        Assert.False(ChatView.IsLoginOf("mohammad-yehya", "Mohammad Ahmad"));
        Assert.False(ChatView.IsLoginOf("aya", "Aya"));
        Assert.False(ChatView.IsLoginOf("ayashabal", "Aya Shabal"));
        Assert.False(ChatView.IsLoginOf("", "Aya Shabal"));
    }
}

public class ChatPinsTests
{
    private static ChatThread Chat(string id, ChatKind kind, bool unread = false) =>
        new(id, kind, null, [new ChatPerson("u" + id, "Person " + id)], null, unread, null, DateTimeOffset.UnixEpoch);

    [Fact]
    public void Pins_keep_their_order_survive_a_restart_and_toggle_off()
    {
        var file = Path.Combine(Path.GetTempPath(), $"chatpins-{Guid.NewGuid():N}.json");
        try
        {
            var pins = new ChatPins(file);
            Assert.True(pins.Toggle("b"));
            Assert.True(pins.Toggle("a"));
            Assert.Equal(["b", "a"], new ChatPins(file).Ids);
            Assert.False(pins.Toggle("b"));
            Assert.Equal(["a"], new ChatPins(file).Ids);
            Assert.True(new ChatPins(file).Has("a"));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Chips_filter_and_pinned_chats_lead_in_pin_order()
    {
        var chats = new[] { Chat("1", ChatKind.OneOnOne, unread: true), Chat("2", ChatKind.Group), Chat("3", ChatKind.OneOnOne), Chat("4", ChatKind.Group, unread: true) };
        Assert.Equal(["1", "4"], ChatPins.Filter(chats, ChatFilter.Unread).Select(c => c.Id));
        Assert.Equal(["1", "3"], ChatPins.Filter(chats, ChatFilter.People).Select(c => c.Id));
        Assert.Equal(["2", "4"], ChatPins.Filter(chats, ChatFilter.Groups).Select(c => c.Id));
        Assert.Equal(4, ChatPins.Filter(chats, ChatFilter.All).Count);
        var (pinned, rest) = ChatPins.Split(chats, ["3", "gone", "1"]);
        Assert.Equal(["3", "1"], pinned.Select(c => c.Id));
        Assert.Equal(["2", "4"], rest.Select(c => c.Id));
    }
}
