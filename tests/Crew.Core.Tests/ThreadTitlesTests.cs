using Crew.Core.Ai;
using Crew.Core.Git;
using Crew.Core.Settings;
using Crew.Core.Tests.Fakes;
using Crew.Core.Widgets;

namespace Crew.Core.Tests;

public class ThreadTitlesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    private static GitThread Asked(string text, string title) => GitThread.New("main", T0, title: title) with { Turns = [new ChatTurn(ChatTurn.User, text, T0)] };
    private static AskResult Answer(string text) => new(text, null, "claude", "m", null, 1);

    [Fact]
    public void A_thread_needs_a_name_until_it_has_one_of_its_own()
    {
        Assert.True(ThreadTitles.Needs(Asked("give 5 designs for the login", ThreadTitles.Unnamed)));
        Assert.True(ThreadTitles.Needs(Asked("give 5 designs for the login\nplease", "give 5 designs for the login"))); // named before by its first line
        Assert.False(ThreadTitles.Needs(Asked("give 5 designs for the login", "Login page designs")));
        Assert.False(ThreadTitles.Needs(Asked("Plan it", ThreadTitles.Unnamed) with { IssueKey = "CREW-1" }));
    }

    [Fact]
    public void Secrets_never_go_with_the_question()
    {
        var p = ThreadTitles.Prompt("DB_URL=mysql://admin:hunter2x@host/db\nmy password: abc123!\n\"api_key\": \"k-998\"\nuse mysql://root:pw9@h/x\nsk0123456789abcdefghijklmnop\nwhy is TIME = slow here?");
        foreach (var secret in new[] { "hunter2x", "abc123!", "k-998", "pw9", "sk0123456789" }) Assert.DoesNotContain(secret, p);
        Assert.Contains("why is TIME = slow here?", p);
        Assert.Contains("{\"title\": \"...\"}", p);
        Assert.True(ThreadTitles.Prompt(new string('x', 9000) + " y").Length < 2200);
    }

    [Fact]
    public async Task The_small_model_names_it_and_a_bad_answer_gives_none()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(Answer("""{"title":"\"Login page designs.\""}"""));
        relay.Results.Enqueue(Answer("""{"title":" "}"""));
        var s = new CrewSettings { AiFallbackToAuto = false };
        s.SetJobModel(AiJob.Report, new ModelRef("claude", "claude-haiku-5-5"));
        Assert.Equal("Login page designs", await ThreadTitles.AskAsync(relay, "give 5 designs", s, CancellationToken.None));
        Assert.Equal("claude-haiku-5-5", relay.Requests[0].Model);
        Assert.Null(await ThreadTitles.AskAsync(relay, "give 5 designs", new CrewSettings { AiFallbackToAuto = false }, CancellationToken.None));
    }
}
