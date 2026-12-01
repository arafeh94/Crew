namespace Crew.Core.Ai;

/// <summary>
/// The highlight standard for AI-written text shown in Crew: key phrases wrapped in **double asterisks**,
/// rendered semibold in the accent colour. Never used in text that is sent to Jira.
/// </summary>
public static class Highlights
{
    public static string Instruction(string where) =>
        $"HIGHLIGHTS: in {where}, wrap the 1–2 most important phrases in **double asterisks** (the blocker, the decision needed, " +
        "the owner, a key date, what done means). Keep highlights short (2–6 words). Never put asterisks inside comment text " +
        "(it is posted to Jira as written). Use no other markdown.";

    /// <summary>Removes highlight markers (for text that leaves Crew, e.g. comments posted to Jira).</summary>
    public static string Strip(string text) => text.Replace("**", "");
}
