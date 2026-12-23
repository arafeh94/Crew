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
    public void A_colour_set_elsewhere_stays_through_the_pages_later_saves()
    {
        var store = new SettingsStore(Path.Combine(TempDir(), "settings.json"));
        store.Save(new CrewSettings { ProjectColors = new(StringComparer.OrdinalIgnoreCase) { ["api"] = "#111111", ["web"] = "#222222" } });
        var page = store.Load();
        var edit = new SettingsEdit(page);
        // The page's own colours, written into the copy at every save (it doesn't redraw them from the file).
        var shown = new Dictionary<string, string>(page.ProjectColors, StringComparer.OrdinalIgnoreCase);

        var elsewhere = store.Load();
        elsewhere.ProjectColors["api"] = "#999999";
        store.Save(elsewhere);

        shown["web"] = "#555555";
        SavePage(store, page, edit, p => p.ProjectColors = new(shown, StringComparer.OrdinalIgnoreCase));
        SavePage(store, page, edit, p => { p.ProjectColors = new(shown, StringComparer.OrdinalIgnoreCase); p.PollSeconds = 90; });

        var saved = store.Load();
        Assert.Equal("#999999", saved.ProjectColors["api"]);
        Assert.Equal("#555555", saved.ProjectColors["web"]);
        Assert.Equal(90, saved.PollSeconds);
    }

    // ---- Settings → Commands: merged item by item, by id ---------------------------------------------------------

    private const string Api = @"C:\api";

    private static ProjectCommand RunCommand(string command) => new() { Program = "terminal", Project = Api, Title = "Run", Command = command, Run = true };

    private static ProjectCommand Command(string title, string command) => new() { Program = "terminal", Project = Api, Title = title, Command = command };

    /// <summary>An edit of the commands made elsewhere while the page is open (an entry marked ▶ for a project, as Crew made them before ▶ moved into Project settings).</summary>
    private static ProjectCommand? OwnRun(IEnumerable<ProjectCommand> commands, string repo) =>
        commands.FirstOrDefault(c => c.Run && !c.ForCurrentProject && string.Equals(c.Project.TrimEnd('\\'), repo.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));

    private static bool SetRun(List<ProjectCommand> commands, string repo, string command)
    {
        if (OwnRun(commands, repo) is { } own)
        {
            if (own.Command == command) return false;
            own.Command = command;
            return true;
        }
        if (ProjectCommand.RunFor(commands, repo)?.Command == command) return false;
        commands.Add(new ProjectCommand { Program = "terminal", Project = repo, Title = "Run", Command = command, Run = true });
        return true;
    }

    /// <summary>The Settings page's Commands as it saves them (CommandsNow): new entries, each with its row's id.</summary>
    private static List<ProjectCommand> Rows(IEnumerable<ProjectCommand> shown) =>
        shown.Select(c => new ProjectCommand { Id = c.Id, Program = c.Program, Project = c.Project, Title = c.Title, Command = c.Command, Merge = c.Merge, Run = c.Run }).ToList();

    /// <summary>The page's save: what it shows into its copy, the file's for the rest, written, counted from there.</summary>
    private static void SavePage(SettingsStore store, CrewSettings page, SettingsEdit edit, Action<CrewSettings> shown)
    {
        shown(page);
        edit.TakeUnchangedFrom(store.Load());
        store.Save(page);
        edit.Saved();
    }

    [Fact]
    public void A_run_command_set_elsewhere_while_the_page_is_open_stays()
    {
        var store = new SettingsStore(Path.Combine(TempDir(), "settings.json"));
        store.Save(new CrewSettings { ProjectCommands = [RunCommand("npm start"), Command("Tests", "pytest")] });
        var page = store.Load();
        var edit = new SettingsEdit(page);
        var rows = Rows(page.ProjectCommands);

        // The Git tab's Project settings, meanwhile: api's ▶.
        var elsewhere = store.Load();
        Assert.True(SetRun(elsewhere.ProjectCommands, Api, "npm run dev"));
        store.Save(elsewhere);

        // The page: another command edited.
        rows[1].Command = "pytest -q";
        SavePage(store, page, edit, p => p.ProjectCommands = Rows(rows));

        var saved = store.Load().ProjectCommands;
        Assert.Equal(new[] { "npm run dev", "pytest -q" }, saved.Select(c => c.Command));
        Assert.Equal(rows.Select(r => r.Id), saved.Select(c => c.Id));
    }

    [Fact]
    public void A_run_command_set_elsewhere_stays_through_the_pages_later_saves()
    {
        var store = new SettingsStore(Path.Combine(TempDir(), "settings.json"));
        store.Save(new CrewSettings { ProjectCommands = [RunCommand("npm start"), Command("Tests", "pytest")] });
        var page = store.Load();
        var edit = new SettingsEdit(page);
        var rows = Rows(page.ProjectCommands);

        var elsewhere = store.Load();
        SetRun(elsewhere.ProjectCommands, Api, "npm run dev");
        store.Save(elsewhere);

        // The page saves as it goes, and its rows still show "npm start" (they aren't redrawn from the file).
        rows[1].Command = "pytest -q";
        SavePage(store, page, edit, p => p.ProjectCommands = Rows(rows));
        rows.Add(Command("Lint", "ruff check ."));
        SavePage(store, page, edit, p => p.ProjectCommands = Rows(rows));
        SavePage(store, page, edit, p => { p.ProjectCommands = Rows(rows); p.PollSeconds = 90; });

        var saved = store.Load();
        Assert.Equal(new[] { "npm run dev", "pytest -q", "ruff check ." }, saved.ProjectCommands.Select(c => c.Command));
        Assert.Equal(90, saved.PollSeconds);
    }

    [Fact]
    public void The_page_wins_when_it_edits_that_same_run_command()
    {
        var store = new SettingsStore(Path.Combine(TempDir(), "settings.json"));
        store.Save(new CrewSettings { ProjectCommands = [RunCommand("npm start"), Command("Tests", "pytest")] });
        var page = store.Load();
        var edit = new SettingsEdit(page);
        var rows = Rows(page.ProjectCommands);

        var elsewhere = store.Load();
        SetRun(elsewhere.ProjectCommands, Api, "npm run dev");
        store.Save(elsewhere);

        rows[0].Command = "npm run serve";
        SavePage(store, page, edit, p => p.ProjectCommands = Rows(rows));

        var saved = store.Load().ProjectCommands;
        Assert.Equal(new[] { "npm run serve", "pytest" }, saved.Select(c => c.Command)); // that entry, not a second one
        Assert.Equal("npm run serve", OwnRun(saved, Api)?.Command);
    }

    [Fact]
    public void Commands_added_or_removed_on_the_page_or_elsewhere_stay_so()
    {
        var store = new SettingsStore(Path.Combine(TempDir(), "settings.json"));
        store.Save(new CrewSettings { ProjectCommands = [Command("A", "a"), Command("B", "b"), Command("C", "c")] });
        var page = store.Load();
        var edit = new SettingsEdit(page);
        var rows = Rows(page.ProjectCommands);

        // Elsewhere, meanwhile: C removed, D added (a new project's ▶).
        var elsewhere = store.Load();
        elsewhere.ProjectCommands.RemoveAll(c => c.Title == "C");
        Assert.True(SetRun(elsewhere.ProjectCommands, @"C:\web", "d"));
        store.Save(elsewhere);

        // The page: B removed, N added after C (which it still shows, untouched).
        rows.RemoveAll(c => c.Title == "B");
        rows.Add(Command("N", "n"));
        SavePage(store, page, edit, p => p.ProjectCommands = Rows(rows));

        var saved = store.Load().ProjectCommands;
        Assert.Equal(new[] { "a", "n", "d" }, saved.Select(c => c.Command));
        Assert.Equal(saved.Count, saved.Select(c => c.Id).Distinct().Count());
    }

    [Fact]
    public void New_commands_get_an_id_and_a_copy_keeps_it()
    {
        var any = new ProjectCommand { Project = ProjectCommand.CurrentProject, Title = "Any", Command = "make", Run = true };
        var commands = new List<ProjectCommand> { any };
        Assert.True(SetRun(commands, Api, "npm start"));

        var own = OwnRun(commands, Api)!;
        Assert.False(string.IsNullOrWhiteSpace(own.Id));
        Assert.False(string.IsNullOrWhiteSpace(any.Id));
        Assert.NotEqual(any.Id, own.Id);
        Assert.True(Guid.TryParse(own.Id, out _));
        Assert.Equal(any.Id, any.In(Api).Id);
    }

    [Fact]
    public void Commands_in_an_older_file_without_ids_get_the_same_ids_at_every_load()
    {
        var store = new SettingsStore(Path.Combine(TempDir(), "settings.json"));
        File.WriteAllText(store.Path, """
            {
              "pollSeconds": 90,
              "projectCommands": [
                { "program": "terminal", "project": "C:\\api", "title": "Run", "command": "npm start", "merge": false, "run": true },
                { "program": "claude", "project": "*", "title": "Review", "command": "/review", "merge": true, "run": false },
                { "program": "claude", "project": "*", "title": "Review", "command": "/review", "merge": true, "run": false }
              ]
            }
            """);

        var first = store.Load();
        var ids = first.ProjectCommands.Select(c => c.Id).ToList();
        Assert.Equal(90, first.PollSeconds);
        Assert.Equal(3, ids.Count);
        Assert.All(ids, id => Assert.True(Guid.TryParse(id, out _)));
        Assert.Equal(3, ids.Distinct().Count()); // even the two alike
        Assert.Equal(ids, store.Load().ProjectCommands.Select(c => c.Id)); // the page and the Git tab read the same ids

        // Saved once, they're in the file.
        store.Save(first);
        Assert.Contains($"\"id\": \"{ids[0]}\"", File.ReadAllText(store.Path));
        Assert.Equal(ids, store.Load().ProjectCommands.Select(c => c.Id));
    }

    [Fact]
    public void An_older_file_without_ids_still_keeps_a_run_set_elsewhere()
    {
        var store = new SettingsStore(Path.Combine(TempDir(), "settings.json"));
        File.WriteAllText(store.Path, """
            { "projectCommands": [
                { "program": "terminal", "project": "C:\\api", "title": "Run", "command": "npm start", "run": true },
                { "program": "terminal", "project": "C:\\api", "title": "Tests", "command": "pytest" } ] }
            """);
        var page = store.Load();
        var edit = new SettingsEdit(page);
        var rows = Rows(page.ProjectCommands);

        var elsewhere = store.Load();
        SetRun(elsewhere.ProjectCommands, Api, "npm run dev");
        store.Save(elsewhere);

        rows[1].Command = "pytest -q";
        SavePage(store, page, edit, p => p.ProjectCommands = Rows(rows));

        Assert.Equal(new[] { "npm run dev", "pytest -q" }, store.Load().ProjectCommands.Select(c => c.Command));
    }

    [Fact]
    public void EffectivePollSeconds_ClampsTo30() =>
        Assert.Equal(30, new CrewSettings { PollSeconds = 5 }.EffectivePollSeconds);
}
