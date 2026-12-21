using Crew.Core.Settings;

namespace Crew.Core.Tests;

public class SettingsTests
{
    private static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "crew-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void Load_MissingFile_ReturnsDefaults()
    {
        var s = new SettingsStore(Path.Combine(TempDir(), "settings.json")).Load();
        Assert.Equal("https://example.atlassian.net", s.JiraBaseUrl);
        Assert.Equal(new[] { "PROJ" }, s.ProjectKeys);
        Assert.Equal(new[] { "In Progress" }, s.InProgressStatuses);
        Assert.Equal(60, s.PollSeconds); Assert.Equal(3, s.StaleDays);
        Assert.False(s.AlertOnMyChanges); Assert.True(s.DailyBrief);
        Assert.Equal(new TimeOnly(9, 0), s.DailyBriefAt);
        Assert.Null(s.AiModel); Assert.True(s.AiFallbackToAuto);
        Assert.Equal(new[] { "claude-ollama-laptop" }, s.LocalProviders);
        Assert.True(s.StartWithWindows);
        Assert.Equal("Glance", s.Theme); // a new install starts on Glance, not following Windows
    }

    [Fact]
    public void Load_MergesOldGitRepos_IntoProjectFolders()
    {
        var store = new SettingsStore(Path.Combine(TempDir(), "settings.json"));
        File.WriteAllText(store.Path, """{ "gitRepos": ["C:\\a", "C:\\b"], "projectPaths": ["c:\\A", "C:\\c"] }""");
        var loaded = store.Load();
        Assert.Equal(new[] { "c:\\A", "C:\\c", "C:\\b" }, loaded.ProjectPaths);
        store.Save(loaded);
        Assert.DoesNotContain("gitRepos", File.ReadAllText(store.Path));
    }

    [Fact]
    public void Load_OldFeedColumns_StillLoads_AndAreDroppedOnSave()
    {
        // The Activity table's columns are gone (the feed has none): a settings file that still has them loads as before.
        var store = new SettingsStore(Path.Combine(TempDir(), "settings.json"));
        File.WriteAllText(store.Path, """{ "pollSeconds": 90, "feedColumns": [ { "id": "When", "width": 60, "visible": true } ] }""");
        var loaded = store.Load();
        Assert.Equal(90, loaded.PollSeconds);
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(store.Path)!, "settings.bad.json")));
        store.Save(loaded);
        Assert.DoesNotContain("feedColumns", File.ReadAllText(store.Path));
    }

    [Fact]
    public void GitRepos_AreTheProjectFoldersWithGit()
    {
        var repo = TempDir();
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        var s = new CrewSettings { ProjectPaths = [repo, TempDir(), ""] };
        Assert.Equal(new[] { repo }, s.GitRepos());
    }

    [Fact]
    public void SaveLoad_RoundTrips_InboxRules()
    {
        var store = new SettingsStore(Path.Combine(TempDir(), "settings.json"));
        store.Save(new CrewSettings { InboxRules = [new("→ In Review"), new("replied on", InboxRule.Focus, ["INSTRUCT-4"])], InboxView = "focused" });
        var loaded = store.Load();
        Assert.Equal([["→ In Review"], ["replied on", "INSTRUCT-4"], [InboxRule.NotAboutMe]], loaded.InboxRules.Select(r => r.Conditions));
        Assert.All(loaded.InboxRules.Take(2), r => Assert.Equal(InboxRule.Focus, r.Action));
        Assert.Equal("focused", loaded.InboxView);
    }

    [Fact]
    public void The_default_rule_is_added_once_on_and_stays_as_you_leave_it()
    {
        var store = new SettingsStore(Path.Combine(TempDir(), "settings.json"));
        var s = store.Load(); // a new install
        var rule = Assert.Single(s.InboxRules);
        Assert.Equal([InboxRule.NotAboutMe], rule.Conditions);
        Assert.Equal([InboxRule.Ignore], rule.Actions);
        Assert.True(rule.Enabled);

        s.InboxRules = [rule with { Enabled = false }];
        store.Save(s);
        Assert.False(Assert.Single(store.Load().InboxRules).Enabled);

        s.InboxRules = [];
        store.Save(s);
        Assert.Empty(store.Load().InboxRules);
    }

    [Theory]
    [InlineData(InboxRule.Ignore, 1)]
    [InlineData(InboxRule.Delete, 1)]
    [InlineData(InboxRule.Read, 2)] // only marks them read: they'd still notify
    public void The_default_rule_is_not_added_beside_your_own(string action, int rules)
    {
        var s = new CrewSettings { InboxRules = [new(InboxRule.NotAboutMe, action) { Enabled = false }] };
        s.AddDefaultRules();
        Assert.Equal(rules, s.InboxRules.Count);
    }

    [Fact]
    public void SaveLoad_RoundTrips_Team()
    {
        var store = new SettingsStore(Path.Combine(TempDir(), "settings.json"));
        var team = new List<TeamMember> { new("a1", "Sara"), new("a2", "Fred") };
        store.Save(new CrewSettings { Team = team, DailyBriefAt = new TimeOnly(8, 30) });
        var loaded = store.Load();
        Assert.Equal(team, loaded.Team);
        Assert.Equal(new TimeOnly(8, 30), loaded.DailyBriefAt);
        Assert.Contains("\"08:30\"", File.ReadAllText(store.Path));
    }

    [Fact]
    public void Load_CorruptFile_ReturnsDefaults_AndKeepsBackup()
    {
        var dir = TempDir();
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, "{oops");
        var s = new SettingsStore(path).Load();
        Assert.Equal(60, s.PollSeconds);
        Assert.True(File.Exists(Path.Combine(dir, "settings.bad.json")));
    }

    [Theory]
    [InlineData("""{ "dailyBriefAt": "9:00" }""")] // not HH:mm: FormatException
    [InlineData("""{ "dailyBriefAt": null }""")] // ArgumentNullException
    [InlineData("""{ "pollSeconds": "often" }""")]
    [InlineData("""[1, 2]""")]
    [InlineData("""null""")]
    public void Load_BadValue_ReturnsDefaults_AndKeepsBackup(string json)
    {
        var dir = TempDir();
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, json);
        var s = new SettingsStore(path).Load();
        Assert.Equal(new TimeOnly(9, 0), s.DailyBriefAt);
        Assert.Equal(60, s.PollSeconds);
        Assert.False(File.Exists(path)); // onboarding shows again
        Assert.Equal(json, File.ReadAllText(Path.Combine(dir, "settings.bad.json")));
    }

    [Fact]
    public void Load_LockedFile_ReturnsDefaults_WithoutThrowing()
    {
        var dir = TempDir();
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, "{}");
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(60, new SettingsStore(path).Load().PollSeconds);
    }

    [Fact]
    public void Save_AtTheSameTime_NeitherFails()
    {
        var dir = TempDir();
        var path = Path.Combine(dir, "settings.json");
        Parallel.For(0, 40, i => new SettingsStore(path).Save(new CrewSettings { PollSeconds = 60 + i }));
        Assert.InRange(new SettingsStore(path).Load().PollSeconds, 60, 99);
        Assert.Equal(new[] { "settings.json" }, Directory.GetFiles(dir).Select(Path.GetFileName));
    }

    [Fact]
    public void A_setting_this_build_does_not_know_survives_its_save()
    {
        var store = new SettingsStore(Path.Combine(TempDir(), "settings.json"));
        File.WriteAllText(store.Path, """{ "pollSeconds": 90, "fromANewerBuild": { "c:\\repo": ["dev", "uat"] } }""");
        var s = store.Load();
        s.PollSeconds = 120;
        store.Save(s);
        Assert.Contains("uat", File.ReadAllText(store.Path));
        Assert.Equal(120, store.Load().PollSeconds);
    }

    [Fact]
    public void The_settings_page_saves_only_what_it_changed()
    {
        var store = new SettingsStore(Path.Combine(TempDir(), "settings.json"));
        store.Save(new CrewSettings { PollSeconds = 60, PinnedIssues = ["A-1"] });
        var page = store.Load();
        var edit = new SettingsEdit(page);

        // While the page is open: branches pinned, an issue pinned, a filter saved elsewhere in Crew.
        var elsewhere = store.Load();
        elsewhere.PinnedBranches["c:\\repo"] = ["dev", "uat"];
        elsewhere.PinnedIssues.Add("A-2");
        elsewhere.PrView = "Mine";
        store.Save(elsewhere);

        page.PollSeconds = 120;
        edit.TakeUnchangedFrom(store.Load());
        store.Save(page);
        edit.Saved();

        var saved = store.Load();
        Assert.Equal(120, saved.PollSeconds);
        Assert.Equal(["dev", "uat"], saved.PinnedBranches["c:\\repo"]);
        Assert.Equal(["A-1", "A-2"], saved.PinnedIssues);
        Assert.Equal("Mine", saved.PrView);

        // Saved again from the same page after an unpin: the unpin stays, and so does the page's own change.
        saved.PinnedBranches.Clear();
        store.Save(saved);
        edit.TakeUnchangedFrom(store.Load());
        store.Save(page);
        Assert.Empty(store.Load().PinnedBranches);
        Assert.Equal(120, store.Load().PollSeconds);
    }

    [Fact]
    public void A_colour_set_elsewhere_while_the_page_is_open_stays()
    {
        var store = new SettingsStore(Path.Combine(TempDir(), "settings.json"));
        store.Save(new CrewSettings { ProjectColors = new(StringComparer.OrdinalIgnoreCase) { ["api"] = "#111111", ["web"] = "#222222", ["old"] = "#333333" } });
        var page = store.Load();
        var edit = new SettingsEdit(page);

        // The Git tab's Project settings, meanwhile: api's colour, and a new project's.
        var elsewhere = store.Load();
        elsewhere.ProjectColors["api"] = "#999999";
        elsewhere.ProjectColors["jobs"] = "#444444";
        store.Save(elsewhere);

        // The page: web's colour changed, old's removed (back to Auto).
        page.ProjectColors["web"] = "#555555";
        page.ProjectColors.Remove("old");
        edit.TakeUnchangedFrom(store.Load());
        store.Save(page);

        var saved = store.Load().ProjectColors;
        Assert.Equal("#999999", saved["api"]);
        Assert.Equal("#555555", saved["web"]);
        Assert.Equal("#444444", saved["jobs"]);
        Assert.False(saved.ContainsKey("old"));
        Assert.Equal(3, saved.Count);
    }

    [Fact]
    public void EffectivePollSeconds_ClampsTo30() =>
        Assert.Equal(30, new CrewSettings { PollSeconds = 5 }.EffectivePollSeconds);
}
