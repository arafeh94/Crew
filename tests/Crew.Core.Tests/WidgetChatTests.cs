using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Tests.Fakes;
using Crew.Core.Widgets;

namespace Crew.Core.Tests;

public sealed class WidgetChatTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-wc-" + Guid.NewGuid().ToString("N"));
    private readonly WidgetStore _store;
    private readonly FakeRelay _relay = new();
    private string? _setting = "claude/opus";
    private readonly WidgetChat _chat;

    public WidgetChatTests()
    {
        _store = new WidgetStore(_root);
        _chat = new WidgetChat(_store, _relay, () => _setting);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private static AskResult Answer(string text) => new(text, null, "claude", "opus", null, 10);

    [Fact]
    public async Task A_message_and_its_answer_are_kept_and_asked_read_only_in_the_widget_folder()
    {
        var id = _store.Create().Id;
        _relay.Results.Enqueue(Answer("Which repos?"));
        _chat.Say(id, "  a widget for my PRs  ");
        var reply = await _chat.AnswerAsync(id, CancellationToken.None);

        Assert.Equal("Which repos?", reply.Text);
        var ask = Assert.Single(_relay.Requests);
        Assert.Equal("readonly", ask.Mode);
        Assert.Equal(_store.Dir(id), ask.Cwd); // WIDGET.md and current/ are both inside it
        Assert.Equal(("claude", "opus"), (ask.Provider, ask.Model));
        Assert.Contains("User: a widget for my PRs", ask.Prompt);
        Assert.Contains("Nothing is built yet", ask.Prompt);
        Assert.True(File.Exists(Path.Combine(_store.Dir(id), "WIDGET.md")));

        // Kept on disk: a new store (Crew restarted) reads the same conversation.
        var turns = new WidgetStore(_root).Chat(id);
        Assert.Equal([ChatTurn.User, ChatTurn.Claude], turns.Select(t => t.Role));
        Assert.Equal("a widget for my PRs", turns[0].Text);
    }

    [Fact]
    public async Task The_chat_is_handed_the_widget_on_screen_and_the_files_attached_to_the_last_message()
    {
        var id = _store.Create().Id;
        var dir = Path.Combine(_root, "attachments");
        Directory.CreateDirectory(dir);
        string File_(string name, byte[] data) { var p = Path.Combine(dir, name); File.WriteAllBytes(p, data); return p; }
        var old = File_("old.png", [1]);
        var shot = File_("table.png", [0x89, 0x50, 0x4E, 0x47]);
        var notes = File_("notes.txt", "hours look wrong"u8.ToArray());
        var pdf = File_("spec.pdf", [0x25, 0x50, 0, 1]);
        var screen = File_("screen.png", [0x89, 0x50]);
        string Attached(string words, params string[] paths) => words + "\n\n" + AgentAttachments.Heading + "\n" + string.Join("\n", paths.Select(p => "- " + p));

        _chat.Say(id, Attached("earlier", old));
        _relay.Results.Enqueue(Answer("ok"));
        _chat.Say(id, Attached("why is this cramped?", shot, notes, pdf, Path.Combine(dir, "gone.png")));
        await _chat.AnswerAsync(id, CancellationToken.None, new WidgetScreen(screen, "Hours  Days\nSam  63.75h  7"));

        var ask = Assert.Single(_relay.Requests);
        // The widget's screenshot first, then the last message's images and text files; not a PDF (Relay can't hand
        // it over and the ask would fail), not a file that's gone, not an earlier message's.
        Assert.Equal([screen, shot, notes], ask.Attachments);
        Assert.Contains("screenshot of the widget as the user sees it right now", ask.Prompt);
        Assert.Contains("Sam  63.75h  7", ask.Prompt);
        Assert.Contains("Don't try to open their paths", ask.Prompt);
    }

    [Fact]
    public async Task Without_a_screen_or_files_the_chat_asks_with_no_attachments()
    {
        var id = _store.Create().Id;
        _relay.Results.Enqueue(Answer("ok"));
        _chat.Say(id, "hi");
        await _chat.AnswerAsync(id, CancellationToken.None);
        Assert.Null(_relay.Requests[0].Attachments);
        Assert.DoesNotContain("screenshot of the widget", _relay.Requests[0].Prompt);
    }

    [Fact]
    public async Task With_a_widget_built_the_chat_may_read_its_files()
    {
        var id = _store.Create().Id;
        File.WriteAllText(Path.Combine(_store.CurrentDir(id), "index.html"), "<p>hi</p>");
        _relay.Results.Enqueue(Answer("It redraws."));
        _chat.Say(id, "what does Refresh do?");
        await _chat.AnswerAsync(id, CancellationToken.None);
        Assert.Contains("read its files", _relay.Requests[0].Prompt);
        Assert.DoesNotContain("Nothing is built yet", _relay.Requests[0].Prompt);
    }

    [Fact]
    public async Task The_reply_is_shown_as_it_is_written_and_kept_as_it_ended()
    {
        var id = _store.Create().Id;
        _relay.Writes.AddRange(["Which", "Which repos"]);
        _relay.Results.Enqueue(Answer("Which repos?"));
        _chat.Say(id, "a widget for my PRs");
        var seen = new List<string>();
        var reply = await _chat.AnswerAsync(id, CancellationToken.None, onText: seen.Add);
        Assert.Equal(["Which", "Which repos"], seen);
        Assert.Equal("Which repos?", reply.Text);
        Assert.Equal(2, _store.Chat(id).Count); // no turn for the pieces
    }

    [Fact]
    public async Task An_answer_that_fails_is_kept_as_an_error_turn()
    {
        var id = _store.Create().Id;
        _relay.Results.Enqueue(new AskResult(null, null, null, null, "Relay isn't running", 0));
        _chat.Say(id, "hello");
        var reply = await _chat.AnswerAsync(id, CancellationToken.None);
        Assert.Equal("Relay isn't running", reply.Error);
        Assert.Equal(2, _store.Chat(id).Count);
    }

    [Fact]
    public async Task Build_makes_a_plan_from_the_chat_and_asks_the_round_for_it()
    {
        var id = _store.Create().Id;
        _chat.Say(id, "PRs waiting on review, oldest first");
        _relay.Results.Enqueue(Answer("All repos?"));
        await _chat.AnswerAsync(id, CancellationToken.None);
        _chat.Say(id, "yes, all of them");
        Assert.True(WidgetChat.HasUnbuilt(_store.Chat(id)));

        _chat.BeginBuild(id);
        _relay.Results.Enqueue(new AskResult(null, JsonDocument.Parse("""{"steps":["Read every repo","Oldest first"]}""").RootElement, "claude", "opus", null, 5));
        var plan = await _chat.PlanAsync(id, CancellationToken.None);
        Assert.Equal(["Read every repo", "Oldest first"], plan);
        Assert.Equal("readonly", _relay.Requests[^1].Mode);
        Assert.NotNull(_relay.Requests[^1].Schema);
        Assert.Contains("User: yes, all of them", _relay.Requests[^1].Prompt);
        _chat.SetPlan(id, plan);

        var request = _chat.BuildRequest(id);
        Assert.Contains("User: PRs waiting on review, oldest first", request);
        Assert.Contains("You: All repos?", request);
        Assert.Contains("1. Read every repo\n2. Oldest first", request);

        _chat.EndBuild(id, "Built the PR list.", null);
        var turns = _store.Chat(id);
        Assert.True(turns[^1].Built);
        Assert.Equal("Built the PR list.", turns[^1].Text);
        Assert.False(WidgetChat.HasUnbuilt(turns));
        Assert.Contains("[Built: Read every repo; Oldest first]", WidgetPrompt.Transcript(turns));
    }

    [Fact]
    public void A_failed_build_leaves_the_talk_unbuilt()
    {
        var id = _store.Create().Id;
        _chat.Say(id, "a clock");
        _chat.BeginBuild(id);
        _chat.EndBuild(id, null, "the agent stopped");
        Assert.True(WidgetChat.HasUnbuilt(_store.Chat(id)));
        Assert.Contains("[A build didn't finish: the agent stopped]", WidgetPrompt.Transcript(_store.Chat(id)));
    }

    [Fact]
    public void A_plan_without_json_is_read_from_its_lines()
    {
        var plan = WidgetChat.ReadPlan(Answer("1. Read Jira\n2) Show the time\n- Keep rows in place\n\n"));
        Assert.Equal(["Read Jira", "Show the time", "Keep rows in place"], plan);
        Assert.Empty(WidgetChat.ReadPlan(new AskResult(null, null, null, null, "down", 0)));
    }

    [Fact]
    public void A_build_left_open_when_crew_closed_is_marked_stopped()
    {
        var id = _store.Create().Id;
        _chat.Say(id, "a clock");
        _chat.BeginBuild(id);
        _chat.Interrupted(id);
        var build = _store.Chat(id)[^1];
        Assert.True(build.Done);
        Assert.Equal(WidgetChat.StoppedText, build.Error);
        Assert.Empty(build.Plan!);
    }

    [Fact]
    public async Task A_good_round_returns_what_the_agent_said()
    {
        var id = _store.Create().Id;
        _relay.OnRun = cwd => File.WriteAllTextAsync(Path.Combine(cwd, "index.html"), "v1");
        _relay.TaskResults.Enqueue(new RelayTaskResult("", "done", "  Built a clock.  ", null, [], []));
        var r = await new WidgetBuilder(_store, _relay, () => _setting).RunRoundAsync(id, "a clock", CancellationToken.None);
        Assert.True(r.Ok, r.Error);
        Assert.Equal("Built a clock.", r.Answer);
    }
}
