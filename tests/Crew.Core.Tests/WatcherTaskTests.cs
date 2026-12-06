using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Xunit;

namespace Crew.Core.Tests;

public class WatcherTaskTests
{
    private static readonly ClaudeProject[] Known = [new("schools_backend", "Django backend"), new("schools_web", "React web app")];
    private static readonly string[] Bases = ["app", "uat", "dev"];

    private static NoteContext Ctx(bool watcher) =>
        new([new TeamMember("c1", "Claude Shannon")], new TeamMember("me1", "Mohamad Arfah"), ["Task", "Bug"], [], new DateOnly(2026, 12, 6), null, watcher);

    [Fact]
    public void Claude_asked_while_off_is_noticed_unless_a_teammate_answers_to_it()
    {
        NoteContext Off(params TeamMember[] team) => new(team, new TeamMember("me1", "Mohamad Arfah"), ["Task"], [], new DateOnly(2026, 12, 6), null, false);
        Assert.True(WatcherTask.AskedWhileOff("@claude, make sure students table is gone", Off()));
        Assert.True(WatcherTask.AskedWhileOff("fix it @Claude", Off()));
        Assert.False(WatcherTask.AskedWhileOff("@claude fix it", Ctx(true)));             // on: it works
        Assert.False(WatcherTask.AskedWhileOff("@claude fix it", Ctx(false)));            // a teammate called Claude
        Assert.False(WatcherTask.AskedWhileOff("mail me@claude.ai, @claudette", Off()));  // not the word @claude
    }

    [Fact]
    public void Lines_are_read_from_the_text_box_whose_lines_end_in_cr()
    {
        // The New issue box gives its text with \r between lines.
        var box = "Stop all writes.\r\r:::crew checklist title=\"Done when\"\r- [ ] No writes\r:::\r\rprojects: schools_backend, schools_web\rbases: dev";
        var (picks, error) = WatcherTask.Read(box, Known, Bases);
        Assert.Null(error);
        Assert.Equal(["schools_backend", "schools_web"], picks!.Projects);
        Assert.Equal(["dev"], picks.Bases);
        var again = WatcherTask.WithLines(box, new ClaudePicks(["schools_web"], ["uat"]));
        Assert.EndsWith(":::\n\nprojects: schools_web\nbases: uat", again);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(again, "projects:"));
    }

    [Fact]
    public void Claude_is_a_token_only_when_on()
    {
        Assert.Equal(TokenKind.Watcher, NoteTokens.Resolve("claude", Ctx(true))?.Kind);
        // Off: @claude means what it always did (here, a teammate called Claude).
        Assert.Equal(TokenKind.Person, NoteTokens.Resolve("claude", Ctx(false))?.Kind);
        var (free, tokens) = NoteTokens.Parse("@claude fix the export", Ctx(true));
        Assert.Equal("fix the export", free);
        Assert.Contains(tokens, t => t.Kind == TokenKind.Watcher);
    }

    [Fact]
    public void Claude_is_suggested_only_when_on()
    {
        Assert.Contains(NoteTokens.Suggest("cl", Ctx(true)), s => s.Token.Kind == TokenKind.Watcher);
        Assert.DoesNotContain(NoteTokens.Suggest("cl", Ctx(false)), s => s.Token.Kind == TokenKind.Watcher);
    }

    [Fact]
    public void Title_gets_one_prefix()
    {
        Assert.Equal("@claude Fix export", WatcherTask.Title("Fix export"));
        Assert.Equal("@claude Fix export", WatcherTask.Title("@claude: Fix export"));
        Assert.True(WatcherTask.IsTitle("  @Claude Fix export"));
        Assert.False(WatcherTask.IsTitle("@claudette Fix"));
        Assert.False(WatcherTask.IsTitle("Fix @claude"));
    }

    [Fact]
    public void Check_spells_names_as_settings_and_keeps_their_order()
    {
        var (p, error) = WatcherTask.Check(["SCHOOLS_WEB", "schools_backend"], ["dev", "App"], Known, Bases);
        Assert.Null(error);
        Assert.Equal(["schools_backend", "schools_web"], p!.Projects);
        Assert.Equal(["app", "dev"], p.Bases);
    }

    [Fact]
    public void No_branch_means_the_least_released()
    {
        var (p, _) = WatcherTask.Check(["schools_web"], [], Known, Bases);
        Assert.Equal(["dev"], p!.Bases);
    }

    [Fact]
    public void Unknown_or_missing_names_are_errors()
    {
        Assert.Contains("schools_mobile", WatcherTask.Check(["schools_mobile"], ["dev"], Known, Bases).Error);
        Assert.Contains("main", WatcherTask.Check(["schools_web"], ["main"], Known, Bases).Error);
        Assert.NotNull(WatcherTask.Check([], ["dev"], Known, Bases).Error); // two projects: say which
        Assert.Equal(["schools_web"], WatcherTask.Check([], ["dev"], [Known[1]], Bases).Picks!.Projects); // one: it
        Assert.NotNull(WatcherTask.Check(["schools_web"], ["dev"], Known, []).Error);
    }

    [Fact]
    public void Lines_replace_old_ones_and_read_back()
    {
        var picks = new ClaudePicks(["schools_backend", "schools_web"], ["app", "dev"]);
        var text = WatcherTask.WithLines("Fix the export.\n\nprojects: old\nbases: uat", picks);
        Assert.Equal("Fix the export.\n\nprojects: schools_backend, schools_web\nbases: app, dev", text);
        var (read, error) = WatcherTask.Read(text, Known, Bases);
        Assert.Null(error);
        Assert.Equal(picks.Projects, read!.Projects);
        Assert.Equal(picks.Bases, read.Bases);
    }

    [Fact]
    public void Read_takes_markdown_and_rejects_missing_lines()
    {
        var (read, _) = WatcherTask.Read("Do it.\n- **projects:** `schools_web`\n- **bases:** uat", Known, Bases);
        Assert.Equal(["schools_web"], read!.Projects);
        Assert.Equal(["uat"], read.Bases);
        Assert.Contains("bases:", WatcherTask.Read("projects: schools_web", Known, Bases).Error);
        Assert.Contains("projects:", WatcherTask.Read("bases: dev", Known, Bases).Error);
    }

    [Fact]
    public void Prompt_lists_projects_and_branches_in_release_order()
    {
        var part = WatcherTask.PromptPart(Known, Bases);
        Assert.Contains("schools_backend: Django backend", part);
        Assert.Contains("app -> uat -> dev", part);
        Assert.Contains("(dev)", part);
        var prompt = QuickIssueService.Prompt(new QuickCommand("task", null, "fix export"), part);
        Assert.True(prompt.IndexOf(part, StringComparison.Ordinal) < prompt.IndexOf("NOTE:", StringComparison.Ordinal));
    }

    [Fact]
    public void Projects_are_named_by_folder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "crew-watcher-" + Guid.NewGuid().ToString("N"), "schools_backend");
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "manage.py"), "");
            var projects = WatcherTask.Projects([dir + "\\", "", dir]);
            var only = Assert.Single(projects);
            Assert.Equal("schools_backend", only.Name);
            Assert.Equal("Django backend", only.Kind);
        }
        finally { Directory.Delete(Path.GetDirectoryName(dir)!, true); }
    }
}
