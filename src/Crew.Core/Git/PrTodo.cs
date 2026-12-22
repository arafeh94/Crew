using System.Text;
using System.Text.Json;

namespace Crew.Core.Git;

/// <summary>
/// One open review comment of the branch's pull request, as a row of Ask Claude's to-do list (spec 5): the thread, its
/// first comment (what a reply goes under), where it is, who wrote it and what, and how far it got.
/// </summary>
/// <param name="Talk">The whole thread as "Author: text" lines (what Fix sends).</param>
/// <param name="Commit">The change that fixed it (short hash), for the reply.</param>
public sealed record TodoRow(string Thread, long Comment, string Path, int Line, string Author, string Text, string Talk,
    string State = TodoRow.Open, string? Commit = null)
{
    public const string Open = "open", Fixing = "fixing", Fixed = "fixed", Replied = "replied", Resolved = "resolved";

    /// <summary>"Cart.cs:42", or the file alone on the file.</summary>
    public string Where => Path.Split('/')[^1] + (Line > 0 ? $":{Line}" : "");
}

/// <summary>The branch's pull request's open review comments, read as rows, and what each asks of Claude.</summary>
public static class PrTodo
{
    /// <summary>The open threads as rows (resolved and Crew's own unposted ones left out), oldest first as GitHub lists them.</summary>
    public static IReadOnlyList<TodoRow> From(IReadOnlyList<ReviewThread> threads) =>
        [.. threads.Where(t => !t.Resolved && !t.Local && t.Notes.Count > 0).Select(t => new TodoRow(
            t.Id, t.Notes[0].Id, t.Path, t.Line, t.Notes[0].Author, t.Notes[0].Text,
            string.Join("\n", t.Notes.Select(n => $"{n.Author}: {n.Text.Trim()}"))))];

    /// <summary>
    /// The list read again: rows already there keep where they got (fixing, fixed, replied) with the new text; a thread
    /// resolved since is Resolved; a new one is added at the end.
    /// </summary>
    public static IReadOnlyList<TodoRow> Merge(IReadOnlyList<TodoRow> rows, IReadOnlyList<ReviewThread> threads)
    {
        var open = From(threads).ToDictionary(r => r.Thread);
        var known = threads.ToDictionary(t => t.Id);
        var merged = rows.Select(r => open.TryGetValue(r.Thread, out var now) ? now with { State = r.State, Commit = r.Commit }
            : known.TryGetValue(r.Thread, out var t) && t.Resolved ? r with { State = TodoRow.Resolved } : r).ToList();
        merged.AddRange(open.Values.Where(n => rows.All(r => r.Thread != n.Thread)));
        return merged;
    }

    public static int Waiting(IReadOnlyList<TodoRow> rows) => rows.Count(r => r.State is TodoRow.Open or TodoRow.Fixing);

    public static string Encode(TodoRow row) => JsonSerializer.Serialize(row);

    public static TodoRow? Decode(string text)
    {
        try { return JsonSerializer.Deserialize<TodoRow>(text); }
        catch (JsonException) { return null; }
    }

    /// <summary>The question shown in the thread for Fix ("Address Dana's comment on Cart.cs:42").</summary>
    public static string FixQuestion(TodoRow row) => $"Address {row.Author}'s comment on {row.Where}";

    /// <summary>Fix's request: the comment, where it is, and the whole thread.</summary>
    public static string FixRequest(int number, TodoRow row)
    {
        var b = new StringBuilder();
        b.AppendLine($"Address this review comment on pull request #{number}, at {row.Path}{(row.Line > 0 ? $" line {row.Line}" : "")}: change the code as it asks.");
        b.AppendLine("If it's wrong or asks for something that shouldn't change, change nothing and say why (that goes in the reply).");
        b.AppendLine("The review thread:");
        b.Append(row.Talk);
        return b.ToString();
    }

    /// <summary>Fix all's request: every open comment, one change each where it can.</summary>
    public static string FixAllRequest(int number, IReadOnlyList<TodoRow> rows)
    {
        var b = new StringBuilder();
        b.AppendLine($"Address these {rows.Count} review comments on pull request #{number}: change the code as each asks.");
        b.AppendLine("Skip one that's wrong and say why.");
        foreach (var r in rows)
        {
            b.AppendLine();
            b.AppendLine($"{r.Path}{(r.Line > 0 ? $" line {r.Line}" : "")}:");
            b.AppendLine(r.Talk);
        }
        return b.ToString().TrimEnd();
    }

    /// <summary>The reply for a fixed comment.</summary>
    public static string Done(string commit) => $"Done in {commit}.";

    /// <summary>What Claude is asked to draft a reply to a comment it didn't fix (an explanation).</summary>
    public static string ReplyQuestion(TodoRow row) =>
        $"Write a short reply (one to three sentences, no greeting) to this review comment on {row.Path}{(row.Line > 0 ? $" line {row.Line}" : "")}, " +
        "from the developer, plain text. Read the code it's about. If the code already does what it asks, say where; if it shouldn't change, say why.\n" +
        "The review thread:\n" + row.Talk;
}
