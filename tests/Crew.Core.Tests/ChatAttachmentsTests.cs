using System.Net;
using System.Text.Json.Nodes;
using Crew.Core.Teams;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class ChatAttachmentsTests
{
    private const string Id = "153fa47d-18c9-4179-be08-9879815a9f90";
    private const string About = $$"""{"id":"it","name":"a 1.pdf","eTag":"\"{153FA47D-18C9-4179-BE08-9879815A9F90},2\"","webDavUrl":"https://corp-my.sharepoint.com/a%201.pdf"}""";

    [Fact]
    public void A_message_carries_its_pictures_and_files_as_graph_wants_them()
    {
        var body = ChatClient.SendBody("Look", null, [new OutgoingPicture("a.png", "image/png", [1, 2, 3], 40, 30)], [new SharedFile(Id, "https://x/a.pdf", "a.pdf")]);
        Assert.Equal($"Look<p><img src=\"../hostedContents/1/$value\" width=\"40\" height=\"30\"></p><attachment id=\"{Id}\"></attachment>", (string?)body["body"]!["content"]);
        Assert.Equal("""[{"@microsoft.graph.temporaryId":"1","contentBytes":"AQID","contentType":"image/png"}]""", body["hostedContents"]!.ToJsonString());
        Assert.Equal($$"""[{"id":"{{Id}}","contentType":"reference","contentUrl":"https://x/a.pdf","name":"a.pdf"}]""", body["attachments"]!.ToJsonString());
        Assert.False(ChatClient.SendBody("Look").ContainsKey("hostedContents"));
    }

    [Fact]
    public async Task A_small_file_goes_in_one_request_and_is_shared_with_the_chats_people_to_read()
    {
        var http = new FakeHttpHandler().Respond("""{"id":"it"}""").Respond(About).Respond("""{"value":[]}""");
        var file = await new ChatFilesClient(new HttpClient(http), _ => Task.FromResult("tok")).ShareAsync("a#1.pdf", [1], ["p1", "p2"], null, default);

        Assert.Equal(new SharedFile(Id, "https://corp-my.sharepoint.com/a%201.pdf", "a 1.pdf"), file);
        Assert.Contains("/me/drive/root:/Microsoft%20Teams%20Chat%20Files/a_1.pdf:/content?", http.Requests[0].RequestUri!.AbsoluteUri);
        var invite = JsonNode.Parse(http.Bodies[2]!)!;
        Assert.Equal("""[{"objectId":"p1"},{"objectId":"p2"}]""", invite["recipients"]!.ToJsonString());
        Assert.Equal("""["read"]""", invite["roles"]!.ToJsonString());
        Assert.True((bool)invite["requireSignIn"]!);
        Assert.False((bool)invite["sendInvitation"]!);
    }

    [Fact]
    public async Task A_large_file_goes_in_pieces_without_the_token()
    {
        var size = ChatFilesClient.OneRequest + 1;
        var http = new FakeHttpHandler().Respond("""{"uploadUrl":"https://up.example/s"}""").Respond("{}", HttpStatusCode.Accepted).Respond("""{"id":"it"}""", HttpStatusCode.Created).Respond(About);
        List<long> told = [];
        await new ChatFilesClient(new HttpClient(http), _ => Task.FromResult("tok")).ShareAsync("a.zip", new byte[size], [], told.Add, default);

        Assert.Equal([ChatFilesClient.Chunk, size], told);
        Assert.All(http.Requests.Skip(1).Take(2), r => Assert.Null(r.Headers.Authorization));
        Assert.Equal($"bytes {ChatFilesClient.Chunk}-{size - 1}/{size}", http.Requests[2].Content!.Headers.ContentRange!.ToString());
        Assert.Equal(4, http.Requests.Count); // no one to share with: no invite
    }

    [Fact]
    public async Task The_token_never_goes_to_an_address_that_is_not_teams()
    {
        var http = new FakeHttpHandler();
        var client = new ChatClient(new HttpClient(http), _ => Task.FromResult("tok"), "me");
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.PictureAsync("https://evil.example/hostedContents/1/$value", default));
        Assert.Empty(http.Requests);
    }

    [Fact]
    public void A_files_card_says_what_it_is_and_how_far_it_is()
    {
        Assert.Equal("Spreadsheet · 240 KB", $"{ChatView.FileKind("a.XLSX")} · {ChatView.Size(240 * 1024)}");
        Assert.Equal(("File", "PSD file", "1 KB", "61 MB"), (ChatView.FileKind("a"), ChatView.FileKind("a.psd"), ChatView.Size(3), ChatView.Size(61 * 1048576)));
        Assert.Equal("Sending · 38 of 61 MB", ChatView.Sending(38 * 1048576 + 5, 61 * 1048576));
    }

    [Fact]
    public void A_picture_alone_reads_as_one_in_the_list()
    {
        var at = DateTimeOffset.UnixEpoch;
        ChatPost P(string text) => new("1", "c", "u", "L", at, text, false, at, [], []);
        Assert.Equal("Picture", ChatView.Summary(P("[image]")));
        Assert.Equal("2 pictures", ChatView.Summary(P("[image]\n[image]")));
        Assert.Equal("look", ChatView.Summary(P("look [image]")));
    }
}
