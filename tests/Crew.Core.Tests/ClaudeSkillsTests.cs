using Crew.Core.Ai;

namespace Crew.Core.Tests;

public class ClaudeSkillsTests
{
    [Fact]
    public void Reads_a_skill_from_its_front_matter()
    {
        var s = ClaudeSkills.Parse("---\nname: ship-pr\ndescription: \"How a collaborator ships a change\"\n---\n# body", "folder");
        Assert.Equal(new SlashCommand("ship-pr", "How a collaborator ships a change", false), s);
        Assert.Equal("plain", ClaudeSkills.Parse("no front matter", "plain")!.Name);
    }

    [Fact]
    public void Reads_skill_folders_and_skips_ones_without_skill_md()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "crew-ui"));
            File.WriteAllText(Path.Combine(root, "crew-ui", "SKILL.md"), "---\nname: crew-ui\ndescription: Rules for Crew's UI\n---\n");
            Directory.CreateDirectory(Path.Combine(root, "synced"));
            Assert.Equal([new SlashCommand("crew-ui", "Rules for Crew's UI", false)], ClaudeSkills.Read([root, Path.Combine(root, "missing")]));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void The_provider_profile_or_the_default_one() =>
        Assert.Equal(
            [Path.Combine("C:", "Users", "a", ".claude-ultra").Replace('/', Path.DirectorySeparatorChar), Path.Combine("H", ".claude")],
            [ClaudeSkills.ConfigDir("[env]\nCLAUDE_CONFIG_DIR = \"C:/Users/a/.claude-ultra\"\n", "H"), ClaudeSkills.ConfigDir("[env]\n", "H")]);

    [Fact]
    public void Crew_commands_first_and_a_name_once()
    {
        var all = ClaudeSkills.All([new("simplify", "repo's own", false), new("crew-ui", "", false)]);
        Assert.Equal(["new", "clear", "threads", "model", "btw", "simplify", "crew-ui", "code-review", "security-review"], all.Select(c => c.Name));
        Assert.Equal("repo's own", all.First(c => c.Name == "simplify").Description);
        Assert.Equal(["clear", "crew-ui", "code-review"], ClaudeSkills.Matching(all, "c").Select(c => c.Name));
    }

    [Fact]
    public void Typed_commands_and_the_skill_request()
    {
        var all = ClaudeSkills.All([]);
        Assert.Equal(("clear", ""), ClaudeSkills.Typed(" /clear ", all) is { } c ? (c.Command.Name, c.Args) : default);
        var r = ClaudeSkills.Typed("/code-review focus on the router", all)!.Value;
        var request = ClaudeSkills.Request(r.Command, r.Args);
        Assert.StartsWith("Use the code-review skill (the Skill tool) on the branch on screen. focus on the router", request);
        Assert.Contains(Crew.Core.Git.ReviewMethod.Steps, request); // for a provider or a mode without the skill
        Assert.Equal("Use the simplify skill (the Skill tool) on the branch on screen.", ClaudeSkills.Request(all.First(c => c.Name == "simplify"), ""));
        Assert.Null(ClaudeSkills.Typed("/unknown thing", all));
        Assert.Null(ClaudeSkills.Typed("what does /clear do", all));
    }
}
