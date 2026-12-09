using System.Net;
using System.Text;
using Crew.Core.Cloud;
using Crew.Core.Tests.Fakes;
using Crew.Core.Widgets;

namespace Crew.Core.Tests;

public class CloudStorageTests
{
    private const string Root = "https://graph.microsoft.com/v1.0/me/drive/special/approot";

    private static (CloudStorage Cloud, FakeHttpHandler Http) Make(string folder = "")
    {
        var http = new FakeHttpHandler();
        var cloud = new CloudStorage(new HttpClient(http), _ => Task.FromResult("tok"));
        return (folder.Length == 0 ? cloud : cloud.In(folder), http);
    }

    private const string FileJson = """{"name":"a b.json","size":5,"lastModifiedDateTime":"2026-12-09T10:00:00Z","eTag":"\"e1\"","file":{"mimeType":"application/json"}}""";

    [Theory]
    [InlineData("a/b.txt", "a/b.txt")]
    [InlineData(@"\a//b.txt ", "a/b.txt")]
    [InlineData(" notes / x.json", "notes/x.json")]
    public void Clean_keeps_names_inside(string name, string clean) => Assert.Equal(clean, CloudStorage.Clean(name));

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("../x")]
    [InlineData("a/../../x")]
    [InlineData("a:b")]
    [InlineData("what?")]
    [InlineData("dot.")]
    public void Clean_refuses_names_that_leave_or_OneDrive_refuses(string name) =>
        Assert.Throws<ArgumentException>(() => CloudStorage.Clean(name));

    [Fact]
    public async Task Write_puts_the_bytes_inside_its_folder_with_the_token()
    {
        var (cloud, http) = Make("widgets/quick-notes");
        http.Respond(FileJson, HttpStatusCode.Created);
        var item = await cloud.WriteAsync("notes/a b.json", Encoding.UTF8.GetBytes("{\"x\":1}"), "application/json", default);

        var req = Assert.Single(http.Requests);
        Assert.Equal(HttpMethod.Put, req.Method);
        Assert.Equal(Root + ":/widgets/quick-notes/notes/a%20b.json:/content", req.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer tok", req.Headers.Authorization!.ToString());
        Assert.Equal("application/json", req.Content!.Headers.ContentType!.MediaType);
        Assert.False(req.Headers.Contains("If-Match"));
        Assert.Equal(new CloudItem("notes/a b.json", 5, DateTimeOffset.Parse("2026-12-09T10:00:00Z"), "application/json", "\"e1\"", false), item);
    }

    [Fact]
    public async Task Write_with_an_etag_refuses_a_file_changed_elsewhere()
    {
        var (cloud, http) = Make();
        http.Respond("""{"error":{"code":"resourceModified","message":"ETag does not match"}}""", HttpStatusCode.PreconditionFailed);
        var ex = await Assert.ThrowsAsync<CloudException>(() => cloud.WriteAsync("a.txt", [1], "text/plain", default, "\"old\""));
        Assert.Equal(412, ex.Status);
        Assert.Equal("\"old\"", Assert.Single(http.Requests[0].Headers.GetValues("If-Match")));
    }

    [Fact]
    public async Task Write_over_4_MB_goes_through_an_upload_session_without_the_token()
    {
        var (cloud, http) = Make("w");
        http.Respond("""{"uploadUrl":"https://upload.example/s1"}""");
        http.Respond(FileJson, HttpStatusCode.Created);
        var data = new byte[CloudStorage.SimpleLimit + 1];
        await cloud.WriteAsync("big.bin", data, null, default);

        Assert.Equal(2, http.Requests.Count);
        Assert.Equal(HttpMethod.Post, http.Requests[0].Method);
        Assert.Equal(Root + ":/w/big.bin:/createUploadSession", http.Requests[0].RequestUri!.AbsoluteUri);
        var piece = http.Requests[1];
        Assert.Equal("https://upload.example/s1", piece.RequestUri!.AbsoluteUri);
        Assert.Null(piece.Headers.Authorization);
        Assert.Equal($"bytes 0-{data.Length - 1}/{data.Length}", piece.Content!.Headers.ContentRange!.ToString());
    }

    [Fact]
    public async Task Get_is_null_when_there_is_no_such_file()
    {
        var (cloud, http) = Make();
        http.Respond("""{"error":{"code":"itemNotFound"}}""", HttpStatusCode.NotFound);
        Assert.Null(await cloud.GetAsync("missing.txt", default));
    }

    [Fact]
    public async Task List_reads_every_page_and_names_from_the_folder()
    {
        var (cloud, http) = Make("w");
        http.Respond("""{"value":[{"name":"a.txt","size":1,"file":{"mimeType":"text/plain"}}],"@odata.nextLink":"https://graph.microsoft.com/v1.0/next"}""");
        http.Respond("""{"value":[{"name":"pics","size":0,"folder":{"childCount":2}}]}""");
        var items = await cloud.ListAsync("docs", default);

        Assert.Equal(Root + ":/w/docs:/children?$top=200", http.Requests[0].RequestUri!.AbsoluteUri);
        Assert.Equal("https://graph.microsoft.com/v1.0/next", http.Requests[1].RequestUri!.AbsoluteUri);
        Assert.Equal(["docs/a.txt", "docs/pics"], items.Select(i => i.Name));
        Assert.True(items[1].Folder);
    }

    [Fact]
    public async Task List_of_the_whole_storage_reads_the_Crew_folder()
    {
        var (cloud, http) = Make();
        http.Respond("""{"value":[]}""");
        Assert.Empty(await cloud.ListAsync(null, default));
        Assert.Equal(Root + "/children?$top=200", http.Requests[0].RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task List_of_a_folder_not_made_yet_is_empty()
    {
        var (cloud, http) = Make();
        http.Respond("{}", HttpStatusCode.NotFound);
        Assert.Empty(await cloud.ListAsync("nothing", default));
    }

    [Fact]
    public async Task Read_downloads_from_the_address_OneDrive_gives_without_the_token()
    {
        var (cloud, http) = Make();
        http.Respond("""{"name":"n.txt","size":2,"file":{"mimeType":"text/plain"},"@microsoft.graph.downloadUrl":"https://dl.example/n"}""");
        http.Respond("hi");
        var got = await cloud.ReadAsync("n.txt", default);

        Assert.Equal("hi", Encoding.UTF8.GetString(got!.Value.Data));
        Assert.Equal("text/plain", got.Value.Item.Type);
        Assert.Equal("https://dl.example/n", http.Requests[1].RequestUri!.AbsoluteUri);
        Assert.Null(http.Requests[1].Headers.Authorization);
    }

    [Fact]
    public async Task Delete_says_whether_there_was_one()
    {
        var (cloud, http) = Make();
        http.Respond("", HttpStatusCode.NoContent).Respond("{}", HttpStatusCode.NotFound);
        Assert.True(await cloud.DeleteAsync("a.txt", default));
        Assert.False(await cloud.DeleteAsync("a.txt", default));
        Assert.Equal(HttpMethod.Delete, http.Requests[0].Method);
    }

    [Fact]
    public async Task OneDrive_full_is_said_in_plain_words()
    {
        var (cloud, http) = Make();
        http.Respond("{}", (HttpStatusCode)507);
        var ex = await Assert.ThrowsAsync<CloudException>(() => cloud.WriteAsync("a.txt", [1], null, default));
        Assert.Equal("Your OneDrive is full.", ex.Message);
    }

    [Fact]
    public void Cloud_is_a_bridge_api_and_documented()
    {
        foreach (var m in new[] { "cloudStatus", "cloudList", "cloudGet", "cloudRead", "cloudSave", "cloudRemove" })
            Assert.Contains(m, Bridge.Methods);
        foreach (var s in new[] { "crew.cloud.status(", "crew.cloud.save(", "crew.cloud.read(", "crew.cloud.get(", "crew.cloud.list(", "crew.cloud.remove(" })
            Assert.Contains(s, WidgetPrompt.Reference());
        Assert.Contains("cloud: Object.freeze(", Bridge.Script);
    }
}
