using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Crew.Core.Tests.Fakes;

namespace Crew.Core.Tests;

public class CommentWriterTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly List<TeamMember> Team = [new("s1", "sam.astor")];

    private static IssueDetail Issue(params IssueComment[] comments) => new(
        "PROJ-7", "Fix login timeout", "In Progress", "indeterminate", "Bug",
        new JiraUser("s1", "sam.astor"), new JiraUser("l1", "Lena Hart"), "High",
        Now.AddDays(-10), Now.AddDays(-4), Now.AddDays(-9), "Users get logged out after 5 minutes.",
        comments, comments.Length);

    private static AskResult Answer(string json) =>
        new(null, JsonDocument.Parse(json).RootElement, "p", "m", null, 10);

    [Fact]
    public void Prompt_WithoutDraft_AsksToWrite_AndHasIssueContext()
    {
        var p = CommentWriter.Prompt(Issue(new IssueComment(new JiraUser("s1", "sam.astor"), Now.AddDays(-2), "Still debugging")), "", Team, Now);
        Assert.Contains("write a short, useful comment", p);
        Assert.Contains("PROJ-7: Fix login timeout", p);
        Assert.Contains("Users get logged out", p);
        Assert.Contains("sam.astor, 2d ago: Still debugging", p);
        Assert.Matches(@"- @\S+ = sam\.astor", p);
        Assert.DoesNotContain("Lead's draft", p);
    }

    [Fact]
    public void Prompt_WithDraft_AsksToImprove_AndIncludesIt()
    {
        var p = CommentWriter.Prompt(Issue(), "@sam whats up with this", Team, Now);
        Assert.Contains("improve the lead's draft", p);
        Assert.Contains("Lead's draft:\n@sam whats up with this", p.Replace("\r\n", "\n"));
        Assert.Contains("No comments yet.", p);
    }

    [Fact]
    public async Task WriteAsync_ReturnsTheModelsComment()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(Answer("""{"comment":"  @sam.astor what is blocking the fix?  "}"""));
        var r = await CommentWriter.WriteAsync(relay, Issue(), "", new CrewSettings { Team = Team, AiFallbackToAuto = false }, CancellationToken.None);
        Assert.Null(r.Error);
        Assert.Equal("@sam.astor what is blocking the fix?", r.Text);
        Assert.Equal(CommentWriter.Schema.GetRawText(), relay.Requests[0].Schema?.GetRawText());
    }

    [Fact]
    public async Task WriteAsync_EmptyAnswer_IsAnError()
    {
        var relay = new FakeRelay();
        relay.Results.Enqueue(Answer("""{"comment":"  "}"""));
        var r = await CommentWriter.WriteAsync(relay, Issue(), "", new CrewSettings { Team = Team, AiFallbackToAuto = false }, CancellationToken.None);
        Assert.Null(r.Text);
        Assert.NotNull(r.Error);
    }

    [Fact]
    public void TryParse_ReadsFencedTextAnswers()
    {
        var ok = CommentWriter.TryParse(new AskResult("```json\n{\"comment\":\"Done?\"}\n```", null, null, null, null, 0), out var text);
        Assert.True(ok);
        Assert.Equal("Done?", text);
    }

    // A model that wraps its answer twice ({"comment": "{\"comment\": ...}"}) gave the inner JSON as the comment, and
    // it was posted to Jira like that.
    [Fact]
    public void TryParse_UnwrapsAnAnswerWrappedTwice()
    {
        var wrapped = JsonDocument.Parse("""{"comment":"{\"comment\": \"@ahmad Could you check **Part 3**?\"}"}""").RootElement.Clone();
        Assert.True(CommentWriter.TryParse(new AskResult(null, wrapped, null, null, null, 0), out var text));
        Assert.Equal("@ahmad Could you check **Part 3**?", text);

        Assert.True(CommentWriter.TryParse(new AskResult("""{"comment":"```json\n{\"comment\":\"Done?\"}\n```"}""", null, null, null, null, 0), out text));
        Assert.Equal("Done?", text);

        var description = JsonDocument.Parse("""{"description":"{\"description\":\"Steps\"}"}""").RootElement.Clone();
        Assert.True(DescriptionWriter.TryParse(new AskResult(null, description, null, null, null, 0), out text));
        Assert.Equal("Steps", text);
    }

    // A comment that is about JSON, or only looks like it, stays as written.
    [Theory]
    [InlineData("""{"a": 1} is what the API returns""")]
    [InlineData("""{"other": "x"}""")]
    [InlineData("""{not json}""")]
    public void TryParse_KeepsTextThatOnlyLooksLikeJson(string comment)
    {
        var json = JsonDocument.Parse(JsonSerializer.Serialize(new { comment })).RootElement.Clone();
        Assert.True(CommentWriter.TryParse(new AskResult(null, json, null, null, null, 0), out var text));
        Assert.Equal(comment, text);
    }

    // Valid JSON that isn't an object is a bad answer (the next model is tried), not an exception that stops the chain.
    [Theory]
    [InlineData("\"just a string\"")]
    [InlineData("[{\"comment\":\"x\"}]")]
    [InlineData("42")]
    [InlineData("null")]
    public void TryParse_NonObjectAnswer_IsNotAnAnswer(string answer)
    {
        var r = new AskResult(answer, null, null, null, null, 0);
        Assert.False(CommentWriter.TryParse(r, out _));
        Assert.False(DescriptionWriter.TryParse(r, out _));
        Assert.False(Crew.Core.Board.JqlWriter.TryParse(r, out _));
        Assert.False(Crew.Core.Board.StatusFilterWriter.TryParse(r, out _));
        Assert.False(Crew.Core.Reports.MonthReports.TryParse(r, out _));
    }
}
