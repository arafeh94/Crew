using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Git;
using Crew.Core.Widgets;

namespace Crew.Core.Tests;

public class GitThreadsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "crew-threads-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset T0 = new(2026, 12, 16, 9, 0, 0, TimeSpan.Zero);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private static GitThread Thread(string id, DateTimeOffset at, string? parent = null, string state = GitThreadState.Done) =>
        new(id, "t " + id, "dev", at, at, state, null, [new ChatTurn(ChatTurn.User, "hi", at)], parent);

    [Fact]
    public void Threads_are_kept_per_repo_and_read_back_newest_first()
    {
        var store = new GitThreadStore(_dir);
        store.Put(@"C:\code\api", Thread("a", T0));
        store.Put(@"C:\code\api", Thread("b", T0.AddMinutes(5)));
        store.Put(@"C:\other\api", Thread("c", T0)); // the same folder name elsewhere is another repo

        var again = new GitThreadStore(_dir); // read from the files
        Assert.Equal(["b", "a"], again.All(@"C:\code\api").Select(t => t.Id));
        Assert.Equal(["c"], again.All(@"C:\other\api").Select(t => t.Id));
        Assert.Equal("hi", again.Get(@"C:\code\api", "a")!.Turns[0].Text);
    }

    [Fact]
    public void An_answer_given_read_only_says_so_after_a_reload()
    {
        var store = new GitThreadStore(_dir);
        store.Put("r", Thread("a", T0) with { Turns = [new ChatTurn(ChatTurn.User, "Plan it", T0), new ChatTurn(ChatTurn.Claude, "The plan.", T0.AddMinutes(1), ReadOnly: true)] });
        Assert.Equal([false, true], new GitThreadStore(_dir).Get("r", "a")!.Turns.Select(t => t.ReadOnly));
        // A turn saved before answers said so reads as not read only.
        Assert.False(JsonSerializer.Deserialize<ChatTurn>("""{"Role":"claude","Text":"hi","At":"2026-12-16T09:00:00+00:00"}""")!.ReadOnly);
    }

    [Fact]
    public void A_change_replaces_the_thread_and_deleting_takes_its_agents_too()
    {
        var store = new GitThreadStore(_dir);
        store.Put("r", Thread("p", T0));
        store.Put("r", Thread("kid", T0, parent: "p"));
        store.Put("r", Thread("other", T0));
        var changed = store.Change("r", "p", t => t with { Status = "Answered" });
        Assert.Equal("Answered", changed!.Status);
        Assert.Null(store.Change("r", "none", t => t));

        store.Delete("r", "p");
        Assert.Equal(["other"], new GitThreadStore(_dir).All("r").Select(t => t.Id));
    }

    [Fact]
    public void Threads_left_working_when_Crew_closed_say_they_stopped()
    {
        var store = new GitThreadStore(_dir);
        store.Put("r", Thread("w", T0, state: GitThreadState.Working));
        store.Put("r", Thread("d", T0));
        store.Interrupted("r");
        var w = store.Get("r", "w")!;
        Assert.Equal(GitThreadState.Stopped, w.State);
        Assert.Equal(GitThreadState.Done, store.Get("r", "d")!.State);
    }

    [Fact]
    public void One_Relay_went_on_with_is_given_back_still_working()
    {
        var store = new GitThreadStore(_dir);
        var job = new GitJob("ask-1", "claude", "opus", ReadOnly: true);
        store.Put("r", Thread("w", T0, state: GitThreadState.Working) with { Job = job, Turns = [new ChatTurn(ChatTurn.User, "go", T0)] });
        store.Put("r", Thread("answered", T0, state: GitThreadState.Working) with { Job = job, Turns = [new ChatTurn(ChatTurn.Claude, "done", T0)] }); // its change was running
        var again = new GitThreadStore(_dir);
        Assert.Equal(job, Assert.Single(again.Interrupted("r")).Job);
        Assert.Equal(GitThreadState.Working, again.Get("r", "w")!.State);
        Assert.Equal((GitThreadState.Stopped, null), (again.Get("r", "answered")!.State, again.Get("r", "answered")!.Job));
    }

    [Fact]
    public void Past_the_limit_the_oldest_finished_threads_go_with_their_agents()
    {
        var store = new GitThreadStore(_dir);
        store.Put("r", Thread("oldest", T0, state: GitThreadState.Working)); // working: kept
        store.Put("r", Thread("old", T0.AddMinutes(1)));
        store.Put("r", Thread("old-kid", T0.AddMinutes(1), parent: "old"));
        for (var i = 0; i < GitThreadStore.Keep - 1; i++) store.Put("r", Thread("n" + i, T0.AddHours(1 + i)));
        var ids = store.All("r").Select(t => t.Id).ToList();
        Assert.Contains("oldest", ids);
        Assert.DoesNotContain("old", ids);
        Assert.DoesNotContain("old-kid", ids);
        Assert.Equal(GitThreadStore.Keep, ids.Count(id => id != "old-kid"));
    }

    [Fact]
    public void A_title_is_the_first_line_asked_short_without_the_files()
    {
        Assert.Equal("Fix the login", GitThread.TitleOf("\n  Fix the login\nand more"));
        Assert.Equal(60, GitThread.TitleOf(new string('x', 90)).Length);
        Assert.Equal("Images", GitThread.TitleOf(AgentAttachments.Heading + "\n- C:\\a.png"));
        Assert.Equal("Look", GitThread.TitleOf("Look\n\n" + AgentAttachments.Heading + "\n- C:\\a.png"));
        // Pasted terminal output: lines end with a lone \r, and spaces line things up.
        Assert.Equal("> my_ai_instructor_web@0.1.0 dev", GitThread.TitleOf("\r  > my_ai_instructor_web@0.1.0   dev\r  > vite\r\r  VITE v8.3.5  ready"));
        // Settings and passwords pasted before the question never show.
        Assert.Equal("what else do I need?", GitThread.TitleOf("DB_URL=mysql://admin:s3cret@host/db\nexport KEY = abc\nwhat else do I need?"));
        Assert.Equal("DB_URL", GitThread.TitleOf("DB_URL=mysql://admin:s3cret@host/db"));
        Assert.Equal("check the database on mysql+pymysql://localhost:3306/db", GitThread.TitleOf("check the database on mysql+pymysql://admin:s3cret@localhost:3306/db"));
        Assert.Equal("why is a == b false here", GitThread.TitleOf("why is a == b false here"));
    }

    [Fact]
    public void An_unreadable_file_reads_as_no_threads()
    {
        var store = new GitThreadStore(_dir);
        Directory.CreateDirectory(_dir);
        File.WriteAllText(store.PathOf("r"), "{ not json");
        Assert.Empty(store.All("r"));
        store.Put("r", Thread("a", T0)); // and it is written over
        Assert.Single(new GitThreadStore(_dir).All("r"));
    }
}

public class GitAgentReplyTests
{
    private static AskResult Json(string json) => new(json, JsonDocument.Parse(json).RootElement, "claude", "opus", null, 0);

    [Fact]
    public void Agents_get_branches_of_their_own_and_follow_ups_are_read()
    {
        var r = Json("""
            {"answer":"On it.","plan":{"branch":"health","steps":["Add the endpoint"],"message":"Add a health check"},
             "agents":[{"title":"Health","task":"Write tests for /health"},{"title":"","task":"Check the registry for old keys\nand report"},{"title":"x","task":""},
                       {"title":"Four","task":"a"},{"title":"Five","task":"b"}],
             "next":["Open a PR",""," Add a test "]}
            """);
        var a = GitAgent.Parse(r, "dev", ["dev"])!;
        Assert.Equal("claude/health", a.Plan!.Branch);
        var agents = a.Agents!;
        Assert.Equal(["claude/health-2", "claude/check-the-registry-for-old-keys", "claude/four", "claude/five"], agents.Select(x => x.Plan.Branch));
        Assert.Equal("Check the registry for old keys", agents[1].Title);
        Assert.Equal(["Write tests for /health"], agents[0].Plan.Steps);
        Assert.Equal(("dev", "Health"), (agents[0].Plan.From, agents[0].Plan.Message));
        Assert.Equal(["Open a PR", "Add a test"], a.Next);
    }

    [Fact]
    public void A_place_to_open_without_a_line_keeps_the_answer() =>
        Assert.Equal("a.cs", Assert.Single(GitAgent.Parse(Json("""{"answer":"Here","open":[{"path":"a.cs","line":null}]}"""), "dev", [])!.Open!).Path);

    [Fact]
    public void A_linked_projects_threads_follow_its_first_repository()
    {
        var folder = Directory.CreateTempSubdirectory("crew-gather").FullName;
        var store = new GitThreadStore(folder);
        var at = DateTimeOffset.UnixEpoch;
        GitThread Of(string id, string? link, string state = GitThreadState.Done) => GitThread.New("main", at) with { Id = id, Link = link, State = state };
        store.Put("api", Of("mine", "L"));
        store.Put("api", Of("child", null) with { ParentId = "mine" });
        store.Put("api", Of("busy", "L", GitThreadState.Working));
        store.Put("api", Of("own", null));
        store.Put("web", Of("new", "L"));
        Assert.Equal(["child", "mine"], store.Gather("L", ["api", "web"], "web").Select(t => t.Id).Order());
        var again = new GitThreadStore(folder); // as saved
        Assert.Equal(["child", "mine", "new"], again.All("web").Select(t => t.Id).Order());
        Assert.Equal(["busy", "own"], again.All("api").Select(t => t.Id).Order());
    }

    [Fact]
    public void A_working_tree_kept_with_a_job_still_says_what_changed()
    {
        var repo = Directory.CreateTempSubdirectory("crew-snap").FullName;
        File.WriteAllText(Path.Combine(repo, "a|b.txt".Replace('|', '_')), "1");
        WorkChange[] now = [new("a_b.txt", "M"), new("gone.txt", "D")];
        var before = WorkSnapshot.From(WorkSnapshot.Of(repo, now).Lines());
        Assert.Empty(WorkSnapshot.Changed(before, WorkSnapshot.Of(repo, now)));
        File.WriteAllText(Path.Combine(repo, "a_b.txt"), "123");
        Assert.Equal(["a_b.txt"], WorkSnapshot.Changed(before, WorkSnapshot.Of(repo, now)));
    }

    [Fact]
    public void An_answer_that_only_starts_agents_counts_and_none_without_a_branch()
    {
        var r = Json("""{"answer":"","agents":[{"title":"Tests","task":"Write tests"}]}""");
        Assert.Single(GitAgent.Parse(r, "dev", [])!.Agents!);
        Assert.Null(GitAgent.Parse(Json("""{"answer":"Hi","agents":[{"title":"Tests","task":"Write tests"}]}"""), "", [])!.Agents);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("{\"ans", "")]
    [InlineData("{\"answer\": \"I added", "I added")]
    [InlineData("{\"answer\":\"Line one\\nline \\\"two\\\"\",\"next\":[", "Line one\nline \"two\"")]
    [InlineData("{\"answer\":\"cut \\", "cut ")]
    [InlineData("{\"answer\":\"caf\\u00e9 \\u00", "café ")]
    [InlineData("```json\n{\"answer\":\"fenced", "fenced")]
    [InlineData("Plain words so far", "Plain words so far")]
    public void The_answer_so_far_comes_out_of_the_reply_while_it_streams(string streamed, string expected) =>
        Assert.Equal(expected, GitAgent.AnswerSoFar(streamed));
}
