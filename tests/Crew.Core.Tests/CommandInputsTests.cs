using Crew.Core.Settings;
using Xunit;

namespace Crew.Core.Tests;

public class CommandInputsTests
{
    [Fact]
    public void Branch_IsAPicker_OtherTextIsTyped_RepeatsAskedOnce()
    {
        var inputs = CommandInputs.Parse("/push {branch} then tag {version} on {branch}");
        Assert.Equal(2, inputs.Count);
        Assert.Equal(CommandInputs.Kind.Branch, inputs[0].Kind);
        Assert.Equal("Branch", inputs[0].Label);
        Assert.Equal(CommandInputs.Kind.Text, inputs[1].Kind);
        Assert.Equal("version", inputs[1].Label);
    }

    [Fact]
    public void BranchWithLabel()
    {
        var input = Assert.Single(CommandInputs.Parse("/merge {Branch: Target branch}"));
        Assert.Equal(CommandInputs.Kind.Branch, input.Kind);
        Assert.Equal("Target branch", input.Label);
    }

    [Fact]
    public void Fill_ReplacesEveryOccurrence()
    {
        var text = CommandInputs.Fill("/push {branch} and {branch}", new Dictionary<string, string> { ["{branch}"] = "uat" });
        Assert.Equal("/push uat and uat", text);
    }

    [Fact]
    public void NoPlaceholders()
    {
        Assert.Empty(CommandInputs.Parse("pytest -q"));
        Assert.Empty(CommandInputs.Parse("echo {}"));
    }
}
