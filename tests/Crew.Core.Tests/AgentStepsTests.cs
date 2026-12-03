using System.Text.Json;
using Crew.Core.Ai;

namespace Crew.Core.Tests;

public sealed class AgentStepsTests
{
    private static string Assistant(string blocks) => "{\"type\":\"assistant\",\"message\":{\"content\":[" + blocks + "]}}\n";
    private static string Tool(string name, string input) => $$"""{"type":"tool_use","id":"x","name":"{{name}}","input":{{input}}}""";
    private static (string, string)[] Pairs(IEnumerable<AgentStep> steps) => steps.Select(s => (s.Title, s.Detail)).ToArray();

    [Fact]
    public void Tools_and_notes_become_plain_steps_in_order()
    {
        var feed = new AgentSteps();
        var steps = feed.Feed(
            "{\"type\":\"system\",\"subtype\":\"init\",\"tools\":[\"Write\"]}\n"
            + "{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_delta\"}}\n"
            + Assistant(Tool("Bash", """{"command":"cat ../WIDGET.md","description":"Read widget docs"}"""))
            + Assistant(Tool("Write", """{"file_path":"C:\\Users\\a\\current\\index.html","content":"<html>"}"""))
            + "{\"type\":\"user\",\"message\":{\"content\":[{\"type\":\"tool_result\"}]}}\n"
            + Assistant("""{"type":"text","text":"\n  Built the files; now checking.\nMore detail"}""")
            + Assistant(Tool("Read", """{"file_path":"C:/tmp/shots/wide.png"}"""))
            + "{\"type\":\"result\",\"subtype\":\"success\"}\n");
        Assert.Equal(
            [("Running a command", "Read widget docs"), ("Writing a file", "index.html"), ("Thinking", "Built the files; now checking."),
             ("Looking at a screenshot", "wide.png"), ("Wrapping up", "")],
            Pairs(steps));
        Assert.Equal([1, 2, 3, 4, 5], steps.Select(s => s.Id));
    }

    [Fact]
    public void A_line_split_across_pieces_is_read_once_it_is_whole()
    {
        var feed = new AgentSteps();
        var line = Assistant(Tool("Edit", """{"file_path":"app.js"}"""));
        Assert.Empty(feed.Feed(line[..25]));
        Assert.Empty(feed.Feed(line[25..^1]));
        Assert.Equal([("Editing a file", "app.js")], Pairs(feed.Feed("\n")));
    }

    [Fact]
    public void Broken_lines_are_skipped_and_repeats_shown_once()
    {
        var feed = new AgentSteps();
        var read = Assistant(Tool("Read", """{"file_path":"a.css"}"""));
        var steps = feed.Feed("{\"type\":\"assistant\",\"message\":{ broken\n" + read + read + Assistant(Tool("Read", """{"file_path":"b.css"}""")));
        Assert.Equal([("Reading a file", "a.css"), ("Reading a file", "b.css")], Pairs(steps));
        Assert.Empty(feed.Feed(""));
    }

    [Theory]
    [InlineData("Glob", """{"pattern":"**/*.js"}""", "Finding files", "**/*.js")]
    [InlineData("Grep", """{"pattern":"crew.ready"}""", "Searching the code", "crew.ready")]
    [InlineData("PowerShell", """{"command":"Get-ChildItem\nmore"}""", "Running a command", "Get-ChildItem")]
    [InlineData("WebSearch", """{"query":"waveform svg"}""", "Searching the web", "waveform svg")]
    [InlineData("Skill", """{"skill":"dataviz"}""", "Using a skill", "dataviz")]
    [InlineData("TodoWrite", """{"todos":[{"content":""},{"content":"Draw the chart"}]}""", "Planning", "Draw the chart")]
    [InlineData("mcp__relay__task_log", "{}", "Using task log", "")]
    [InlineData("Mystery", "{}", "Mystery", "")]
    public void Each_tool_has_words(string name, string input, string title, string detail)
    {
        using var doc = JsonDocument.Parse(input);
        Assert.Equal((title, detail), AgentSteps.Tool(name, doc.RootElement));
    }

    [Fact]
    public void Task_log_replies_parse_with_their_cursor()
    {
        var log = RelayClient.ParseTaskLog("""{"more":true,"next":65536,"state":"running","task_id":"t","text":"abc"}""", 0);
        Assert.Equal(new RelayTaskLog("abc", 65536, true, "running"), log);
        Assert.Equal(new RelayTaskLog("", 42, false, ""), RelayClient.ParseTaskLog("{}", 42));
    }
}
