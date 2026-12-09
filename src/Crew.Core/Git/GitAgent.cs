using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Crew.Core.Ai;

namespace Crew.Core.Git;

/// <summary>
/// A change Ask Claude offers to make: the new branch it works on, the branch it starts from, its steps and the commit
/// message it proposes. Nothing happens until the developer presses Run.
/// </summary>
public sealed record GitPlan(string Branch, string From, IReadOnlyList<string> Steps, string Message);

/// <summary>What Ask Claude answered: its words, and a plan when the question asked for a change.</summary>
public sealed record GitAnswer(string Text, GitPlan? Plan);

/// <summary>
/// Ask Claude acting on a repo: a Run sets a Claude Code task (Relay) going in a new worktree of the branch on screen,
/// on a branch of its own, so the checkout the developer is on isn't touched. The agent leaves its changes uncommitted;
/// Commit, Push and Create PR stay the developer's clicks.
/// </summary>
public static partial class GitAgent
{
    /// <summary>Every branch the agent makes starts with this.</summary>
    public const string Prefix = "claude/";

    /// <summary>The ask's schema: the answer, and a plan only when a change was asked for.</summary>
    public static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "answer": { "type": "string" },
            "plan": {
              "type": "object",
              "properties": {
                "branch": { "type": "string" },
                "steps": { "type": "array", "items": { "type": "string" } },
                "message": { "type": "string" }
              },
              "required": ["branch", "steps", "message"]
            }
          },
          "required": ["answer"]
        }
        """).RootElement;

    /// <summary>The prompt's part that lets Claude offer a change (instead of only naming buttons).</summary>
    public const string PromptGuide = """
        When they ask you to change code (edit, fix, add, refactor, write tests…), you can do it: add a "plan" to your
        reply. They press Run, and a coding agent makes the change in a new worktree on a new branch from the branch on
        screen, so their checkout isn't touched. They review the changes and commit them. The plan: "branch" (a short
        kebab-case name, e.g. push-retry), "steps" (3 to 6 short steps, in order) and "message" (the commit message).
        Then "answer" says in one or two sentences what you'll do. No plan for a question or advice.
        """;

    /// <summary>Reads Ask Claude's reply: the answer, and the plan (from <paramref name="from"/>) if it made one.</summary>
    public static GitAnswer? Parse(AskResult r, string from, IReadOnlyCollection<string> branches)
    {
        if (DiffReview.Root(r, out var doc) is not { } root)
            return r.Answer is { Length: > 0 } plain && !plain.TrimStart().StartsWith('{') ? new GitAnswer(plain.Trim(), null) : null;
        using (doc)
        {
            var answer = DiffReview.S(root, "answer").Trim();
            GitPlan? plan = null;
            if (from.Length > 0 && root.TryGetProperty("plan", out var p) && p.ValueKind == JsonValueKind.Object)
            {
                var steps = p.TryGetProperty("steps", out var s) && s.ValueKind == JsonValueKind.Array
                    ? s.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!.Trim()).Where(x => x.Length > 0).ToList()
                    : [];
                var name = DiffReview.S(p, "branch");
                var message = DiffReview.S(p, "message").Trim();
                if (steps.Count > 0)
                    plan = new GitPlan(BranchName(name, branches), from, steps, message.Length > 0 ? message : steps[0]);
            }
            return answer.Length > 0 || plan is not null ? new GitAnswer(answer.Length > 0 ? answer : "Here's the plan.", plan) : null;
        }
    }

    [GeneratedRegex(@"[^a-z0-9._/-]+")]
    private static partial Regex Unsafe();

    /// <summary>"Push Retry!" → claude/push-retry; a name taken already gets -2, -3….</summary>
    public static string BranchName(string raw, IReadOnlyCollection<string> taken)
    {
        var name = raw.Trim().ToLowerInvariant();
        if (name.StartsWith(Prefix)) name = name[Prefix.Length..];
        name = Unsafe().Replace(name.Replace(' ', '-'), "-").Trim('-', '/', '.');
        name = Regex.Replace(name, "-{2,}", "-").Replace("..", ".");
        if (name.Length == 0) name = "change";
        if (name.Length > 48) name = name[..48].TrimEnd('-', '/', '.');
        var full = Prefix + name;
        for (var n = 2; taken.Contains(full); n++) full = $"{Prefix}{name}-{n}";
        return full;
    }

    /// <summary>The worktree's folder: beside the repo, named after it and the branch (Crew-claude-push-retry).</summary>
    public static string Folder(string repo, string branch)
    {
        var dir = repo.TrimEnd('\\', '/');
        var parent = Path.GetDirectoryName(dir) ?? dir;
        var baseName = Path.GetFileName(dir) + "-" + branch.Replace('/', '-');
        var folder = Path.Combine(parent, baseName);
        for (var n = 2; Directory.Exists(folder) || File.Exists(folder); n++) folder = Path.Combine(parent, $"{baseName}-{n}");
        return folder;
    }

    /// <summary>The coding agent's task: the request, the plan, where it is, and what it leaves to the developer.</summary>
    public static string TaskPrompt(string repoName, GitPlan plan, string request)
    {
        var b = new StringBuilder();
        b.AppendLine($"You are in a git worktree of the {repoName} repository, on the new branch {plan.Branch}, made from {plan.From}.");
        b.AppendLine("Work only in this folder. Don't commit, push, switch branches or touch other worktrees: leave your changes");
        b.AppendLine("uncommitted. The developer reviews them and commits.");
        b.AppendLine();
        b.AppendLine("The developer asked: " + request.Trim());
        b.AppendLine();
        b.AppendLine("The plan you agreed on:");
        for (var i = 0; i < plan.Steps.Count; i++) b.AppendLine($"{i + 1}. {plan.Steps[i]}");
        b.AppendLine();
        b.AppendLine("Follow the repository's conventions. Run the tests that cover your change if they run quickly.");
        b.AppendLine("End with two or three sentences: what you changed, and whether the tests passed.");
        return b.ToString();
    }
}
