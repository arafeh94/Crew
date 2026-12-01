using Crew.Core.Ai;
using Crew.Core.Board;
using Crew.Core.Jira;
using Crew.Core.Settings;

namespace Crew.Core.Tests;

public class StatusFilterWriterTests
{
    private static readonly IReadOnlyList<JiraStatus> Real =
        [new("In Review", "indeterminate"), new("In QA", "indeterminate"), new("Planned", "new"), new("Refined", "new")];

    [Fact]
    public void Keep_uses_real_names_only_and_drops_empty_filters()
    {
        var kept = StatusFilterWriter.Keep(
            [new StatusFilter("Review: QA", ["in review", "In QA", "Testing"]), new StatusFilter("Ghost", ["Nope"]), new StatusFilter("Planning", ["planned", "REFINED"])],
            Real);
        Assert.Equal(["Review QA", "Planning"], kept.Select(f => f.Name));
        Assert.Equal(["In Review", "In QA"], kept[0].Statuses);
        Assert.Equal(["Planned", "Refined"], kept[1].Statuses);
    }

    [Fact]
    public void Parses_the_answer_as_json_or_fenced_text()
    {
        var text = "```json\n{\"filters\":[{\"name\":\"Review\",\"statuses\":[\"In Review\"]}]}\n```";
        Assert.True(StatusFilterWriter.TryParse(new AskResult(text, null, null, null, null, 1), out var f));
        Assert.Equal("Review", Assert.Single(f!).Name);
        Assert.False(StatusFilterWriter.TryParse(new AskResult("no json here", null, null, null, null, 1), out _));
    }

    [Fact]
    public void Prompt_lists_the_statuses_and_the_description()
    {
        var p = StatusFilterWriter.Prompt("one for testing", Real);
        Assert.Contains("- In QA · indeterminate", p);
        Assert.Contains("one for testing", p);
    }
}
