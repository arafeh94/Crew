using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using System.Runtime.InteropServices.WindowsRuntime;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Crew.App.Views;

/// <summary>
/// A file's icon by its type, as an IDE's file icons: the languages people know by their mark get it, drawn in its own
/// colours (Python's snakes, the TS and JS squares, React's atom for TSX and JSX, C#'s hexagon, JSON's braces, the HTML
/// and CSS shields, Markdown's M↓, pseudocode's Ψ, Figma's five shapes for .fig, a design frame for .figcraft:
/// <see cref="Mark"/>); documents a letter badge in their colour (PDF, W,
/// P, X, J2: Segoe has no such marks); the rest a Segoe Fluent glyph in the colour that tells the type at a glance. The
/// marks' colours are the languages' own (Ψ and the .figcraft frame take the theme's), the one exception to the theme's palette besides the
/// code colours (Syntax.cs). The one icon for a file everywhere: the Files tree, the changed-file rows, the tabs and the
/// search results.
/// </summary>
internal static class FileIcons
{
    /// <summary>The width every file icon takes, mark, badge or glyph, so names line up.</summary>
    public const double Width = 20;

    /// <summary>What decides a file's icon: two paths with the same key show the same icon (a row filled again keeps it).</summary>
    public static string KeyOf(string path) => $"{ExtOf(path)}|{Glyph(path)}|{Tint(path)}|{BadgeOf(path)?.Text}";

    public static FrameworkElement Icon(string path, double size = 13)
    {
        var ext = ExtOf(path);
        var side = size + 4;
        if (Theme.Current != _drawnIn) { Drawn.Clear(); Drawing.Clear(); _drawnIn = Theme.Current; }
        // A mark drawn once already: one Image on its picture, in place of the seven elements that draw it.
        if (Drawn.TryGetValue((ext, side, _scale), out var picture))
            return new Image { Source = picture, Width = Width, Height = side, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
        var art = MarkOf(ext, size);
        FrameworkElement mark = art
            ?? (BadgeOf(path) is var (text, color)
                ? Badge(text, color, size)
                : new FontIcon { Glyph = Glyph(path), FontSize = size, Foreground = Theme.B(Tint(path)), VerticalAlignment = VerticalAlignment.Center });
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        if (art is not null) DrawOnce(art, ext, side);
        return new Grid { Width = Width, VerticalAlignment = VerticalAlignment.Center, Children = { mark } };
    }

    // ------------------------------------------------------------------ each mark drawn once

    /// <summary>
    /// Each mark's picture, by type, size and the screen's scale, taken from the first one shown. Building a mark is a
    /// Viewbox, a Canvas and its shapes (Python's: two parsed paths, a rotation, two dots), about 1 ms a row: a long
    /// file tree spent most of a row's time on its icon. Every row after the first shows the picture instead.
    /// </summary>
    private static readonly Dictionary<(string Ext, double Side, double Scale), ImageSource> Drawn = [];
    /// <summary>Being drawn, or failed (not tried again); with how many tries came out empty.</summary>
    private static readonly Dictionary<(string Ext, double Side, double Scale), int> Drawing = [];
    /// <summary>The theme the pictures are in: Ψ, the .figcraft frame and the light/dark marks take its colours.</summary>
    private static Palette? _drawnIn;
    /// <summary>The screen's scale the last mark was shown at: the pictures are in its pixels.</summary>
    private static double _scale = 1;

    private static string ExtOf(string path) => System.IO.Path.GetExtension(RepoFileOps.NameOf(path)).ToLowerInvariant();

    /// <summary>Once <paramref name="mark"/> shows, take its picture for the rows after it (if none is taken yet).</summary>
    private static void DrawOnce(FrameworkElement mark, string ext, double side)
    {
        mark.Loaded += Take;

        async void Take(object sender, RoutedEventArgs e)
        {
            mark.Loaded -= Take;
            if (mark.XamlRoot is not { } root) return;
            _scale = root.RasterizationScale;
            var key = (ext, side, _scale);
            if (Drawn.ContainsKey(key) || Drawing.TryGetValue(key, out var tries) && tries < 0) return;
            Drawing[key] = -1; // taking it now
            var palette = Theme.Current;
            try
            {
                var bitmap = new RenderTargetBitmap();
                await bitmap.RenderAsync(mark);
                var pixels = (await bitmap.GetPixelsAsync()).ToArray();
                var drawn = false;
                for (var i = 3; i < pixels.Length && !drawn; i += 4) drawn = pixels[i] != 0;
                if (!drawn)
                {
                    // Not painted yet (scrolled away at once): a later row tries again, three times at most.
                    Drawing[key] = tries + 1 < 3 ? tries + 1 : -1;
                    return;
                }
                if (palette != Theme.Current) return;
                Drawn[key] = bitmap;
                Log.Write($"timing: file icon {ext} drawn once, {bitmap.PixelWidth}x{bitmap.PixelHeight} px at {_scale:0.##}x");
            }
            catch (Exception ex)
            {
                Log.Write($"file icon {ext}: picture failed, drawn each time: {ex.Message}");
            }
        }
    }

    // ------------------------------------------------------------------ the languages' own marks

    /// <summary>A language's mark, drawn on a 24-unit square scaled to the icon's size; null for a type without one.</summary>
    public static FrameworkElement? Mark(string path, double size = 13) => MarkOf(ExtOf(path), size);

    private static FrameworkElement? MarkOf(string ext, double size)
    {
        var dark = Theme.Current.Dark;
        var art = ext switch
        {
            ".py" or ".pyi" or ".pyw" => Python(),
            ".ts" or ".mts" or ".cts" => Square("#3178C6", "TS", "#FFFFFF"),
            ".js" or ".mjs" or ".cjs" => Square("#F7DF1E", "JS", "#1A1A1A"),
            ".tsx" => Atom(dark ? "#4FA3F0" : "#2F74C0"),
            ".jsx" => Atom(dark ? "#61DAFB" : "#0A7EA4"),
            ".cs" or ".csx" => Hexagon("#9B4F96", "C#"),
            ".json" or ".jsonc" => Braces(dark ? "#E8C547" : "#B08800"),
            ".html" or ".htm" or ".xhtml" => Shield("#E44D26", "M8.6 8.2 L5.6 12 L8.6 15.8 M15.4 8.2 L18.4 12 L15.4 15.8"),
            ".css" => Shield("#1572B6", Hash),
            ".scss" or ".sass" or ".less" => Shield("#CD6799", Hash),
            ".md" or ".markdown" => MarkdownMark(dark ? "#5AA9F0" : "#2F74C0"),
            ".psu" => Psi(Theme.Current.ReviewText),
            ".fig" => FigmaMark(),
            ".figcraft" => FrameMark(Theme.Current.ReviewText),
            _ => null,
        };
        if (art is null) return null;
        var side = size + 4;
        return new Viewbox { Width = side, Height = side, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, Child = art };
    }

    private const string Hash = "M10.2 7.2 L9.2 16.8 M14.8 7.2 L13.8 16.8 M7 10.2 H17.6 M6.4 13.8 H17";

    private static Canvas Art(params UIElement[] parts)
    {
        var c = new Canvas { Width = 24, Height = 24 };
        foreach (var part in parts) c.Children.Add(part);
        return c;
    }

    private static T At<T>(T e, double x, double y) where T : UIElement
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
        return e;
    }

    private static Geometry Geo(string data) => (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), data);

    private static Path Fill(string data, string color) => new() { Data = Geo(data), Fill = Theme.B(color) };

    private static Path Stroke(string data, string color, double width) => new()
    {
        Data = Geo(data), Stroke = Theme.B(color), StrokeThickness = width,
        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
    };

    private static TextBlock Letters(string text, string color, double size, double right, double bottom)
    {
        var t = new TextBlock
        {
            Text = text, FontSize = size, FontWeight = FontWeights.Bold, Foreground = Theme.B(color),
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), CharacterSpacing = -30, Width = 24 - right,
            TextAlignment = TextAlignment.Right, LineHeight = size, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        };
        Canvas.SetLeft(t, 0);
        Canvas.SetTop(t, 24 - bottom - size);
        return t;
    }

    /// <summary>TypeScript's and JavaScript's mark: their letters at the foot of a square of their colour.</summary>
    private static Canvas Square(string back, string text, string fore) => Art(
        At(new Rectangle { Width = 22, Height = 22, RadiusX = 3, RadiusY = 3, Fill = Theme.B(back) }, 1, 1),
        Letters(text, fore, 11.5, 3, 2.2));

    /// <summary>C#'s: a hexagon with its name.</summary>
    private static Canvas Hexagon(string back, string text) => Art(
        Fill("M12 1.2 L21.6 6.6 V17.4 L12 22.8 L2.4 17.4 V6.6 Z", back),
        Letters(text, "#FFFFFF", 10, 4.6, 6.6));

    /// <summary>Python's two snakes, blue over yellow, each with its eye.</summary>
    private static Canvas Python()
    {
        const string snake = "M12 1.5 C8.6 1.5 7.6 2.8 7.6 4.6 V6.6 H12.3 V7.4 H5.2 C2.9 7.4 1.5 8.9 1.5 12.1 C1.5 15.3 2.9 16.6 5 16.6 " +
                             "H6.6 V14.3 C6.6 12.6 8 11.2 9.7 11.2 H14.3 C15.7 11.2 16.4 10.4 16.4 9.1 V4.6 C16.4 2.8 15 1.5 12 1.5 Z";
        var top = Fill(snake, "#3776AB");
        var bottom = Fill(snake, "#FFD43B");
        bottom.RenderTransform = new RotateTransform { Angle = 180, CenterX = 12, CenterY = 12 };
        return Art(top, bottom, Dot(9.6, 4.2, 0.95), Dot(14.4, 19.8, 0.95));
    }

    private static Ellipse Dot(double x, double y, double r, string color = "#FFFFFF")
    {
        var e = new Ellipse { Width = r * 2, Height = r * 2, Fill = Theme.B(color) };
        Canvas.SetLeft(e, x - r);
        Canvas.SetTop(e, y - r);
        return e;
    }

    /// <summary>React's atom (TSX and JSX): three orbits and the nucleus.</summary>
    private static Canvas Atom(string color)
    {
        var parts = new List<UIElement>();
        foreach (var angle in new[] { 0.0, 60, 120 })
        {
            var orbit = new Ellipse { Width = 21, Height = 8.2, Stroke = Theme.B(color), StrokeThickness = 1.5 };
            Canvas.SetLeft(orbit, 1.5);
            Canvas.SetTop(orbit, 7.9);
            orbit.RenderTransform = new RotateTransform { Angle = angle, CenterX = 10.5, CenterY = 4.1 };
            parts.Add(orbit);
        }
        parts.Add(Dot(12, 12, 2.1, color));
        return Art([.. parts]);
    }

    /// <summary>JSON's braces.</summary>
    private static Canvas Braces(string color) => Art(
        Stroke("M9 4 C6.6 4 6.8 5.6 6.8 8 C6.8 10.4 6.2 11.6 4.4 12 C6.2 12.4 6.8 13.6 6.8 16 C6.8 18.4 6.6 20 9 20", color, 2),
        Stroke("M15 4 C17.4 4 17.2 5.6 17.2 8 C17.2 10.4 17.8 11.6 19.6 12 C17.8 12.4 17.2 13.6 17.2 16 C17.2 18.4 17.4 20 15 20", color, 2));

    /// <summary>HTML's and CSS's shield, with their sign on it.</summary>
    private static Canvas Shield(string back, string sign) => Art(
        Fill("M3 1.6 L4.7 20.3 L12 22.5 L19.3 20.3 L21 1.6 Z", back),
        Stroke(sign, "#FFFFFF", 1.9));

    /// <summary>Markdown's M↓ in a frame.</summary>
    private static Canvas MarkdownMark(string color) => Art(
        At(new Rectangle { Width = 22, Height = 14.5, RadiusX = 2.5, RadiusY = 2.5, Stroke = Theme.B(color), StrokeThickness = 1.6 }, 1, 4.75),
        Stroke("M5 15.2 V8.8 L8 12.2 L11 8.8 V15.2", color, 1.7),
        Stroke("M16 8.6 V15 M13.6 12.6 L16 15.2 L18.4 12.6", color, 1.7));

    /// <summary>Pseudocode's Ψ (for .psu) on a soft tile, in the theme's colour: pseudocode has no colour of its own.</summary>
    private static Canvas Psi(string color) => Art(
        At(new Rectangle { Width = 22, Height = 22, RadiusX = 4, RadiusY = 4, Fill = Theme.Soft(color) }, 1, 1),
        Stroke("M6.6 6 V9.6 C6.6 12.9 9 14.8 12 14.8 C15 14.8 17.4 12.9 17.4 9.6 V6 M12 4 V20", color, 2.3));

    /// <summary>Figma's mark (.fig): its five shapes in its own colours.</summary>
    private static Canvas FigmaMark() => Art(
        Fill("M12 2.4 V8.8 H8.8 A3.2 3.2 0 0 1 8.8 2.4 Z", "#F24E1E"),
        Fill("M12 2.4 H15.2 A3.2 3.2 0 0 1 15.2 8.8 H12 Z", "#FF7262"),
        Fill("M12 8.8 V15.2 H8.8 A3.2 3.2 0 0 1 8.8 8.8 Z", "#A259FF"),
        Fill("M12 15.2 H8.8 A3.2 3.2 0 0 0 8.8 21.6 A3.2 3.2 0 0 0 12 18.4 Z", "#0ACF83"),
        Dot(15.2, 12, 3.2, "#1ABCFE"));

    /// <summary>A design file's frame (.figcraft): the frame tool's # on a soft tile, in the theme's colour.</summary>
    private static Canvas FrameMark(string color) => Art(
        At(new Rectangle { Width = 22, Height = 22, RadiusX = 4, RadiusY = 4, Fill = Theme.Soft(color) }, 1, 1),
        Stroke("M9 5 V19 M15 5 V19 M5 9 H19 M5 15 H19", color, 2));

    /// <summary>
    /// A badge of one to three letters on a soft round-cornered tile of <paramref name="color"/> (a file type's, or the
    /// search's C for a class and f for a function; <paramref name="round"/>: a circle).
    /// </summary>
    public static Border Badge(string text, string color, double size = 13, bool round = false)
    {
        var height = size + 4;
        var wide = text.Length >= 3;
        return new Border
        {
            Width = round ? height : wide ? height + 3 : height,
            Height = height,
            CornerRadius = new CornerRadius(round ? height / 2 : 4),
            Background = Theme.Soft(color),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = wide ? size * 0.56 : size * 0.68,
                FontWeight = FontWeights.Bold,
                CharacterSpacing = wide ? -40 : 0,
                Foreground = Theme.B(color),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    /// <summary>The letters and colour of a type that shows a badge, or null for one that shows a glyph.</summary>
    public static (string Text, string Color)? BadgeOf(string path)
    {
        var p = Theme.Current;
        return System.IO.Path.GetExtension(RepoFileOps.NameOf(path)).ToLowerInvariant() switch
        {
            ".py" or ".pyi" or ".pyw" => ("Py", p.InfoText),
            ".js" or ".mjs" or ".cjs" => ("JS", p.WarningText),
            ".jsx" => ("JSX", p.WarningText),
            ".ts" or ".mts" or ".cts" => ("TS", p.AccentText),
            ".tsx" => ("TSX", p.AccentText),
            ".html" or ".htm" or ".xhtml" => ("<>", p.CriticalText),
            ".pdf" => ("PDF", p.CriticalText),
            ".doc" or ".docx" or ".odt" or ".rtf" => ("W", p.InfoText),
            ".ppt" or ".pptx" or ".odp" => ("P", p.CriticalText),
            ".xls" or ".xlsx" or ".ods" or ".csv" or ".tsv" => ("X", p.SuccessText),
            ".j2" or ".jinja" or ".jinja2" => ("J2", p.ReviewText),
            _ => null,
        };
    }

    /// <summary>A file's glyph by its kind: code, document, picture, sound, video, archive, data … (a badge's type too).</summary>
    public static string Glyph(string path)
    {
        var name = RepoFileOps.NameOf(path).ToLowerInvariant();
        var ext = System.IO.Path.GetExtension(name);
        if (name is "dockerfile" or "makefile" or ".gitignore" or ".gitattributes" or ".editorconfig" || name.StartsWith(".env")) return "\uE713";
        return ext switch
        {
            ".md" or ".markdown" or ".txt" or ".rst" or ".adoc" or ".doc" or ".docx" or ".odt" or ".rtf" => "\uE8A5",
            ".pdf" => "\uEA90",
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".ico" or ".svg" or ".tif" or ".tiff" or ".avif" => "\uEB9F",
            ".mp3" or ".wav" or ".ogg" or ".flac" or ".m4a" or ".aac" => "\uE8D6",
            ".mp4" or ".webm" or ".mov" or ".mkv" or ".avi" => "\uE714",
            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".tgz" or ".nupkg" or ".jar" => "\uF012",
            ".csv" or ".tsv" or ".xlsx" or ".xls" or ".ods" => "\uE80A",
            ".ppt" or ".pptx" or ".odp" => "\uE8A1",
            ".json" or ".yaml" or ".yml" or ".toml" or ".xml" or ".ini" or ".cfg" or ".conf" or ".config" or ".props" or ".csproj" or ".sln" => "\uE713",
            ".ttf" or ".otf" or ".woff" or ".woff2" => "\uE8D2",
            ".html" or ".htm" => "\uE774",
            ".exe" or ".dll" or ".so" or ".dylib" or ".bin" => "\uE7B8",
            ".sh" or ".bash" or ".zsh" or ".ps1" or ".psm1" or ".bat" or ".cmd" => "\uE756",
            "" => "\uE8A5",
            _ => "\uE943",
        };
    }

    /// <summary>A glyph's colour, from the theme, by the file's type (a badge's is its own).</summary>
    public static string Tint(string path)
    {
        if (BadgeOf(path) is var (_, color)) return color;
        var p = Theme.Current;
        var name = RepoFileOps.NameOf(path).ToLowerInvariant();
        var ext = System.IO.Path.GetExtension(name);
        if (name is "dockerfile" or "makefile") return p.InfoText;
        if (name.StartsWith('.')) return p.Text3;
        return ext switch
        {
            ".ipynb" => p.InfoText,
            ".vue" or ".svelte" => p.WarningText,
            ".css" or ".scss" or ".sass" or ".less" => p.CriticalText,
            ".json" or ".yaml" or ".yml" or ".toml" or ".xml" or ".ini" or ".cfg" or ".conf" or ".config" or ".props" or ".csproj" or ".sln" or ".lock" => p.AccentText,
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".ico" or ".svg" or ".tif" or ".tiff" or ".avif"
                or ".sh" or ".bash" or ".zsh" or ".ps1" or ".psm1" or ".bat" or ".cmd" => p.SuccessText,
            ".md" or ".markdown" or ".txt" or ".rst" or ".adoc" or "" => p.Text2,
            ".mp3" or ".wav" or ".ogg" or ".flac" or ".m4a" or ".aac" or ".mp4" or ".webm" or ".mov" or ".mkv" or ".avi"
                or ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".tgz" or ".nupkg" or ".jar" => p.ReviewText,
            ".ttf" or ".otf" or ".woff" or ".woff2" or ".exe" or ".dll" or ".so" or ".dylib" or ".bin" => p.Text3,
            _ => p.ReviewText,
        };
    }
}
