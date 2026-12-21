namespace Crew.Core.Text;

/// <summary>A word in a text: where it starts and how long it is.</summary>
public readonly record struct WordSpan(int Start, int Length)
{
    public int End => Start + Length;
    public string Of(string text) => text.Substring(Start, Length);
}

/// <summary>
/// Words for Alt+Enter's spelling fixes: the word at the caret, whether it is a word people write (not code), and the
/// text with it replaced.
/// </summary>
public static class Words
{
    /// <summary>
    /// The run of letters the caret is in or touches (an apostrophe inside it, as in "don't", belongs to it); the one
    /// before the caret when it sits right after a word. Null when the caret touches no letter.
    /// </summary>
    public static WordSpan? At(string text, int caret)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        var at = caret < text.Length && IsWordChar(text, caret) ? caret : caret > 0 && IsWordChar(text, caret - 1) ? caret - 1 : -1;
        if (at < 0) return null;
        var start = at;
        while (start > 0 && IsWordChar(text, start - 1)) start--;
        var end = at + 1;
        while (end < text.Length && IsWordChar(text, end)) end++;
        // An apostrophe at either end is a quote, not part of the word.
        while (start < end && IsApostrophe(text[start])) start++;
        while (end > start && IsApostrophe(text[end - 1])) end--;
        return end > start ? new WordSpan(start, end - start) : null;
    }

    /// <summary>
    /// Whether the word at <paramref name="span"/> is written for people, so its spelling can be checked: letters only,
    /// one word (not part of `snake_case`, a path, a number or an address), not camelCase and not ALL CAPS.
    /// </summary>
    public static bool IsProse(string text, WordSpan span)
    {
        if (span.Length < 2) return false;
        // Glued to code: the token around it has digits, underscores, dots between letters, slashes or @.
        var before = span.Start > 0 ? text[span.Start - 1] : ' ';
        var after = span.End < text.Length ? text[span.End] : ' ';
        if (IsCodeGlue(before) || IsCodeGlue(after)) return false;
        if (before == '.' && span.Start > 1 && char.IsLetterOrDigit(text[span.Start - 2])) return false; // obj.name
        if (after == '.' && span.End + 1 < text.Length && char.IsLetterOrDigit(text[span.End + 1])) return false; // file.py
        var word = span.Of(text);
        var letters = word.Where(char.IsLetter).ToList();
        if (letters.Count > 1 && letters.All(char.IsUpper)) return false; // HTTP, TODO
        for (var i = 1; i < word.Length; i++)
            if (char.IsUpper(word[i]) && char.IsLower(word[i - 1])) return false; // camelCase, iPhone
        return true;
    }

    /// <summary>The text with the word at <paramref name="span"/> replaced, and where the caret goes (after it).</summary>
    public static (string Text, int Caret) Replace(string text, WordSpan span, string with) =>
        (text[..span.Start] + with + text[span.End..], span.Start + with.Length);

    private static bool IsWordChar(string text, int i)
    {
        var c = text[i];
        if (char.IsLetter(c)) return true;
        // An apostrophe between two letters: "don't", "it’s".
        return IsApostrophe(c) && i > 0 && i + 1 < text.Length && char.IsLetter(text[i - 1]) && char.IsLetter(text[i + 1]);
    }

    private static bool IsApostrophe(char c) => c is '\'' or '\u2019';

    private static bool IsCodeGlue(char c) => char.IsDigit(c) || c is '_' or '/' or '\\' or '@' or '#' or '$' or '`' or '<' or '>' or '=';
}
