using System.Text.RegularExpressions;

namespace Crew.Core.Settings;

/// <summary>
/// Inputs asked for when a saved project command runs: each "{…}" in its text. "{branch}" (or "{branch:Target}")
/// is picked from the base branches in Settings; anything else ("{ticket key}") is typed, with its text as the label.
/// The same placeholder written twice is asked once.
/// </summary>
public static partial class CommandInputs
{
    public enum Kind { Text, Branch }

    /// <param name="Token">The placeholder as written, e.g. "{branch:Target}".</param>
    /// <param name="Label">What the input is called: the text after "branch:", or the whole text.</param>
    public record Input(string Token, string Label, Kind Kind);

    [GeneratedRegex(@"\{([^{}\r\n]+)\}")]
    private static partial Regex Placeholder();

    public static IReadOnlyList<Input> Parse(string command)
    {
        var list = new List<Input>();
        foreach (Match m in Placeholder().Matches(command))
        {
            if (list.Any(i => i.Token == m.Value)) continue;
            var inner = m.Groups[1].Value.Trim();
            if (inner.Length == 0) continue;
            var parts = inner.Split(':', 2, StringSplitOptions.TrimEntries);
            if (parts[0].Equals("branch", StringComparison.OrdinalIgnoreCase))
                list.Add(new Input(m.Value, parts.Length > 1 && parts[1].Length > 0 ? parts[1] : "Branch", Kind.Branch));
            else list.Add(new Input(m.Value, inner, Kind.Text));
        }
        return list;
    }

    /// <summary>The command with each placeholder replaced by its value (by token).</summary>
    public static string Fill(string command, IReadOnlyDictionary<string, string> values) =>
        Placeholder().Replace(command, m => values.TryGetValue(m.Value, out var v) ? v : m.Value);
}
