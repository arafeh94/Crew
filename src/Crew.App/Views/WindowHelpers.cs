using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinRT.Interop;

namespace Crew.App.Views;

internal static partial class WindowHelpers
{
    public static void Setup(Window w, string title, int width, int height)
    {
        w.Title = title;
        // Themes use solid colours; no see-through backdrop.
        w.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "crew.ico"));
        var scale = GetDpiForWindow(WindowNative.GetWindowHandle(w)) / 96.0;
        w.AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(width * scale), (int)(height * scale)));
        if (DisplayArea.GetFromWindowId(w.AppWindow.Id, DisplayAreaFallback.Primary) is { } area)
        {
            var size = w.AppWindow.Size;
            w.AppWindow.Move(new Windows.Graphics.PointInt32(
                area.WorkArea.X + Math.Max(0, (area.WorkArea.Width - size.Width) / 2),
                area.WorkArea.Y + Math.Max(0, (area.WorkArea.Height - size.Height) / 2)));
        }
    }

    public static void BringToFront(Window w)
    {
        w.AppWindow.Show();
        if (w.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        w.Activate();
        SetForegroundWindow(WindowNative.GetWindowHandle(w));
    }

    public static Style? Style(string key) =>
        Application.Current.Resources.TryGetValue(key, out var s) ? s as Style : null;

    /// <summary>A theme brush; Crew's own colour ("Crew:" + key in App.xaml) wins over the system one.</summary>
    public static Brush Brush(string key) =>
        Application.Current.Resources.TryGetValue("Crew:" + key, out var c) && c is Brush crew ? crew
        : Application.Current.Resources.TryGetValue(key, out var b) && b is Brush brush ? brush
        : new SolidColorBrush(Colors.Gray);

    public static TextBlock Text(string text, string? style = null, string? brush = null)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        // Only set what was asked for: assigning null would wipe the theme's foreground and hide the text.
        if (style is not null && Style(style) is { } s) t.Style = s;
        if (brush is not null) t.Foreground = Brush(brush);
        return t;
    }

    // Button styles follow the current theme (Services.Theme). Set on each button (lightweight styling).

    private static SolidColorBrush Hex(string hex, byte alpha = 255)
    {
        var c = Crew.App.Services.Theme.Parse(hex);
        return new SolidColorBrush(Windows.UI.Color.FromArgb(alpha, c.R, c.G, c.B));
    }

    /// <summary>Sets a button resource. Each key must be set only once per button: WinUI throws (0x800F0902) on overwrite.</summary>
    public static void SetResource(ResourceDictionary d, string key, object value) => d[key] = value;

    private static void Paint(Button b, SolidColorBrush bg, SolidColorBrush bgHover, SolidColorBrush bgPressed,
        SolidColorBrush fg, SolidColorBrush fgHover, SolidColorBrush border, SolidColorBrush borderHover,
        SolidColorBrush? bgDisabled = null, SolidColorBrush? fgDisabled = null)
    {
        var p = Crew.App.Services.Theme.Current;
        SetResource(b.Resources, "ButtonBackground", bg);
        SetResource(b.Resources, "ButtonBackgroundPointerOver", bgHover);
        SetResource(b.Resources, "ButtonBackgroundPressed", bgPressed);
        SetResource(b.Resources, "ButtonBackgroundDisabled", bgDisabled ?? bg);
        SetResource(b.Resources, "ButtonForeground", fg);
        SetResource(b.Resources, "ButtonForegroundPointerOver", fgHover);
        SetResource(b.Resources, "ButtonForegroundPressed", fg);
        SetResource(b.Resources, "ButtonForegroundDisabled", fgDisabled ?? Hex(p.Text3));
        SetResource(b.Resources, "ButtonBorderBrush", border);
        SetResource(b.Resources, "ButtonBorderBrushPointerOver", borderHover);
        SetResource(b.Resources, "ButtonBorderBrushPressed", borderHover);
        SetResource(b.Resources, "ButtonBorderBrushDisabled", border);
        b.Background = bg;
        b.Foreground = fg;
        b.BorderBrush = border;
    }

    /// <summary>Material UI button variants.</summary>
    public enum ButtonKind { Contained, Outlined, Text }

    /// <summary>MUI "contained": filled accent, white label. Use for the one main action in a box.</summary>
    public static T Primary<T>(T b) where T : Button => Style(b, ButtonKind.Contained);

    public static T Style<T>(T b, ButtonKind kind) where T : Button
    {
        var p = Crew.App.Services.Theme.Current;
        var clear = new SolidColorBrush(Colors.Transparent);
        switch (kind)
        {
            case ButtonKind.Contained:
                var white = new SolidColorBrush(Colors.White);
                Paint(b, Hex(p.Accent), Hex(p.AccentHover), Hex(p.AccentPressed), white, new SolidColorBrush(Colors.White), Hex(p.Accent), Hex(p.AccentHover),
                    Hex(p.Accent, 0x40), new SolidColorBrush(Windows.UI.Color.FromArgb(0xA0, 255, 255, 255)));
                b.Translation = new System.Numerics.Vector3(0, 0, 8); // MUI elevation
                b.Shadow = new ThemeShadow();
                break;
            case ButtonKind.Outlined:
                Paint(b, clear, Hex(p.Accent, 0x14), Hex(p.Accent, 0x24), Hex(p.AccentText), Hex(p.AccentText), Hex(p.Accent, 0x80), Hex(p.Accent, 0xD0));
                break;
            default:
                Paint(b, clear, Hex(p.Accent, 0x14), Hex(p.Accent, 0x24), Hex(p.AccentText), Hex(p.AccentText), clear, clear);
                break;
        }
        b.CornerRadius = new CornerRadius(4);
        return b;
    }

    /// <summary>Compact-overlay glyphs used by Windows' own "keep on top" buttons (Calculator, Media Player).</summary>
    public const string EnterCompactGlyph = "\uEE49"; // MiniExpand2Mirrored
    public const string ExitCompactGlyph = "\uEE47";  // MiniContract2

    /// <summary>
    /// A title-bar caption button (like minimize/maximize/close): 46 wide, square, flat, same hover colours.
    /// </summary>
    public static Button CaptionButton(string glyph, string name, double height = 32)
    {
        var p = Crew.App.Services.Theme.Current;
        var b = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 10 },
            Width = 46,
            Height = height,
            Padding = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
            CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Top,
        };
        var clear = new SolidColorBrush(Colors.Transparent);
        Paint(b, clear, Hex(p.TabHover), Hex(p.Card), Hex(p.Text2), Hex(p.Text1), clear, clear);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, name);
        return b;
    }

    /// <summary>MUI icon button: round, no fill until hovered (name is for screen readers).</summary>
    public static Button IconButton(string glyph, string name)
    {
        var p = Crew.App.Services.Theme.Current;
        var b = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 16 },
            Width = 38,
            Height = 38,
            Padding = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
            CornerRadius = new CornerRadius(19),
        };
        var clear = new SolidColorBrush(Colors.Transparent);
        Paint(b, clear, Hex(p.Text1, 0x14), Hex(p.Text1, 0x24), Hex(p.Text2), Hex(p.Text1), clear, clear);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, name);
        return b;
    }

    /// <summary>
    /// Crew''s standard (MUI) button: icon + uppercase label. primary = contained; text = text-only; otherwise outlined.
    /// </summary>
    public static Button CrewButton(string glyph, string label, bool primary = false, bool text = false)
    {
        var b = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new FontIcon { Glyph = glyph, FontSize = 13 },
                    new TextBlock { Text = label.ToUpperInvariant(), FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, CharacterSpacing = 50 },
                },
            },
            Padding = new Thickness(14, 6, 16, 6),
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return Style(b, primary ? ButtonKind.Contained : text ? ButtonKind.Text : ButtonKind.Outlined);
    }
    public static Border Card(UIElement child) => new()
    {
        Background = Brush("CardBackgroundFillColorDefaultBrush"),
        BorderBrush = Brush("CardStrokeColorDefaultBrush"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(16),
        Child = child,
    };

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(IntPtr hwnd);
}
