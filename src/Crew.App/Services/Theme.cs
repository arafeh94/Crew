using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Crew.App.Services;

/// <summary>
/// One complete colour set. Every view takes its colours from these tokens (through Theme or the
/// resource keys Theme.Apply writes); nothing else in the app picks a colour.
/// </summary>
public sealed record Palette
{
    public required string Name { get; init; }
    public required bool Dark { get; init; }

    // Surfaces, darkest to lightest (dark themes): strip < page < card < card2. Border separates them.
    public required string Strip { get; init; }
    public required string Page { get; init; }
    public required string Card { get; init; }
    public required string Card2 { get; init; }
    public required string Border { get; init; }

    // Text: primary, secondary, muted.
    public required string Text1 { get; init; }
    public required string Text2 { get; init; }
    public required string Text3 { get; init; }

    // The one accent: main button, highlights, links, focus, toggles. OnAccent = text on an accent fill.
    public required string Accent { get; init; }
    public required string AccentHover { get; init; }
    public required string AccentPressed { get; init; }
    public required string AccentText { get; init; }
    public required string OnAccent { get; init; }

    // Status, only where something has that meaning.
    public required string Success { get; init; }
    public required string Warning { get; init; }
    public required string Critical { get; init; }
    public required string Info { get; init; }
    public required string Review { get; init; }

    // Text drawn on a status's Theme.Soft tint (pills), or on a card: the status colour lightened (dark themes) or
    // darkened (light themes) just enough to reach 4.5:1 there. Use Theme.TextOn(hex) rather than these directly.
    public required string SuccessText { get; init; }
    public required string WarningText { get; init; }
    public required string CriticalText { get; init; }
    public required string InfoText { get; init; }
    public required string ReviewText { get; init; }
}

public static class Theme
{
    public const string System = "System";

    public static readonly IReadOnlyList<Palette> All =
    [
        // Default dark: neutral greys + brand orange (from the icon).
        new()
        {
            Name = "Glance", Dark = true,
            Strip = "#141414", Page = "#1A1A1A", Card = "#222222", Card2 = "#2B2B2B", Border = "#343434",
            Text1 = "#EDEDED", Text2 = "#A3A3A3", Text3 = "#6E6E6E",
            Accent = "#C2410C", AccentHover = "#D14B13", AccentPressed = "#A8380A", AccentText = "#FF9A66", OnAccent = "#FFFFFF",
            Success = "#3CC47C", Warning = "#E8B931", Critical = "#F05252", Info = "#5EA2FF", Review = "#A78BFA",
            SuccessText = "#4CC986", WarningText = "#E8B931", CriticalText = "#F58989", InfoText = "#7BB3FF", ReviewText = "#B9A2FB",
        },
        new()
        {
            Name = "Slate", Dark = true,
            Strip = "#0F1115", Page = "#161A20", Card = "#1E232B", Card2 = "#262C36", Border = "#2E3541",
            Text1 = "#E8ECF2", Text2 = "#A4ACB9", Text3 = "#6F7887",
            Accent = "#3B82F6", AccentHover = "#5B97F8", AccentPressed = "#2F6FD8", AccentText = "#7DB0FF", OnAccent = "#FFFFFF",
            Success = "#3CC47C", Warning = "#E8B931", Critical = "#F05252", Info = "#5EA2FF", Review = "#A78BFA",
            SuccessText = "#50CA89", WarningText = "#E8B931", CriticalText = "#F58989", InfoText = "#7EB5FF", ReviewText = "#BAA5FB",
        },
        new()
        {
            Name = "Midnight", Dark = true,
            Strip = "#070B14", Page = "#0B1220", Card = "#111A2E", Card2 = "#18233B", Border = "#22304D",
            Text1 = "#E6EDF7", Text2 = "#9AA8BF", Text3 = "#62708A",
            Accent = "#8B5CF6", AccentHover = "#A07BF8", AccentPressed = "#7444E0", AccentText = "#B9A0FF", OnAccent = "#FFFFFF",
            Success = "#3DD68C", Warning = "#F5C451", Critical = "#FF6B6B", Info = "#6EA8FF", Review = "#C4B5FD",
            SuccessText = "#3DD68C", WarningText = "#F5C451", CriticalText = "#FF7A7A", InfoText = "#74ABFF", ReviewText = "#C4B5FD",
        },
        new()
        {
            Name = "Graphite", Dark = true,
            Strip = "#111111", Page = "#171717", Card = "#1F1F1F", Card2 = "#272727", Border = "#303030",
            Text1 = "#EDEDED", Text2 = "#A8A8A8", Text3 = "#707070",
            Accent = "#0D7F75", AccentHover = "#0F8F84", AccentPressed = "#0A6A62", AccentText = "#5EEAD4", OnAccent = "#FFFFFF",
            Success = "#4ADE80", Warning = "#E9B949", Critical = "#F26D6D", Info = "#60A5FA", Review = "#A78BFA",
            SuccessText = "#4ADE80", WarningText = "#E9B949", CriticalText = "#F58D8D", InfoText = "#73B0FB", ReviewText = "#B59EFB",
        },
        // Deep green-black, a jade accent with dark text on it.
        new()
        {
            Name = "Forest", Dark = true,
            Strip = "#0A100D", Page = "#0F1612", Card = "#151F1A", Card2 = "#1C2822", Border = "#26352D",
            Text1 = "#E7F0EA", Text2 = "#A2B5AA", Text3 = "#6E8277",
            Accent = "#34D399", AccentHover = "#4ADEA8", AccentPressed = "#22B884", AccentText = "#5EE3AE", OnAccent = "#04170F",
            Success = "#7BD88F", Warning = "#E9C46A", Critical = "#F2706A", Info = "#6CB8F0", Review = "#B49CF0",
            SuccessText = "#7BD88F", WarningText = "#E9C46A", CriticalText = "#F2827E", InfoText = "#6CB8F0", ReviewText = "#B49CF0",
        },
        // Aubergine surfaces, a rose accent.
        new()
        {
            Name = "Plum", Dark = true,
            Strip = "#120C16", Page = "#18111D", Card = "#211827", Card2 = "#2A1F32", Border = "#3A2B45",
            Text1 = "#F3EAF6", Text2 = "#B9A8C2", Text3 = "#85728F",
            Accent = "#C4285F", AccentHover = "#CC3468", AccentPressed = "#A82152", AccentText = "#FF8FB8", OnAccent = "#FFFFFF",
            Success = "#5FD3A0", Warning = "#F2C063", Critical = "#FF6B6B", Info = "#7AA7FF", Review = "#C9A2FF",
            SuccessText = "#5FD3A0", WarningText = "#F2C063", CriticalText = "#FF7575", InfoText = "#7AA7FF", ReviewText = "#C9A2FF",
        },
        // Deep teal-navy, a bright cyan accent with dark text on it.
        new()
        {
            Name = "Abyss", Dark = true,
            Strip = "#06111A", Page = "#091722", Card = "#0E202D", Card2 = "#142A39", Border = "#1D3849",
            Text1 = "#E2F1F7", Text2 = "#98B3C2", Text3 = "#62808F",
            Accent = "#2DD4E8", AccentHover = "#4ADDEE", AccentPressed = "#1AB8CC", AccentText = "#67E3F2", OnAccent = "#03222A",
            Success = "#4ADE9B", Warning = "#F7C35F", Critical = "#FF7070", Info = "#7FB2FF", Review = "#B79CFF",
            SuccessText = "#4ADE9B", WarningText = "#F7C35F", CriticalText = "#FF7A7A", InfoText = "#7FB2FF", ReviewText = "#B79CFF",
        },
        new()
        {
            Name = "Light", Dark = false,
            Strip = "#E9EBEF", Page = "#F5F6F8", Card = "#FFFFFF", Card2 = "#F2F4F7", Border = "#DDE1E7",
            Text1 = "#1B2230", Text2 = "#4C5566", Text3 = "#7B8494",
            Accent = "#E8622A", AccentHover = "#F0733E", AccentPressed = "#CF5520", AccentText = "#C2410C", OnAccent = "#FFFFFF",
            Success = "#1F8A52", Warning = "#A16207", Critical = "#D93A3A", Info = "#2563EB", Review = "#7C3AED",
            SuccessText = "#197143", WarningText = "#8A5406", CriticalText = "#B23030", InfoText = "#2157CF", ReviewText = "#7537DF",
        },
        new()
        {
            Name = "Paper", Dark = false,
            Strip = "#EAE4D9", Page = "#F7F4EE", Card = "#FFFDF9", Card2 = "#F3EEE6", Border = "#E4DDD1",
            Text1 = "#2B2620", Text2 = "#5E564B", Text3 = "#8A8175",
            Accent = "#2F6E5B", AccentHover = "#3A8169", AccentPressed = "#265A4A", AccentText = "#2F6E5B", OnAccent = "#FFFFFF",
            Success = "#2F7D4B", Warning = "#8A5A00", Critical = "#C9362F", Info = "#2D5DA8", Review = "#6D4BB8",
            SuccessText = "#296E42", WarningText = "#845600", CriticalText = "#B13029", InfoText = "#2D5DA8", ReviewText = "#6D4BB8",
        },
        // Light: pink-cream surfaces, a berry accent.
        new()
        {
            Name = "Blossom", Dark = false,
            Strip = "#F2E4E6", Page = "#FBF4F4", Card = "#FFFFFF", Card2 = "#F8EDEE", Border = "#EBD8DB",
            Text1 = "#2A1A20", Text2 = "#5E4A52", Text3 = "#8E7880",
            Accent = "#B4235A", AccentHover = "#C2306A", AccentPressed = "#9A1B4B", AccentText = "#A11F51", OnAccent = "#FFFFFF",
            Success = "#1E8A5A", Warning = "#A86200", Critical = "#D0342C", Info = "#2C62D6", Review = "#7A3FD0",
            SuccessText = "#176E45", WarningText = "#8F5300", CriticalText = "#B42D25", InfoText = "#2659C8", ReviewText = "#773BCF",
        },
        // Light: sand surfaces, a terracotta accent.
        new()
        {
            Name = "Dune", Dark = false,
            Strip = "#E9DFCF", Page = "#F6F0E6", Card = "#FFFCF6", Card2 = "#F1E9DB", Border = "#E0D4C0",
            Text1 = "#2A2118", Text2 = "#5C4F40", Text3 = "#8A7B68",
            Accent = "#B5482A", AccentHover = "#C25433", AccentPressed = "#9A3B21", AccentText = "#A13F24", OnAccent = "#FFFFFF",
            Success = "#3B7D3A", Warning = "#9A6400", Critical = "#C23A2E", Info = "#2F6597", Review = "#7A4AA8",
            SuccessText = "#316B30", WarningText = "#815500", CriticalText = "#AA3428", InfoText = "#2D5F8F", ReviewText = "#7446A0",
        },
    ];

    public static IEnumerable<string> Names => new[] { System }.Concat(All.Select(p => p.Name));

    public static Palette Current { get; private set; } = All[0];

    /// <summary>Resolves "System" to Glance or Light following the Windows app mode.</summary>
    public static Palette Resolve(string? name)
    {
        if (All.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } p) return p;
        var dark = Application.Current.RequestedTheme == ApplicationTheme.Dark;
        return All.First(x => x.Name == (dark ? "Glance" : "Light"));
    }

    // ---- Token helpers for views ----

    public static SolidColorBrush B(string hex, byte alpha = 255)
    {
        var c = Parse(hex);
        return new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
    }

    /// <summary>
    /// One kept brush per colour, for rows filled again and again (the Files list): <see cref="B"/> makes a new brush
    /// each call, and a fast scroll through Files made tens of thousands, each a XAML object .NET holds, which set off
    /// full garbage collections that froze the scroll. Never change the brush this returns: every row shares it.
    /// UI thread only.
    /// </summary>
    public static SolidColorBrush Shared(string hex, byte alpha = 255)
    {
        if (!SharedBrushes.TryGetValue((hex, alpha), out var brush)) SharedBrushes[(hex, alpha)] = brush = B(hex, alpha);
        return brush;
    }

    private static readonly Dictionary<(string Hex, byte Alpha), SolidColorBrush> SharedBrushes = [];

    /// <summary>
    /// The theme colour for a colour role (a meta.json "color": accent, success, warning, critical, info, review), or
    /// null for none. A widget's or handler's icon is drawn on <see cref="Soft"/> of it, in <see cref="TextOn"/> of it.
    /// </summary>
    public static string? RoleHex(string? role) => role switch
    {
        "accent" => Current.Accent,
        "success" => Current.Success,
        "warning" => Current.Warning,
        "critical" => Current.Critical,
        "info" => Current.Info,
        "review" => Current.Review,
        _ => null,
    };

    /// <summary>A soft tint of a colour for backgrounds (pills, badges, avatars).</summary>
    public static SolidColorBrush Soft(string hex) => B(hex, Current.Dark ? (byte)0x2E : (byte)0x22);

    private static readonly string[] ProjectDark = ["#5EA2FF", "#A78BFA", "#2DD4BF", "#F472B6", "#FBBF24", "#A3E635", "#FB923C", "#38BDF8"];
    private static readonly string[] ProjectLight = ["#2563EB", "#7C3AED", "#0F766E", "#BE185D", "#A16207", "#4D7C0F", "#C2410C", "#0369A1"];
    // Text on a project colour's tint (chips), index-matched to the lists above.
    private static readonly string[] ProjectDarkText = ["#7EB5FF", "#BAA5FB", "#2DD4BF", "#F68EC5", "#FBBF24", "#A3E635", "#FB9B4C", "#44C1F8"];
    private static readonly string[] ProjectLightText = ["#2157CF", "#7235DA", "#0E6D65", "#B31757", "#8A5406", "#426B0D", "#AB390B", "#03659B"];

    /// <summary>The text colour for a project colour's chip, in the current theme (any other colour is returned unchanged).</summary>
    public static string ProjectText(string projectHex)
    {
        var text = Current.Dark ? ProjectDarkText : ProjectLightText;
        foreach (var set in new[] { ProjectDark, ProjectLight })
            for (var i = 0; i < set.Length; i++)
                if (string.Equals(set[i], projectHex, StringComparison.OrdinalIgnoreCase)) return text[i];
        return projectHex;
    }

    /// <summary>
    /// The colour for text drawn on <paramref name="hex"/>'s Theme.Soft tint: the palette's *Text token for a status
    /// colour, the project text for a project colour, else the colour itself.
    /// </summary>
    public static string TextOn(string hex)
    {
        var p = Current;
        foreach (var (status, text) in new[] { (p.Success, p.SuccessText), (p.Warning, p.WarningText), (p.Critical, p.CriticalText), (p.Info, p.InfoText), (p.Review, p.ReviewText) })
            if (string.Equals(status, hex, StringComparison.OrdinalIgnoreCase)) return text;
        return ProjectText(hex);
    }

    /// <summary>Colours to choose from for a project (Settings → Projects): the theme's project colours.</summary>
    public static IReadOnlyList<string> ProjectChoices => Current.Dark ? ProjectDark : ProjectLight;

    private static string? Chosen(string name)
    {
        try
        {
            return AppHost.Instance.Settings.ProjectColors is { } map && map.TryGetValue(name, out var hex) && hex.StartsWith('#') ? hex : null;
        }
        catch (Exception) { return null; } // settings not loaded yet
    }

    /// <summary>A fixed colour per project (repo) name, the same on every run: string.GetHashCode is randomised per process.</summary>
    public static string Project(string name)
    {
        if (Chosen(name) is { } chosen) return chosen;
        return Auto(name);
    }

    /// <summary>The colour a project gets when none was chosen in Settings.</summary>
    public static string Auto(string name)
    {
        var h = 2166136261u;
        foreach (var ch in name.ToLowerInvariant()) h = (h ^ ch) * 16777619u;
        var set = Current.Dark ? ProjectDark : ProjectLight;
        return set[h % (uint)set.Length];
    }

    /// <summary>
    /// A person's colour, the same everywhere their face shows (the chats, the people picker, comments) and on every run:
    /// one of the theme's project colours picked by their name (Jira and Teams know a person by different ids, never by
    /// a different name). Fill is drawn as a <see cref="Soft"/> tint, Ink is the initials' colour on it.
    /// </summary>
    public static (string Fill, string Ink) Person(string? name)
    {
        var key = new string((name ?? "").Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        var h = 2166136261u;
        foreach (var ch in key) h = (h ^ ch) * 16777619u;
        var i = (int)(h % (uint)ProjectDark.Length);
        return Current.Dark ? (ProjectDark[i], ProjectDarkText[i]) : (ProjectLight[i], ProjectLightText[i]);
    }

    /// <summary>A due date's colour, everywhere one shows: late = critical, today = warning, later = secondary text.</summary>
    public static string Due(Crew.Core.Board.DueTone tone) => tone switch
    {
        Crew.Core.Board.DueTone.Late => Current.CriticalText,
        Crew.Core.Board.DueTone.Today => Current.WarningText,
        _ => Current.Text2,
    };

    /// <summary>Colour for a priority: high = critical, medium = warning, low = muted text.</summary>
    public static string Priority(string? priority) => priority?.ToLowerInvariant() switch
    {
        "high" or "highest" or "critical" or "blocker" => Current.Critical,
        "low" or "lowest" or "trivial" => Current.Text3,
        _ => Current.Warning,
    };

    /// <summary>Colour for an AI health rating.</summary>
    public static string Health(string health) => health switch
    {
        "critical" => Current.Critical,
        "at-risk" => Current.Warning,
        _ => Current.Success,
    };

    /// <summary>Colour for a Jira status: progress = info, review/testing = review, done = success, blocked = critical.</summary>
    public static string Status(string? status)
    {
        var s = (status ?? "").ToLowerInvariant();
        if (s.Contains("done") || s.Contains("closed") || s.Contains("resolved")) return Current.Success;
        if (s.Contains("review") || s.Contains("test") || s.Contains("qa")) return Current.Review;
        if (s.Contains("progress") || s.Contains("doing") || s.Contains("develop")) return Current.Info;
        if (s.Contains("block") || s.Contains("won't") || s.Contains("cancel")) return Current.Critical;
        return Current.Text2;
    }

    /// <summary>
    /// A status written inside a grey line (Text2): its own colour, or the main text colour for one without (Paused, To
    /// Do), whose grey would be the line's.
    /// </summary>
    public static SolidColorBrush StatusInk(string? status) =>
        Status(status) is var hex && hex == Current.Text2 ? B(Current.Text1) : B(TextOn(hex));

    /// <summary>Pill colours for a status: soft tint background, coloured text.</summary>
    public static (SolidColorBrush Back, SolidColorBrush Fore) StatusPill(string? status)
    {
        var hex = Status(status);
        return (Soft(hex), B(TextOn(hex)));
    }

    public static ElementTheme ElementTheme => Current.Dark ? ElementTheme.Dark : ElementTheme.Light;

    /// <summary>Writes the palette into the app resources (its own merged dictionary). Windows built afterwards use it.</summary>
    public static void Apply(string? name)
    {
        var p = Resolve(name);
        Current = p;
        var app = Application.Current.Resources;
        if (_dictionary is not null) app.MergedDictionaries.Remove(_dictionary);
        var r = new ResourceDictionary();
        void Set(string key, string hex, byte alpha = 255) => r[key] = B(hex, alpha);
        void SetColor(string key, string hex) => r[key] = Parse(hex);

        // Crew keys
        Set("CrewStripBackground", p.Strip);
        Set("CrewPageBackground", p.Page);
        Set("CrewDivider", p.Border);
        Set("CrewChipBackground", p.Card2);   // chips and tags are neutral
        Set("CrewChipForeground", p.Text2);

        // System keys Crew's views ask for (via WindowHelpers.Brush, "Crew:" wins)
        Set("Crew:CardBackgroundFillColorDefaultBrush", p.Card);
        Set("Crew:CardBackgroundFillColorSecondaryBrush", p.Card2);
        Set("Crew:CardStrokeColorDefaultBrush", p.Border);
        Set("Crew:TextFillColorPrimaryBrush", p.Text1);
        Set("Crew:TextFillColorSecondaryBrush", p.Text2);
        Set("Crew:TextFillColorTertiaryBrush", p.Text3);
        Set("Crew:AccentTextFillColorPrimaryBrush", p.AccentText);
        Set("Crew:SystemFillColorCriticalBrush", p.Critical);
        Set("Crew:SystemFillColorCautionBrush", p.Warning);
        Set("Crew:SystemFillColorCautionBackgroundBrush", p.Warning, p.Dark ? (byte)0x2E : (byte)0x22);
        Set("Crew:SystemFillColorSuccessBrush", p.Success);
        Set("Crew:SystemFillColorAttentionBrush", p.Info);

        // The app's accent for built-in controls (links, focus, toggles, sliders, checkboxes, selection)
        SetColor("SystemAccentColor", p.Accent);
        SetColor("SystemAccentColorLight1", p.AccentHover);
        SetColor("SystemAccentColorLight2", p.AccentText);
        SetColor("SystemAccentColorLight3", p.AccentText);
        SetColor("SystemAccentColorDark1", p.AccentPressed);
        SetColor("SystemAccentColorDark2", p.AccentPressed);
        SetColor("SystemAccentColorDark3", p.AccentPressed);
        Set("AccentFillColorDefaultBrush", p.Accent);
        Set("AccentFillColorSecondaryBrush", p.AccentHover);
        Set("AccentFillColorTertiaryBrush", p.AccentPressed);
        Set("AccentTextFillColorPrimaryBrush", p.AccentText);
        Set("AccentTextFillColorSecondaryBrush", p.AccentText);
        Set("AccentTextFillColorTertiaryBrush", p.AccentHover);
        Set("HyperlinkButtonForeground", p.AccentText);
        Set("HyperlinkButtonForegroundPointerOver", p.AccentHover);
        Set("HyperlinkButtonForegroundPressed", p.AccentPressed);
        Set("TextOnAccentFillColorPrimaryBrush", p.OnAccent);

        // Picked items in lists and tile grids (the status filters' tiles, every GridPicker): WinUI takes these from
        // the Windows accent (SystemListAccent*), not SystemAccentColor, so they came out in the OS colour (red on the
        // lead's PC). The palette's accent instead: a soft fill, the tick and the selection bar in the accent.
        var soft = p.Dark ? (byte)0x2E : (byte)0x22;
        var softer = p.Dark ? (byte)0x40 : (byte)0x30;
        var softest = p.Dark ? (byte)0x52 : (byte)0x40;
        void SetTint(string key, string hex, byte alpha)
        {
            var c = Parse(hex);
            r[key] = Windows.UI.Color.FromArgb(alpha, c.R, c.G, c.B);
        }
        SetTint("SystemListAccentLowColor", p.Accent, soft);
        SetTint("SystemListAccentMediumColor", p.Accent, softer);
        SetTint("SystemListAccentHighColor", p.Accent, softest);
        Set("SystemControlHighlightListAccentLowBrush", p.Accent, soft);
        Set("SystemControlHighlightListAccentMediumBrush", p.Accent, softer);
        Set("SystemControlHighlightListAccentHighBrush", p.Accent, softest);
        foreach (var item in new[] { "ListViewItem", "GridViewItem" })
        {
            Set(item + "BackgroundSelected", p.Accent, soft);
            Set(item + "BackgroundSelectedPointerOver", p.Accent, softer);
            Set(item + "BackgroundSelectedPressed", p.Accent, softest);
            Set(item + "SelectionIndicatorBrush", p.Accent);
            Set(item + "SelectionIndicatorPointerOverBrush", p.AccentHover);
            Set(item + "SelectionIndicatorPressedBrush", p.AccentPressed);
            Set(item + "CheckBrush", p.OnAccent);
            Set(item + "CheckBoxBrush", p.Text3);
            Set(item + "CheckBoxSelectedBrush", p.Accent);
            Set(item + "CheckBoxSelectedPointerOverBrush", p.AccentHover);
            Set(item + "CheckBoxSelectedPressedBrush", p.AccentPressed);
            Set(item + "SelectedBorderBrush", p.Accent);
            Set(item + "ForegroundSelected", p.Text1);
        }

        // Tabs
        Set("TabViewBackground", p.Strip);
        Set("TabViewItemHeaderBackgroundPointerOver", p.Card);
        Set("TabViewItemHeaderBackgroundPressed", p.Card2);
        Set("TabViewItemHeaderBackgroundSelected", p.Page);
        Set("TabViewItemHeaderBackgroundSelectedPointerOver", p.Page);
        Set("TabViewItemHeaderForeground", p.Text2);
        Set("TabViewItemHeaderForegroundPointerOver", p.Text1);
        Set("TabViewItemHeaderForegroundSelected", p.Text1);
        Set("TabViewItemIconForeground", p.Text3);
        Set("TabViewItemIconForegroundSelected", p.AccentText);
        Set("TabViewItemSeparator", p.Border);
        Set("TabViewSelectedItemBorderBrush", p.Border);
        r["TabViewItemHeaderBackground"] = new SolidColorBrush(Colors.Transparent);

        app.MergedDictionaries.Add(r);
        _dictionary = r;
    }

    private static ResourceDictionary? _dictionary;

    public static Color Parse(string hex)
    {
        hex = hex.TrimStart('#');
        return Color.FromArgb(255, Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16));
    }
}
