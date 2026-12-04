using System.Net;
using Crew.Core.Tests.Fakes;
using Crew.Core.Updates;

namespace Crew.Core.Tests;

public class ReleaseCheckerTests
{
    private const string Latest = """
        {"tag_name":"v1.0.338.1234","name":"Home: your name","assets":[
          {"name":"Crew-1.0.338.1234-x64.msix","browser_download_url":"https://github.com/arafeh94/Crew/releases/download/v1.0.338.1234/Crew-1.0.338.1234-x64.msix"},
          {"name":"Crew-1.0.338.1234-x64.msix.sha256","browser_download_url":"https://github.com/arafeh94/Crew/releases/download/v1.0.338.1234/Crew-1.0.338.1234-x64.msix.sha256"},
          {"name":"crew-release.cer","browser_download_url":"https://github.com/arafeh94/Crew/releases/download/v1.0.338.1234/crew-release.cer"}]}
        """;

    [Fact]
    public async Task Latest_release_asks_GitHub_and_finds_the_msix_and_its_checksum()
    {
        var http = new FakeHttpHandler().Respond(Latest);
        var r = await new ReleaseChecker(new HttpClient(http)).LatestAsync(CancellationToken.None);
        Assert.NotNull(r);
        Assert.Equal(new Version(1, 0, 338, 1234), r.Version);
        Assert.Equal("Home: your name", r.Title);
        Assert.EndsWith("-x64.msix", r.MsixUrl);
        Assert.EndsWith("-x64.msix.sha256", r.ShaUrl);
        var req = Assert.Single(http.Requests);
        Assert.Equal("https://api.github.com/repos/arafeh94/Crew/releases/latest", req.RequestUri!.AbsoluteUri);
        Assert.Contains("Crew-update-check", req.Headers.UserAgent.ToString());
    }

    [Fact]
    public async Task No_release_yet_is_no_update_and_an_error_is_an_error()
    {
        Assert.Null(await new ReleaseChecker(new HttpClient(new FakeHttpHandler().Respond("{}", HttpStatusCode.NotFound))).LatestAsync(CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ReleaseChecker(new HttpClient(new FakeHttpHandler().Respond("{}", HttpStatusCode.Forbidden))).LatestAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData("v1.0.338.1234", "1.0.338.1234")]
    [InlineData("1.0.338.1234", null)]
    [InlineData("v0.1.0", null)]
    [InlineData("v1.0.338.1234-beta", null)]
    public void Only_four_part_v_tags_are_versions(string tag, string? expected) =>
        Assert.Equal(expected, ReleaseChecker.VersionOf(tag)?.ToString());

    [Fact]
    public void A_release_without_its_files_or_with_files_elsewhere_is_ignored()
    {
        Assert.Null(ReleaseChecker.Parse("""{"tag_name":"v1.0.338.1234","assets":[]}"""));
        Assert.Null(ReleaseChecker.Parse(Latest.Replace("https://github.com/", "https://evil.example/")));
        Assert.Null(ReleaseChecker.Parse("not json"));
    }

    [Fact]
    public void Newer_release_is_one_update_same_or_older_is_none()
    {
        var r = ReleaseChecker.Parse(Latest);
        var older = ReleaseChecker.StatusOf(r, new Version(1, 0, 337, 9000));
        Assert.True(older.Ready);
        Assert.Equal("1.0.338.1234", older.Version);
        Assert.Equal("v1.0.338.1234", older.Latest);
        Assert.False(ReleaseChecker.StatusOf(r, new Version(1, 0, 338, 1234)).Ready);
        Assert.False(ReleaseChecker.StatusOf(r, new Version(1, 0, 339, 1)).Ready);
        Assert.False(ReleaseChecker.StatusOf(null, new Version(1, 0, 0, 0)).Ready);
    }
}
