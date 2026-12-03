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

    private static string Ev(string ev) => "{\"type\":\"stream_event\",\"event\":" + ev + ",\"session_id\":\"s\"}\n";
    private static string Piece(int index, string json) =>
        Ev("{\"type\":\"content_block_delta\",\"index\":" + index + ",\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":" + JsonSerializer.Serialize(json) + "}}");

    [Fact]
    public void A_call_shows_when_it_starts_and_gains_its_file_name_while_still_streaming()
    {
        var feed = new AgentSteps();
        var started = feed.Feed(
            Ev("""{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}""")
            + Ev("""{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"hmm"}}""")
            + Ev("""{"type":"content_block_start","index":1,"content_block":{"type":"tool_use","id":"toolu_1","name":"Write","input":{}}}""")
            + Piece(1, "{\"file_path\": \"C:\\\\w\\\\current\\\\index"));
        Assert.Equal([(1, "Thinking", ""), (2, "Writing a file", "")], started.Select(s => (s.Id, s.Title, s.Detail)));

        // The name completes, then a long file body streams: the same step gets its detail once.
        var named = feed.Feed(Piece(1, ".html\", \"content\": \"<html><body>\\\"url\\\": \\\"x\\\"") + Piece(1, "</body></html>\"}"));
        Assert.Equal([(2, "Writing a file", "index.html")], named.Select(s => (s.Id, s.Title, s.Detail)));

        // When the call ends and the whole message arrives, nothing new is shown for it.
        var ended = feed.Feed(
            Ev("""{"type":"content_block_stop","index":1}""")
            + Assistant(Tool("Write", """{"file_path":"C:/w/current/index.html","content":"<html>"}""").Replace("\"id\":\"x\"", "\"id\":\"toolu_1\"")));
        Assert.Empty(ended);
    }

    [Fact]
    public void A_note_after_a_think_fills_in_that_step()
    {
        var feed = new AgentSteps();
        var steps = feed.Feed(
            Ev("""{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}""")
            + Assistant("""{"type":"text","text":"Checking the layout."}"""));
        Assert.Equal([(1, "Thinking", ""), (1, "Thinking", "Checking the layout.")], steps.Select(s => (s.Id, s.Title, s.Detail)));
    }

    private static string Tokens(int delta) => "{\"type\":\"system\",\"subtype\":\"thinking_tokens\",\"estimated_tokens\":1,\"estimated_tokens_delta\":" + delta + "}\n";

    [Fact]
    public void A_long_think_counts_up_its_reasoning_then_takes_its_note()
    {
        var feed = new AgentSteps();
        var steps = feed.Feed(
            Ev("""{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}""")
            + Tokens(400) + Tokens(500) + Tokens(150)
            + Assistant("""{"type":"text","text":"Drawing the week chart."}""")
            + Assistant(Tool("Read", """{"file_path":"a.css"}""")) + Tokens(50));
        Assert.Equal(
            [(1, "Thinking", ""), (1, "Thinking", "400 tokens so far"), (1, "Thinking", "900 tokens so far"), (1, "Thinking", "1.1k tokens so far"),
             (1, "Thinking", "Drawing the week chart."), (2, "Reading a file", "a.css"), (3, "Thinking", ""), (3, "Thinking", "50 tokens so far")],
            steps.Select(s => (s.Id, s.Title, s.Detail)));
        Assert.Equal("24.9k tokens", AgentSteps.Tokens(24_850));
    }

    [Fact]
    public void A_command_shows_its_description_once_the_call_is_complete()
    {
        var feed = new AgentSteps();
        var steps = feed.Feed(
            Ev("""{"type":"content_block_start","index":0,"content_block":{"type":"tool_use","id":"t","name":"Bash","input":{}}}""")
            + Piece(0, "{\"command\": \"ls -la\", ")
            + Piece(0, "\"description\": \"List the folder\"}")
            + Ev("""{"type":"content_block_stop","index":0}"""));
        Assert.Equal([(1, "Running a command", ""), (1, "Running a command", "ls -la"), (1, "Running a command", "List the folder")],
            steps.Select(s => (s.Id, s.Title, s.Detail)));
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
