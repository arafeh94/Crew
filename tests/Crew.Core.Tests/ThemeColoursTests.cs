using System.Text.RegularExpressions;

namespace Crew.Core.Tests;

/// <summary>
/// AGENTS.md's one palette: every colour in the app comes from the theme (Theme.Current.*, Theme.B, Theme.Soft). These
/// scan src/Crew.App so WinUI's colour resources (TextFillColorPrimaryBrush and the like came out grey in a tab, as if
/// disabled) and hard-coded colours don't come back.
/// </summary>
public sealed class ThemeColoursTests
{
    private static readonly string App = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Crew.App"));

    /// <summary>
    /// The files allowed their own colours: the theme (its palettes, and the WinUI keys it writes for built-in
    /// controls), the diff view's code colours, the languages' marks on file icons, and the logo.
    /// </summary>
    private static readonly string[] Exceptions = ["Services/Theme.cs", "Services/Syntax.cs", "Views/FileIcons.cs", "Views/BuildingAnimation.cs"];

    /// <summary>A line whose colour isn't the UI's (a picture's pixels, a mask) says so with this, and why.</summary>
    private const string Marker = "// not a theme colour:";

    /// <summary>WinUI's colour resources: the Fluent text, fill and stroke brushes and the older SystemControl ones.</summary>
    internal static readonly Regex Resource = new(
        @"\b(?:TextFillColor|AccentTextFillColor|TextOnAccentFillColor|AccentFillColor|SystemFillColor|ControlFillColor|ControlAltFillColor|" +
        @"ControlStrongFillColor|ControlSolidFillColor|ControlOnImageFillColor|SubtleFillColor|CardBackgroundFillColor|" +
        @"CardStrokeColor|ControlStrokeColor|ControlStrongStrokeColor|SurfaceStrokeColor|DividerStrokeColor|FocusStrokeColor|" +
        @"LayerFillColor|LayerOnAcrylicFillColor|LayerOnMicaBaseAltFillColor|SolidBackgroundFillColor|SmokeFillColor|" +
        @"SystemControl(?:Foreground|Background|Highlight|Disabled|PageBackground|PageText|Description)|SystemBase(?:High|Medium|Low)|SystemChrome)\w*");

    /// <summary>A colour written out: "#RRGGBB" or "#AARRGGBB", an ARGB with literal channels, or a named colour.</summary>
    internal static readonly Regex Literal = new(
        @"(?<![\w&])#(?:[0-9A-Fa-f]{8}|[0-9A-Fa-f]{6})\b" +
        @"|\bColor(?:Helper)?\.FromArgb\(\s*(?!0\s*,|0x0+\s*,)[^,()]+,\s*(?:0x[0-9A-Fa-f]+|\d+)\s*,\s*(?:0x[0-9A-Fa-f]+|\d+)\s*,\s*(?:0x[0-9A-Fa-f]+|\d+)\s*\)" +
        @"|\bColors\.(?!Transparent\b)[A-Z]\w*");

    [Fact]
    public void The_app_uses_no_WinUI_colour_resources() => AssertNone(Resource,
        "WinUI colour resources: use the theme instead (Theme.B(Theme.Current.Text1), Text2, Text3, Card, Card2, Border, Accent, AccentText, Critical, Warning, Success, Info; Theme.Soft for tints).");

    [Fact]
    public void The_app_writes_out_no_colours() => AssertNone(Literal,
        $"Hard-coded colours: use the theme instead (Theme.Current.*, Theme.B, Theme.Soft). A colour that isn't the UI's (a picture's pixels) ends its line with \"{Marker} <why>\".");

    [Theory]
    [InlineData("Foreground = Brush(\"TextFillColorSecondaryBrush\")")]
    [InlineData("<TextBlock Foreground=\"{ThemeResource CardStrokeColorDefaultBrush}\" />")]
    [InlineData("Background = Brush(\"SystemControlBackgroundBaseLowBrush\")")]
    public void Resources_are_caught(string line) => Assert.Matches(Resource, line);

    [Theory]
    [InlineData("var c = \"#1F6FEB\";")]
    [InlineData("<Border Background=\"#FF202020\" />")]
    [InlineData("new SolidColorBrush(Windows.UI.Color.FromArgb(255, 18, 18, 20))")]
    [InlineData("Color.FromArgb(0x99, 0, 0, 0)")]
    [InlineData("Foreground = new SolidColorBrush(Colors.White)")]
    public void Literals_are_caught(string line) => Assert.Matches(Literal, line);

    [Theory]
    [InlineData("new SolidColorBrush(Microsoft.UI.Colors.Transparent)")]
    [InlineData("Windows.UI.Color.FromArgb(alpha, c.R, c.G, c.B)")]
    [InlineData("ClearColor = Color.FromArgb(0, 0, 0, 0)")]
    [InlineData("Text = $\"#{number}\"")]
    [InlineData("Glyph = \"&#xE74A;\"")]
    [InlineData("Foreground = Theme.B(Theme.Current.Text2)")]
    [InlineData("box.Resources[\"TextControlBorderBrush\"] = Theme.B(p.Border)")]
    public void Theme_colours_and_clear_pass(string line)
    {
        Assert.DoesNotMatch(Resource, line);
        Assert.DoesNotMatch(Literal, line);
    }

    private static void AssertNone(Regex pattern, string advice)
    {
        Assert.True(Directory.Exists(App), "src/Crew.App not found at " + App);
        var files = Directory.EnumerateFiles(App, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
            .Select(f => (Full: f, Rel: Path.GetRelativePath(App, f).Replace('\\', '/')))
            .Where(f => !f.Rel.StartsWith("bin/", StringComparison.OrdinalIgnoreCase) && !f.Rel.StartsWith("obj/", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.True(files.Count > 50, $"only {files.Count} source files found under {App}");
        var hits = new List<string>();
        foreach (var (full, rel) in files)
        {
            if (Exceptions.Contains(rel, StringComparer.OrdinalIgnoreCase)) continue;
            var lines = File.ReadAllLines(full);
            for (var i = 0; i < lines.Length; i++)
                if (!lines[i].Contains(Marker, StringComparison.Ordinal) && pattern.Match(lines[i]) is { Success: true } m)
                    hits.Add($"{rel}:{i + 1}: {m.Value}");
        }
        Assert.True(hits.Count == 0, advice + "\n" + string.Join("\n", hits));
    }
}
