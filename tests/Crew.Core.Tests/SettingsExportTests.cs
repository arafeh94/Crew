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
    public void Commands_keep_their_ids_through_export_and_import()
    {
        var s = new CrewSettings
        {
            ProjectCommands =
            [
                new ProjectCommand { Project = @"C:\api", Title = "Run", Command = "npm start", Run = true },
                new ProjectCommand { Project = ProjectCommand.CurrentProject, Program = "claude", Title = "Review", Command = "/review", Merge = true },
            ],
        };
        var ids = s.ProjectCommands.Select(c => c.Id).ToList();
        using var doc = JsonDocument.Parse(SettingsExport.Build(s, null, null, Now));
        var exported = doc.RootElement.GetProperty("settings");
        Assert.Equal(ids, exported.GetProperty("projectCommands").EnumerateArray().Select(c => c.GetProperty("id").GetString()));

        // Imported: the export's settings as this PC's settings file.
        var dir = Path.Combine(Path.GetTempPath(), "crew-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var store = new SettingsStore(Path.Combine(dir, "settings.json"));
        File.WriteAllText(store.Path, exported.GetRawText());
        var imported = store.Load().ProjectCommands;
        Assert.Equal(ids, imported.Select(c => c.Id));
        Assert.Equal(new[] { "npm start", "/review" }, imported.Select(c => c.Command));

        // An export from before ids: its commands get them, the same each time it's read.
        var old = exported.GetRawText().Replace($"\"id\": \"{ids[0]}\",", "").Replace($"\"id\": \"{ids[1]}\",", "");
        Assert.DoesNotContain("\"id\"", old);
        File.WriteAllText(store.Path, old);
        var filled = store.Load().ProjectCommands.Select(c => c.Id).ToList();
        Assert.All(filled, id => Assert.True(Guid.TryParse(id, out _)));
        Assert.Equal(2, filled.Distinct().Count());
        Assert.Equal(filled, store.Load().ProjectCommands.Select(c => c.Id));
    }

    [Fact]
    public void Every_excluded_name_is_a_real_setting()
    {
        var names = typeof(CrewSettings).GetProperties().Select(p => p.Name).ToHashSet();
        Assert.All(SettingsExport.Excluded, n => Assert.Contains(n, names));
    }

    [Fact]
    public void Export_keeps_the_teams_chat_checker_settings()
    {
        var s = new CrewSettings { TeamsChatChecks = true, TeamsChatListSeconds = 45, TeamsChatOpenSeconds = 6, TeamsChatNotify = false };
        using var doc = JsonDocument.Parse(SettingsExport.Build(s, null, null, Now));
        var settings = doc.RootElement.GetProperty("settings");
        Assert.True(settings.GetProperty("teamsChatChecks").GetBoolean());
        Assert.Equal(45, settings.GetProperty("teamsChatListSeconds").GetInt32());
        Assert.Equal(6, settings.GetProperty("teamsChatOpenSeconds").GetInt32());
        Assert.False(settings.GetProperty("teamsChatNotify").GetBoolean());

        var defaults = new CrewSettings();
        Assert.False(defaults.TeamsChatChecks); // off until the owner turns it on
        Assert.Equal((60, 15), (defaults.TeamsChatListSeconds, defaults.TeamsChatOpenSeconds));
        Assert.True(defaults.TeamsChatNotify); // Windows notifications for chats: on until the user turns them off
    }
}
