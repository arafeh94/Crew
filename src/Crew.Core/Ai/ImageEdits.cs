using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Crew.Core.Ai;

/// <summary>
/// One change Crew draws on the picture (in its pixels): <c>fill</c> covers a box with a colour (none: the colour
/// around the box), <c>text</c> writes at a top-left corner, <c>copy</c> puts a box of the original picture elsewhere.
/// </summary>
public record ImageEdit(string Op, double X, double Y, double W = 0, double H = 0, string? Text = null, double Size = 0,
    string? Color = null, bool Bold = false, double ToX = 0, double ToY = 0)
{
    public ImageEdit Scaled(double f) => this with { X = X * f, Y = Y * f, W = W * f, H = H * f, Size = Size * f, ToX = ToX * f, ToY = ToY * f };
}

/// <summary>What the model asked to draw, and its short note on what it changed and suggests.</summary>
public record ImageEditPlan(IReadOnlyList<ImageEdit> Edits, string? Note);

/// <summary>A mark the person made on the picture, in picture pixels: a hand-drawn stroke, or a typed note at a point.</summary>
public record ImageMark(IReadOnlyList<(double X, double Y)> Points, string? Note = null);

/// <summary>
/// The image viewer's AI button in one ask without tools: the model sees the marked picture once and answers with a
/// short list of edits, which Crew draws on the clean picture itself. It used to be asked to save a new PNG, so an
/// agent painted it with scripts and looked at its crops again and again: 22 turns and ~1M tokens for one "&gt;".
/// </summary>
public static class ImageEdits
{
    public const string Fill = "fill", Text = "text", Copy = "copy";

    /// <summary>The longest side of the picture sent: larger ones the model shrinks anyway, which skews its coordinates.</summary>
    public const int MaxSide = 1568;

    public const int MaxEdits = 40;

    public static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "edits": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "op": { "type": "string", "enum": ["fill", "text", "copy"] },
                  "x": { "type": "number" }, "y": { "type": "number" },
                  "w": { "type": "number" }, "h": { "type": "number" },
                  "text": { "type": "string" }, "size": { "type": "number" },
                  "color": { "type": "string" }, "bold": { "type": "boolean" },
                  "toX": { "type": "number" }, "toY": { "type": "number" }
                },
                "required": ["op", "x", "y"]
              }
            },
            "note": { "type": "string" }
          },
          "required": ["edits", "note"]
        }
        """).RootElement;

    /// <summary>The scale that brings a picture's longest side down to <see cref="MaxSide"/> (1 when it already fits).</summary>
    public static double SendScale(int width, int height) => Math.Min(1.0, (double)MaxSide / Math.Max(1, Math.Max(width, height)));

    public static string Prompt(int width, int height, IReadOnlyList<ImageMark> marks, double scale)
    {
        var b = new StringBuilder();
        b.AppendLine($"The attached picture ({width}x{height} pixels) has marks a person drew on it: hand-drawn lines and short text notes. They ask for changes to the picture.");
        if (marks.Count > 0)
        {
            b.AppendLine("The marks (pixels in the attached picture, x right and y down from the top-left corner):");
            foreach (var m in marks) b.AppendLine("- " + Describe(m, scale));
        }
        b.AppendLine();
        b.AppendLine("Work out what the marks ask for and answer with the edits that make those changes. Crew draws them on the picture without the marks, so never erase or redraw a mark.");
        b.AppendLine("Edits, in pixels of the attached picture:");
        b.AppendLine("- {\"op\":\"fill\",\"x\",\"y\",\"w\",\"h\",\"color\"}: covers a box with a solid colour, to clear what is there. Leave out color to use the colour around the box.");
        b.AppendLine("- {\"op\":\"text\",\"x\",\"y\",\"text\",\"size\",\"color\",\"bold\"}: writes one line of text; x,y is its top-left corner, size its font size in pixels. Match the size and colour of the text near it.");
        b.AppendLine("- {\"op\":\"copy\",\"x\",\"y\",\"w\",\"h\",\"toX\",\"toY\"}: copies a box of the picture to toX,toY. Copies always take from the picture as it was, so to move something: fill where it was, then copy it.");
        b.AppendLine("Edits are drawn in order: fills first, then copies and text. Use as few as the change needs and keep everything else as it is.");
        b.AppendLine("note: at most two short sentences: what you changed, and one further improvement you suggest.");
        b.AppendLine("Answer as JSON: {\"edits\":[...],\"note\":\"...\"}");
        return b.ToString();
    }

    /// <summary>A mark in a few words: a note's text and place, a loop's box, or a line's two ends (it was drawn from the first to the second).</summary>
    public static string Describe(ImageMark m, double scale)
    {
        static string N(double v) => Math.Round(v).ToString(CultureInfo.InvariantCulture);
        if (m.Points.Count == 0) return "an empty mark";
        var pts = m.Points.Select(p => (X: p.X * scale, Y: p.Y * scale)).ToList();
        if (!string.IsNullOrWhiteSpace(m.Note))
            return $"a note \"{m.Note.Trim()}\" at x {N(pts[0].X)}, y {N(pts[0].Y)}";
        double x0 = pts.Min(p => p.X), x1 = pts.Max(p => p.X), y0 = pts.Min(p => p.Y), y1 = pts.Max(p => p.Y);
        var (first, last) = (pts[0], pts[^1]);
        var span = Math.Max(x1 - x0, y1 - y0);
        var gap = Math.Sqrt(Math.Pow(first.X - last.X, 2) + Math.Pow(first.Y - last.Y, 2));
        return pts.Count > 8 && span > 0 && gap < span * 0.3
            ? $"a loop around x {N(x0)}-{N(x1)}, y {N(y0)}-{N(y1)}"
            : $"a line from x {N(first.X)}, y {N(first.Y)} to x {N(last.X)}, y {N(last.Y)}";
    }

    /// <summary>A parser for <see cref="RelayTargets.AskFirstAsync"/>: the plan, kept inside a <paramref name="width"/> x <paramref name="height"/> picture.</summary>
    public static RelayTargets.Parser<ImageEditPlan> Parser(int width, int height) => (AskResult r, out ImageEditPlan? plan) =>
    {
        plan = null;
        try
        {
            if (r.Json is { } j) plan = Parse(j, width, height);
            else if (!string.IsNullOrWhiteSpace(r.Answer))
            {
                using var doc = JsonDocument.Parse(RelayTargets.StripFence(r.Answer));
                plan = Parse(doc.RootElement, width, height);
            }
        }
        catch (JsonException) { return false; }
        return plan is { Edits.Count: > 0 };
    };

    /// <summary>The edits Crew can draw, kept inside the picture; unknown or empty ones are left out.</summary>
    public static ImageEditPlan Parse(JsonElement root, int width, int height)
    {
        var edits = new List<ImageEdit>();
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("edits", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var e in list.EnumerateArray())
                if (e.ValueKind == JsonValueKind.Object && Fit(Read(e), width, height) is { } ok && edits.Count < MaxEdits)
                    edits.Add(ok);
        var note = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("note", out var n) && n.ValueKind == JsonValueKind.String
            ? n.GetString()?.Trim() : null;
        return new ImageEditPlan(edits, string.IsNullOrEmpty(note) ? null : note);
    }

    private static ImageEdit Read(JsonElement e)
    {
        double Num(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        string? Str(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var bold = e.TryGetProperty("bold", out var b) && b.ValueKind == JsonValueKind.True;
        return new ImageEdit((Str("op") ?? "").Trim().ToLowerInvariant(), Num("x"), Num("y"), Num("w"), Num("h"),
            Str("text"), Num("size"), Str("color"), bold, Num("toX"), Num("toY"));
    }

    private static ImageEdit? Fit(ImageEdit e, int width, int height)
    {
        var x = Math.Clamp(e.X, 0, width);
        var y = Math.Clamp(e.Y, 0, height);
        switch (e.Op)
        {
            case Fill or Copy:
                var w = Math.Min(e.W, width - x);
                var h = Math.Min(e.H, height - y);
                if (w < 1 || h < 1) return null;
                if (e.Op == Fill) return new ImageEdit(Fill, x, y, w, h, Color: Hex(e.Color));
                return new ImageEdit(Copy, x, y, w, h, ToX: Math.Clamp(e.ToX, 0, width - 1), ToY: Math.Clamp(e.ToY, 0, height - 1));
            case Text:
                if (string.IsNullOrWhiteSpace(e.Text)) return null;
                var size = e.Size > 0 ? Math.Clamp(e.Size, 6, Math.Max(6, height)) : 16;
                return new ImageEdit(Text, x, y, Text: e.Text.Trim(), Size: size, Color: Hex(e.Color) ?? "#000000", Bold: e.Bold);
            default:
                return null;
        }
    }

    /// <summary>"#RRGGBB" (also from "RRGGBB" or "#RGB"), or null when it isn't a colour.</summary>
    public static string? Hex(string? c)
    {
        var s = c?.Trim().TrimStart('#') ?? "";
        if (s.Length == 3) s = string.Concat(s.Select(ch => $"{ch}{ch}"));
        if (s.Length == 8) s = s[..6]; // drop alpha
        return s.Length == 6 && s.All(Uri.IsHexDigit) ? "#" + s.ToUpperInvariant() : null;
    }

    /// <summary>The colour seen most often (e.g. around a box to fill), or null when there is none.</summary>
    public static T? MostCommon<T>(IEnumerable<T> colors) where T : struct =>
        colors.GroupBy(c => c).OrderByDescending(g => g.Count()).Select(g => (T?)g.Key).FirstOrDefault();
}
