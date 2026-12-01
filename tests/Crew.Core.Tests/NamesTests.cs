using Crew.Core.Board;

namespace Crew.Core.Tests;

public class NamesTests
{
    [Theory]
    [InlineData("Mohamad Arfah Dabberni", "Dabberni, Mohama")]
    [InlineData("Ahmad Hammoud", "Hammoud, Ahmad")]
    [InlineData("aya.shahal", "shahal, aya")]
    [InlineData("Marwa", "Marwa")]
    [InlineData("  Fouad   Abdeen ", "Abdeen, Fouad")]
    public void Short_IsLastThenFirstCutToSix(string name, string expected) => Assert.Equal(expected, Names.Short(name));
}
