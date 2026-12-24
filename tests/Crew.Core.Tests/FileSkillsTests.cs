using Crew.Core.Git;
using Crew.Core.Handlers;

namespace Crew.Core.Tests;

/// <summary>File skills: a handler's skill.md, which one a file gets, and the prompts that carry them.</summary>
public class FileSkillsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-skills-" + Guid.NewGuid().ToString("N")[..8]);

    public FileSkillsTests()
    {
        Handler("figcraft", "viewer", """{"name":"FigCraft","type":"viewer","extensions":[".figcraft"],"mode":"binary"}""", "# FigCraft\nA ZIP with document.json.");
        Handler("sql", "viewer", """{"name":"SQL","type":"viewer","extensions":[".sql"],"mode":"text"}""", "# SQL\nRun it from Crew.");
        Handler("sqllang", "language", """{"name":"SQL colours","type":"language","extensions":[".sql",".psql"]}""", "# SQL colours");
        Handler("env", "viewer", """{"name":"Env","type":"viewer","prefixes":[".env"],"filenames":[".envrc"],"mode":"text"}""", "# Env");
        Handler("markdown", "viewer", """{"name":"Markdown","type":"viewer","extensions":[".md"],"mode":"text"}""", skill: null);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private void Handler(string slug, string kind, string meta, string? skill)
    {
        var dir = Path.Combine(_root, slug);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "meta.json"), meta);
        File.WriteAllText(Path.Combine(dir, kind == "viewer" ? "index.html" : "language.json"), kind == "viewer" ? "<html></html>" : "{}");
        if (skill is not null) File.WriteAllText(Path.Combine(dir, FileSkills.FileName), skill);
    }

    private IReadOnlyList<FileHandler> All => HandlerGallery.List(_root);

    [Fact]
    public void A_handler_with_a_skill_md_has_a_skill_and_the_list_names_what_each_takes()
    {
        Assert.Equal(Path.Combine(_root, "figcraft", "skill.md"), All.Single(h => h.Slug == "figcraft").Skill);
        Assert.Null(All.Single(h => h.Slug == "markdown").Skill);
        var list = FileSkills.List(All);
        Assert.Equal(["Env", "FigCraft", "SQL", "SQL colours"], list.Select(s => s.Name));
        Assert.Equal([".envrc", ".env…"], list.Single(s => s.Slug == "env").Takes);
        Assert.Equal([".figcraft"], list.Single(s => s.Slug == "figcraft").Takes);
    }

    [Fact]
    public void A_file_gets_its_viewers_skill_then_its_languages_and_none_without_one()
    {
        Assert.Equal("figcraft", FileSkills.For(All, @"C:\repo\designs\des.figcraft")?.Slug);
        Assert.Equal("sql", FileSkills.For(All, "db/dev.sql")?.Slug); // the viewer before the language
        Assert.Equal("sqllang", FileSkills.For(All, "q.psql")?.Slug);
        Assert.Equal("env", FileSkills.For(All, ".env.local")?.Slug);
        Assert.Null(FileSkills.For(All, "README.md")); // its viewer has no skill
        Assert.Null(FileSkills.For(All, "main.py"));
    }

    [Fact]
    public void An_agent_asks_by_file_extension_or_name()
    {
        Assert.Equal("figcraft", FileSkills.Find(All, "des.figcraft")?.Slug);
        Assert.Equal("figcraft", FileSkills.Find(All, ".figcraft")?.Slug);
        Assert.Equal("figcraft", FileSkills.Find(All, "figcraft")?.Slug);
        Assert.Equal("figcraft", FileSkills.Find(All, "FigCraft")?.Slug);
        Assert.Equal("sqllang", FileSkills.Find(All, "sql colours")?.Slug);
        Assert.Equal("sql", FileSkills.Find(All, "sql")?.Slug);
        Assert.Null(FileSkills.Find(All, "design.fig"));
        Assert.Null(FileSkills.Find(All, "  "));
    }

    [Fact]
    public void A_long_skill_is_cut_and_a_missing_one_reads_as_null()
    {
        var path = Path.Combine(_root, "figcraft", "skill.md");
        File.WriteAllText(path, new string('x', FileSkills.MaxText + 500));
        var skill = FileSkills.For(All, "a.figcraft")!;
        Assert.EndsWith("…(cut)", FileSkills.Text(skill));
        Assert.True(FileSkills.Text(skill)!.Length < FileSkills.MaxText + 20);
        File.Delete(path);
        Assert.Null(FileSkills.Text(skill));
    }

    [Fact]
    public void The_skill_md_is_installed_with_its_handler()
    {
        var store = new HandlerStore(Path.Combine(_root, "_installed"));
        store.Install(All.Single(h => h.Slug == "figcraft"));
        var installed = store.Installed().Single();
        Assert.StartsWith(store.Root, installed.Skill);
        Assert.Contains("document.json", FileSkills.Text(FileSkills.For(store.Installed(), "x.figcraft")!));
    }

    [Fact]
    public void Ask_Claude_lists_every_skill_and_gives_the_open_files_in_full()
    {
        var skills = FileSkills.List(All);
        var open = FileSkills.For(All, "designs/des.figcraft")!;
        var state = new GitState("Notes", "master", false, [], [], OpenFile: "designs/des.figcraft",
            Skills: skills, OpenSkill: open, OpenSkillText: FileSkills.Text(open));
        var prompt = GitAssist.Prompt(state, [], "make a dropdown design", DateTimeOffset.Now, reads: true);
        Assert.Contains("File skills", prompt);
        Assert.Contains($"- FigCraft (.figcraft): {open.Path}", prompt);
        Assert.Contains($"- SQL (.sql): {Path.Combine(_root, "sql", "skill.md")}", prompt);
        Assert.Contains("The skill for designs/des.figcraft (FigCraft)", prompt);
        Assert.Contains("A ZIP with document.json.", prompt);
        Assert.True(prompt.IndexOf("File skills", StringComparison.Ordinal) < prompt.IndexOf("Question:", StringComparison.Ordinal));

        // No open file with a skill: only the list. No skills at all: nothing.
        var listOnly = GitAssist.Prompt(state with { OpenFile = null, OpenSkill = null, OpenSkillText = null }, [], "q", DateTimeOffset.Now);
        Assert.Contains("File skills", listOnly);
        Assert.DoesNotContain("A ZIP with document.json.", listOnly);
        Assert.DoesNotContain("File skills", GitAssist.Prompt(new GitState("Notes", "master", false, [], []), [], "q", DateTimeOffset.Now));
    }

    [Theory]
    [InlineData("use figcraft crew", "figcraft")]
    [InlineData("make a login design", "figcraft")]
    [InlineData("a mockup of the login page", "figcraft")]
    [InlineData("change login.figcraft", "figcraft")]
    [InlineData("why is dev.sql slow, and design a page for it", "sql,sqllang")] // two at most, the files named first
    [InlineData("fix the 12 console errors", "")]
    [InlineData("the designer's branch", "")]
    [InlineData("open it in the browser and reword it", "")]
    public void A_request_brings_the_skills_it_is_about(string request, string slugs) =>
        Assert.Equal(slugs, string.Join(",", FileSkills.Asked(FileSkills.List(All), request).Select(s => s.Slug)));

    [Theory]
    [InlineData("make a diagram of the login flow", "drawio,mermaid")]
    [InlineData("make a mermaid diagram", "mermaid,drawio")] // the one named first
    [InlineData("make a presentation about the release", "deckcraft")]
    [InlineData("move this out of the presentation layer", "")]
    [InlineData("put this in an Excel file", "spreadsheet")]
    [InlineData("draw a logo", "vectorcraft")]
    [InlineData("write it as a word document", "word")]
    [InlineData("rename this word and fix the icon", "")]
    public void Everyday_words_bring_the_gallerys_skills(string request, string slugs)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Crew.sln")) && !Directory.Exists(Path.Combine(dir.FullName, "src", "Crew.App", "HandlerGallery"))) dir = dir.Parent;
        var gallery = FileSkills.List(HandlerGallery.List(Path.Combine(dir!.FullName, "src", "Crew.App", "HandlerGallery")));
        Assert.Equal(slugs, string.Join(",", FileSkills.Asked(gallery, request).Select(s => s.Slug)));
    }

    [Fact]
    public void Claudes_look_at_a_design_names_the_pictures_and_what_didnt_open()
    {
        var look = GitAssist.LookAtDesign("make a login design", ["designs/login.figcraft (Page 1)"], ["designs/b.figcraft: not a ZIP"]);
        Assert.Contains("in order: designs/login.figcraft (Page 1).", look);
        Assert.Contains("Crew can't open designs/b.figcraft: not a ZIP.", look);
        Assert.EndsWith("They asked: make a login design", look);
    }

    [Fact]
    public void A_request_for_a_design_carries_the_skill_itself_since_its_file_may_be_out_of_the_agents_reach()
    {
        var state = new GitState("Notes", "master", false, [], [], Skills: FileSkills.List(All));
        Assert.Contains("A ZIP with document.json.", GitAssist.Prompt(state, [], "make a login design", DateTimeOffset.Now, reads: true));
        // "Go on" after it is still about the design.
        Assert.Contains("A ZIP with document.json.", GitAssist.Prompt(state, [(true, "make a login design"), (false, "Which page?")], "the first", DateTimeOffset.Now, reads: true));
        // The open file's skill isn't given twice.
        var open = FileSkills.For(All, "des.figcraft")!;
        var prompt = GitAssist.Prompt(state with { OpenFile = "des.figcraft", OpenSkill = open, OpenSkillText = FileSkills.Text(open) }, [], "change this design", DateTimeOffset.Now, reads: true);
        Assert.Equal(2, prompt.Split("A ZIP with document.json.").Length);
        Assert.Contains("A ZIP with document.json.", GitAgent.TaskPrompt("Notes", new GitPlan("claude/x", "master", ["Draw it"], "X"), "make a login design", FileSkills.List(All)));
    }

    [Fact]
    public void The_coding_agents_task_lists_the_skills_too()
    {
        var plan = new GitPlan("claude/dropdown", "master", ["Make des.figcraft"], "Dropdown");
        var task = GitAgent.TaskPrompt("Notes", plan, "make a dropdown design", FileSkills.List(All));
        Assert.Contains($"- FigCraft (.figcraft): {Path.Combine(_root, "figcraft", "skill.md")}", task);
        Assert.DoesNotContain("File skills", GitAgent.TaskPrompt("Notes", plan, "x"));
    }
}
