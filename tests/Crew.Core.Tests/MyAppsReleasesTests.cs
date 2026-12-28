using Crew.Core.Tests.Fakes;
using Crew.Core.Updates;

namespace Crew.Core.Tests;

public class MyAppsReleasesTests
{
    private const string List = """
        {"apps":[
          {"package":"com.arafeh.relay","releases":[{"versionName":"0.6","notes":"","signed":"myapps-release 2\npackage=com.arafeh.relay\n"},{"versionName":"0.5.1"}]},
          {"package":"com.arafeh.crew","releases":[
            {"versionName":"1.0.361.26403","notes":"Rust works.","signed":"myapps-release 4\ninstall=package\nversion=1.0.361.26403\n"},
            {"versionName":"1.0.366","notes":"Old.","signed":"myapps-release 3\ninstall=package\nget=https://github.com/arafeh94/Crew#install\n"}]},
          {"package":"com.old.crew","releases":[{"versionName":"1.0.366","signed":"myapps-release 3\ninstall=package\nget=https://github.com/x\n"}]}]}
        """;

    [Fact]
    public async Task The_newest_version_of_an_app_comes_from_the_stores_list()
    {
        var http = new FakeHttpHandler().Respond(List);
        var r = await new MyAppsReleases(new HttpClient(http)).LatestAsync(MyAppsReleases.Crew, CancellationToken.None);
        Assert.Equal((new Version(1, 0, 361, 26403), "Rust works."), (r!.Version, r.Title));
        Assert.Equal(MyAppsReleases.Server + "/api/apps?platform=windows", Assert.Single(http.Requests).RequestUri!.AbsoluteUri);
        Assert.Equal(0, ReleaseChecker.StatusOf(r, new Version(1, 0, 361, 26403)).Behind);
        Assert.Equal(1, ReleaseChecker.StatusOf(r, new Version(1, 0, 361, 26402)).Behind);
    }

    [Fact]
    public void A_version_that_only_links_to_another_page_is_none_and_a_missing_0_is_added()
    {
        Assert.Null(MyAppsReleases.Parse(List, "com.old.crew"));
        Assert.Null(MyAppsReleases.Parse(List, "com.not.there"));
        Assert.Null(MyAppsReleases.Parse("not json", MyAppsReleases.Crew));
        Assert.Equal(new Version(0, 6, 0), MyAppsReleases.Parse(List, MyAppsReleases.Relay)!.Version);
    }

    [Theory]
    [InlineData("myapps", true, true, UpdateOrigin.MyApps)] // source.json is left from a clone's install before it
    [InlineData("github", true, true, UpdateOrigin.GitHub)]
    [InlineData(null, true, true, UpdateOrigin.Clone)]
    [InlineData(null, false, true, UpdateOrigin.GitHub)] // a release from before the build said it
    [InlineData(null, false, false, UpdateOrigin.None)]
    public void Updates_come_from_where_Crew_was_installed_from(string? built, bool clone, bool packaged, UpdateOrigin expected) =>
        Assert.Equal(expected, UpdateOrigins.Of(built, clone, packaged));
}
