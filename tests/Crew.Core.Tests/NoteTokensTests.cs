using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Xunit;

namespace Crew.Core.Tests;

public class NoteTokensTests
{
    private static readonly DateOnly Sat = new(2026, 12, 5);

    private static readonly TeamMember[] Team =
    [
        new("s1", "Souheir Jammal"),
        new("s2", "said.asfour"),
        new("m1", "Mohammad Ahmad"),
        new("l1", "Layla Hammoud"),
    ];

    private static readonly JiraIssue[] Parents =
    [
        new("INSTRUCT-469", "Onboarding Flow", "To Do", null, null, DateTimeOffset.UnixEpoch, null, 0, 0, Type: "Epic"),
        new("INSTRUCT-1083", "Assignment flow", "To Do", null, null, DateTimeOffset.UnixEpoch, null, 0, 0, Type: "Story"),
    ];

    private static readonly NoteContext Ctx = new(Team, new TeamMember("me1", "Mohamad Arfah"), ["Task", "Bug", "Story", "Epic"], Parents, Sat);

    [Fact]
    public void At_so_suggests_Souheir_and_Said_under_people()
    {
        var people = NoteTokens.Suggest("so", Ctx).Where(s => s.Token.Kind == TokenKind.Person).Select(s => s.Token.Label).ToList();
        Assert.Equal(["Souheir Jammal"], people);
        var asPeople = NoteTokens.Suggest("as", Ctx).Where(s => s.Token.Kind == TokenKind.Person).Select(s => s.Token.Label).ToList();
        Assert.Equal(["said.asfour"], asPeople);
        var s = NoteTokens.Suggest("s", Ctx).Where(s => s.Token.Kind == TokenKind.Person).Select(s => s.Token.Label).ToList();
        Assert.Equal(["said.asfour", "Souheir Jammal"], s);
    }

    [Fact]
    public void Parse_takes_the_tokens_out_and_keeps_people_and_unknown_ones()
    {
        // An @person tags them: it stays in the text and isn't a token (it doesn't assign).
        var (free, tokens) = NoteTokens.Parse("@task classroom data for reports @souheir @5 @fri @nobody", Ctx);
        Assert.Equal("classroom data for reports @souheir @nobody", free);
        Assert.Equal([TokenKind.Type, TokenKind.Points, TokenKind.Due], tokens.Select(t => t.Kind).ToArray());
        Assert.Equal("Task", tokens[0].Value);
        Assert.Equal(5, tokens[1].Points);
        Assert.Equal(new DateOnly(2026, 12, 11), tokens[2].Due);
    }

    [Fact]
    public void Tagged_lists_the_people_once_each_in_order()
    {
        var tagged = NoteTokens.Tagged("ask @layla, then @souheir and @me; @layla again @nobody", Ctx);
        Assert.Equal(["l1", "s1", "me1"], tagged.Select(m => m.AccountId).ToArray());
        Assert.Equal("layla", NoteTokens.HandleOf(tagged[0], Ctx));
        Assert.Equal("me", NoteTokens.HandleOf(tagged[2], Ctx));
    }

    [Fact]
    public void Untagged_reads_each_tag_as_a_first_name()
    {
        Assert.Equal("ask Layla, then Said about @nobody", NoteTokens.Untagged("ask @layla, then @said about @nobody", Ctx));
    }

    [Fact]
    public void Points_round_down_to_a_tier()
    {
        Assert.Equal(3, NoteTokens.Resolve("4pt", Ctx)!.Points);
        Assert.Equal(21, NoteTokens.Resolve("21pt", Ctx)!.Points);
        Assert.Equal(["1pt", "13pt"], NoteTokens.Suggest("1", Ctx).Where(s => s.Token.Kind == TokenKind.Points).Select(s => s.Insert).ToArray());
    }

    [Theory]
    [InlineData("today", "2026-12-05")]
    [InlineData("tomorrow", "2026-12-06")]
    [InlineData("mon", "2026-12-07")]
    [InlineData("sat", "2026-12-12")] // a weekday is the next one, never today
    [InlineData("dec7", "2026-12-07")]
    [InlineData("dec1", "2027-12-01")] // already past this year
    [InlineData("3days", "2026-12-08")]
    public void Dates(string word, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), NoteTokens.DueDate(word, Sat));

    [Fact]
    public void Parent_by_key_or_by_at_par()
    {
        var t = NoteTokens.Resolve("instruct-469", Ctx)!;
        Assert.Equal((TokenKind.Parent, "INSTRUCT-469", "INSTRUCT-469 Onboarding Flow"), (t.Kind, t.Value, t.Label));
        var par = NoteTokens.Suggest("par", Ctx).Where(s => s.Token.Kind == TokenKind.Parent).Select(s => s.Insert).ToArray();
        Assert.Equal(["INSTRUCT-469", "INSTRUCT-1083"], par); // the epic first
        Assert.Equal(["INSTRUCT-469"], NoteTokens.Suggest("onboa", Ctx).Where(s => s.Token.Kind == TokenKind.Parent).Select(s => s.Insert).ToArray());
    }

    [Fact]
    public void Ambiguous_names_stay_text()
    {
        Assert.Null(NoteTokens.Resolve("a", Ctx)); // Ahmad and Asfour
        Assert.Equal("l1", NoteTokens.Resolve("ha", Ctx)!.Value); // only Hammoud
    }

    [Fact]
    public void Reserved_handles_stay_text()
    {
        var ctx = Ctx with { Reserved = ["mon", "layla"] };
        Assert.Null(NoteTokens.Resolve("mon", ctx));
        Assert.Equal("meet @mon with @layla", NoteTokens.Parse("meet @mon with @layla", ctx).FreeText);
    }

    [Fact]
    public void At_finds_the_word_under_the_caret()
    {
        Assert.Equal(new ActiveToken(8, 11, "so"), NoteTokens.At("reports @so", 11));
        Assert.Null(NoteTokens.At("reports so", 10));
    }
}
