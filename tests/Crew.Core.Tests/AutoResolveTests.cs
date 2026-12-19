using Crew.Core.Ai;
using Crew.Core.Git;

namespace Crew.Core.Tests;

public class AutoResolveTests
{
    private const string ClaudeWork = """
        # Claude Code profile in ~/.claude-work
        name    = "claude-work"
        run     = ["claude", "-p", "--input-format", "stream-json", "--output-format", "stream-json",
                   "--verbose", "--include-partial-messages"]
        prompt  = "stdin-jsonl"

        [env]
        CLAUDE_CONFIG_DIR = "C:/Users/me/.claude-work"

        [model]
        args    = ["--model", "{model}"]
        default = "claude-sonnet-5-5"

        [output]
        tokens_in  = ["type=result:usage.input_tokens",
                      "type=result:usage.cache_read_input_tokens"]
        """;

    private const string Ollama = """
        name     = "claude-ollama-laptop"
        run      = ["claude", "-p"]
        endpoint = "http://127.0.0.1:11435"   # tunnel
        [env]
        ANTHROPIC_BASE_URL = "{endpoint}"
        [model]
        args = ["--model", "{model}"]
        """;

    private const string Agy = """
        name    = "antigravity"
        run     = ["agy", "--input-format", "stream-json", "--output-format", "stream-json", "{args}", "-p", ""]
        [model]
        args = ["--model", "{model}"]
        """;

    private const string Server = """
        name = "ollama-laptop"
        run  = ["ollama-proxy", "serve"]
        """;

    private static string? Files(string name) => name switch
    {
        "claude-work" => ClaudeWork,
        "claude-ollama-laptop" => Ollama,
        "antigravity" => Agy,
        "ollama-laptop" => Server,
        "work-opus" => "extends = \"claude-work\"\n[model]\nargs = [\"--model\", \"{model}\", \"--effort\", \"high\"]\n",
        _ => null,
    };

    [Fact]
    public void A_claude_profile_runs_claude_with_its_config_folder_and_model()
    {
        var cli = RelayAgents.For("claude-work", "claude-opus-5-5", Files)!;
        Assert.Equal("claude", cli.Cli);
        Assert.Equal("C:/Users/me/.claude-work", cli.Env["CLAUDE_CONFIG_DIR"]);
        Assert.Equal(["--model", "claude-opus-5-5"], cli.ModelArgs);
        Assert.Equal("claude-work · opus 5.5", cli.Short);
    }

    [Fact]
    public void Env_values_fill_in_the_providers_own_settings() =>
        Assert.Equal("http://127.0.0.1:11435", RelayAgents.For("claude-ollama-laptop", "qwen3", Files)!.Env["ANTHROPIC_BASE_URL"]);

    [Fact]
    public void A_provider_that_extends_another_takes_its_cli_and_env()
    {
        var cli = RelayAgents.For("work-opus", "claude-opus-5-5", Files)!;
        Assert.Equal("claude", cli.Cli);
        Assert.Equal("C:/Users/me/.claude-work", cli.Env["CLAUDE_CONFIG_DIR"]);
        Assert.Equal(["--model", "claude-opus-5-5", "--effort", "high"], cli.ModelArgs);
    }

    [Fact]
    public void The_first_model_in_the_chain_that_runs_an_interactive_cli_is_used()
    {
        ModelRef[] chain = [new(null, null), new("ollama-laptop", "qwen3"), new("missing", "x"), new("claude-work", "claude-opus-5-5")];
        Assert.Equal("claude-work", RelayAgents.First(chain, Files)!.Provider);
        Assert.Null(RelayAgents.First([new ModelRef("ollama-laptop", "qwen3")], Files));
    }

    [Fact]
    public void Antigravity_starts_its_prompt_interactively_with_the_model()
    {
        var cli = RelayAgents.First([new ModelRef("antigravity", "gemini-4-hydrogen-low")], Files)!;
        Assert.Equal("agy", cli.Cli);
        Assert.Equal(["--model", "gemini-4-hydrogen-low", "--prompt-interactive", "Resolve"], cli.InteractiveArgs("Auto resolve #142", "Resolve"));
        Assert.Equal("antigravity · gemini-4-hydrogen-low", cli.Short);
    }

    [Fact]
    public void Claude_starts_named_with_the_prompt_after_its_options()
    {
        var cli = RelayAgents.For("claude-work", "claude-opus-5-5", Files)!;
        Assert.Equal(["--model", "claude-opus-5-5", "--name", "Auto resolve #142", "--", "-p looks like an option"],
            cli.InteractiveArgs("Auto resolve #142", "-p looks like an option"));
    }

    [Fact]
    public void The_branch_and_its_folder_sit_beside_the_repo()
    {
        var job = new AutoResolveJob(@"C:\code\schools_backend", 142, "Bank flow", "feat/bank_new_flow", "dev", ["a.tsx"]);
        Assert.Equal("crew/resolve-142", job.Branch);
        Assert.Equal(@"C:\code\schools_backend-resolve-142", job.Folder);
    }

    [Fact]
    public void The_prompts_name_the_branch_folder_marker_and_the_push()
    {
        var job = new AutoResolveJob(@"C:\code\schools_backend", 142, "Bank flow", "feat/bank_new_flow", "dev", ["src/a.tsx", "src/b.ts"]);
        var start = AutoResolve.StartPrompt(job);
        Assert.Contains("git worktree add \"C:\\code\\schools_backend-resolve-142\" -b crew/resolve-142 origin/feat/bank_new_flow", start);
        Assert.Contains("git -c merge.conflictStyle=zdiff3 merge --no-ff --no-commit origin/dev", start); // the ancestor's lines in each conflict
        Assert.Contains("<!-- crew-review severity=conflict line=<a> -->", start);
        Assert.Contains("repos/{owner}/{repo}/pulls/142/comments", start);
        Assert.Contains("git push origin crew/resolve-142:feat/bank_new_flow", start);
        Assert.Contains("src/a.tsx, src/b.ts", start);
        var resume = AutoResolve.ResumePrompt(job);
        Assert.Contains("git worktree add \"C:\\code\\schools_backend-resolve-142\" crew/resolve-142", resume);
        Assert.Contains("in_reply_to_id", resume);
    }

    [Fact]
    public void Answers_waiting_are_its_open_questions_someone_replied_to()
    {
        ThreadNote Q(string sev = AutoResolve.Severity) => new(1, "me", DateTimeOffset.Now, "Which?", true, sev);
        ThreadNote Reply(bool claude = false) => new(2, claude ? "me" : "Arafeh", DateTimeOffset.Now, "Keep both", claude);
        ReviewThread T(bool resolved, params ThreadNote[] notes) => new("t", "a.tsx", 4, resolved, null, notes);
        ReviewThread[] threads =
        [
            T(false, Q(), Reply()),             // waiting
            T(false, Q()),                      // asked, no answer yet
            T(false, Q(), Reply(), Reply(true)), // answered and acted on
            T(true, Q(), Reply()),              // resolved
            T(false, Q("question"), Reply()),   // a review question, not Auto resolve's
        ];
        Assert.Equal(1, AutoResolve.Waiting(threads));
        Assert.Equal(3, AutoResolve.Asked(threads));
    }
}
