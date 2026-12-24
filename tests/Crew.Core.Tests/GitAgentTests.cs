using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Git;

namespace Crew.Core.Tests;

public class GitAgentTests
{
    private static AskResult Json(string json) => new(json, JsonDocument.Parse(json).RootElement, "claude", "opus", null, 0);

    [Fact]
    public void A_change_comes_with_a_plan_from_the_branch_on_screen()
    {
        var r = Json("""{"answer":"I'll add a retry.","plan":{"branch":"Push Retry!","steps":["Read the job","Wrap send()",""],"message":"Retry push"}}""");
        var a = GitAgent.Parse(r, "uat", ["dev", "uat"])!;
        Assert.Equal("I'll add a retry.", a.Text);
        var plan = a.Plan!;
        Assert.Equal(("claude/push-retry", "uat", "Retry push"), (plan.Branch, plan.From, plan.Message));
        Assert.Equal(["Read the job", "Wrap send()"], plan.Steps);
    }

    [Fact]
    public void A_question_has_no_plan_and_plain_text_is_an_answer()
    {
        Assert.Null(GitAgent.Parse(Json("""{"answer":"It was skipped: a conflict."}"""), "dev", [])!.Plan);
        Assert.Equal("Plain words", GitAgent.Parse(new AskResult("Plain words", null, null, null, null, 0), "dev", [])!.Text);
        // A plan without steps isn't one.
        Assert.Null(GitAgent.Parse(Json("""{"answer":"ok","plan":{"branch":"x","steps":[],"message":"m"}}"""), "dev", [])!.Plan);
    }

    [Fact]
    public void Branch_names_are_safe_and_free()
    {
        Assert.Equal("claude/fix-login", GitAgent.BranchName("claude/Fix  Login", []));
        Assert.Equal("claude/change", GitAgent.BranchName("!!!", []));
        Assert.Equal("claude/a.b", GitAgent.BranchName("a..b?", []));
        Assert.Equal("claude/fix-3", GitAgent.BranchName("fix", ["claude/fix", "claude/fix-2"]));
    }

    [Fact]
    public void The_folder_sits_beside_the_repo()
    {
        var repo = Path.Combine(Path.GetTempPath(), "crew-agent-" + Guid.NewGuid().ToString("N")[..6], "schools");
        Assert.Equal(Path.Combine(Path.GetDirectoryName(repo)!, "schools-claude-push-retry"), GitAgent.Folder(repo, "claude/push-retry"));
    }

    [Fact]
    public void The_task_keeps_the_agent_in_its_worktree_and_leaves_the_commit_to_crew()
    {
        var prompt = GitAgent.TaskPrompt("schools", new GitPlan("claude/push-retry", "uat", ["Read", "Wrap"], "Retry"), "Add a retry");
        Assert.Contains("on the new branch claude/push-retry, made from uat", prompt);
        Assert.Contains("Don't commit, push, switch branches", prompt);
        Assert.Contains("The developer asked: Add a retry", prompt);
        Assert.Contains("2. Wrap", prompt);
        Assert.Contains("Crew commits them on uat", prompt);
    }

    [Fact]
    public void The_report_is_the_agents_words_without_its_tests_line()
    {
        Assert.Equal(new GitReport("Off modules are left out.", "passed"), GitAgent.Report("Off modules are left out.\n\n**Tests: passed**\n"));
        Assert.Equal(new GitReport("Done.", "not run"), GitAgent.Report("Done.\nTests: not run"));
        Assert.Equal(new GitReport("I ran the tests: passed.", null), GitAgent.Report("I ran the tests: passed."));
        Assert.Equal(new GitReport("", null), GitAgent.Report(null));
    }

    [Fact]
    public void The_commit_says_who_wrote_it()
    {
        Assert.Equal("Co-Authored-By: Claude <noreply@anthropic.com>", GitAgent.Trailer("claude-work"));
        Assert.Equal("Assisted-By: codex", GitAgent.Trailer("codex"));
    }

    [Fact]
    public void Ask_claude_is_told_it_can_make_a_change()
    {
        var state = new GitState("Crew", "dev", false, [], [], SelectedBranch: "uat");
        var prompt = GitAssist.Prompt(state, [], "Add a retry", DateTimeOffset.Now);
        Assert.Contains("do it yourself now, start to end", prompt);
        Assert.Contains("Never push", prompt);
        var readOnly = GitAssist.Prompt(state, [], "Add a retry", DateTimeOffset.Now, changes: false);
        Assert.Contains("Read only", readOnly);
        Assert.DoesNotContain("plan", readOnly);
    }

    [Fact]
    public void A_typed_branch_name_is_kept_as_git_takes_it()
    {
        Assert.Equal("asdas-asdasd--asdas", GitAgent.TypedBranch("asdas asdasd  asdas"));
        Assert.Equal("asdas-asdasd-asdas", GitAgent.TypedBranch("asdas asdasd  asdas", whole: true));
        Assert.Equal("Feature/INSTRUCT-12-fix", GitAgent.TypedBranch("Feature/INSTRUCT-12 fix?*", whole: true));
        Assert.Equal("a.b/c", GitAgent.TypedBranch("-a..b//c/.lock", whole: true));
        Assert.Equal("", GitAgent.TypedBranch(" ~^: ", whole: true));
    }
    [Fact]
    public void Files_to_open_are_read_with_their_lines_without_repeats()
    {
        var a = GitAgent.Parse(Json("""{"answer":"Opened the listener.","open":[{"path":"app/listeners.py","line":42},"tests/test_a.py",{"path":"app/listeners.py"},{"path":"not a path"}]}"""), "dev", [])!;

        Assert.Equal([new CodeRef("app/listeners.py", 42, 0), new CodeRef("tests/test_a.py", 0, 0)], a.Open);
    }

    [Fact]
    public void An_answer_that_only_opens_files_is_an_answer()
    {
        var a = GitAgent.Parse(Json("""{"answer":"","open":[{"path":"app/main.py","line":3}]}"""), "dev", [])!;

        Assert.Equal("Opened.", a.Text);
        Assert.Single(a.Open!);
        Assert.Null(GitAgent.Parse(Json("""{"answer":"ok"}"""), "dev", [])!.Open);
    }

    [Fact]
    public void The_prompt_says_how_to_point_at_code_and_names_the_open_tabs()
    {
        var s = new GitState("app", "dev", false, [], [], OpenFile: "app/main.py", OpenTabs: ["app/main.py", "tests/test_a.py"], OpenLine: 12);

        var prompt = GitAssist.Prompt(s, [], "where is it?", DateTimeOffset.Now, reads: true);

        Assert.Contains(GitAgent.CodeGuide, prompt);
        Assert.Contains("Open on screen: app/main.py, the cursor on line 12", prompt);
        Assert.Contains("Open in Files' tabs: app/main.py, tests/test_a.py", prompt);
        Assert.Contains("\"open\": [{\"path\", \"line\"}]", prompt);
    }

    [Fact]
    public void A_sql_file_s_database_goes_in_the_prompt()
    {
        var s = new GitState("app", "dev", false, [], [], OpenFile: "q.sql", Database: new Crew.Core.Sql.SqlConnectionInfo
            { Engine = Crew.Core.Sql.SqlEngine.MySql, Host = "db.local", Database = "shop", User = "app", Environment = "Prod", ReadOnly = true }.Describe("seed.sql"));

        var prompt = GitAssist.Prompt(s, [], "write a query", DateTimeOffset.Now, reads: true);

        Assert.Contains("The open .sql file's database", prompt);
        Assert.Contains("MySQL / MariaDB, database \"shop\" on db.local:3306 (run configuration \"seed.sql\", user app, Prod environment, read only)", prompt);
        // Its tables aren't sent: Claude looks up the ones it needs.
        Assert.Contains("database_schema tool (project \"app\", file \"q.sql\")", prompt);
        Assert.DoesNotContain("database_schema", GitAssist.Prompt(s, [], "write a query", DateTimeOffset.Now, reads: false));
        Assert.DoesNotContain("The open .sql file's database", GitAssist.Prompt(s with { Database = null }, [], "q", DateTimeOffset.Now, reads: true));
    }

    [Fact]
    public void Commands_to_run_are_read_one_line_each_at_most_three()
    {
        var a = GitAgent.Parse(Json("""
            {"answer":"Installing, then starting it.","run":[
              {"title":"Install packages","command":"npm install"},
              {"command":"npm run dev"},
              {"title":"Two lines","command":"npm ci\nnpm test"},
              {"title":"Again","command":"npm install"},
              {"title":"A title far longer than forty characters for a button","command":"npm run build"},
              {"title":"Fourth","command":"npm run lint"}]}
            """), "dev", ["dev"])!;
        Assert.Equal([("Install packages", "npm install"), ("npm run dev", "npm run dev")], a.Run!.Take(2).Select(r => (r.Title, r.Command)));
        Assert.Equal(GitAgent.MaxRun, a.Run!.Count); // the two-line and repeated ones aren't offered; the fourth is past the limit
        Assert.Equal("npm run build", a.Run[2].Command);
        Assert.True(a.Run[2].Title.Length <= 40 && a.Run[2].Title.EndsWith('…'));
        Assert.Null(a.Plan);
        // Only commands: still an answer.
        Assert.Equal("Ready to run.", GitAgent.Parse(Json("""{"answer":"","run":[{"command":"npm test"}]}"""), "dev", ["dev"])!.Text);
        Assert.Null(GitAgent.Parse(Json("""{"answer":"No."}"""), "dev", ["dev"])!.Run);
    }
}
