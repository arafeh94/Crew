using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Crew.Core.Widgets;

/// <summary>One shape of a drawn icon: path data in the 24 × 24 box, filled, stroked or both in the icon's one colour.</summary>
/// <param name="Width">The line's width (0: not stroked).</param>
public sealed record IconShape(string Data, bool Fill, double Width);

/// <summary>
/// A widget's own icon: icon.svg beside its meta.json, drawn on a 24 × 24 grid in one colour, which Crew picks (the
/// widget's colour in the current theme). Where a widget has one, its Icon (<see cref="WidgetInfo.Icon"/>,
/// <see cref="GalleryItem.Icon"/>) is that drawing instead of a glyph, rewritten here to plain paths so that nothing else
/// from the file reaches the app. meta.json's glyph stays the fallback, for a file that can't be read this way.
/// </summary>
public static class WidgetDrawing
{
    public const string FileName = "icon.svg";
    public const double Size = 24;
    private const int MaxChars = 16_000, MaxShapes = 60;
    private const string Start = "<svg ";
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";

    /// <summary>Whether a widget's Icon is a drawing (else it is a glyph).</summary>
    public static bool Is(string? icon) => icon?.StartsWith(Start, StringComparison.Ordinal) == true;

    /// <summary>The icon.svg in a widget's folder as its Icon, or null when there is none or Crew can't draw it.</summary>
    public static string? Read(string dir)
    {
        var path = Path.Combine(dir, FileName);
        try { return File.Exists(path) && new FileInfo(path).Length <= MaxChars * 2 ? Clean(File.ReadAllText(path)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The SVG as plain paths in one colour (currentColor), or null when it isn't an icon Crew can draw.</summary>
    public static string? Clean(string svg)
    {
        if (svg.Length > MaxChars || Parse(svg) is not { Count: > 0 } shapes) return null;
        var text = new StringBuilder(Start + "xmlns=\"" + Svg.NamespaceName + "\" viewBox=\"0 0 24 24\" fill=\"none\" stroke-linecap=\"round\" stroke-linejoin=\"round\">");
        foreach (var s in shapes)
        {
            text.Append("<path d=\"").Append(s.Data).Append('"');
            if (s.Fill) text.Append(" fill=\"currentColor\"");
            if (s.Width > 0) text.Append(" stroke=\"currentColor\" stroke-width=\"").Append(N(s.Width)).Append('"');
            text.Append("/>");
        }
        return text.Append("</svg>").ToString();
    }

    /// <summary>The drawing's shapes; none when <paramref name="icon"/> isn't a drawing.</summary>
    public static IReadOnlyList<IconShape> Shapes(string icon) => Is(icon) ? Parse(icon) ?? [] : [];

    /// <summary>The drawing as an SVG document in a colour ("#RRGGBB"), for what can't take a brush (a tab's icon).</summary>
    public static string Colored(string icon, string hex) => icon.Replace("currentColor", hex);

    private static List<IconShape>? Parse(string svg)
    {
        XElement? root;
        try
        {
            using var reader = XmlReader.Create(new StringReader(svg), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            root = XDocument.Load(reader).Root;
        }
        catch (XmlException) { return null; }
        if (root?.Name.LocalName != "svg") return null;
        var box = ((string?)root.Attribute("viewBox") ?? "").Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        if (box.Length != 4 || Num(box[0]) != 0 || Num(box[1]) != 0 || Num(box[2]) != Size || Num(box[3]) != Size) return null;
        var shapes = new List<IconShape>();
        return Walk(root, fill: true, stroke: false, width: 1, shapes, depth: 0) ? shapes : null;
    }

    /// <summary>Adds an element's shapes, with the fill and line it inherits. False: something in it Crew doesn't draw.</summary>
    private static bool Walk(XElement e, bool fill, bool stroke, double width, List<IconShape> into, int depth)
    {
        if (depth > 8 || into.Count > MaxShapes) return false;
        // These would draw something else than the shapes say: the whole file is refused, not drawn wrong.
        if (e.Attribute("transform") is not null || e.Attribute("style") is not null || e.Attribute("class") is not null) return false;
        if ((string?)e.Attribute("fill") is { } f) fill = f.Trim() != "none";
        if ((string?)e.Attribute("stroke") is { } s) stroke = s.Trim() != "none";
        if ((string?)e.Attribute("stroke-width") is { } w)
        {
            if (Num(w) is not { } n || n is < 0 or > Size) return false;
            width = n;
        }
        double A(string name) => (string?)e.Attribute(name) is { } v ? Num(v) ?? double.NaN : 0;
        string? data;
        switch (e.Name.LocalName)
        {
            case "svg" when depth == 0:
            case "g":
                foreach (var child in e.Elements())
                    if (!Walk(child, fill, stroke, width, into, depth + 1)) return false;
                return true;
            case "title" or "desc": return true;
            case "path": data = PathData((string?)e.Attribute("d") ?? ""); break;
            case "circle": data = Ellipse(A("cx"), A("cy"), A("r"), A("r")); break;
            case "ellipse": data = Ellipse(A("cx"), A("cy"), A("rx"), A("ry")); break;
            case "rect":
                var (rx, ry) = (e.Attribute("rx") is null ? A("ry") : A("rx"), e.Attribute("ry") is null ? A("rx") : A("ry"));
                data = Rect(A("x"), A("y"), A("width"), A("height"), rx, ry);
                break;
            case "line": data = PathData(FormattableString.Invariant($"M{A("x1")} {A("y1")}L{A("x2")} {A("y2")}")); break;
            case "polyline": data = PathData("M" + (string?)e.Attribute("points")); break;
            case "polygon": data = PathData("M" + (string?)e.Attribute("points") + "Z"); break;
            default: return false;
        }
        if (data is null) return false;
        if (fill || (stroke && width > 0)) into.Add(new IconShape(data, fill, stroke ? width : 0));
        return true;
    }

    private static string? Ellipse(double cx, double cy, double rx, double ry) =>
        !(rx > 0 && ry > 0) || !double.IsFinite(cx + cy + rx + ry) ? null
            : $"M {N(cx - rx)} {N(cy)} A {N(rx)} {N(ry)} 0 1 1 {N(cx + rx)} {N(cy)} A {N(rx)} {N(ry)} 0 1 1 {N(cx - rx)} {N(cy)} Z";

    private static string? Rect(double x, double y, double w, double h, double rx, double ry)
    {
        if (!(w > 0 && h > 0 && rx >= 0 && ry >= 0) || !double.IsFinite(x + y + w + h + rx + ry)) return null;
        (rx, ry) = (Math.Min(rx, w / 2), Math.Min(ry, h / 2));
        if (rx == 0 || ry == 0) return $"M {N(x)} {N(y)} H {N(x + w)} V {N(y + h)} H {N(x)} Z";
        string Corner(double toX, double toY) => $"A {N(rx)} {N(ry)} 0 0 1 {N(toX)} {N(toY)}";
        return $"M {N(x + rx)} {N(y)} H {N(x + w - rx)} {Corner(x + w, y + ry)} V {N(y + h - ry)} {Corner(x + w - rx, y + h)} "
            + $"H {N(x + rx)} {Corner(x, y + h - ry)} V {N(y + ry)} {Corner(x + rx, y)} Z";
    }

    /// <summary>
    /// SVG path data with every command and number written out ("a2 2 0 012 2" has flags and numbers run together, which
    /// XAML's path parser refuses), or null when it isn't path data.
    /// </summary>
    private static string? PathData(string d)
    {
        var text = new StringBuilder();
        var i = 0;
        var command = '\0';
        var repeat = false;
        void Skip() { while (i < d.Length && (char.IsWhiteSpace(d[i]) || d[i] == ',')) i++; }
        double? Number()
        {
            Skip();
            var from = i;
            if (i < d.Length && d[i] is ('+' or '-')) i++;
            var dot = false;
            while (i < d.Length && (char.IsAsciiDigit(d[i]) || (d[i] == '.' && !dot))) dot |= d[i++] == '.';
            if (i < d.Length && d[i] is ('e' or 'E'))
            {
                i++;
                if (i < d.Length && d[i] is ('+' or '-')) i++;
                while (i < d.Length && char.IsAsciiDigit(d[i])) i++;
            }
            return Num(d[from..i]);
        }
        while (true)
        {
            Skip();
            if (i >= d.Length) break;
            if (char.IsAsciiLetter(d[i])) { command = d[i++]; repeat = false; }
            else if (command is '\0' or 'z' or 'Z') return null;
            else if (repeat && command is ('m' or 'M')) command = command == 'm' ? 'l' : 'L'; // more points after a move are lines
            var count = char.ToUpperInvariant(command) switch { 'M' or 'L' or 'T' => 2, 'H' or 'V' => 1, 'C' => 6, 'S' or 'Q' => 4, 'A' => 7, 'Z' => 0, _ => -1 };
            if (count < 0 || (text.Length == 0 && command is not ('m' or 'M'))) return null;
            if (text.Length > 0) text.Append(' ');
            text.Append(command);
            for (var n = 0; n < count; n++)
            {
                double? value;
                if (count == 7 && n is (3 or 4))
                {
                    Skip();
                    if (i >= d.Length || d[i] is not ('0' or '1')) return null;
                    value = d[i++] - '0';
                }
                else value = Number();
                if (value is not { } v || Math.Abs(v) > 1000) return null;
                text.Append(' ').Append(N(v));
            }
            repeat = true;
        }
        return text.Length > 0 ? text.ToString() : null;
    }

    private static double? Num(string s) =>
        double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;

    private static string N(double n) => Math.Round(n, 4).ToString("0.####", CultureInfo.InvariantCulture);
}
