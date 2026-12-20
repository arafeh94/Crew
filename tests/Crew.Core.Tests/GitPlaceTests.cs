using Crew.Core.Git;

namespace Crew.Core.Tests;

public class GitPlaceTests
{
    [Fact]
    public void What_was_kept_comes_back_from_the_file()
    {
        var place = new GitPlace { Repo = @"C:\code\api", Left = 2, HideIgnored = true };
        var api = place.For(@"C:\code\api");
        api.Open = ["app", "app/auth"];
        api.Tabs = [new TabPlace("app/main.py", 12, 5), new TabPlace(".env")];
        api.Active = "app/main.py";
        api.Hidden = ["playgrounds", "notes.txt"];

        var back = GitPlace.Parse(place.ToJson());

        Assert.Equal(@"C:\code\api", back.Repo);
        Assert.Equal(2, back.Left);
        Assert.True(back.HideIgnored);
        var r = back.Find(@"c:\CODE\api")!; // Windows paths: any case
        Assert.Equal(["app", "app/auth"], r.Open);
        Assert.Equal([new TabPlace("app/main.py", 12, 5), new TabPlace(".env")], r.Tabs);
        Assert.Equal("app/main.py", r.Active);
        Assert.Equal(["playgrounds", "notes.txt"], r.Hidden);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{ not json")]
    [InlineData("""{"repos": {"C:\\a": {"open": null, "tabs": [null, {"path": ""}, {"path": "x.py"}]}}}""")]
    public void A_missing_or_broken_file_is_a_fresh_start_not_a_crash(string? json)
    {
        var place = GitPlace.Parse(json);

        Assert.Equal(0, place.Left);
        Assert.False(place.HideIgnored);
        foreach (var r in place.Repos.Values)
        {
            Assert.NotNull(r.Open);
            Assert.NotNull(r.Hidden);
            Assert.All(r.Tabs, t => Assert.False(string.IsNullOrEmpty(t.Path)));
        }
        Assert.Null(place.Find(@"C:\b"));
    }
}
