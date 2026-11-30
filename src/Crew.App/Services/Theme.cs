using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Crew.App.Services;

/// <summary>A complete Crew colour set. Colours are "#RRGGBB".</summary>
public record Palette(
    string Name, bool Dark,
    string Strip, string Page, string Card, string Card2, string Divider,
    string Text1, string Text2, string Text3,
    string Accent, string AccentHover, string AccentPressed, string AccentText,
    string Chip, string ChipText,
    string Critical, string Caution, string CautionBg, string Success,
    string TabHover, string TabSeparator);

/// <summary>Crew's themes. Applied by writing Crew's colour keys into the application resources.</summary>
public static class Theme
{
    public const string System = "System";

    public static readonly IReadOnlyList<Palette> All =
    [
        // Glance: neutral dark grey, as in the glance-tile design; the default for dark mode.
        new("Glance", true, "#161616", "#1C1C1C", "#242424", "#2B2B2B", "#333333", "#F2F2F2", "#B3B3B3", "#7A7A7A",
            "#4C8DFF", "#66A0FF", "#3B7AE8", "#5EA2FF", "#1E3354", "#8DBBFF", "#F25555", "#F0A43A", "#3A2A10", "#3CC85F", "#262626", "#3D3D3D"),
        new("Slate", true, "#0F1115", "#161A20", "#1E232B", "#252B35", "#2A303A", "#E8ECF2", "#A4ACB9", "#6F7887",
            "#3B82F6", "#5B97F8", "#2F6FD8", "#6EA8FF", "#1D2A44", "#A9C7FF", "#EF5A5A", "#F2C14E", "#3A2F12", "#3CC47C", "#1A1E25", "#3A414D"),
        new("Midnight", true, "#060A12", "#0B1220", "#111A2E", "#16213A", "#1E2A44", "#E6EDF7", "#9AA8BF", "#62708A",
            "#4F8CFF", "#6EA0FF", "#3D76E6", "#7FAEFF", "#13254A", "#A8C4FF", "#FF6B6B", "#F5C451", "#33290F", "#3DD68C", "#0E1628", "#2A3756"),
        new("Graphite", true, "#111111", "#171717", "#1F1F1F", "#262626", "#2E2E2E", "#EDEDED", "#A8A8A8", "#707070",
            "#14B8A6", "#2DD4BF", "#0F9C8C", "#5EEAD4", "#123A36", "#99F6E4", "#F26D6D", "#E9B949", "#352B10", "#4ADE80", "#1B1B1B", "#3A3A3A"),
        new("Light", false, "#E6E9EF", "#F4F6F9", "#FFFFFF", "#F8FAFC", "#DDE2EA", "#1B2230", "#4C5566", "#7B8494",
            "#2563EB", "#3B74EE", "#1D4FC4", "#2563EB", "#E3ECFD", "#1D4ED8", "#D93A3A", "#9A6A00", "#FDF1D3", "#1F8A52", "#EEF1F5", "#B9C0CC"),
        new("Paper", false, "#EAE4D9", "#F7F4EE", "#FFFDF9", "#FBF8F2", "#E4DDD1", "#2B2620", "#5E564B", "#8A8175",
            "#C2410C", "#D4561F", "#A6370A", "#B23C0B", "#FBE6D7", "#9A3412", "#C9362F", "#8A5A00", "#F8EBCB", "#2F7D4B", "#F1ECE3", "#C6BCAC"),
    ];

    public static IEnumerable<string> Names => new[] { System }.Concat(All.Select(p => p.Name));

    public static Palette Current { get; private set; } = All[0];

    /// <summary>Resolves "System" to Slate or Light following the Windows app mode.</summary>
    public static Palette Resolve(string? name)
    {
        if (All.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } p) return p;
        var dark = Application.Current.RequestedTheme == ApplicationTheme.Dark;
        return All.First(x => x.Name == (dark ? "Glance" : "Light"));
    }

    /// <summary>Writes the palette into the app resources. Windows created afterwards use it.</summary>
    public static void Apply(string? name)
    {
        var p = Resolve(name);
        Current = p;
        // Crew's colours live in their own dictionary, merged after XamlControlsResources so they win.
        // Switching themes replaces that dictionary.
        var app = Application.Current.Resources;
        if (_dictionary is not null) app.MergedDictionaries.Remove(_dictionary);
        var r = new ResourceDictionary();
        void Put(string key, object value) => r[key] = value;
        void Set(string key, string hex) => Put(key, new SolidColorBrush(Parse(hex)));

        Set("CrewStripBackground", p.Strip);
        Set("CrewPageBackground", p.Page);
        Set("CrewDivider", p.Divider);
        Set("CrewChipBackground", p.Chip);
        Set("CrewChipForeground", p.ChipText);
        Set("Crew:CardBackgroundFillColorDefaultBrush", p.Card);
        Set("Crew:CardBackgroundFillColorSecondaryBrush", p.Card2);
        Set("Crew:CardStrokeColorDefaultBrush", p.Divider);
        Set("Crew:TextFillColorPrimaryBrush", p.Text1);
        Set("Crew:TextFillColorSecondaryBrush", p.Text2);
        Set("Crew:TextFillColorTertiaryBrush", p.Text3);
        Set("Crew:AccentTextFillColorPrimaryBrush", p.AccentText);
        Set("Crew:SystemFillColorCriticalBrush", p.Critical);
        Set("Crew:SystemFillColorCautionBrush", p.Caution);
        Set("Crew:SystemFillColorCautionBackgroundBrush", p.CautionBg);
        Set("Crew:SystemFillColorSuccessBrush", p.Success);
        Set("Crew:SystemFillColorAttentionBrush", p.AccentText);

        Set("TabViewBackground", p.Strip);
        Set("TabViewItemHeaderBackgroundPointerOver", p.TabHover);
        Set("TabViewItemHeaderBackgroundPressed", p.Card);
        Set("TabViewItemHeaderBackgroundSelected", p.Page);
        Set("TabViewItemHeaderBackgroundSelectedPointerOver", p.Page);
        Set("TabViewItemHeaderForeground", p.Text2);
        Set("TabViewItemHeaderForegroundPointerOver", p.Text1);
        Set("TabViewItemHeaderForegroundSelected", p.Text1);
        Set("TabViewItemIconForeground", p.Text3);
        Set("TabViewItemIconForegroundSelected", p.AccentText);
        Set("TabViewItemSeparator", p.TabSeparator);
        Set("TabViewSelectedItemBorderBrush", p.Divider);
        Put("TabViewItemHeaderBackground", new SolidColorBrush(Colors.Transparent));
        app.MergedDictionaries.Add(r);
        _dictionary = r;
    }

    private static ResourceDictionary? _dictionary;

    public static ElementTheme ElementTheme => Current.Dark ? ElementTheme.Dark : ElementTheme.Light;

    /// <summary>Pill colours (background, text) for a status, as in the glance tile.</summary>
    public static (Color Back, Color Fore) StatusPill(string? status, bool done)
    {
        var s = (status ?? "").ToLowerInvariant();
        var dark = Current.Dark;
        if (done || s.Contains("done") || s.Contains("closed") || s.Contains("resolved"))
            return dark ? (Parse("#10331C"), Parse("#3DD56D")) : (Parse("#DCF5E3"), Parse("#1B7A3A"));
        if (s.Contains("review") || s.Contains("test") || s.Contains("qa"))
            return dark ? (Parse("#2B2766"), Parse("#A9A3FF")) : (Parse("#E7E5FF"), Parse("#4B42C9"));
        if (s.Contains("progress") || s.Contains("doing") || s.Contains("develop"))
            return dark ? (Parse("#173A63"), Parse("#6CB0FF")) : (Parse("#DCEBFF"), Parse("#1D5FC2"));
        if (s.Contains("block") || s.Contains("won't") || s.Contains("cancel"))
            return dark ? (Parse("#3D1717"), Parse("#FF7A7A")) : (Parse("#FDE2E2"), Parse("#B42323"));
        return dark ? (Parse("#333333"), Parse("#D0D0D0")) : (Parse("#E8E8E8"), Parse("#404040"));
    }

    public static Color Parse(string hex)
    {
        hex = hex.TrimStart('#');
        return Color.FromArgb(255, Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16));
    }
}
