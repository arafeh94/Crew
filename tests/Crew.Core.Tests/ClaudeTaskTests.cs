using Crew.Core.Issues;
using Crew.Core.Jira;
using Xunit;

namespace Crew.Core.Tests;

public class ClaudeTaskTests
{
    private static IssueDetail Issue(params IssueComment[] comments) => new(
        "INSTRUCT-1107", "Modify AI tutor", "To Do", "new", "Task",
        new JiraUser("a1", "Fouad Abdeen"), new JiraUser("a2", "Lead"), "Medium",
        new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), null,
        "1. Rename \"Your Subjects\".\n[image: mock.png]", comments, comments.Length,
        [new JiraAttachment("1", "mock.png", "image/png", 10)]);

    [Fact]
    public void Pull_request_prompts_name_it_and_change_nothing_unasked()
    {
        var pr = new Crew.Core.Git.PullRequest(843, "Tutor rename", "INSTRUCT-1107-tutor", "dev", "https://github.com/o/r/pull/843", "ann", false);
        var p = ClaudeTask.PrPrompt(pr);
        Assert.Contains("#843: Tutor rename", p);
        Assert.Contains("INSTRUCT-1107-tutor → dev", p);
        Assert.Contains("gh pr diff 843", p);
        var s = ClaudeTask.PrSystemPrompt(pr, "INSTRUCT-1107");
        Assert.Contains("for Jira issue INSTRUCT-1107", s);
        Assert.Contains("Don't merge, close, push", s);
        Assert.DoesNotContain("Jira issue", ClaudeTask.PrSystemPrompt(pr, null));
    }

    [Fact]
    public void Review_prompt_has_the_task_and_the_pull_request()
    {
        var p = ClaudeTask.ReviewPrompt(Issue(), "https://x/browse/INSTRUCT-1107", new Dictionary<string, string> { ["mock.png"] = @"C:\t\mock.png" },
            843, "INSTRUCT-1107-tutor", "dev", "https://github.com/o/r/pull/843");
        Assert.StartsWith("Jira task: INSTRUCT-1107 — Modify AI tutor", p);
        Assert.Contains(@"mock.png: C:\t\mock.png", p);
        Assert.Contains("Review pull request #843 (INSTRUCT-1107-tutor → dev)", p);
        Assert.DoesNotContain("Let's start planning", p);

        var s = ClaudeTask.ReviewSystemPrompt("INSTRUCT-1107", 843, "INSTRUCT-1107-tutor", "dev", 4792);
        Assert.Contains("gh pr checkout 843", s);
        Assert.Contains("git diff origin/dev...HEAD", s);
        Assert.Contains("never stash, reset or", s);
        Assert.Contains("http://127.0.0.1:4792/api/issues/INSTRUCT-1107/comments", s);
        Assert.Contains("ask me: \"Post a summary of this review as a comment on INSTRUCT-1107 in Jira?\"", s);
        Assert.Contains("post a summary, not the full review", s);
        Assert.Contains("if you have a code-review skill", s);
        Assert.Contains("Try to prove each finding wrong", s); // an agent without the skill
        Assert.DoesNotContain("127.0.0.1", ClaudeTask.ReviewSystemPrompt("INSTRUCT-1107", 843, "h", "dev"));
        var tagged = ClaudeTask.ReviewSystemPrompt("INSTRUCT-1107", 843, "h", "dev", 4792, "@fouad");
        Assert.Contains("@fouad **Review of PR #843**", tagged);
        Assert.Contains("Keep the @fouad at the start", tagged);
    }

    [Fact]
    public void Prompt_has_the_task_comments_in_order_and_the_ask()
    {
        var p = ClaudeTask.Prompt(Issue(
            new IssueComment(new JiraUser("a2", "Lead"), new DateTimeOffset(2026, 11, 3, 0, 0, 0, TimeSpan.Zero), "second"),
            new IssueComment(new JiraUser("a1", "Fouad Abdeen"), new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.Zero), "first")),
            "https://x/browse/INSTRUCT-1107");

        Assert.StartsWith("I'm building this Jira task: INSTRUCT-1107 — Modify AI tutor", p);
        Assert.Contains("Assignee: Fouad Abdeen", p);
        Assert.Contains("Rename \"Your Subjects\"", p);
        Assert.Contains("[image in Jira: mock.png]", p);
        Assert.Contains("- mock.png", p);
        Assert.True(p.IndexOf("first", StringComparison.Ordinal) < p.IndexOf("second", StringComparison.Ordinal));
        Assert.EndsWith("Don't change any files until I approve it.", p.TrimEnd());
    }

    [Fact]
    public void Long_prompts_drop_the_oldest_comments_first()
    {
        var comments = Enumerable.Range(0, 40)
            .Select(n => new IssueComment(null, new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero).AddHours(n), $"c{n:00} " + new string('x', 1000)))
            .ToArray();
        var p = ClaudeTask.Prompt(Issue(comments), "u");

        Assert.True(p.Length <= ClaudeTask.MaxPromptLength);
        Assert.Contains("c39 ", p);
        Assert.DoesNotContain("c00 ", p);
        Assert.Contains("older not shown", p);
        Assert.Contains("Let's start planning", p);
    }

    [Fact]
    public void Downloaded_images_are_given_by_path()
    {
        var p = ClaudeTask.Prompt(Issue(), "u", new Dictionary<string, string> { ["mock.png"] = @"C:\t\mock.png" });

        Assert.Contains(@"[image: C:\t\mock.png]", p);
        Assert.Contains(@"- mock.png: C:\t\mock.png", p);
        Assert.Contains("open each image and look at it", p);
        Assert.DoesNotContain("only in Jira", p);
    }

    [Fact]
    public void System_prompt_names_the_key()
    {
        var s = ClaudeTask.SystemPrompt("INSTRUCT-1107");
        Assert.Contains("--grep=INSTRUCT-1107", s);
        Assert.Contains("wait for me to approve", s);
    }

    [Fact]
    public void Approved_plan_is_posted_through_crews_api_when_it_is_on()
    {
        var on = ClaudeTask.SystemPrompt("INSTRUCT-1107", 4792);
        Assert.Contains("http://127.0.0.1:4792/api/issues/INSTRUCT-1107/comments", on);
        Assert.Contains("before you change any file", on);
        var lines = on.ReplaceLineEndings("\n").Split('\n');
        Assert.Contains("$plan = @'", lines);
        Assert.Contains("'@", lines); // PowerShell needs the here-string end at column 0
        Assert.DoesNotContain("/api/issues/", ClaudeTask.SystemPrompt("INSTRUCT-1107"));
    }

    [Fact]
    public void Start_plan_asks_the_git_tab_the_terminals_prompt_with_its_images_attached()
    {
        var local = new Dictionary<string, string> { ["mock.png"] = @"C:\t\mock.png", ["spec.pdf"] = @"C:\t\spec.pdf" };
        var q = ClaudeTask.PlanQuestion(Issue(), "https://x/browse/INSTRUCT-1107", local, 4792);

        // The terminal's first message, then its system prompt after it, as for an agent without one.
        Assert.StartsWith(ClaudeTask.Prompt(Issue(), "https://x/browse/INSTRUCT-1107", local) + "\n\n---\n\n" + ClaudeTask.SystemPrompt("INSTRUCT-1107", 4792), q);
        Assert.Contains("Let's start planning how to execute it", q);
        Assert.DoesNotContain("git switch", q); // the Git tab names the branch on screen
        // The images go as attachments (Ask Claude hands them to the model); the bubble shows the words before them.
        Assert.Equal([@"C:\t\mock.png"], Crew.Core.Ai.AgentAttachments.Paths(q));
        Assert.StartsWith("I'm building this Jira task: INSTRUCT-1107", Crew.Core.Ai.AgentAttachments.Words(q));
        Assert.DoesNotContain(Crew.Core.Ai.AgentAttachments.Heading, ClaudeTask.PlanQuestion(Issue(), "u"));

        Assert.Equal("Plan INSTRUCT-1107: Modify AI tutor", ClaudeTask.PlanTitle(Issue()));
    }
}
