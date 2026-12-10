using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Crew.Core.Ai;

namespace Crew.Core.Git;

/// <summary>
/// A change Ask Claude makes: the branch it works on meanwhile, the branch it starts from and commits to, its steps and
/// the commit's message.
/// </summary>
public sealed record GitPlan(string Branch, string From, IReadOnlyList<string> Steps, string Message);

/// <summary>How an agent's run ended: what it said, and "passed", "failed" or "not run" for its tests (null: it didn't say).</summary>
public sealed record GitReport(string Text, string? Tests);

/// <summary>What Ask Claude answered: its words, and a plan when the question asked for a change.</summary>
public sealed record GitAnswer(string Text, GitPlan? Plan);

/// <summary>
/// Ask Claude acting on a repo, in Auto: an agent task (Relay) works in a new worktree of the branch on screen, on a
/// branch of its own, so the developer's files aren't touched meanwhile. What it changed becomes one commit on the branch
/// on screen, for the developer to review (or undo). Push and Create PR stay the developer's clicks.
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
        reply. A coding agent starts on it at once, on a copy of the branch on screen as last committed (uncommitted
        changes aren't in it), and the result is one commit on that branch, which they review. The plan: "branch" (a short
        kebab-case name for the copy, e.g. push-retry), "steps" (1 to 6 short steps, in order) and "message" (the commit's
        subject: what changes, under 70 characters). Then "answer" says in one sentence what you'll do. No plan for a
        question or advice; if what they want isn't clear, ask instead of planning.
        """;

    /// <summary>The same place in the prompt when Claude only reads.</summary>
    public const string ReadOnlyGuide =
        "You can't change code now: the developer has you on Read only, or no branch is checked out. If they ask for a change, say what you'd change, and that Auto makes it on a branch.";

    /// <summary>Reads Ask Claude's reply: the answer, and the plan (from <paramref name="from"/>) if it made one.</summary>
    public static GitAnswer? Parse(AskResult r, string from, IReadOnlyCollection<string> branches)
    {
        if (DiffReview.Root(r, out var doc) is not { } root)
            return r.Answer is { Length: > 0 } plain && !plain.TrimStart().StartsWith('{') ? new GitAnswer(plain.Trim(), null) : null;
        using (doc)
        {
            var answer = DiffReview.S(root, "answer").Trim();
            // The reply a second time inside "answer" (Claude does it with a schema): its words are read, and its plan
            // when there's none outside.
            var inner = answer.StartsWith('{') && Inner(answer) is { } i ? Parse(new AskResult(null, i, null, null, null, 0), from, branches) : null;
            if (inner is not null) answer = inner.Text;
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
            plan ??= inner?.Plan;
            return answer.Length > 0 || plan is not null ? new GitAnswer(answer.Length > 0 ? answer : "Working on it.", plan) : null;
        }
    }

    /// <summary>Text that is itself a reply: an object whose "answer" is text. Null for anything else, such as an answer about JSON.</summary>
    private static JsonElement? Inner(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.ValueKind == JsonValueKind.Object && DiffReview.S(doc.RootElement, "answer").Length > 0 ? doc.RootElement.Clone() : null;
        }
        catch (JsonException) { return null; }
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
        b.AppendLine($"uncommitted. Crew commits them on {plan.From} when you finish, and the developer reviews that commit.");
        b.AppendLine();
        b.AppendLine("The developer asked: " + request.Trim());
        b.AppendLine();
        b.AppendLine("The plan you agreed on:");
        for (var i = 0; i < plan.Steps.Count; i++) b.AppendLine($"{i + 1}. {plan.Steps[i]}");
        b.AppendLine();
        b.AppendLine("Follow the repository's conventions. Run the tests that cover your change if they run quickly.");
        b.AppendLine("End with one or two sentences for the developer: what's different now, in plain words. Then a last line that says");
        b.AppendLine("only \"Tests: passed\", \"Tests: failed\" or \"Tests: not run\".");
        return b.ToString();
    }

    [GeneratedRegex(@"^[\s*_`]*tests:[\s*_`]*(passed|failed|not run)[\s*_`.]*$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex TestsLine();

    /// <summary>The agent's last words, its "Tests: …" line taken out of them.</summary>
    public static GitReport Report(string? answer)
    {
        var text = answer ?? "";
        var line = TestsLine().Matches(text).LastOrDefault();
        return new GitReport(TestsLine().Replace(text, "").Trim(), line?.Groups[1].Value.ToLowerInvariant());
    }

    /// <summary>Who wrote the commit with the developer, for its last line: Claude, or the other provider that did.</summary>
    public static string Trailer(string? provider) => provider is { Length: > 0 } p && !p.StartsWith("claude", StringComparison.OrdinalIgnoreCase)
        ? "Assisted-By: " + p : "Co-Authored-By: Claude <noreply@anthropic.com>";
}
