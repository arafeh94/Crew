using System.Text.Json;
using Crew.Core.Settings;

namespace Crew.Core.Tests;

public class SettingsExportTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 9, 30, 0, TimeSpan.Zero);

    [Fact]
    public void Export_keeps_how_crew_is_set_up_and_drops_this_pcs_session()
    {
        var s = new CrewSettings
        {
            JiraBaseUrl = "https://acme.atlassian.net",
            ProjectKeys = ["INSTRUCT"],
            AgentRunner = "claude-work",
            MyAccountId = "me-1",
            TeamsAccount = "me@acme.com",
            OpenTabs = ["issue:INSTRUCT-1"],
        };
        using var doc = JsonDocument.Parse(SettingsExport.Build(s, """{"In QA":"check"}""", "jeff-secret", Now));
        var root = doc.RootElement;

        Assert.Equal("settings", root.GetProperty("crew").GetString());
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        var settings = root.GetProperty("settings");
        Assert.Equal("https://acme.atlassian.net", settings.GetProperty("jiraBaseUrl").GetString());
        Assert.Equal("claude-work", settings.GetProperty("agentRunner").GetString());
        Assert.False(settings.TryGetProperty("myAccountId", out _));
        Assert.False(settings.TryGetProperty("teamsAccount", out _));
        Assert.False(settings.TryGetProperty("openTabs", out _));
        Assert.Equal("check", root.GetProperty("statusIcons").GetProperty("In QA").GetString());
        Assert.Equal("jeff-secret", root.GetProperty("secrets").GetProperty("jeffKey").GetString());
    }

    [Fact]
    public void Export_without_a_jeff_key_or_icons_has_neither()
    {
        using var doc = JsonDocument.Parse(SettingsExport.Build(new CrewSettings(), null, null, Now));
        Assert.False(doc.RootElement.TryGetProperty("secrets", out _));
        Assert.False(doc.RootElement.TryGetProperty("statusIcons", out _));
        Assert.Equal("crew-settings-2026-12-07.json", SettingsExport.FileName(Now));
    }

    [Fact]
    public void Every_excluded_name_is_a_real_setting()
    {
        var names = typeof(CrewSettings).GetProperties().Select(p => p.Name).ToHashSet();
        Assert.All(SettingsExport.Excluded, n => Assert.Contains(n, names));
    }
}
