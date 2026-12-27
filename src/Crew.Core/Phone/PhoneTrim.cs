using System.Text;
using System.Text.Json.Nodes;

namespace Crew.Core.Phone;

/// <summary>
/// Makes a record fit an item: the least useful part goes first (a diff's end, output's oldest lines, a turn's steps,
/// then the end of its longest text). What can't be cut (a picture) doesn't fit.
/// </summary>
public static class PhoneTrim
{
    /// <summary>The record's text in at most <paramref name="max"/> bytes; null when it can't be made to fit.</summary>
    public static string? Fit(PhoneRecord record, int max)
    {
        var text = record.ToText();
        if (Size(text) <= max) return text;
        if (record.Data.ContainsKey("data")) return null; // a picture, or a design's page
        var r = record with { Data = (JsonObject)record.Data.DeepClone() };
        if (r.Type is "diff" or "file") r.Data["cut"] = true;
        if (r.Type == "files") r.Data["more"] = true;
        // A commit of very many files: how many there are is worth more than their names.
        if (r.Type == "turn" && r.Data["changes"] is JsonArray changes)
        {
            foreach (var c in changes.OfType<JsonObject>()) if (c["files"] is JsonArray files) c["files"] = files.Count;
            if (Size(text = r.ToText()) <= max) return text;
        }
        string[] lists = r.Type switch { "diff" => ["hunks"], "output" => ["lines"], "prText" => ["files"], "files" => ["files"], "turn" => ["steps", "files", "changes"], _ => [] };
        foreach (var name in lists)
        {
            if (r.Data[name] is not JsonArray list) continue;
            while (list.Count > 0 && Size(text = r.ToText()) > max)
            {
                if (name == "hunks" && list[^1] is JsonObject hunk && hunk["lines"] is JsonArray { Count: > 1 } lines) Drop(lines, Over(text, max), fromStart: false);
                else Drop(list, Over(text, max), fromStart: name is "lines" or "steps");
            }
            if (list.Count == 0) r.Data.Remove(name);
            if (Size(text = r.ToText()) <= max) return text;
        }
        for (var turn = 0; turn < 40; turn++)
        {
            var longest = r.Data.Where(p => p.Value is JsonValue v && v.TryGetValue<string>(out _)).Select(p => (p.Key, Text: p.Value!.GetValue<string>()))
                .OrderByDescending(p => p.Text.Length).FirstOrDefault();
            if (longest.Text is not { Length: > 200 } words) return null;
            var keep = Math.Max(100, Math.Min(words.Length * 9 / 10, (int)(words.Length * ((double)max / Size(text)) * 0.97)));
            if (char.IsHighSurrogate(words[keep - 1])) keep--;
            r.Data[longest.Key] = words[..keep].TrimEnd('…', ' ') + "…";
            if (Size(text = r.ToText()) <= max) return text;
        }
        return null;
    }

    private static double Over(string text, int max) => 1 - (double)max / Size(text);

    private static void Drop(JsonArray list, double share, bool fromStart)
    {
        var n = Math.Clamp((int)Math.Ceiling(list.Count * share), 1, list.Count);
        while (n-- > 0) list.RemoveAt(fromStart ? 0 : list.Count - 1);
    }

    private static int Size(string text) => Encoding.UTF8.GetByteCount(text);
}
