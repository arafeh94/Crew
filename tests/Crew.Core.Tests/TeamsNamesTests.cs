using Crew.Core.Settings;
using Crew.Core.Teams;

namespace Crew.Core.Tests;

public class TeamsNamesTests
{
    private static TeamsPerson P(string id, string name, string email, string? given = null, string? surname = null) =>
        new(id, name, [email], given, surname);

    [Fact]
    public void Label_IsFirstName_ThenThreeLettersOfTheLastName()
    {
        Assert.Equal("Layla Ham.", TeamsNames.Label(P("1", "Layla Hammoud", "l@x.com", "Layla", "Hammoud")));
        Assert.Equal("Mohamad Ali", TeamsNames.Label(P("1", "x", "m@x.com", "Mohamad", "Ali"))); // three letters: whole
        Assert.Equal("Tarek Al.", TeamsNames.Label(P("1", "Tarek Al Saleh", "t@x.com", "Tarek", "Al Saleh")));
        // A cut that spells a rude word takes a fourth letter, or the whole name when it has only four.
        Assert.Equal("Mostafa Assa.", TeamsNames.Label(P("1", "Mostafa Assad", "m@x.com", "Mostafa", "Assad")));
        Assert.Equal("Mostafa Assa.", TeamsNames.Label(P("1", "Mostafa Assad", "m@x.com")));
        Assert.Equal("Rami Assi", TeamsNames.Label(P("1", "Rami Assi", "r@x.com", "Rami", "Assi")));
        Assert.Equal("Nour Zebi.", TeamsNames.Label(P("1", "Nour Zebian", "n@x.com", "Nour", "Zebian")));
    }

    [Fact]
    public void Label_WithoutDirectoryNames_UsesTheDisplayName()
    {
        Assert.Equal("Layla Ham.", TeamsNames.Label(P("1", "Layla Hammoud", "l@x.com")));
        Assert.Equal("Layla Ham.", TeamsNames.Label(P("1", "Hammoud, Layla", "l@x.com")));
        Assert.Equal("Tarek Sal.", TeamsNames.Label(P("1", "Tarek Al Saleh", "t@x.com")));
        Assert.Equal("Marwa", TeamsNames.Label(P("1", "Marwa", "m@x.com")));
    }

    [Fact]
    public void Map_ByJiraEmail_First()
    {
        var team = new[] { new TeamMember("a1", "Someone Else") };
        var people = new[] { P("u1", "Aya Shahal", "Aya.Shahal@corp.com", "Aya", "Shahal") };
        var map = TeamsNames.Map(team, new Dictionary<string, string> { ["a1"] = "aya.shahal@corp.com" }, people);
        Assert.Equal("Aya Sha.", map["a1"]);
    }

    [Fact]
    public void Map_WithoutEmails_MatchesTheEmailsNamePart_OrTheName()
    {
        var team = new[] { new TeamMember("a1", "aya.shahal"), new TeamMember("a2", "Tarek Al Saleh"), new TeamMember("a3", "Marwa") };
        var people = new[]
        {
            P("u1", "Aya S.", "aya.shahal@corp.com", "Aya", "Shahal"),
            P("u2", "Tarek Al Saleh", "t.saleh@corp.com", "Tarek", "Al Saleh"),
            P("u3", "Marwa Khaled", "m.khaled@corp.com", "Marwa", "Khaled"),
        };
        var map = TeamsNames.Map(team, new Dictionary<string, string>(), people);
        Assert.Equal("Aya Sha.", map["a1"]);
        Assert.Equal("Tarek Al.", map["a2"]);
        Assert.Equal("Marwa Kha.", map["a3"]);
    }

    [Fact]
    public void Map_LeavesOutAnyoneNotFoundOrAmbiguous()
    {
        // Same first name, different last name: not a match (it would show someone else's name).
        var team = new[] { new TeamMember("a1", "Mohammad Ahmad"), new TeamMember("a2", "Sara") };
        var people = new[]
        {
            P("u1", "Mohammad Ali", "m.ali@corp.com", "Mohammad", "Ali"),
            P("u2", "Sara One", "s1@corp.com"),
            P("u3", "Sara Two", "s2@corp.com"),
        };
        Assert.Empty(TeamsNames.Map(team, new Dictionary<string, string>(), people));
    }

    [Fact]
    public void Find_TakesTheJiraEmailFirst_ThenTheName_ElseNobody()
    {
        var people = new List<TeamsPerson>
        {
            P("u1", "Layla Hammoud", "layla.h@corp.com", "Layla", "Hammoud"),
            P("u2", "Tarek Saleh", "tsaleh@corp.com", "Tarek", "Saleh"),
        };
        Assert.Equal("u2", TeamsNames.Find("Someone Else", " TSaleh@corp.com ", people)?.UserId); // the email wins over the name
        Assert.Equal("u1", TeamsNames.Find("Layla Hammoud", null, people)?.UserId);
        Assert.Null(TeamsNames.Find("Nobody Here", "nobody@corp.com", people));
    }

    [Fact]
    public void People_keeps_the_person_each_label_came_from()
    {
        // "Souheir Jam." is her label; finding her again by that label failed ("Jam." isn't "Jammal"), so a chat with her
        // starts from the person the label was made from.
        var people = new[] { P("u1", "Souheir Al Jammal", "s.jammal@corp.com", "Souheir", "Al Jammal"), P("u2", "Layla Hammoud", "l.h@corp.com") };
        var team = new[] { new TeamMember("a1", "Souheir Al Jammal"), new TeamMember("a2", "Nobody Here") };

        var matched = TeamsNames.People(team, new Dictionary<string, string>(), people);

        Assert.Equal("u1", Assert.Single(matched).Value.UserId);
        Assert.Equal(TeamsNames.Map(team, new Dictionary<string, string>(), people)["a1"], TeamsNames.Label(matched["a1"]));
    }
}
