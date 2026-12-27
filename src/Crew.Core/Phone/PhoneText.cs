using System.Text.RegularExpressions;

namespace Crew.Core.Phone;

/// <summary>What may leave the PC in a record's words: no tokens, keys, passwords, .env values or local paths.</summary>
public static partial class PhoneText
{
    public const string Hidden = "•••";

    /// <summary>
    /// The text without secrets and local paths: a path keeps only its last part. <paramref name="secrets"/>: values to
    /// hide wherever they are (a project's .env); short ones are left, they'd take ordinary words with them.
    /// </summary>
    /// <param name="root">The project's folder: paths inside it are shown from there ("src/App.cs").</param>
    public static string Safe(string? text, IEnumerable<string>? secrets = null, string? root = null)
    {
        if (string.IsNullOrEmpty(text)) return "";
        foreach (var s in (secrets ?? []).Where(s => s.Length >= 6).Distinct().OrderByDescending(s => s.Length)) text = text.Replace(s, Hidden, StringComparison.Ordinal);
        text = PrivateKey().Replace(text, Hidden);
        text = Login().Replace(text, "://" + Hidden + "@");
        text = Token().Replace(text, Hidden);
        text = Named().Replace(text, m => m.Groups[1].Value + Hidden);
        if (root is { Length: > 3 })
        {
            var inside = string.Join(@"[\\/]+", root.TrimEnd('\\', '/').Split('\\', '/').Select(Regex.Escape));
            text = Regex.Replace(text, @"(?:file:/{2,3})?" + inside + @"(?:[\\/]+|(?![\w.-]))", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        }
        return LocalPath().Replace(text, m => m.Value.TrimEnd('\\', '/') is var p && p.LastIndexOfAny(['\\', '/']) is >= 0 and var at && at < p.Length - 1 ? p[(at + 1)..] : "");
    }

    /// <summary>A line of code or a diff: its secrets hidden, all else as it is (hiding what looks like a path would change the code).</summary>
    public static string Code(string? text, IEnumerable<string>? secrets = null)
    {
        if (string.IsNullOrEmpty(text)) return "";
        foreach (var s in (secrets ?? []).Where(s => s.Length >= 6).Distinct().OrderByDescending(s => s.Length)) text = text.Replace(s, Hidden, StringComparison.Ordinal);
        return Token().Replace(Login().Replace(text, "://" + Hidden + "@"), Hidden);
    }

    /// <summary>A sentence for the person out of an error: safe, one line, short.</summary>
    public static string Error(string? text, string otherwise = "It didn't work. Look at Crew on your PC.")
    {
        var line = Safe(text).Split('\n', '\r').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        return line is null ? otherwise : line.Length <= 300 ? line : line[..299].TrimEnd() + "…";
    }

    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?(?:-----END [A-Z ]*PRIVATE KEY-----|\z)")]
    private static partial Regex PrivateKey();

    [GeneratedRegex(@"://[^\s/@:]*:[^\s/@]+@")]
    private static partial Regex Login();

    [GeneratedRegex(@"\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_\w{20,}|glpat-[\w-]{16,}|xox[a-z]-[\w-]{10,}|sk-[\w-]{16,}|AKIA[0-9A-Z]{16}|AIza[\w-]{30,}|ATATT[\w=-]{20,}|eyJ[\w-]{10,}\.[\w-]{10,}(?:\.[\w-]*)?)")]
    private static partial Regex Token();

    [GeneratedRegex(@"(\b(?:Bearer|Basic)\s+|(?:password|passwd|pwd|secret|token|api[_-]?key|access[_-]?key|client[_-]?secret)""?'?\s*[=:]\s*[""']?)(?!•)[^\s""',;)]{6,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Named();

    // C:\…, \\server\…, /home/…, /Users/…, /mnt/c/… and /c/Users/…, up to a space or a quote. A web address isn't one.
    [GeneratedRegex(@"(?<![\w/:.])(?:file:/{2,3})?(?:(?<![A-Za-z])[A-Za-z]:[\\/]+(?![\\/])|\\\\[\w.$-]+\\|/(?:home|Users|root|mnt/[a-z]|[a-z]/Users|tmp|var|etc)/)(?:Program Files(?: \(x86\))?[\\/]+)?[^\s""'<>|*?:,;)\]]*", RegexOptions.CultureInvariant)]
    private static partial Regex LocalPath();
}
