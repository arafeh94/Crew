namespace Crew.Core.Ai;

/// <summary>
/// The highlight standard for AI-written text shown in Crew. Two levels, chosen by the AI anywhere in the text:
/// **important** (rendered blue) and !!urgent!! (rendered yellow: urgent, critical, blockers, deadlines, risks,
/// and negative sentiment such as frustration, repeated requests or warnings). Never used in text sent to Jira.
/// </summary>
public static class Highlights
{
    public static string Instruction(string where) =>
        $"HIGHLIGHTS: in {where}, mark what the lead must not miss, anywhere in the sentence (not only names or statuses):\n" +
        "  **phrase** = important (a key fact, decision, owner, what done means);\n" +
        "  !!phrase!! = urgent or critical: blockers, deadlines, risks, and negative sentiment in comments\n" +
        "  (frustration, someone repeating a request, warnings like \"do not use this function\").\n" +
        "  Keep each mark short (2–8 words), 1–3 marks per field, only where it truly matters. Never mark inside\n" +
        "  comment text (it is posted to Jira as written). Use no other markdown.";

    /// <summary>Removes highlight markers (for text that leaves Crew, e.g. comments posted to Jira).</summary>
    public static string Strip(string text) => text.Replace("**", "").Replace("!!", "");

    /// <summary>
    /// For text Crew sends to Jira (comments, descriptions): drops the urgent marks only. **bold** stays, as the
    /// editors say, and becomes Jira bold.
    /// </summary>
    public static string ForJira(string text) => text.Replace("!!", "");

    public enum Level { None, Important, Urgent }

    /// <summary>Splits text into runs with their highlight level.</summary>
    public static IReadOnlyList<(string Text, Level Level)> Parse(string text)
    {
        var runs = new List<(string, Level)>();
        // Each mark toggles on its own, so nested marks like **!!stalled!!** work; urgent wins when both are on.
        bool important = false, urgent = false;
        Level Current() => urgent ? Level.Urgent : important ? Level.Important : Level.None;
        var sb = new System.Text.StringBuilder();
        void Flush() { if (sb.Length > 0) { runs.Add((sb.ToString(), Current())); sb.Clear(); } }
        for (var i = 0; i < text.Length; i++)
        {
            if (i + 1 < text.Length && text[i] == '*' && text[i + 1] == '*')
            {
                Flush();
                important = !important;
                i++;
                continue;
            }
            if (i + 1 < text.Length && text[i] == '!' && text[i + 1] == '!')
            {
                Flush();
                urgent = !urgent;
                i++;
                continue;
            }
            sb.Append(text[i]);
        }
        Flush();
        return runs;
    }
}
