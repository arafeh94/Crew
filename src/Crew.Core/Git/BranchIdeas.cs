using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>A name for a new branch, and where it comes from ("From the Jira issue").</summary>
public sealed record BranchIdea(string Name, string From);

/// <summary>
/// Names for a new branch, for the New branch window: from the chat's Jira issue, the uncommitted changes and the chat's
/// title. Made only of what Crew already holds (no model, git or Jira is asked), so they are there as the window opens.
/// </summary>
public static partial class BranchIdeas
{
    public const string FromIssue = "From the Jira issue", FromChanges = "From your changes", FromChat = "From this chat";

    /// <summary>The longest name after its "feat/", cut at a word.</summary>
    private const int MaxLength = 40;

    /// <param name="issue">The chat's issue, if it has one: its key, title and type.</param>
    /// <param name="chat">The chat's title, once it has a real one.</param>
    /// <param name="summary">The commit summary, if the user typed one: it says what the changes do better than their names.</param>
    /// <param name="branches">Every branch the repositories have: their way of naming is followed, and none is offered again.</param>
    public static IReadOnlyList<BranchIdea> For((string Key, string Title, string? Type)? issue, string? chat, string? summary,
        IReadOnlyList<WorkChange> changes, IReadOnlyCollection<string> branches)
    {
        var ideas = new List<BranchIdea>();
        void Add(string prefix, string name, string from)
        {
            var full = prefix + name;
            if (name.Length > 0 && !branches.Contains(full, StringComparer.OrdinalIgnoreCase) && !ideas.Any(i => i.Name.Equals(full, StringComparison.OrdinalIgnoreCase)))
                ideas.Add(new BranchIdea(full, from));
        }
        var (feat, fix) = (Prefix(branches, "feature/", "feat/"), Prefix(branches, "fix/", "bugfix/"));
        string Kind(string text) => Fixes().IsMatch(text) ? fix : feat;
        if (issue is { } i)
        {
            var key = i.Key.Trim().ToUpperInvariant();
            var words = Slug(i.Title, MaxLength - key.Length - 1);
            Add(i.Type?.Contains("bug", StringComparison.OrdinalIgnoreCase) == true ? fix : feat, words.Length > 0 ? $"{key}-{words}" : key, FromIssue);
        }
        if (!string.IsNullOrWhiteSpace(summary)) Add(Kind(summary), Slug(Verb().Replace(summary, "")), FromChanges);
        else Add(feat, Files(changes), FromChanges);
        if (!string.IsNullOrWhiteSpace(chat)) Add(Kind(chat), Slug(Verb().Replace(chat, "")), FromChat);
        return ideas;
    }

    /// <summary>The way the repositories write it: the one most of their branches start with, <paramref name="usual"/> when none does.</summary>
    private static string Prefix(IReadOnlyCollection<string> branches, string usual, string other)
    {
        int Count(string prefix) => branches.Count(b => b.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        return Count(other) > Count(usual) ? other : usual;
    }

    /// <summary>
    /// What the changed files say: the file whose name has the most words (a test is often named after the change:
    /// test_cors_platform_origins.py → cors-platform-origins); with only short names, the one they share a folder or a
    /// name with most ("update-auth"). "" when there are none.
    /// </summary>
    private static string Files(IReadOnlyList<WorkChange> changes)
    {
        var names = changes.Select(c => Words(Path.GetFileNameWithoutExtension(c.Path.Replace('\\', '/').TrimEnd('/')))
            .Where(w => !Plain.Contains(w)).ToList()).ToList();
        if (names.Where(n => n.Count > 1).OrderByDescending(n => n.Count).FirstOrDefault() is { } said) return Cut(string.Join('-', said), MaxLength);
        var common = changes.SelectMany((c, at) => c.Path.Replace('\\', '/').Split('/')[..^1].SelectMany(Words).Concat(names[at]).Distinct())
            .Where(w => w.Length > 2 && !Plain.Contains(w)).GroupBy(w => w).OrderByDescending(g => g.Count()).FirstOrDefault();
        return common is null ? "" : "update-" + common.Key;
    }

    /// <summary>Words that say nothing about a change.</summary>
    private static readonly HashSet<string> Plain = new(StringComparer.Ordinal)
    {
        "test", "tests", "spec", "specs", "init", "index", "main", "readme", "src", "app", "lib", "modules", "module", "core", "common", "utils", "util", "helpers", "page",
    };

    private static readonly HashSet<string> Small = new(StringComparer.Ordinal)
    {
        "a", "an", "the", "is", "are", "was", "be", "to", "of", "in", "on", "at", "for", "from", "with", "and", "or", "it", "its", "this", "that", "my", "our", "your",
    };

    /// <summary>"Backend rejecting the tunnel origin" → backend-rejecting-tunnel-origin; small words go, unless they are all there is.</summary>
    private static string Slug(string text, int max = MaxLength)
    {
        var words = Words(text);
        var told = words.Where(w => !Small.Contains(w)).ToList();
        return Cut(string.Join('-', told.Count > 0 ? told : words), max);
    }

    private static List<string> Words(string text)
    {
        var plain = new StringBuilder();
        foreach (var c in Humps().Replace(text, "$1 $2").Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && c is not ('\'' or '\u2019')) plain.Append(c);
        return [.. NotWord().Split(plain.ToString().ToLowerInvariant()).Where(w => w.Length > 0)];
    }

    private static string Cut(string name, int max)
    {
        if (max <= 0) return "";
        if (name.Length <= max) return name;
        var end = name.LastIndexOf('-', max);
        return end > 0 ? name[..end] : name[..max];
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotWord();

    // "ResetLink" → Reset Link
    [GeneratedRegex("([a-z0-9])([A-Z])")]
    private static partial Regex Humps();

    [GeneratedRegex(@"\b(fix(es|ed|ing)?|bugs?|broken|errors?|fail(s|ed|ing|ure)?|crash(es|ed|ing)?|wrong|stuck|missing|reject(s|ed|ing)?|(isn|doesn|can|won)['\u2019]?t)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Fixes();

    // The prefix says these already: "Fix the login" → fix/login.
    [GeneratedRegex(@"^\s*(?:(?:feat|feature|fix|bugfix|chore|docs|refactor|test)(?:\([^)]*\))?!?:\s*)?(?:(?:fix(?:es|ed|ing)?|add(?:s|ed|ing)?)\s+)?", RegexOptions.IgnoreCase)]
    private static partial Regex Verb();
}
