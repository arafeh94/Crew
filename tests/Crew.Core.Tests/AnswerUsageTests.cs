using Crew.Core.Ai;
using Crew.Core.Git;
using Xunit;

namespace Crew.Core.Tests;

public class AnswerUsageTests
{
    private static AskResult Result(string? provider, string? model, long ms = 0, long tin = 0, long tout = 0) =>
        new("hi", null, provider, model, null, ms, tin, tout);

    [Fact]
    public void An_answer_says_its_time_and_tokens()
    {
        Assert.Equal("14 s \u00B7 3.2k in \u00B7 640 out", GitAssist.Usage(Result("claude", "opus", 13_600, 3_240, 640)));
        Assert.Equal("2 min 5 s \u00B7 120k in", GitAssist.Usage(Result("claude", "opus", 125_000, 120_400)));
        Assert.Equal("1 s", GitAssist.Usage(Result("claude", "opus", 80)));
        Assert.Null(GitAssist.Usage(Result("claude", "opus")));
    }

    [Fact]
    public void A_line_says_when_another_model_answered()
    {
        var asked = new ModelRef("claude", "claude-opus-5-6");
        Assert.Null(GitAssist.Fallback(asked, Result("claude", "claude-opus-5-6")));
        Assert.Null(GitAssist.Fallback(asked, Result("claude", "opus-5-6"))); // Relay's short name for the same one
        Assert.Null(GitAssist.Fallback(asked, Result(null, null)));
        Assert.Equal("claude-opus-5-6 didn't answer, so claude \u00B7 claude-sonnet-5-6 did.", GitAssist.Fallback(asked, Result("claude", "claude-sonnet-5-6")));
        Assert.Equal("claude-opus-5-6 didn't answer, so opencode \u00B7 glm did.", GitAssist.Fallback(asked, Result("opencode", "glm")));
    }
}
