using Crew.Core.Ai;
using Crew.Core.Changes;
using Crew.Core.Settings;

namespace Crew.Core.Tests;

public class InboxRuleWriterTests
{
    [Fact]
    public void Parses_the_answer_as_json_or_fenced_text()
    {
        var text = "```json\n{\"rules\":[{\"conditions\":[\"replied on\"]},{\"conditions\":[\" → In Review \", \"\", \"Sara\"]}]}\n```";
        Assert.True(InboxRuleWriter.TryParse(new AskResult(text, null, null, null, null, 1), out var rules));
        Assert.Equal([["replied on"], ["→ In Review", "Sara"]], rules!.Select(r => r.Conditions));
        Assert.False(InboxRuleWriter.TryParse(new AskResult("no json here", null, null, null, null, 1), out _));
        Assert.False(InboxRuleWriter.TryParse(new AskResult("{\"rules\":[{\"conditions\":[\" \"]}]}", null, null, null, null, 1), out _));
    }

    [Fact]
    public void Keep_drops_repeats_and_caps_conditions()
    {
        var many = Enumerable.Range(1, 8).Select(i => "w" + i).ToList();
        var kept = InboxRuleWriter.Keep([new("replied on"), new("Replied On"), new("a", InboxRule.Focus, many)]);
        Assert.Equal(2, kept.Count);
        Assert.Equal(InboxRuleWriter.MaxConditions, kept[1].Conditions.Count);
    }

    [Fact]
    public void Prompt_has_the_description_the_lead_and_real_notifications()
    {
        var p = InboxRuleWriter.Prompt("my tasks moving to review",
            [("Sara moved INSTRUCT-12: In Progress → In Review", "Report sync"), ("Sara moved INSTRUCT-12: In Progress → In Review", "again")],
            "Mohamad");
        Assert.Contains("my tasks moving to review", p);
        Assert.Contains("The lead is Mohamad", p);
        Assert.Contains("- Sara moved INSTRUCT-12: In Progress → In Review | Report sync", p);
        Assert.DoesNotContain("| again", p); // one example per title
    }

    [Fact]
    public void Parses_actions_and_drops_unknown_ones()
    {
        var text = "{\"rules\":[{\"conditions\":[\"bot\"],\"actions\":[\"ignore\",\"read\",\"explode\"]},{\"conditions\":[\"release\"],\"actions\":[\"tab:Releases\"]},{\"conditions\":[\"replied on\"]}]}";
        Assert.True(InboxRuleWriter.TryParse(new AskResult(text, null, null, null, null, 1), out var rules));
        Assert.Equal([[InboxRule.Ignore, InboxRule.Read], ["tab:Releases"], [InboxRule.Focus]], rules!.Select(r => r.Actions));
        Assert.Contains("\"ignore\"", InboxRuleWriter.Prompt("mute bots", [], null));
    }

    [Fact]
    public void The_ai_knows_every_kind_of_condition_and_they_come_back_as_stored()
    {
        var p = InboxRuleWriter.Prompt("replies, not bots", [], "Mohamad");
        Assert.Contains("{not} bot", p);
        Assert.Contains("\"" + InboxRule.AboutMe + "\"", p);
        Assert.Contains("\"" + InboxRule.NotAboutMe + "\"", p);
        Assert.Contains("Never put {not} before them", p);

        var text = "{\"rules\":[{\"conditions\":[\"replied on\",\"{Not}  bot\"]},{\"conditions\":[\"{About me}\",\"→ In Review\"]},{\"conditions\":[\"{not} {about me}\"],\"actions\":[\"ignore\"]},{\"conditions\":[\"{not}\"]}]}";
        Assert.True(InboxRuleWriter.TryParse(new AskResult(text, null, null, null, null, 1), out var rules));
        Assert.Equal([["replied on", "{not} bot"], [InboxRule.AboutMe, "→ In Review"], [InboxRule.NotAboutMe]], rules!.Select(r => r.Conditions));
    }
}
