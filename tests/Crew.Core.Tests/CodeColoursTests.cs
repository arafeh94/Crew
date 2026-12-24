using Crew.Core.Teams;

namespace Crew.Core.Tests;

public class CodeColoursTests
{
    private static string Show(string code, string? language)
    {
        var pieces = CodeColours.Split(code, language);
        Assert.Equal(code, string.Concat(pieces.Select(p => p.Text))); // nothing lost, nothing added
        return string.Join(" ", pieces.Where(p => p.Kind != CodeKind.Plain).Select(p => $"{p.Kind}<{p.Text}>"));
    }

    [Fact]
    public void Json_has_its_keys_and_values_apart() => Assert.Equal(
        "Key<\"form\"> String<\"Self: \\\"x\\\"\"> Key<\"n\"> Number<12.5> Key<\"ok\"> Keyword<true>",
        Show("{\n  \"form\": \"Self: \\\"x\\\"\",\n  \"n\": 12.5, \"ok\": true\n}", "json"));

    [Theory]
    [InlineData("return 1 # why\nx = \"# no\"", "python", "Keyword<return> Number<1> Comment<# why> String<\"# no\">")]
    [InlineData("var a = b; // it's\n#if X", "csharp", "Keyword<var> Comment<// it's> Keyword<if>")]
    [InlineData("select a -- note\nfrom t where n = 'x'", "sql", "Keyword<select> Comment<-- note> Keyword<from> Keyword<where> String<'x'>")]
    [InlineData("run-name: go\nn: 3", "yaml", "Key<run-name> Key<n> Number<3>")]
    [InlineData("curl https://x.org/a # c", "bash", "Comment<# c>")]
    [InlineData("return it", null, "")]
    [InlineData("return 1", "text", "")]
    public void Each_language_by_its_own_marks(string code, string? language, string expected) => Assert.Equal(expected, Show(code, language));

    [Fact]
    public void Very_long_code_stays_plain() => Assert.Single(CodeColours.Split(new string('1', CodeColours.Most + 1), "json"));
}
