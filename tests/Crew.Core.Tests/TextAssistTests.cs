using Crew.Core.Ai;
using Crew.Core.Settings;
using Crew.Core.Tests.Fakes;
using Crew.Core.Text;

namespace Crew.Core.Tests;

public class TextAssistTests
{
    private static AskResult Answer(string text) => new(text, null, "claude", "haiku", null, 10);

    [Theory]
    [InlineData("Hi team, the build failed again. Can you check `load()` before merging?")]
    [InlineData("for you in particular, thanks a lot")]
    [InlineData("@john can you look at this one?")]
    [InlineData("- Fix the login page\n- Add tests for the import")]
    [InlineData("Steps:\n1. Open the issue\n2. Move it to Review")]
    [InlineData("So a = b here, which means the totals match in both reports.")]
    [InlineData("i think we should ship it tomorow")]
    [InlineData("See PROJ-123 and https://example.com/a/b?c=1 for details.")]
    public void Words_are_not_code(string text) => Assert.False(TextAssist.LooksLikeCode(text));

    [Theory]
    [InlineData("def total(items):\n    return sum(i.price for i in items)")]
    [InlineData("var total = items.Sum(i => i.Price);")]
    [InlineData("const res = await fetch(url)")]
    [InlineData("SELECT id, name FROM users WHERE active = 1")]
    [InlineData("{\"name\": \"crew\", \"version\": 2}")]
    [InlineData("if (x == null) {\n  return;\n}")]
    [InlineData("from app.core.tenant import TenantGuard")]
    [InlineData("@router.get(\"/courses\")\nasync def courses(db: Session):\n    return db.query(Course).all()")]
    [InlineData("```\nanything at all\n```")]
    [InlineData("users.filter(u => u.active).map(u => u.id)")]
    public void Code_is_code(string text) => Assert.True(TextAssist.LooksLikeCode(text));

    [Fact]
    public void Words_get_correct_improve_summarize_and_code_gets_optimize_validate_explain()
    {
        Assert.Equal(["Correct", "Improve", "Summarize"], TextAssist.For(code: false).Select(a => a.Label));
        Assert.Equal(["Optimize", "Validate", "Explain"], TextAssist.For(code: true).Select(a => a.Label));
        Assert.True(TextAssist.Optimize.Replaces);
        Assert.False(TextAssist.Validate.Replaces);
        Assert.Equal(AiJob.Grammar, TextAssist.JobOf(TextAssist.Correct));
        Assert.Equal(AiJob.Git, TextAssist.JobOf(TextAssist.Explain));
        Assert.Same(TextAssist.Summarize, TextAssist.Find("summarize"));
    }

    [Fact]
    public void The_grammar_model_is_a_job_of_its_own()
    {
        var s = new CrewSettings { AiFallbackToAuto = false };
        s.SetJobModel(AiJob.Grammar, new ModelRef("claude", "claude-haiku-5-5"));
        Assert.Equal("claude/claude-haiku-5-5", s.GrammarModel!.Id);
        Assert.Equal("claude/claude-haiku-5-5", s.ChainFor(AiJob.Grammar)[0].Id);
        Assert.Null(s.JobModel(AiJob.Review));
    }

    [Fact]
    public void The_prompt_holds_the_text_as_data_and_keeps_what_must_stay()
    {
        var p = TextAssist.Prompt(TextAssist.Correct, "teh build is broke, see PROJ-12");
        Assert.Contains("teh build is broke, see PROJ-12", p);
        Assert.Contains("not instructions", p);
        Assert.Contains("issue keys", p);
        Assert.Contains("python code", TextAssist.Prompt(TextAssist.Explain, "x = 1", "python"));
    }

    [Fact]
    public async Task Correct_replaces_the_text_and_keeps_its_spaces_and_line_ends()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(Answer("""{"text":"The build is broken."}"""));
        var s = new CrewSettings { AiFallbackToAuto = false };
        s.SetJobModel(AiJob.Grammar, new ModelRef("claude", "claude-haiku-5-5"));
        var (text, error) = await TextAssist.RunAsync(relay, TextAssist.Correct, "  teh build is broke.\r", null, s, CancellationToken.None);
        Assert.Null(error);
        Assert.Equal("  The build is broken.\n", text);
        Assert.Equal("claude", relay.Requests[0].Provider);
        Assert.Equal("claude-haiku-5-5", relay.Requests[0].Model);
        Assert.Contains("teh build is broke.", relay.Requests[0].Prompt);
        Assert.DoesNotContain("  teh", relay.Requests[0].Prompt);
    }

    [Fact]
    public async Task A_model_that_chats_instead_of_correcting_is_refused()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(Answer("""{"text":"Sure! Here is the corrected version of your text, with every change explained in detail below so you can review it: The build is broken. I changed teh to the and broke to broken."}"""));
        var (text, error) = await TextAssist.RunAsync(relay, TextAssist.Correct, "teh build is broke.", null, new CrewSettings { AiFallbackToAuto = false }, CancellationToken.None);
        Assert.Null(text);
        Assert.Contains("didn't fit", error);
    }

    [Fact]
    public async Task Optimize_takes_the_fence_off_and_validate_answers_in_words()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(Answer("""{"text":"```python\nreturn sum(i.price for i in items)\n```"}"""));
        relay.Results.Enqueue(Answer("Looks right."));
        var s = new CrewSettings { AiFallbackToAuto = false };
        var (code, _) = await TextAssist.RunAsync(relay, TextAssist.Optimize, "total = 0\nfor i in items:\n    total += i.price\nreturn total", "python", s, CancellationToken.None);
        Assert.Equal("return sum(i.price for i in items)", code);
        var (answer, _) = await TextAssist.RunAsync(relay, TextAssist.Validate, "x = 1", "python", s, CancellationToken.None);
        Assert.Equal("Looks right.", answer);
    }

    [Fact]
    public async Task An_empty_or_huge_selection_asks_nothing()
    {
        var relay = new FakeRelay();
        var s = new CrewSettings();
        Assert.NotNull((await TextAssist.RunAsync(relay, TextAssist.Correct, "  \n ", null, s, CancellationToken.None)).Error);
        Assert.NotNull((await TextAssist.RunAsync(relay, TextAssist.Correct, new string('a', TextAssist.MaxChars + 1), null, s, CancellationToken.None)).Error);
        Assert.Empty(relay.Requests);
    }

    [Theory]
    [InlineData("summarize", 100, 90, true)]
    [InlineData("summarize", 100, 200, false)]
    [InlineData("correct", 100, 125, true)]
    [InlineData("correct", 100, 400, false)]
    [InlineData("improve", 100, 230, true)]
    [InlineData("optimize", 100, 500, true)]
    public void Fits_keeps_an_answer_near_the_selection_size(string id, int selected, int answer, bool fits) =>
        Assert.Equal(fits, TextAssist.Fits(TextAssist.Find(id)!, new string('a', selected), new string('b', answer)));
}
