using Crew.Core.Ai;
using Crew.Core.Settings;
using Xunit;

namespace Crew.Core.Tests;

public class AiJobModelsTests
{
    private static CrewSettings WithChain() => new()
    {
        AiChain = [new ModelRef("antigravity", "gemini-4-hydrogen-low"), new ModelRef("claude", "claude-sonnet-5-5")],
        AiFallbackToAuto = false,
    };

    [Fact]
    public void A_job_with_no_model_picked_uses_relays_default()
    {
        var s = WithChain();
        foreach (var job in Enum.GetValues<AiJob>())
            Assert.Equal(s.EffectiveChain(), s.ChainFor(job));
    }

    [Fact]
    public void A_picked_model_goes_first_and_relays_order_follows_without_repeating_it()
    {
        var s = WithChain();
        s.SetJobModel(AiJob.Review, new ModelRef("claude", "claude-sonnet-5-5"));
        Assert.Equal(["claude/claude-sonnet-5-5", "antigravity/gemini-4-hydrogen-low"], s.ChainFor(AiJob.Review).Select(m => m.Id));
        Assert.Equal(s.EffectiveChain(), s.ChainFor(AiJob.Git)); // the other jobs keep the default
    }

    [Fact]
    public void Each_job_keeps_its_own_model_and_vision_is_the_image_model()
    {
        var s = WithChain();
        s.SetJobModel(AiJob.Git, new ModelRef("claude", "claude-haiku-5-5"));
        s.SetJobModel(AiJob.Vision, new ModelRef("claude", "claude-opus-5-5"));
        s.SetJobModel(AiJob.Conflict, new ModelRef("opencode", "deepseek-v4.1-flash-free"));
        s.SetJobModel(AiJob.Report, new ModelRef("claude-work", "claude-opus-5-5"));
        Assert.Equal("claude/claude-haiku-5-5", s.GitModel?.Id);
        Assert.Equal("claude/claude-opus-5-5", s.ImageModel?.Id);
        Assert.Equal("opencode/deepseek-v4.1-flash-free", s.ChainFor(AiJob.Conflict)[0].Id);
        Assert.Equal("claude-work/claude-opus-5-5", s.ChainFor(AiJob.Report)[0].Id);
        Assert.Null(s.JobModel(AiJob.Review));
    }

    [Fact]
    public void Picking_relays_default_or_auto_clears_the_job()
    {
        var s = WithChain();
        s.SetJobModel(AiJob.Git, new ModelRef("claude", "claude-haiku-5-5"));
        s.SetJobModel(AiJob.Git, new ModelRef(null, null));
        Assert.Null(s.GitModel);
        s.ReviewModel = new ModelRef(null, null); // an Auto saved by hand reads as the default
        Assert.Equal(s.EffectiveChain(), s.ChainFor(AiJob.Review));
    }

    [Fact]
    public void The_relay_targets_follow_the_job()
    {
        var s = WithChain();
        s.SetJobModel(AiJob.Report, new ModelRef("claude", "claude-opus-5-5"));
        var first = RelayTargets.For("hi", null, s, AiJob.Report).First();
        Assert.False(first.Request.Tools); // a one-shot answer, unless the caller says it looks things up
        Assert.True(RelayTargets.For("hi", null, s, AiJob.Review, tools: true).First().Request.Tools);
        Assert.Equal(("claude", "claude-opus-5-5"), (first.Request.Provider, first.Request.Model));
        Assert.Equal("antigravity", RelayTargets.For("hi", null, s).First().Request.Provider);
    }
}
