using System.Text.RegularExpressions;

namespace Crew.Core.Teams;

public enum CodeKind { Plain, Key, String, Number, Keyword, Comment }

/// <summary>
/// A code block's pieces, for colouring it in a chat: strings, numbers, comments, the common languages' keywords, and
/// JSON's and YAML's keys. Enough to read a snippet by; Files and the diff view have the real editor.
/// </summary>
public static partial class CodeColours
{
    /// <summary>Longer code stays plain: colouring it would hold up the chat.</summary>
    public const int Most = 20_000;

    private static readonly HashSet<string> Words = new((
        "abstract and as async await bool boolean break case catch char class const continue def default del delete do double elif else enum except export extends " +
        "false finally float fn for foreach from func function get global if impl implements import in int interface internal is lambda let long match mod mut " +
        "namespace new None not null object or override package pass private protected pub public raise readonly record ref return sealed self set static str string " +
        "struct super switch this throw throws trait True False true try type typeof undefined use using var virtual void where while with yield").Split(' '), StringComparer.Ordinal);

    private static readonly HashSet<string> Sql = new((
        "ADD ALL ALTER AND AS ASC BEGIN BETWEEN BY CASE CREATE CROSS DELETE DESC DISTINCT DROP ELSE END EXISTS FROM FULL GROUP HAVING IN INDEX INNER INSERT INTO IS JOIN " +
        "KEY LEFT LIKE LIMIT NOT NULL OFFSET ON OR ORDER OUTER PRIMARY RIGHT SELECT SET TABLE THEN UNION UPDATE VALUES VIEW WHEN WHERE WITH").Split(' '), StringComparer.OrdinalIgnoreCase);

    /// <summary>The code in pieces, in order; together they are the code exactly.</summary>
    public static IReadOnlyList<(CodeKind Kind, string Text)> Split(string code, string? language)
    {
        var lang = language?.Trim().ToLowerInvariant() ?? "";
        if (code.Length > Most || lang is "text" or "plaintext" or "plain" or "txt" or "markdown" or "md") return [(CodeKind.Plain, code)];
        var sql = lang.Contains("sql", StringComparison.Ordinal);
        var hash = lang is "python" or "py" or "bash" or "sh" or "shell" or "yaml" or "yml" or "powershell" or "ps1" or "ruby" or "rb" or "toml" or "ini" or "dockerfile" or "r";
        var data = lang is "json" or "jsonc" or "yaml" or "yml";
        var known = lang.Length > 0;
        var pieces = new List<(CodeKind Kind, string Text)>();
        var plainFrom = 0;
        var at = 0;
        while (Token().Match(code, at) is { Success: true } m)
        {
            var slash = m.Groups["slash"].Success;
            var pound = m.Groups["hash"].Success;
            var dash = m.Groups["dash"].Success;
            var kind = CodeKind.Plain;
            if (slash) kind = known && !hash ? CodeKind.Comment : kind;
            else if (pound) kind = hash ? CodeKind.Comment : kind;
            else if (dash) kind = sql ? CodeKind.Comment : kind;
            else if (m.Groups["str"].Success) kind = data && Colon().IsMatch(code, m.Index + m.Length) ? CodeKind.Key : CodeKind.String;
            else if (m.Groups["num"].Success) kind = CodeKind.Number;
            else if (lang is "yaml" or "yml" && Colon().IsMatch(code, m.Index + m.Length)) kind = CodeKind.Key;
            else if (known && (sql ? Sql : Words).Contains(m.Value)) kind = CodeKind.Keyword;
            // Not a comment in this language ("#" in C#): what follows the mark is still code.
            at = kind == CodeKind.Plain && (slash || pound || dash) ? m.Index + 1 : m.Index + m.Length;
            if (kind == CodeKind.Plain) continue;
            if (m.Index > plainFrom) pieces.Add((CodeKind.Plain, code[plainFrom..m.Index]));
            pieces.Add((kind, m.Value));
            plainFrom = at;
        }
        if (plainFrom < code.Length) pieces.Add((CodeKind.Plain, code[plainFrom..]));
        return pieces;
    }

    [GeneratedRegex(@"(?<slash>//[^\n]*|/\*[\s\S]*?\*/)|(?<hash>\#[^\n]*)|(?<dash>--[^\n]*)|(?<str>""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*')|(?<num>\b\d+(?:\.\d+)?\b)|(?<word>[A-Za-z_]\w*(?:-\w+)*(?=\s*:)|[A-Za-z_]\w*)")]
    private static partial Regex Token();

    [GeneratedRegex(@"\G\s*:(?=\s|$)")]
    private static partial Regex Colon();
}
