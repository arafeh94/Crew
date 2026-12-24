using Crew.Core.Updates;

namespace Crew.Core.Tests;

public class RelayReleasesTests
{
    [Fact]
    public void Relays_version_comes_from_its_health_answer()
    {
        Assert.Equal(new Version(0, 2, 0), RelayReleases.InstalledOf("""{"name":"relay","version":"0.2.0"}"""));
        Assert.Null(RelayReleases.InstalledOf("""{"name":"other","version":"0.2.0"}"""));
        Assert.Null(RelayReleases.InstalledOf("not json"));
    }

    [Theory]
    [InlineData("v0.3.0", "v0.3.0")]
    [InlineData("v0.2.0", null)]
    [InlineData("v0.1.9", null)]
    [InlineData("v0.3.0'; calc", null)] // it goes in a script
    [InlineData("nightly", null)]
    public void Only_a_newer_version_is_offered(string tag, string? expected) =>
        Assert.Equal(expected, RelayReleases.Newer(System.Text.Json.JsonSerializer.Serialize(new { tag_name = tag }), new Version(0, 2, 0)));

    [Fact]
    public void An_update_is_ready_for_Relay_alone()
    {
        Assert.True((new UpdateStatus(0, "x", "y") { Relay = "v0.3.0" }).Ready);
        Assert.False(new UpdateStatus(0, "x", "y").Ready);
    }

    [Fact]
    public void The_script_installs_that_release_and_says_how_it_went()
    {
        var s = RelayReleases.Script("v0.3.0", @"C:\it's\r.txt", "Crew relay update");
        Assert.Contains("Version = 'v0.3.0'", s);
        Assert.Contains("https://raw.githubusercontent.com/arafeh94/relay/", s);
        Assert.Contains(@"'C:\it''s\r.txt'", s);
        Assert.DoesNotContain("@TAG", s);
        Assert.DoesNotContain("@TASK", s);
    }
}
