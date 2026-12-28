using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Crew.App.Services;
using WinRT.Interop;

namespace Crew.App.Views;

internal static partial class WindowHelpers
{
#if CREW_TEST
    /// <summary>What a click does, for the test copy: a card or row isn't a button Windows can press in code.</summary>
    internal static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, Action> Presses = [];
#endif

    /// <summary>Tells the test copy what a click on this does; nothing in Crew itself.</summary>
    [System.Diagnostics.Conditional("CREW_TEST")]
    internal static void Press(FrameworkElement at, Action click)
    {
#if CREW_TEST
        Presses.AddOrUpdate(at, click);
#endif
    }

    /// <summary>A Crew window is the one in front (the user is looking at Crew): open issues keep up with Jira only then.</summary>
    public static bool CrewInFront { get; private set; } = true;

    public static void Setup(Window w, string title, int width, int height)
    {
        w.Title = title;
        // Another Crew window taking over is a deactivate then an activate: the flag ends true.
        w.Activated += (_, e) => CrewInFront = e.WindowActivationState != WindowActivationState.Deactivated;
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

    /// <summary>
    /// Dragging an edge can't make <paramref name="w"/> smaller than <paramref name="width"/> × <paramref name="height"/>
    /// (at 100 %; scaled to the window's DPI each time, and cut to its screen's work area so it always fits). Windows
    /// asks through WM_GETMINMAXINFO, answered in device pixels for the monitor the window is on.
    /// </summary>
    public static void KeepMinimumSize(Window w, int width, int height)
    {
        var hwnd = WindowNative.GetWindowHandle(w);
        SubclassProc proc = (h, msg, wParam, lParam, id, data) =>
        {
            if (msg == WmGetMinMaxInfo)
            {
                try
                {
                    var scale = GetDpiForWindow(h) / 96.0;
                    int minW = (int)(width * scale), minH = (int)(height * scale);
                    if (DisplayArea.GetFromWindowId(w.AppWindow.Id, DisplayAreaFallback.Nearest) is { } area)
                    {
                        minW = Math.Min(minW, area.WorkArea.Width);
                        minH = Math.Min(minH, area.WorkArea.Height);
                    }
                    // MINMAXINFO: ptReserved, ptMaxSize, ptMaxPosition, then ptMinTrackSize (x, y).
                    Marshal.WriteInt32(lParam, 24, minW);
                    Marshal.WriteInt32(lParam, 28, minH);
                }
                catch (Exception ex) { Log.Write("window minimum size: " + ex.Message); }
            }
            return DefSubclassProc(h, msg, wParam, lParam);
        };
        KeptProcs.Add(proc); // the native side holds only a pointer: the delegate must outlive the window
        SetWindowSubclass(hwnd, proc, 1, 0);
    }

    private const uint WmGetMinMaxInfo = 0x0024;
    private static readonly List<SubclassProc> KeptProcs = [];
    private delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    /// <summary>
    /// Paints the window itself in the theme's page colour, under WinUI's page. WinUI leaves it unpainted, which shows
    /// black wherever the page isn't drawn yet: the new part after maximizing, for as long as the UI thread is busy.
    /// A brush on the window's class does nothing here (WinUI answers WM_ERASEBKGND itself), nor does a SystemBackdrop.
    /// </summary>
    public static void PaintBehindPage(Window w)
    {
        var color = Crew.App.Services.Theme.Parse(Crew.App.Services.Theme.Current.Page);
        var brush = CreateSolidBrush((uint)(color.R | color.G << 8 | color.B << 16)); // kept as long as the window, as its proc is
        void Fill(IntPtr h, IntPtr dc)
        {
            if (GetClientRect(h, out var area)) FillRect(dc, ref area, brush);
        }
        SubclassProc proc = (h, msg, wParam, lParam, id, data) =>
        {
            if (msg == WmEraseBackground)
            {
                Fill(h, wParam);
                return 1;
            }
            var result = DefSubclassProc(h, msg, wParam, lParam);
            if (msg == WmWindowPosChanged && GetDC(h) is var dc && dc != IntPtr.Zero)
            {
                Fill(h, dc);
                ReleaseDC(h, dc);
            }
            return result;
        };
        KeptProcs.Add(proc);
        SetWindowSubclass(WindowNative.GetWindowHandle(w), proc, 2, 0);
    }

    /// <summary>
    /// Keeps the window off the screen (cloaked: it's shown and draws, but isn't seen) until its first frame is drawn,
    /// so Crew starts with its page and not an empty window. <paramref name="drawn"/> runs then. A window that takes
    /// over <see cref="CloakAtMost"/> shows anyway; one that isn't shown (started to the tray) waits, cloaked, until it is.
    /// </summary>
    public static void HideUntilDrawn(Window w, Action drawn)
    {
        var hwnd = WindowNative.GetWindowHandle(w);
        Cloak(hwnd, true);
        var watching = false;
        void Watch()
        {
            if (watching || !w.AppWindow.IsVisible) return;
            watching = true;
            var started = Environment.TickCount64;
            // From its own thread: the UI thread may be what's busy.
            var limit = new Timer(_ => Cloak(hwnd, false), null, CloakAtMost, Timeout.InfiniteTimeSpan);
            var frames = 0;
            void Rendered(object? sender, RenderedEventArgs e)
            {
                if (++frames < 2) return; // the first can come before the page's own
                CompositionTarget.Rendered -= Rendered;
                limit.Dispose();
                Cloak(hwnd, false);
                Log.Write($"timing: window drawn in {Environment.TickCount64 - started} ms");
                drawn();
            }
            CompositionTarget.Rendered += Rendered;
        }
        w.AppWindow.Changed += (_, e) => { if (e.DidVisibilityChange) Watch(); };
        Watch();
    }

    private static readonly TimeSpan CloakAtMost = TimeSpan.FromSeconds(4);

    private static void Cloak(IntPtr hwnd, bool on)
    {
        var value = on ? 1 : 0;
        DwmSetWindowAttribute(hwnd, 13 /* DWMWA_CLOAK */, ref value, sizeof(int));
    }

    private const uint WmEraseBackground = 0x0014, WmWindowPosChanged = 0x0047;

    [StructLayout(LayoutKind.Sequential)]
    private struct ClientArea { public int Left, Top, Right, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint color);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hwnd, out ClientArea area);

    [DllImport("user32.dll")]
    private static extern int FillRect(IntPtr dc, ref ClientArea area, IntPtr brush);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

    /// <summary>Caption buttons (min/max/close) in the theme's colours, as tall as a tab strip in the title bar.</summary>
    public static void ThemeCaptionButtons(Window w)
    {
        var t = Crew.App.Services.Theme.Current;
        var tb = w.AppWindow.TitleBar;
        tb.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        tb.ButtonForegroundColor = Crew.App.Services.Theme.Parse(t.Text2);
        tb.ButtonHoverBackgroundColor = Crew.App.Services.Theme.Parse(t.Card);
        tb.ButtonHoverForegroundColor = Crew.App.Services.Theme.Parse(t.Text1);
        tb.ButtonPressedBackgroundColor = Crew.App.Services.Theme.Parse(t.Card);
        tb.ButtonPressedForegroundColor = Crew.App.Services.Theme.Parse(t.Text1);
        tb.ButtonInactiveForegroundColor = Crew.App.Services.Theme.Parse(t.Text3);
        tb.PreferredHeightOption = TitleBarHeightOption.Tall; // as tall as the tab strip
    }

    public static void BringToFront(Window w)
    {
#if CREW_TEST
        Crew.App.Services.UiTest.Hide(w); // a theme change's new window goes off the screen too
        w.AppWindow.Show(activateWindow: false); // the test copy never takes the keyboard
#else
        ToFront(w);
#endif
    }

    private static void ToFront(Window w)
    {
        w.AppWindow.Show();
        if (w.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        w.Activate();
        var hwnd = WindowNative.GetWindowHandle(w);
        if (SetForegroundWindow(hwnd) && GetForegroundWindow() == hwnd) return;
        // Asked from the background (a Jira link opened from the browser): Windows only lets the
        // foreground app hand over focus, so join its input queue for the switch.
        var fgThread = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero);
        var me = GetCurrentThreadId();
        if (fgThread == 0 || fgThread == me) return;
        AttachThreadInput(me, fgThread, true);
        BringWindowToTop(hwnd);
        SetForegroundWindow(hwnd);
        AttachThreadInput(me, fgThread, false);
    }

    /// <summary>
    /// The web addresses typed in an editable box, listed under it as clickable links (a text box can't hold
    /// links itself), the same way attached images are listed. Known Discord channels show by name. Updates as
    /// the text changes; hidden when there are none.
    /// </summary>
    public static UIElement LinksUnder(TextBox box)
    {
        var list = new StackPanel { Spacing = 2, Visibility = Visibility.Collapsed };
        var shown = "";
        void Render()
        {
            var urls = Crew.Core.Jira.Markup.WebAddress.Matches(box.Text).Select(m => m.Value).Distinct().ToList();
            var key = string.Join("\n", urls);
            if (key == shown) return;
            shown = key;
            list.Children.Clear();
            list.Visibility = urls.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            var channels = Crew.App.Services.AppHost.Instance.Settings.DiscordChannels;
            foreach (var url in urls)
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) continue;
                var name = channels.FirstOrDefault(c => c.Url.Trim().Equals(url, StringComparison.OrdinalIgnoreCase))?.Name;
                var link = new HyperlinkButton
                {
                    Padding = new Thickness(0),
                    Content = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        Children =
                        {
                            new FontIcon { Glyph = "\uE71B", FontSize = 12 },
                            new TextBlock { Text = name ?? url, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 420 },
                        },
                    },
                };
                link.Click += async (_, _) => await OpenLinkAsync(uri);
                list.Children.Add(link);
            }
        }
        box.TextChanged += (_, _) => Render();
        box.Loaded += (_, _) => Render();
        return list;
    }

    /// <summary>
    /// A message at the bottom of the window (<see cref="CrewToast"/>, Crew's one toast): an error
    /// (<paramref name="error"/>) in the theme's critical colour; with <paramref name="action"/> (e.g. Undo) that
    /// button. For several buttons call <see cref="CrewToast.Show"/>.
    /// </summary>
    public static void Toast(FrameworkElement anyInWindow, string text, bool error = false, (string Label, Action Run)? action = null) =>
        CrewToast.Show(anyInWindow, text, error, action is { } a ? [new CrewToast.Button(a.Label, a.Run)] : []);

    /// <summary>
    /// Opens a link, every link Crew shows (answers, issues, chats, terminals, viewers): an issue on this Jira site (or
    /// crew://open/KEY) in a Crew tab, a web page in Crew's browser (<see cref="App.OpenWebPage"/>). Ctrl held: the
    /// default browser instead. Anything not a web page (mailto:, an app's own link) goes to its app.
    /// </summary>
    public static async Task OpenLinkAsync(Uri uri)
    {
        if (CtrlHeld() && uri.Scheme is "http" or "https")
        {
            await OpenInBrowserAsync(uri);
            return;
        }
        if (Crew.Core.Issues.IssueLinks.Key(uri.ToString(), Crew.App.Services.AppHost.Instance.Settings.JiraBaseUrl) is { } key)
        {
            App.OpenIssue(key);
            return;
        }
        if (uri.Scheme is "http" or "https")
        {
            App.OpenWebPage(uri.ToString());
            return;
        }
        await Windows.System.Launcher.LaunchUriAsync(uri);
    }

    /// <summary>
    /// Whether Ctrl is down now (the click that opened a link): read from the keyboard itself, so it's right for a click
    /// in a WebView2 page (an answer's viewer, the terminal) as well as in WinUI's own text.
    /// </summary>
    public static bool CtrlHeld() => (GetAsyncKeyState(0x11 /* VK_CONTROL */) & 0x8000) != 0;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    /// <summary>Opens a page in the browser, even a Jira issue (marked so the browser extension keeps it there).</summary>
    public static async Task OpenInBrowserAsync(Uri uri)
    {
        if (Crew.Core.Issues.IssueLinks.Key(uri.ToString(), Crew.App.Services.AppHost.Instance.Settings.JiraBaseUrl) is not null && uri.Scheme != Crew.Core.Issues.IssueLinks.Scheme)
            uri = new Uri(Crew.Core.Issues.IssueLinks.ForBrowser(uri.ToString()));
        await Windows.System.Launcher.LaunchUriAsync(uri);
    }

    public static Style? Style(string key) =>
        Application.Current.Resources.TryGetValue(key, out var s) ? s as Style : null;

    /// <summary>A theme brush; Crew's own colour ("Crew:" + key in App.xaml) wins over the system one.</summary>
    public static Brush Brush(string key) =>
        Application.Current.Resources.TryGetValue("Crew:" + key, out var c) && c is Brush crew ? crew
        : Application.Current.Resources.TryGetValue(key, out var b) && b is Brush brush ? brush
        : Hex(Crew.App.Services.Theme.Current.Text2);

    public static TextBlock Text(string text, string? style = null, Brush? brush = null)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        // Only set what was asked for: assigning null would wipe the theme's foreground and hide the text.
        if (style is not null && Style(style) is { } s) t.Style = s;
        if (brush is not null) t.Foreground = brush;
        return t;
    }

    // Button styles follow the current theme (Services.Theme). Set on each button (lightweight styling).

    internal static SolidColorBrush Hex(string hex, byte alpha = 255)
    {
        var c = Crew.App.Services.Theme.Parse(hex);
        return new SolidColorBrush(Windows.UI.Color.FromArgb(alpha, c.R, c.G, c.B));
    }

    /// <summary>Sets a button resource. Each key must be set only once per button: WinUI throws (0x800F0902) on overwrite.</summary>
    public static void SetResource(ResourceDictionary d, string key, object value) => d[key] = value;

    internal static void Paint(Button b, SolidColorBrush bg, SolidColorBrush bgHover, SolidColorBrush bgPressed,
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
        // Hover lights a button at once and lets it go at once: WinUI's ~83 ms background fade left the row just
        // left still lit beside the new one (two highlights) on a quick move down a list.
        // A button loaded while hidden (Reinstall and Remove, shown on hover) has no template yet at Loaded, so the
        // fade stayed: it runs from Transparent, which is white at alpha 0, and flashed a pale grey on every hover.
        // Its first layout (SizeChanged) comes after the template.
        b.Loaded -= NoHoverFade;
        b.Loaded += NoHoverFade;
        b.SizeChanged -= NoHoverFade;
        b.SizeChanged += NoHoverFade;
        if (b.IsLoaded) NoHoverFade(b, null!);
    }

    /// <summary>Drops the button template's background fade (its root ContentPresenter's BrushTransition).</summary>
    private static void NoHoverFade(object sender, RoutedEventArgs e)
    {
        if (sender is Control c && VisualTreeHelper.GetChildrenCount(c) > 0 && VisualTreeHelper.GetChild(c, 0) is ContentPresenter cp)
            cp.BackgroundTransition = null;
    }

    /// <summary>Material UI button variants; Danger: an action that loses work (Drop, Rollback), in the critical colour.</summary>
    public enum ButtonKind { Contained, Outlined, Text, Danger }

    /// <summary>MUI "contained": filled accent, white label. Use for the one main action in a box.</summary>
    public static T Primary<T>(T b) where T : Button => Style(b, ButtonKind.Contained);

    public static T Style<T>(T b, ButtonKind kind) where T : Button
    {
        var p = Crew.App.Services.Theme.Current;
        var clear = new SolidColorBrush(Colors.Transparent);
        switch (kind)
        {
            case ButtonKind.Contained:
                Paint(b, Hex(p.Accent), Hex(p.AccentHover), Hex(p.AccentPressed), Hex(p.OnAccent), Hex(p.OnAccent), Hex(p.Accent), Hex(p.AccentHover),
                    Hex(p.Accent, 0x40), Hex(p.OnAccent, 0xA0));
                b.Translation = new System.Numerics.Vector3(0, 0, 8); // MUI elevation
                b.Shadow = new ThemeShadow();
                break;
            case ButtonKind.Danger:
                // The critical colour's tint with its text colour (4.5:1 on that tint in every theme), stronger on hover.
                var dark = p.Dark;
                Paint(b, Hex(p.Critical, dark ? (byte)0x2E : (byte)0x22), Hex(p.Critical, dark ? (byte)0x48 : (byte)0x36), Hex(p.Critical, dark ? (byte)0x60 : (byte)0x4A),
                    Hex(p.CriticalText), Hex(p.CriticalText), Hex(p.Critical, 0x80), Hex(p.CriticalText));
                break;
            case ButtonKind.Outlined:
                // Outlined = neutral: thin border, normal text; hover lifts to the raised surface.
                Paint(b, clear, Hex(p.Card2), Hex(p.Border), Hex(p.Text1), Hex(p.Text1), Hex(p.Border), Hex(p.Text3));
                break;
            default:
                Paint(b, clear, Hex(p.Card2), Hex(p.Border), Hex(p.Text2), Hex(p.Text1), clear, clear);
                break;
        }
        b.CornerRadius = new CornerRadius(4);
        return b;
    }

    // Picture-in-picture icons (Fluent picture_in_picture enter/exit), drawn as vectors: an outlined window
    // with a small filled window inside. Even-odd fill: outer edge, hole, then the small window filled again.
    private const string PipFrame = "F0 M2,3 H18 A1.5,1.5 0 0 1 19.5,4.5 V15.5 A1.5,1.5 0 0 1 18,17 H2 A1.5,1.5 0 0 1 0.5,15.5 V4.5 A1.5,1.5 0 0 1 2,3 Z M2,4.5 V15.5 H18 V4.5 Z ";
    public const string EnterCompactIcon = PipFrame + "M10,10 H16.5 V14 H10 Z";   // small window bottom-right
    public const string ExitCompactIcon = PipFrame + "M3.5,6 H10 V10 H3.5 Z";     // small window top-left
    public const string CloseIcon = "M4.3,3.2 L10,8.9 L15.7,3.2 L16.8,4.3 L11.1,10 L16.8,15.7 L15.7,16.8 L10,11.1 L4.3,16.8 L3.2,15.7 L8.9,10 L3.2,4.3 Z";

    /// <summary>A vector icon scaled to 16 px (caption-button size), coloured by the button's foreground.</summary>
    private static Viewbox Vector(string data) => new()
    {
        Width = 16,
        Height = 16,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new PathIcon { Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), data) },
    };

    /// <summary>
    /// A title-bar caption button (like minimize/maximize/close): 46 wide, square, flat, same hover colours.
    /// </summary>
    public static Button CaptionButton(string iconPath, string name, double height = 32) => CaptionButton(Vector(iconPath), name, height);

    /// <summary>A caption button with an icon of its own, such as a Segoe Fluent glyph (coloured by the button).</summary>
    public static Button CaptionButton(UIElement icon, string name, double height = 32)
    {
        var p = Crew.App.Services.Theme.Current;
        var b = new Button
        {
            Content = icon,
            Width = 46,
            Height = height,
            Padding = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
            CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Top,
            // Like the system caption buttons: never a tab stop, so opening the window doesn't
            // land keyboard focus here and draw a focus box around it.
            IsTabStop = false,
            UseSystemFocusVisuals = false,
        };
        var clear = new SolidColorBrush(Colors.Transparent);
        Paint(b, clear, Hex(p.Card), Hex(p.Card), Hex(p.Text2), Hex(p.Text1), clear, clear);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, name);
        return b;
    }

    /// <summary>Puts words on the clipboard (every menu's Copy).</summary>
    public static void CopyText(string text)
    {
        var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
        data.SetText(text);
        try { Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data); }
        catch (Exception ex) { Log.Write("copy: " + ex.Message); } // another app holds the clipboard
    }

    /// <summary>
    /// A menu's item: its words, its icon, the keys that do the same shown on its right (<paramref name="keys"/>), and
    /// off when it can't be used now. One look for every menu (the Git tab's files and changes, Run configurations,
    /// Export, the spelling fixes).
    /// </summary>
    public static MenuFlyoutItem MenuItem(string text, string glyph, Action run, string? keys = null, bool enabled = true) =>
        MenuItem(text, new FontIcon { Glyph = glyph }, run, keys, enabled);

    /// <summary>A menu's item with an icon of its own (a coloured one, Claude's, a widget button's): as the one above.</summary>
    public static MenuFlyoutItem MenuItem(string text, IconElement icon, Action run, string? keys = null, bool enabled = true)
    {
        var item = MenuItem(text, run, keys, enabled);
        item.Icon = icon;
        return item;
    }

    /// <summary>
    /// A menu's item with no icon, where a list of names says it (the branches to compare with, the Inbox's tabs and
    /// conditions, the merge button's actions): as the ones above.
    /// </summary>
    public static MenuFlyoutItem MenuItem(string text, Action run, string? keys = null, bool enabled = true)
    {
        var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
        if (keys is not null) item.KeyboardAcceleratorTextOverride = keys;
        item.Click += (_, _) => run();
        return item;
    }

    /// <summary>
    /// A menu's on/off item (the Files tab's Changed only, Hide ignored): its icon where every item has one, and an
    /// accent ✓ on the right while it's on. Not WinUI's ToggleMenuFlyoutItem: one of those makes the whole menu keep an
    /// empty tick column at the left, pushing every icon in. <paramref name="changed"/> gets the new state.
    /// </summary>
    public static MenuFlyoutItem ToggleMenuItem(string text, string glyph, bool on, Action<bool> changed)
    {
        var item = MenuItem(text, glyph, () => changed(!on), keys: on ? "\u2713" : null);
        if (on)
        {
            var tick = Theme.B(Theme.Current.Accent);
            foreach (var key in new[] { "MenuFlyoutItemKeyboardAcceleratorTextForeground", "MenuFlyoutItemKeyboardAcceleratorTextForegroundPointerOver", "MenuFlyoutItemKeyboardAcceleratorTextForegroundPressed" })
                item.Resources[key] = tick;
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(item, on ? "On" : "Off");
        return item;
    }

    /// <summary>
    /// A right-click menu's Refresh, the page's own refresh button in a menu (Home's board, the pull requests): the same
    /// circling arrows, off while the button's refresh runs.
    /// </summary>
    public static MenuFlyoutItem RefreshMenuItem(Button button, Func<Task> refresh)
    {
        var item = new MenuFlyoutItem { Text = "Refresh", Icon = new FontIcon { Glyph = "\uE72C" }, IsEnabled = button.IsEnabled };
        item.Click += async (_, _) => await refresh();
        return item;
    }

    /// <summary>
    /// A menu item for an action that loses work (Rollback, Delete, Drop): its text and icon in the critical colour,
    /// hovered and pressed too. One look for them in every menu.
    /// </summary>
    public static T Danger<T>(T item) where T : MenuFlyoutItem
    {
        var red = Crew.App.Services.Theme.B(Crew.App.Services.Theme.Current.CriticalText);
        foreach (var key in new[] { "MenuFlyoutItemForeground", "MenuFlyoutItemForegroundPointerOver", "MenuFlyoutItemForegroundPressed" })
            SetResource(item.Resources, key, red);
        item.Foreground = red;
        if (item.Icon is FontIcon icon) icon.Foreground = red;
        return item;
    }

    /// <summary>A menu with only <see cref="RefreshMenuItem"/>: a page's right-click on its empty space.</summary>
    public static MenuFlyout RefreshMenu(Button button, Func<Task> refresh)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) => { menu.Items.Clear(); menu.Items.Add(RefreshMenuItem(button, refresh)); };
        return menu;
    }

    /// <summary>MUI icon button: round, no fill until hovered (name is for screen readers).</summary>
    public static Button IconButton(string glyph, string name) => IconButton(new FontIcon { Glyph = glyph, FontSize = 16 }, name);

    /// <summary>A git branch (Octicons "git-branch", 16×16), like Jira's "Create branch".</summary>
    public static IconElement BranchIcon() => new PathIcon
    {
        Data = (Microsoft.UI.Xaml.Media.Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Microsoft.UI.Xaml.Media.Geometry),
            "M9.5 3.25a2.25 2.25 0 1 1 3 2.122V6A2.5 2.5 0 0 1 10 8.5H6a1 1 0 0 0-1 1v1.128a2.251 2.251 0 1 1-1.5 0V5.372a2.25 2.25 0 1 1 1.5 0v1.836A2.493 2.493 0 0 1 6 7h4a1 1 0 0 0 1-1v-.628A2.25 2.25 0 0 1 9.5 3.25Zm-6 0a.75.75 0 1 0 1.5 0 .75.75 0 0 0-1.5 0Zm8.25-.75a.75.75 0 1 0 0 1.5.75.75 0 0 0 0-1.5ZM4.25 12a.75.75 0 1 0 0 1.5.75.75 0 0 0 0-1.5Z"),
        Width = 16,
        Height = 16,
    };

    /// <summary>Changed files (Octicons "file-diff", 16×16): a page with + and −.</summary>
    public static IconElement ChangesIcon() => new PathIcon
    {
        Data = (Microsoft.UI.Xaml.Media.Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Microsoft.UI.Xaml.Media.Geometry),
            "M1 1.75C1 .784 1.784 0 2.75 0h7.586c.464 0 .909.184 1.237.513l2.914 2.914c.329.328.513.773.513 1.237v9.586A1.75 1.75 0 0 1 13.25 16H2.75A1.75 1.75 0 0 1 1 14.25ZM2.75 1.5a.25.25 0 0 0-.25.25v12.5c0 .138.112.25.25.25h10.5a.25.25 0 0 0 .25-.25V4.664a.25.25 0 0 0-.073-.177l-2.914-2.914a.25.25 0 0 0-.177-.073ZM8 3.25a.75.75 0 0 1 .75.75v1.5h1.5a.75.75 0 0 1 0 1.5h-1.5v1.5a.75.75 0 0 1-1.5 0V7h-1.5a.75.75 0 0 1 0-1.5h1.5V4A.75.75 0 0 1 8 3.25ZM5 11.25a.75.75 0 0 1 .75-.75h4.5a.75.75 0 0 1 0 1.5h-4.5a.75.75 0 0 1-.75-.75Z"),
        Width = 16,
        Height = 16,
    };

    /// <summary>
    /// Git (the Git tab's button): a commit on a line, a ring with a bar through it (16×16). A drawn icon: no font
    /// glyph draws git.
    /// </summary>
    public static IconElement GitIcon() => new PathIcon
    {
        Data = (Microsoft.UI.Xaml.Media.Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Microsoft.UI.Xaml.Media.Geometry),
            "M0,7.25 H4.07 A4,4 0 0 1 11.93,7.25 H16 V8.75 H11.93 A4,4 0 0 1 4.07,8.75 H0 Z M8,5.75 A2.25,2.25 0 1 0 8,10.25 A2.25,2.25 0 1 0 8,5.75 Z"),
        Width = 16,
        Height = 16,
    };

    /// <summary>
    /// Sort (the board's sort picker): an arrow pointing down beside four lines, each shorter than the one above
    /// (16×16, rounded ends). No font glyph draws this: Segoe's Sort is two arrows.
    /// </summary>
    public static IconElement SortIcon()
    {
        static string N(double v) => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        // A bar from (x0, y) to (x1, y), 1.5 thick, with round ends.
        static string Bar(double x0, double x1, double y) =>
            $"M{N(x0)},{N(y - 0.75)} H{N(x1)} A0.75,0.75 0 0 1 {N(x1)},{N(y + 0.75)} H{N(x0)} A0.75,0.75 0 0 1 {N(x0)},{N(y - 0.75)} Z ";
        var d = "F1 "
            + $"M2.25,1.75 A0.75,0.75 0 0 1 3.75,1.75 V12.2 L5.47,10.47 A0.75,0.75 0 0 1 6.53,11.53 L3.53,14.53 A0.75,0.75 0 0 1 2.47,14.53 L-0.53,11.53 A0.75,0.75 0 0 1 0.53,10.47 L2.25,12.2 Z "
            + Bar(7.75, 15.25, 2.5) + Bar(7.75, 13.25, 6.5) + Bar(7.75, 11.25, 10.5) + Bar(7.75, 9.25, 14.5);
        return new PathIcon
        {
            Data = (Microsoft.UI.Xaml.Media.Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Microsoft.UI.Xaml.Media.Geometry), d),
            Width = 16,
            Height = 16,
        };
    }

    /// <summary>
    /// Crew AI's swirl at <paramref name="size"/>, centred on the line it sits in: in the accent where it says "this is
    /// Crew AI's" (Ask AI's title, an answer's header, a follow-up), or in the text colour around it.
    /// </summary>
    public static Viewbox AiMark(double size, bool accent = false)
    {
        var icon = AiIcon();
        if (accent) ((IconElement)icon).Foreground = Crew.App.Services.Theme.B(Crew.App.Services.Theme.Current.AccentText);
        return new Viewbox { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center, Child = icon };
    }

    /// <summary>Crew AI's swirl: seven round-ended arms bending the same way out of the middle (16×16). DiffView's main.js draws it too.</summary>
    public static IconElement AiIcon()
    {
        const int arms = 7, steps = 10;
        const double half = 0.833; // half an arm's thickness
        static string N(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        var d = new System.Text.StringBuilder("F1 ");
        for (var i = 0; i < arms; i++)
        {
            var a = i * 2 * Math.PI / arms - Math.PI / 2;
            (double X, double Y) At(double r, double turn) => (8 + Math.Cos(a + turn) * r, 8 + Math.Sin(a + turn) * r);
            var (from, bend, to) = (At(1.467, 0), At(4.333, -0.1), At(6.4, 0.55)); // a quadratic curve, outlined
            var left = new List<string>();
            var right = new List<string>();
            for (var s = 0; s <= steps; s++)
            {
                double t = s / (double)steps, u = 1 - t;
                double x = u * u * from.X + 2 * u * t * bend.X + t * t * to.X, y = u * u * from.Y + 2 * u * t * bend.Y + t * t * to.Y;
                double dx = u * (bend.X - from.X) + t * (to.X - bend.X), dy = u * (bend.Y - from.Y) + t * (to.Y - bend.Y);
                var k = half / Math.Sqrt(dx * dx + dy * dy);
                left.Add($"{N(x + dy * k)},{N(y - dx * k)}");
                right.Insert(0, $"{N(x - dy * k)},{N(y + dx * k)}");
            }
            var cap = $" A{N(half)},{N(half)} 0 0 1 ";
            d.Append($"M{string.Join(" L", left)}{cap}{string.Join(" L", right)}{cap}{left[0]} Z ");
        }
        return new PathIcon
        {
            Data = (Microsoft.UI.Xaml.Media.Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Microsoft.UI.Xaml.Media.Geometry), d.ToString()),
            Width = 16,
            Height = 16,
        };
    }

    /// <summary>Claude's own spark, where Claude itself opens (Open with Claude): ten rays of two lengths from the centre, widening outwards (16×16).</summary>
    public static IconElement ClaudeIcon()
    {
        var d = new System.Text.StringBuilder("F1 ");
        static string P(double x, double y) => $"{x.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)},{y.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}";
        const int rays = 10;
        for (var i = 0; i < rays; i++)
        {
            var a = (i * 360.0 / rays + (i % 2 == 0 ? 0 : 8) - 90) * Math.PI / 180;
            var length = i % 2 == 0 ? 7.6 : 6.0;
            double cx = Math.Cos(a), cy = Math.Sin(a), px = -cy, py = cx;
            double baseR = 0, baseW = 0.35, tipW = 0.8; // rays meet in the middle and widen outwards
            var b1 = (8 + cx * baseR + px * baseW, 8 + cy * baseR + py * baseW);
            var b2 = (8 + cx * baseR - px * baseW, 8 + cy * baseR - py * baseW);
            var t1 = (8 + cx * length + px * tipW, 8 + cy * length + py * tipW);
            var t2 = (8 + cx * length - px * tipW, 8 + cy * length - py * tipW);
            d.Append($"M{P(b1.Item1, b1.Item2)} L{P(t1.Item1, t1.Item2)} L{P(t2.Item1, t2.Item2)} L{P(b2.Item1, b2.Item2)} Z ");
        }
        return new PathIcon
        {
            Data = (Microsoft.UI.Xaml.Media.Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Microsoft.UI.Xaml.Media.Geometry), d.ToString()),
            Width = 16,
            Height = 16,
        };
    }

    /// <summary>
    /// Crew AI's swirl for a busy button: Spin(true) turns it once every 1.6 s until Spin(false), which eases it back
    /// upright from wherever it is. Nothing turns with Windows animations off.
    /// </summary>
    public static (IconElement Icon, Action<bool> Spin) SpinningAiIcon(double size = 14)
    {
        var icon = AiIcon();
        icon.Width = icon.Height = size;
        var rotate = new RotateTransform();
        icon.RenderTransform = rotate;
        icon.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        var clock = new System.Diagnostics.Stopwatch();
        var turn = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = 0, To = 360, Duration = TimeSpan.FromMilliseconds(1600),
            RepeatBehavior = Microsoft.UI.Xaml.Media.Animation.RepeatBehavior.Forever,
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(turn, rotate);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(turn, "Angle");
        var spin = new Microsoft.UI.Xaml.Media.Animation.Storyboard { Children = { turn } };
        void Spin(bool on)
        {
            if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;
            if (on) { clock.Restart(); spin.Begin(); return; }
            if (!clock.IsRunning) return;
            var angle = clock.Elapsed.TotalMilliseconds % 1600 / 1600 * 360;
            clock.Reset();
            spin.Stop();
            var back = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
            {
                From = angle, To = 360, Duration = TimeSpan.FromMilliseconds(250 + (360 - angle) / 360 * 350),
                EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut },
            };
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(back, rotate);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(back, "Angle");
            var settle = new Microsoft.UI.Xaml.Media.Animation.Storyboard { Children = { back } };
            settle.Completed += (_, _) => { settle.Stop(); rotate.Angle = 0; };
            settle.Begin();
        }
        return (icon, Spin);
    }

    /// <summary>
    /// Multi-line TextBoxes take the mouse wheel even when they have nothing to scroll, so the page under the pointer
    /// stops scrolling. Watching every wheel event in the window (handled ones too): over a text box that can't
    /// scroll further that way, the page it sits in scrolls instead.
    /// </summary>
    public static void WheelPassThrough(UIElement root) =>
        root.AddHandler(UIElement.PointerWheelChangedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
        {
            if (!e.Handled || Ancestor<TextBox>(e.OriginalSource as DependencyObject) is not { } box) return;
            var point = e.GetCurrentPoint(box).Properties;
            if (point.IsHorizontalMouseWheel || point.MouseWheelDelta == 0) return;
            var delta = point.MouseWheelDelta;
            // The box's own scroller: if it can still move this way, the wheel is the box's.
            if (Descendant<ScrollViewer>(box) is { ScrollableHeight: > 0.5 } inner)
            {
                var atTop = inner.VerticalOffset <= 0.5;
                var atBottom = inner.VerticalOffset >= inner.ScrollableHeight - 0.5;
                if ((delta > 0 && !atTop) || (delta < 0 && !atBottom)) return;
            }
            if (Ancestor<ScrollViewer>(VisualTreeHelper.GetParent(box)) is not { } page || page.ScrollableHeight <= 0) return;
            page.ChangeView(null, Math.Clamp(page.VerticalOffset - delta, 0, page.ScrollableHeight), null, disableAnimation: false);
        }), handledEventsToo: true);

    private static T? Ancestor<T>(DependencyObject? node) where T : DependencyObject
    {
        for (var n = node; n is not null; n = VisualTreeHelper.GetParent(n))
            if (n is T t) return t;
        return null;
    }

    private static T? Descendant<T>(DependencyObject node) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is T t) return t;
            if (Descendant<T>(child) is { } found) return found;
        }
        return null;
    }

    /// <summary>MUI icon button around any icon (e.g. <see cref="BranchIcon"/>).</summary>
    public static Button IconButton(UIElement icon, string name)
    {
        var p = Crew.App.Services.Theme.Current;
        var b = new Button
        {
            Content = icon,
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
        NameHint(b); // an icon says little: its name shows when the pointer rests on it
        return b;
    }

    /// <summary>A toolbar's icon buttons are all this size (<see cref="ToolButton"/>).</summary>
    public const double ToolSize = 28;

    /// <summary>
    /// A small square icon button in a strip or a form's row: the Git tab's Files strip, a file's actions and the
    /// changes panel, a stash's Drop, Run configurations' list tools, Browse, Project settings' row buttons, the status
    /// menu's arrows, a code block's Copy, an issue's link ✕ and epic buttons. One shape for all of them, one size
    /// (<see cref="ToolSize"/>) unless its row is taller (<paramref name="size"/>: 30 in an issue's cards, a saved view's
    /// ⋯, a dropdown header's 32 through <see cref="TitleBarPanelButton.HeaderButton"/>); <paramref name="glyphSize"/>
    /// for a glyph that's drawn bigger or smaller than others (✕ smaller).
    /// </summary>
    public static Button ToolButton(string glyph, string name, double glyphSize = 13, double size = ToolSize) =>
        ToolButton(new FontIcon { Glyph = glyph, FontSize = glyphSize }, name, size);

    /// <summary>A <see cref="ToolButton(string, string, double, double)"/> around an icon of its own (one that changes, a face).</summary>
    public static Button ToolButton(UIElement icon, string name, double size = ToolSize)
    {
        var b = IconButton(icon, name);
        b.Width = b.Height = size;
        b.CornerRadius = new CornerRadius(6);
        return b;
    }

    /// <summary>Stops one thing among others that go on (an agent, a command): a small square at the end of its row.</summary>
    public static Button StopButton(string name)
    {
        var p = Crew.App.Services.Theme.Current;
        var b = ToolButton(new Microsoft.UI.Xaml.Shapes.Rectangle { Width = 9, Height = 9, RadiusX = 1.5, RadiusY = 1.5, Fill = Crew.App.Services.Theme.B(p.Text1) }, name, 24);
        b.Background = Crew.App.Services.Theme.B(p.Card2);
        b.BorderBrush = Crew.App.Services.Theme.B(p.Border);
        b.BorderThickness = new Thickness(1);
        b.VerticalAlignment = VerticalAlignment.Top;
        return b;
    }

    /// <summary>
    /// A picked row's mark: a soft accent tint behind the row with a bar on its left edge. A layer of its own, under the
    /// row's content (<see cref="Pressable"/> owns the row's background); hidden until its row is picked (set its
    /// Visibility). One look for the lists that keep a picked row: the Git tab's branches and pull requests, Run
    /// configurations, the widget store, and Home's deadlines for the ones waiting for you. <paramref name="radius"/>: the
    /// row's own corners; <paramref name="inset"/>: how far the bar stays from the row's top and bottom.
    /// </summary>
    public static Grid PickedMark(double radius = 6, double inset = 8)
    {
        var p = Crew.App.Services.Theme.Current;
        return new Grid
        {
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Children =
            {
                new Border { Background = Crew.App.Services.Theme.Soft(p.Accent), CornerRadius = new CornerRadius(radius) },
                new Border
                {
                    Width = 3,
                    CornerRadius = new CornerRadius(1.5),
                    Margin = new Thickness(0, inset, 0, inset),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Background = Crew.App.Services.Theme.B(p.AccentText),
                },
            },
        };
    }

    /// <summary>
    /// Wrap lines on or off (the Diff tab's toolbar, the Git tab Files' strip): one look for both, the icon in the
    /// accent while lines wrap, its name saying what a click does. <paramref name="b"/> holds a <see cref="FontIcon"/>.
    /// </summary>
    public static void ShowWrap(Button b, bool on)
    {
        var p = Crew.App.Services.Theme.Current;
        if (b.Content is FontIcon icon)
        {
            icon.Glyph = "\uE751";
            icon.Foreground = Crew.App.Services.Theme.B(on ? p.AccentText : p.Text2);
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, on ? "Don't wrap lines" : "Wrap lines");
    }

    /// <summary>
    /// A short hint shown when the pointer rests on <paramref name="e"/> (WinUI's tooltip, after its hover delay): what
    /// an icon or a block does, in a few words, kept off the page. Empty text takes it away; calling again changes it.
    /// One look everywhere: the card colour, a border, primary text.
    /// </summary>
    /// <param name="placement">Where it shows (the sidebar's, to the right); WinUI's own place when null.</param>
    public static void Hint(FrameworkElement e, string text, Microsoft.UI.Xaml.Controls.Primitives.PlacementMode? placement = null)
    {
        if (text.Length == 0)
        {
            if (ToolTipService.GetToolTip(e) is not null) ToolTipService.SetToolTip(e, null);
            return;
        }
        if (ToolTipService.GetToolTip(e) is ToolTip { Content: TextBlock shown })
        {
            shown.Text = text;
            return;
        }
        var p = Crew.App.Services.Theme.Current;
        var tip = new ToolTip
        {
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 280, FontSize = 12.5, Foreground = Crew.App.Services.Theme.B(p.Text1) },
            Background = Crew.App.Services.Theme.B(p.Card),
            BorderBrush = Crew.App.Services.Theme.B(p.Border),
        };
        if (placement is { } at) tip.Placement = at;
        ToolTipService.SetToolTip(e, tip);
    }

    /// <summary>The element's accessible name as its <see cref="Hint"/>, following the name when it changes (Code → Preview).</summary>
    public static void NameHint(FrameworkElement e)
    {
        void Show() => Hint(e, Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(e) ?? "");
        Show();
        e.RegisterPropertyChangedCallback(Microsoft.UI.Xaml.Automation.AutomationProperties.NameProperty, (_, _) => Show());
    }

    /// <summary>
    /// The app's one dropdown button (board filters, Assign card, issue header): leading icon or avatar, label,
    /// chevron right after it, sized to its content and all the same height.
    /// </summary>
    public static Button PickerButton(FrameworkElement leading, TextBlock label)
    {
        leading.VerticalAlignment = VerticalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.FontSize = 13;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.MaxWidth = 220;
        var chevron = new FontIcon { Glyph = "\uE70D", FontSize = 10, VerticalAlignment = VerticalAlignment.Center };
        return new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { leading, label, chevron } },
            Height = PickerHeight,
            MinHeight = 0,
            Padding = new Thickness(9, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    /// <summary>
    /// A (!) at the end of a row, its <paramref name="text"/> shown as a hint on hover: what a control does, kept off
    /// the page (the Git tab's Pull all branches).
    /// </summary>
    public static FontIcon HintIcon(string text)
    {
        var icon = new FontIcon
        {
            Glyph = "\uE783",
            FontSize = 16,
            Foreground = Crew.App.Services.Theme.B(Crew.App.Services.Theme.Current.Text3),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(icon, text);
        Hint(icon, text);
        return icon;
    }

    /// <summary>Every picker button's height.</summary>
    public const double PickerHeight = 30;

    /// <summary>
    /// A person's initials in a small circle of their own colour (<see cref="Crew.App.Services.Theme.Person"/>: a tint
    /// with the initials in the colour), the same for them everywhere; "?" for no one.
    /// </summary>
    public static Border Avatar(string? name, double size = 20)
    {
        var parts = (name ?? "").Split([' ', '.', '_', '-', '@'], StringSplitOptions.RemoveEmptyEntries);
        if ((name ?? "").Contains('@')) parts = parts.Take(Math.Max(1, parts.Length - 2)).ToArray(); // an email: its name part
        var initials = parts.Length == 0 ? "?" : string.Concat(parts.Take(2).Select(x => char.ToUpperInvariant(x[0])));
        var (fill, ink) = Crew.App.Services.Theme.Person(name);
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            Background = Crew.App.Services.Theme.Soft(fill),
            Child = new TextBlock
            {
                Text = initials,
                FontSize = size * 0.43,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Crew.App.Services.Theme.B(ink),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    /// <summary>
    /// A Jira status as a pill in its colour (<see cref="Crew.App.Services.Theme.StatusPill"/>): the one status pill
    /// of the issue page, its linked issues and the Activity feed. Null: hidden until <see cref="PaintStatusPill"/>
    /// gives it a status. (The Glance tile's feed keeps its own, smaller tag: its rows are 20 px high.)
    /// </summary>
    public static Border StatusPill(string? status)
    {
        var pill = new Border { CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 2, 10, 3), MinHeight = 21, VerticalAlignment = VerticalAlignment.Center };
        PaintStatusPill(pill, status);
        return pill;
    }

    /// <summary>Shows <paramref name="status"/> in a <see cref="StatusPill"/> (a linked issue's status arriving later); null hides it.</summary>
    public static void PaintStatusPill(Border pill, string? status)
    {
        if (status is null) { pill.Visibility = Visibility.Collapsed; return; }
        var (back, fore) = Crew.App.Services.Theme.StatusPill(status);
        pill.Background = back;
        pill.Child = new TextBlock
        {
            Text = status,
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = fore,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 140,
            VerticalAlignment = VerticalAlignment.Center,
        };
        pill.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// A grey line with an issue's status in it ("Bug · In Progress · 4h in status"): the status in its own colour
    /// (<c>Theme.StatusInk</c>), the rest in the line's. Called again, it changes the line in place.
    /// </summary>
    public static void ShowStatusLine(TextBlock line, string before, string status, string after)
    {
        if (line.Inlines.Count != 3)
        {
            line.Inlines.Clear();
            for (var i = 0; i < 3; i++) line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run());
        }
        void Set(int at, string text)
        {
            if (line.Inlines[at] is Microsoft.UI.Xaml.Documents.Run run && run.Text != text) run.Text = text;
        }
        Set(0, before);
        if (line.Inlines[1] is Microsoft.UI.Xaml.Documents.Run middle && (middle.Text != status || status.Length == 0))
            middle.Foreground = Crew.App.Services.Theme.StatusInk(status);
        Set(1, status);
        Set(2, after);
    }

    /// <summary>
    /// A grey pill for what isn't a status (a quoted comment, "Assigned", "+3"): the grey status tint
    /// (<c>Theme.Soft(Text2)</c>), an optional icon in Text2 and the text in Text1. Same size as <see cref="StatusPill"/>.
    /// </summary>
    public static Border NeutralPill(string? glyph, string text) => new()
    {
        CornerRadius = new CornerRadius(11),
        Background = Crew.App.Services.Theme.Soft(Crew.App.Services.Theme.Current.Text2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = NeutralPillContent(glyph, text),
    };

    /// <summary>A <see cref="NeutralPill"/>'s icon and text: also the content of a clickable one (the feed's quote).</summary>
    public static StackPanel NeutralPillContent(string? glyph, string text)
    {
        var t = Crew.App.Services.Theme.Current;
        var s = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Padding = new Thickness(glyph is null ? 10 : 9, 2, 10, 3), MinHeight = 21 };
        if (glyph is not null) s.Children.Add(new FontIcon { Glyph = glyph, FontSize = 12, Foreground = Crew.App.Services.Theme.B(t.Text2), VerticalAlignment = VerticalAlignment.Center });
        s.Children.Add(new TextBlock { Text = text, FontSize = 12, Foreground = Crew.App.Services.Theme.B(t.Text1), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        return s;
    }

    /// <summary>
    /// Crew's "are you sure?" before something that can't be undone (discarding a widget, ending a running terminal,
    /// quitting with terminals running). The safe answer is the default. True when the user picked <paramref name="yes"/>.
    /// </summary>
    public static async Task<bool> ConfirmAsync(XamlRoot root, string title, string body, string yes, string no)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = Crew.App.Services.Theme.ElementTheme,
            Title = title,
            Content = body,
            PrimaryButtonText = yes,
            CloseButtonText = no,
            // The action is the highlighted button, as in ChoiceAsync (highlighting the cancel looked like the action).
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>A widget wants to run a command (crew.terminal.run): the command as it will run, and its folder. True for Allow.</summary>
    public static async Task<bool> AllowCommandAsync(XamlRoot root, string widget, Crew.Core.Widgets.WidgetCommand command)
    {
        var p = Crew.App.Services.Theme.Current;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var body = new StackPanel { Spacing = 14 };
        body.Children.Add(new TextBlock
        {
            Text = "It runs in a Crew terminal, as you. Crew asks again only if the command changes.",
            TextWrapping = TextWrapping.Wrap, Foreground = Crew.App.Services.Theme.B(p.Text2),
        });
        body.Children.Add(new Border
        {
            Background = Crew.App.Services.Theme.B(p.Page), BorderBrush = Crew.App.Services.Theme.B(p.Border), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 9, 14, 9),
            Child = new ScrollViewer
            {
                MaxHeight = 220,
                Content = new TextBlock
                {
                    Text = command.Command, TextWrapping = TextWrapping.Wrap, FontSize = 12, IsTextSelectionEnabled = true,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"), Foreground = Crew.App.Services.Theme.B(p.Text1),
                },
            },
        });
        if (!command.Folder.Equals(home, StringComparison.OrdinalIgnoreCase))
            body.Children.Add(new TextBlock { Text = "In " + command.Folder, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Crew.App.Services.Theme.B(p.Text2) });
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = Crew.App.Services.Theme.ElementTheme,
            Title = $"Let {widget} run this command?",
            Content = body,
            PrimaryButtonText = "Allow",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>
    /// <see cref="ConfirmAsync"/> with a second answer (Save · Don't save · Cancel): Primary for <paramref name="yes"/>,
    /// Secondary for <paramref name="other"/>, None for <paramref name="no"/>.
    /// </summary>
    public static async Task<ContentDialogResult> ChoiceAsync(XamlRoot root, string title, string body, string yes, string other, string no)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = Crew.App.Services.Theme.ElementTheme,
            Title = title,
            Content = body,
            PrimaryButtonText = yes,
            SecondaryButtonText = other,
            CloseButtonText = no,
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync();
    }

    /// <summary>
    /// Crew''s standard (MUI) button: icon + uppercase label. primary = contained; text = text-only; danger = an action
    /// that loses work, in the critical colour (<see cref="InlineConfirm"/>'s yes); otherwise outlined.
    /// </summary>
    public static Button CrewButton(string glyph, string label, bool primary = false, bool text = false, bool danger = false) =>
        CrewButton(new FontIcon { Glyph = glyph, FontSize = 13, Visibility = glyph.Length > 0 ? Visibility.Visible : Visibility.Collapsed }, label, primary, text, danger);

    /// <summary>A <see cref="CrewButton(string, string, bool, bool, bool)"/> with a drawn icon (<see cref="BranchIcon"/>), sized like a glyph.</summary>
    public static Button CrewButton(IconElement icon, string label, bool primary = false, bool text = false, bool danger = false)
    {
        if (icon is not FontIcon) { icon.Width = 13; icon.Height = 13; }
        var b = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    icon,
                    new TextBlock { Text = label.ToUpperInvariant(), FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, CharacterSpacing = 50 },
                },
            },
            Padding = new Thickness(icon.Visibility == Visibility.Visible ? 14 : 16, 6, 16, 6),
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return Style(b, danger ? ButtonKind.Danger : primary ? ButtonKind.Contained : text ? ButtonKind.Text : ButtonKind.Outlined);
    }

    /// <summary>Changes a <see cref="CrewButton"/>'s icon and label in place (a button whose action changes with the state).</summary>
    /// <summary>
    /// Whole file / changes only, for a diff (the Diff tab's toolbar, a commit's diff in the Git tab): one look, its
    /// label saying what a click does. <see cref="ShowWhole"/> changes it in place.
    /// </summary>
    public static Button WholeButton(bool on)
    {
        var b = CrewButton("\uE740", "Whole file", text: true);
        ShowWhole(b, on);
        return b;
    }

    public static void ShowWhole(Button b, bool on) => Relabel(b, on ? "\uE73F" : "\uE740", on ? "Changes only" : "Whole file");

    public static void Relabel(Button b, string glyph, string label)
    {
        if (b.Content is not StackPanel { Children: [FontIcon icon, TextBlock text] }) return;
        icon.Glyph = glyph;
        var shown = glyph.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (icon.Visibility != shown)
        {
            icon.Visibility = shown; // without an icon the label is in the middle
            b.Padding = new Thickness(glyph.Length > 0 ? 14 : 16, b.Padding.Top, 16, b.Padding.Bottom);
        }
        text.Text = label.ToUpperInvariant();
    }

    /// <summary>
    /// A page's column (with a MaxWidth) for a ScrollViewer, in the middle of a wide tab. Put in the scroller by itself
    /// the column was placed by its content's width but drawn at its MaxWidth: a page with little on it sat off to the right.
    /// </summary>
    public static Grid Centred(FrameworkElement column) => new() { Children = { column } };

    // ---- Skeleton loading: grey shapes in the layout of what is coming, gently pulsing. ----

    /// <summary>Every search box's height (<see cref="SearchField"/>).</summary>
    public const double SearchHeight = 32;

    /// <summary>
    /// Crew's one search box (the board, Pull Requests, the Git tab, Settings, chats, the pickers): 32 px high, rounded,
    /// filled with the theme's card colour inside a 1 px border all round (the accent while typing), 13 px text, a
    /// muted placeholder, its magnifier inside at the left, and no WinUI underline or accent bar. The look, the height
    /// and the padding are SearchField's: callers set only the placeholder (and a width or margin). Clear shows at the
    /// right for as long as there is text, focused or not (Windows' own × shows only while the box has focus, so it's
    /// hidden). <paramref name="over"/> sit left of Clear (a key hint).
    /// </summary>
    public static Grid SearchField(TextBox box, params UIElement[] over) => SearchBox(box, pill: false, over);

    /// <summary>
    /// The search box alone at the top of a full-window page (the widget home): <see cref="SearchField"/> as a 40 px
    /// filled pill with 15 px text and no outline, a little lighter while it has the focus.
    /// </summary>
    public static Grid SearchPill(TextBox box) => SearchBox(box, pill: true, []);

    /// <summary>
    /// The one name asked for in a popup (New branch): 44 px high on the page's colour, a 1 px border all round that takes
    /// the accent while typing, as the search box's, and no WinUI underline.
    /// </summary>
    public static TextBox NameField(TextBox box)
    {
        var p = Crew.App.Services.Theme.Current;
        FlatEdge(box, Hex(p.Page), Hex(p.Page), Hex(p.Border), Hex(p.AccentText), Hex(p.Text1), Hex(p.Text3), 1);
        box.CornerRadius = new CornerRadius(6);
        box.FontSize = 14;
        box.Height = 44;
        box.Padding = new Thickness(12, 11, 12, 0);
        return box;
    }

    /// <summary>
    /// WinUI's TextBox draws its bottom edge darker (and 2 px in the accent with focus) from these: the theme's in every
    /// state instead, <paramref name="line"/> px all round.
    /// </summary>
    private static void FlatEdge(TextBox box, Brush fill, Brush lit, Brush edge, Brush focus, Brush ink, Brush muted, double line)
    {
        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver" }) box.Resources[key] = fill;
        box.Resources["TextControlBackgroundFocused"] = lit;
        foreach (var key in new[] { "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlElevationBorderBrush" }) box.Resources[key] = edge;
        foreach (var key in new[] { "TextControlBorderBrushFocused", "TextControlElevationBorderFocusedBrush" }) box.Resources[key] = focus;
        foreach (var key in new[] { "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused" }) box.Resources[key] = ink;
        foreach (var key in new[] { "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused" }) box.Resources[key] = muted;
        box.PlaceholderForeground = muted; // the default style sets its own over the resources
        box.Resources["TextControlBorderThemeThickness"] = new Thickness(line);
        box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(line);
        box.Background = fill;
        box.BorderBrush = edge; // over the style's elevation brush (its darker bottom line)
        box.BorderThickness = new Thickness(line);
    }

    private static Grid SearchBox(TextBox box, bool pill, UIElement[] over)
    {
        var height = pill ? 40 : SearchHeight;
        var line = pill ? 0 : 1; // the border
        var p = Crew.App.Services.Theme.Current;
        var fill = Crew.App.Services.Theme.B(pill ? p.Card : p.Card2);
        var lit = Crew.App.Services.Theme.B(p.Card2);
        var edge = pill ? fill : Crew.App.Services.Theme.B(p.Border);
        var focus = pill ? lit : Crew.App.Services.Theme.B(p.Accent);
        var ink = Crew.App.Services.Theme.B(p.Text1);
        var muted = Crew.App.Services.Theme.B(p.Text3);
        FlatEdge(box, fill, lit, edge, focus, ink, muted, line);
        box.CornerRadius = new CornerRadius(pill ? 20 : 6);
        box.FontSize = pill ? 15 : 13;
        box.Height = height;
        box.MinHeight = 0;
        box.VerticalAlignment = VerticalAlignment.Center;

        var icon = new FontIcon
        {
            Glyph = "\uE721",
            FontSize = pill ? 14 : 12,
            Margin = new Thickness(pill ? 15 : 11, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = muted,
            IsHitTestVisible = false,
        };
        var clear = Style(new Button
        {
            Content = new TextBlock { Text = "CLEAR", FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, CharacterSpacing = 50 },
            Padding = new Thickness(8, 0, 8, 1),
            Height = 22,
            MinHeight = 0,
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
        }, ButtonKind.Outlined);
        if (pill) clear.CornerRadius = new CornerRadius(11);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(clear, "Clear");
        clear.Click += (_, _) => { box.Text = ""; box.Focus(FocusState.Programmatic); };
        void ShowClear() => clear.Visibility = box.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) => ShowClear();
        ShowClear();

        // The text stops where what lies over the box starts.
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(0, 0, pill ? 10 : 5, 0), // clear of the pill's round end
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var e in over) right.Children.Add(e);
        right.Children.Add(clear);
        // The text sits in the middle of the 32 px (1 px border, 13 px text's line; a pill's 40 px, 15 px text's), after
        // the magnifier.
        void Fit() => box.Padding = new Thickness(pill ? 38 : 31, pill ? 10 : 6, right.ActualWidth > 0 ? right.ActualWidth + (pill ? 17 : 12) : 10, 0);
        Fit();
        right.SizeChanged += (_, _) => Fit();
        box.Loaded += (_, _) => HideOwnClear(box);
        box.GotFocus += (_, _) => HideOwnClear(box); // loaded while hidden: it had no template then
        box.TextChanged += (_, _) => HideOwnClear(box); // focused as it was first shown (the widget home): none then either
        return new Grid { Height = height, VerticalAlignment = VerticalAlignment.Center, Children = { box, icon, right } };
    }

    /// <summary>Takes away the × Windows puts in a text box with focus (its template shows it by Visibility, so it gets no width).</summary>
    internal static void HideOwnClear(DependencyObject node)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is Button { Name: "DeleteButton" } own)
            {
                own.MinWidth = 0;
                own.Width = 0;
                own.Opacity = 0; // its × is drawn past a button with no width
                own.IsHitTestVisible = false;
                return;
            }
            HideOwnClear(child);
        }
    }

    /// <summary>
    /// Crew's one button with a chevron joined on its right (Merge, Build with {agent}, Clock in · Office): the button
    /// runs the remembered choice its label names, the chevron opens the choices (and actions) that go with it.
    /// Returns the pair, and the chevron to open them at.
    /// </summary>
    /// <param name="stretch">The button takes the row's width; the chevron keeps its own.</param>
    /// <param name="fitLabel">
    /// Label only (no icon), scaled to fill the button: smaller for a long label, bigger for a short one (up to 18 px
    /// tall), never changing the button's size.
    /// </param>
    public static (Grid Root, Button Arrow) SplitButton(Button main, string arrowName, bool primary, bool stretch = false,
        bool fitLabel = false, double arrowWidth = 34)
    {
        // Before its style applies a button reads no corners: Crew's are 4 (the pair would come out square).
        var corner = main.CornerRadius == default ? new CornerRadius(4) : main.CornerRadius;
        main.CornerRadius = new CornerRadius(corner.TopLeft, 0, 0, corner.BottomLeft);
        if (fitLabel && main.Content is StackPanel look && look.Children.OfType<TextBlock>().FirstOrDefault() is { } text)
        {
            look.Children.Clear();
            main.Padding = new Thickness(12, 6, 12, 6);
            main.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            main.VerticalAlignment = VerticalAlignment.Stretch;
            main.Content = new Viewbox
            {
                Child = text,
                Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
                StretchDirection = StretchDirection.Both,
                Height = 18,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        var arrow = CrewButton("", "", primary: primary);
        arrow.Content = new FontIcon { Glyph = "\uE70D", FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        arrow.CornerRadius = new CornerRadius(0, corner.TopRight, corner.BottomRight, 0);
        arrow.Padding = new Thickness(0);
        arrow.Width = arrowWidth;
        arrow.MinHeight = main.MinHeight;
        arrow.VerticalAlignment = VerticalAlignment.Stretch;
        arrow.HorizontalContentAlignment = HorizontalAlignment.Center;
        arrow.VerticalContentAlignment = VerticalAlignment.Center;
        arrow.Margin = new Thickness(1, 0, 0, 0);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(arrow, arrowName);
        // One button: the chevron is off (and looks it) whenever the button is, e.g. Build with an empty box.
        arrow.IsEnabled = main.IsEnabled;
        main.IsEnabledChanged += (_, _) => arrow.IsEnabled = main.IsEnabled;
        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = stretch ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (stretch) main.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(arrow, 1);
        root.Children.Add(main);
        root.Children.Add(arrow);
        return (root, arrow);
    }

    /// <summary>
    /// A choice in a chevron menu (Merge's methods, Clock in's places): its icon and name, and the chosen one on a
    /// highlighted row with the accent bar on its left and a check on its right (Designs/crew-clock, frame 2).
    /// </summary>
    public static MenuFlyoutItem ChoiceItem(string text, IconElement? icon, bool chosen)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = icon, Template = ChoiceTemplate(chosen, icon is not null) };
        if (chosen) Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, text + ", chosen");
        return item;
    }

    private static readonly Dictionary<string, ControlTemplate> ChoiceTemplates = [];

    /// <summary>
    /// The choice row's look in the theme's colours: one template per theme and state, shared by every row. Without an
    /// icon it keeps no room for one, so its text lines up with the menu's plain items (Merge's Open with Claude).
    /// </summary>
    private static ControlTemplate ChoiceTemplate(bool chosen, bool icon)
    {
        var p = Crew.App.Services.Theme.Current;
        static string Argb(string hex, int alpha) => "#" + alpha.ToString("X2") + hex.TrimStart('#')[^6..];
        var key = $"{chosen}|{icon}|{p.Accent}|{p.Text1}";
        if (ChoiceTemplates.TryGetValue(key, out var kept)) return kept;
        var xaml = $$"""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="MenuFlyoutItem">
              <Grid Margin="4,1,4,1" Height="34" CornerRadius="4" Background="{{(chosen ? Argb(p.Text1, 0x16) : "Transparent")}}">
                <VisualStateManager.VisualStateGroups>
                  <VisualStateGroup x:Name="CommonStates">
                    <VisualState x:Name="Normal"/>
                    <VisualState x:Name="PointerOver"><VisualState.Setters><Setter Target="Hover.Opacity" Value="1"/></VisualState.Setters></VisualState>
                    <VisualState x:Name="Pressed"><VisualState.Setters><Setter Target="Hover.Opacity" Value="1"/></VisualState.Setters></VisualState>
                    <VisualState x:Name="Disabled"><VisualState.Setters><Setter Target="Body.Opacity" Value="0.45"/></VisualState.Setters></VisualState>
                  </VisualStateGroup>
                </VisualStateManager.VisualStateGroups>
                <Border x:Name="Hover" Background="{{Argb(p.Text1, 0x10)}}" CornerRadius="4" Opacity="0"/>
                <Border Width="3" Height="14" CornerRadius="1.5" HorizontalAlignment="Left" Background="{{Argb(p.Accent, 0xFF)}}"
                        Visibility="{{(chosen ? "Visible" : "Collapsed")}}"/>
                <Grid x:Name="Body" Padding="{{(icon ? "12" : "8")}},0,10,0" ColumnSpacing="{{(icon ? "12" : "0")}}">
                  <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="{{(icon ? "16" : "0")}}"/>
                    <ColumnDefinition Width="*"/>
                    <ColumnDefinition Width="Auto"/>
                  </Grid.ColumnDefinitions>
                  <Viewbox Width="16" Height="16" VerticalAlignment="Center" Visibility="{{(icon ? "Visible" : "Collapsed")}}">
                    <ContentPresenter Content="{TemplateBinding Icon}" Foreground="{{Argb(p.Text1, 0xFF)}}"/>
                  </Viewbox>
                  <TextBlock Grid.Column="1" Text="{TemplateBinding Text}" FontSize="14" VerticalAlignment="Center"
                             Foreground="{{Argb(p.Text1, 0xFF)}}"/>
                  <FontIcon Grid.Column="2" Glyph="&#xE73E;" FontSize="12" Margin="16,0,0,0" VerticalAlignment="Center"
                            Foreground="{{Argb(p.Text1, 0xFF)}}" Visibility="{{(chosen ? "Visible" : "Collapsed")}}"/>
                </Grid>
              </Grid>
            </ControlTemplate>
            """;
        return ChoiceTemplates[key] = (ControlTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(xaml);
    }

    /// <summary>A control with its caption above it (Expected by, Reason, First day).</summary>
    public static FrameworkElement Field(string label, UIElement control)
    {
        var caption = new TextBlock { Text = label, FontSize = 12, Foreground = Crew.App.Services.Theme.B(Crew.App.Services.Theme.Current.Text2) };
        return new StackPanel { Spacing = 4, Children = { caption, control } };
    }

    /// <summary>Crew's date box: a calendar that drops down, weeks starting on Monday.</summary>
    public static CalendarDatePicker DateBox(string placeholder, double minWidth = 0) => new()
    {
        PlaceholderText = placeholder,
        MinWidth = minWidth,
        FirstDayOfWeek = Windows.Globalization.DayOfWeek.Monday,
    };

    /// <summary>One pulsing placeholder block.</summary>
    public static Border Bone(double width, double height, double radius = 4)
    {
        var p = Crew.App.Services.Theme.Current;
        var b = new Border
        {
            Height = height,
            CornerRadius = new CornerRadius(radius),
            Background = Hex(p.Text3, (byte)(p.Dark ? 0x38 : 0x2A)),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        if (width > 0) b.Width = width; else b.HorizontalAlignment = HorizontalAlignment.Stretch;
        Pulse(b);
        return b;
    }

    private static void Pulse(UIElement e)
    {
        var anim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = 0.45,
            To = 1,
            Duration = new Duration(TimeSpan.FromMilliseconds(850)),
            AutoReverse = true,
            RepeatBehavior = Microsoft.UI.Xaml.Media.Animation.RepeatBehavior.Forever,
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.SineEase(),
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(anim, e);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(anim, "Opacity");
        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard { Children = { anim } };
        if (e is FrameworkElement fe)
        {
            fe.Loaded += (_, _) => sb.Begin();
            fe.Unloaded += (_, _) => sb.Stop(); // a forever animation on a skeleton that's gone kept ticking every frame
        }
    }

    /// <summary>Text-like lines: full widths with a shorter last line.</summary>
    public static StackPanel SkeletonLines(int lines, double lineHeight = 12, double lastWidth = 0.6)
    {
        var panel = new StackPanel { Spacing = 8 };
        for (var i = 0; i < lines; i++)
        {
            var bone = Bone(0, lineHeight);
            if (i == lines - 1 && lines > 1) bone.Margin = new Thickness(0, 0, 0, 0);
            panel.Children.Add(i == lines - 1 && lines > 1
                ? new Grid { ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(lastWidth, GridUnitType.Star) }, new ColumnDefinition { Width = new GridLength(1 - lastWidth, GridUnitType.Star) } }, Children = { bone } }
                : bone);
        }
        return panel;
    }

    /// <summary>Placeholder cards (e.g. action cards while the AI works).</summary>
    public static StackPanel SkeletonCards(int count)
    {
        var panel = new StackPanel { Spacing = 10 };
        for (var i = 0; i < count; i++)
        {
            var inner = new StackPanel { Spacing = 8 };
            inner.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Bone(90, 14), Bone(70, 14), Bone(40, 14) } });
            inner.Children.Add(SkeletonLines(2, 11, 0.7));
            panel.Children.Add(new Border
            {
                Padding = new Thickness(12),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                BorderBrush = Brush("CrewDivider"),
                Child = inner,
            });
        }
        return panel;
    }

    /// <summary>A settings-like form: title, then section cards with labelled fields.</summary>
    public static UIElement SkeletonForm()
    {
        var panel = new StackPanel { Spacing = 24, Padding = new Thickness(24, 16, 24, 24) };
        panel.Children.Add(Bone(160, 28, 6));
        foreach (var fields in new[] { 4, 3, 5 })
        {
            var section = new StackPanel { Spacing = 14 };
            section.Children.Add(Bone(120, 20, 5));
            for (var i = 0; i < fields; i++)
                section.Children.Add(new StackPanel { Spacing = 6, Children = { Bone(140, 12), Bone(0, 32, 6) } });
            panel.Children.Add(Card(section));
        }
        return new ScrollViewer { Content = panel };
    }

    /// <summary>
    /// AI text with highlights: **important** in the info colour (blue), !!urgent!! in the warning colour (yellow).
    /// </summary>
    public static TextBlock Highlighted(string text, string style = "BodyTextBlockStyle", Brush? brush = null)
    {
        var t = new TextBlock { TextWrapping = TextWrapping.Wrap };
        if (Style(style) is { } s) t.Style = s;
        if (brush is not null) t.Foreground = brush;
        var p = Crew.App.Services.Theme.Current;
        foreach (var (piece, level) in Crew.Core.Ai.Highlights.Parse(text))
        {
            var run = new Microsoft.UI.Xaml.Documents.Run { Text = piece };
            if (level != Crew.Core.Ai.Highlights.Level.None)
            {
                run.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                // important = blue (info), urgent / negative sentiment = yellow (warning)
                run.Foreground = Hex(level == Crew.Core.Ai.Highlights.Level.Urgent ? p.Warning : p.Info);
            }
            t.Inlines.Add(run);
        }
        return t;
    }

    /// <summary>
    /// A scrolling column under a fixed header: content scrolling up goes under rounded corners (lined up with the
    /// cards' sides), instead of a hard cut. The sides become a margin so the corners meet the cards. No shadow:
    /// a gradient over the content looked like a broken edge from a distance.
    /// </summary>
    public static Border SoftScroll(ScrollViewer scroll, double left, double top, double right, double bottom)
    {
        // The scrollbar gets its own lane right of the cards instead of being drawn over their edge; the column
        // keeps the same outer width (the lane comes out of the right margin).
        const double Lane = 14;
        // The space under the content is part of what scrolls: as padding it stayed below the scrolling area, so
        // cards were cut off above a blank band.
        scroll.Padding = new Thickness(0, top, Lane, 0);
        if (scroll.Content is FrameworkElement content)
            content.Margin = new Thickness(content.Margin.Left, content.Margin.Top, content.Margin.Right, content.Margin.Bottom + bottom);
        return new Border
        {
            Margin = new Thickness(left, 0, Math.Max(0, right - Lane), 0),
            CornerRadius = new CornerRadius(8), // clips the content to rounded corners
            Child = scroll,
        };
    }

    /// <summary>
    /// A segmented control over a scrolling column: picking a segment scrolls to its section; scrolling moves the
    /// highlight to the section at the top (the last one once the column is scrolled to the bottom). Sections are
    /// looked up when needed (null = not shown yet), so a column that redraws its cards keeps working.
    /// </summary>
    public static Border SectionTabs(ScrollViewer scroll, FrameworkElement content, IReadOnlyList<(string Glyph, string Label, Func<FrameworkElement?> Section)> sections, Thickness margin) =>
        SectionSegments(scroll, content, sections, margin).Root;

    /// <summary><see cref="SectionTabs"/>, handing back the tabs themselves (to change a label when a count arrives).</summary>
    public static Segments SectionSegments(ScrollViewer scroll, FrameworkElement content, IReadOnlyList<(string Glyph, string Label, Func<FrameworkElement?> Section)> sections, Thickness margin)
    {
        var tabs = new Segments(sections.Select(s => (s.Glyph, s.Label)).ToList(), margin);
        var scrolling = false; // a click is scrolling: don't move the highlight on the way

        FrameworkElement? Shown(int i) => sections[i].Section() is { IsLoaded: true } e ? e : null;
        double Top(FrameworkElement e) => e.TransformToVisual(content).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;

        tabs.Picked += index =>
        {
            if (Shown(index) is not { } section) return;
            var target = Math.Clamp(Top(section) - 8, 0, scroll.ScrollableHeight);
            if (Math.Abs(target - scroll.VerticalOffset) < 1) return; // already there: no ViewChanged would follow
            scrolling = true;
            scroll.ChangeView(null, target, null);
        };
        scroll.ViewChanged += (_, e) =>
        {
            if (e.IsIntermediate) return;
            if (scrolling) { scrolling = false; return; }
            var y = scroll.VerticalOffset;
            tabs.Select(scroll.ScrollableHeight > 0 && y >= scroll.ScrollableHeight - 2 ? sections.Count - 1
                : Enumerable.Range(0, sections.Count).LastOrDefault(i => Shown(i) is { } s && Top(s) - 24 <= y));
        };
        return tabs;
    }

    /// <summary>
    /// Makes a card clickable with the app's button feel: lighter on hover, deeper while pressed, then runs
    /// <paramref name="onClick"/> on release over it (moving off before releasing cancels, like a button).
    /// </summary>
    /// <param name="own">Controls inside the card with their own hover (e.g. a Read button): over one, the card isn't lit too.</param>
    /// <summary>A paste longer than this (characters) is offered as a file instead.</summary>
    public const int LongPasteChars = 200;

    /// <summary>
    /// Puts pasted text in at the caret. A long paste (a log, a stack trace, a JSON body) also gets a small
    /// "Make it a file" button by the box: it takes the text back out and attaches it as pasted-text.txt (.json when
    /// it is JSON) through <paramref name="attach"/>. The button doesn't take focus, so typing on just carries on.
    /// </summary>
    public static void PasteText(TextBox box, string text, Action<IReadOnlyList<Crew.Core.Jira.UploadFile>>? attach)
    {
        var at = box.SelectionStart;
        box.SelectedText = text;
        box.SelectionStart = at + text.Length;
        box.SelectionLength = 0;
        var lines = text.Count(c => c == '\n') + 1;
        if (attach is null || text.Length <= LongPasteChars) return;

        var flyout = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedRight };
        var asFile = CrewButton("\uE8A5", "Make it a file", primary: true);
        asFile.Click += (_, _) =>
        {
            flyout.Hide();
            // The box keeps each line break as a lone CR: take that text back out, where it went in or else wherever it is now.
            var inserted = text.Replace("\r\n", "\r").Replace("\n", "\r");
            var where = at + inserted.Length <= box.Text.Length && string.CompareOrdinal(box.Text, at, inserted, 0, inserted.Length) == 0
                ? at : box.Text.IndexOf(inserted, StringComparison.Ordinal);
            if (where >= 0) box.Text = box.Text.Remove(where, inserted.Length);
            box.SelectionStart = Math.Min(at, box.Text.Length);
            var trimmed = text.TrimStart();
            var json = trimmed.StartsWith('{') || trimmed.StartsWith('[');
            attach([new Crew.Core.Jira.UploadFile(json ? "pasted-text.json" : "pasted-text.txt", System.Text.Encoding.UTF8.GetBytes(text), json ? "application/json" : "text/plain")]);
        };
        flyout.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = $"Long paste · {lines} line{(lines == 1 ? "" : "s")}", VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.B(Theme.Current.Text2) },
                asFile,
            },
        };
        flyout.ShowAt(box, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { ShowMode = Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowMode.Transient });
    }

    /// <summary>
    /// Runs a click's work once the pointer event that made it has finished. Work that removes the clicked element
    /// from the tree (a list redrawn) while WinUI is still routing that event crashes inside WinUI, past any handler.
    /// </summary>
    public static void AfterPointerEvent(Action work) =>
        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().TryEnqueue(() => work());

    /// <summary>
    /// The scroller of a row that scrolls sideways when it doesn't fit, with no bar of its own (WinUI's is hidden):
    /// the mouse wheel (a tilt wheel too) scrolls the row while the pointer is on it and it overflows; otherwise the
    /// page scrolls as usual. Touch and touchpads pan it. <see cref="LeanScroll"/> puts a lean bar under it;
    /// <see cref="Segments"/> fades the side that has more.
    /// </summary>
    public static ScrollViewer SidewaysScroll(FrameworkElement content)
    {
        var scroll = new ScrollViewer
        {
            Content = content,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled,
            ZoomMode = ZoomMode.Disabled,
        };
        scroll.PointerWheelChanged += (_, e) =>
        {
            var over = scroll.ExtentWidth - scroll.ViewportWidth;
            if (over <= 1) return; // fits: the page scrolls
            var wheel = e.GetCurrentPoint(scroll).Properties;
            var delta = wheel.IsHorizontalMouseWheel ? -wheel.MouseWheelDelta : wheel.MouseWheelDelta;
            scroll.ChangeView(Math.Clamp(scroll.HorizontalOffset - delta, 0, over), null, null, disableAnimation: true);
            e.Handled = true;
        };
        return scroll;
    }

    /// <summary>
    /// A row that scrolls sideways when it doesn't fit (<see cref="SidewaysScroll"/>), with a very lean bar: a 3px
    /// thumb under it (WinUI's own bar is hidden: its size is fixed in its template), shown only while the row
    /// overflows, and draggable.
    /// </summary>
    public static FrameworkElement LeanScroll(FrameworkElement content)
    {
        var scroll = SidewaysScroll(content);
        var thumb = new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Height = 3,
            RadiusX = 1.5,
            RadiusY = 1.5,
            HorizontalAlignment = HorizontalAlignment.Left,
            Fill = Theme.B(Theme.Current.Text3),
            Opacity = 0.55,
        };
        var track = new Grid { Height = 3, Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed, Background = Theme.B(Theme.Current.Page, 0), Children = { thumb } };
        void Place()
        {
            var over = scroll.ExtentWidth - scroll.ViewportWidth;
            track.Visibility = over > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (over <= 1 || scroll.ViewportWidth <= 0) return;
            var w = Math.Max(24, scroll.ViewportWidth * scroll.ViewportWidth / scroll.ExtentWidth);
            thumb.Width = w;
            thumb.Margin = new Thickness((scroll.ViewportWidth - w) * (scroll.HorizontalOffset / over), 0, 0, 0);
        }
        scroll.ViewChanged += (_, _) => Place();
        scroll.SizeChanged += (_, _) => Place();
        content.SizeChanged += (_, _) => Place();
        // Drag the thumb (or click the track) to move along the row.
        double? grab = null;
        void ScrollTo(double x)
        {
            var over = scroll.ExtentWidth - scroll.ViewportWidth;
            var room = scroll.ViewportWidth - thumb.Width;
            if (over <= 1 || room <= 0) return;
            scroll.ChangeView(Math.Clamp((x - (grab ?? thumb.Width / 2)) / room, 0, 1) * over, null, null, disableAnimation: true);
        }
        track.PointerPressed += (_, e) =>
        {
            var x = e.GetCurrentPoint(track).Position.X;
            var left = thumb.Margin.Left;
            grab = x >= left && x <= left + thumb.Width ? x - left : thumb.Width / 2;
            track.CapturePointer(e.Pointer);
            ScrollTo(x);
            e.Handled = true;
        };
        track.PointerMoved += (_, e) => { if (grab is not null) ScrollTo(e.GetCurrentPoint(track).Position.X); };
        track.PointerReleased += (_, e) => { grab = null; track.ReleasePointerCapture(e.Pointer); };
        track.PointerCaptureLost += (_, _) => grab = null;
        // A taller hit area than the 3px it draws, so the thumb is easy to catch.
        track.Padding = new Thickness(0);
        var hit = new Grid { Padding = new Thickness(0, 0, 0, 3), Background = Theme.B(Theme.Current.Page, 0), Children = { track } };
        return new StackPanel { Children = { scroll, hit } };
    }

    /// <summary>
    /// A row of buttons kept on one line: when it doesn't fit, ‹ and › at its ends move it along (so do the wheel and
    /// touch, <see cref="SidewaysScroll"/>). An arrow with nothing more on its side is greyed, not removed, so the row
    /// doesn't jump under the pointer.
    /// </summary>
    public static FrameworkElement ArrowScroll(FrameworkElement content)
    {
        var scroll = SidewaysScroll(content);
        var back = ToolButton("\uE76B", "Previous buttons", 11);
        var on = ToolButton("\uE76C", "More buttons", 11);
        back.Visibility = on.Visibility = Visibility.Collapsed;
        var row = new Grid { ColumnSpacing = 4 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(scroll, 1);
        Grid.SetColumn(on, 2);
        row.Children.Add(back);
        row.Children.Add(scroll);
        row.Children.Add(on);
        void Place()
        {
            // Against the whole row's width, not what the arrows leave: they'd come and go in turns near the limit.
            back.Visibility = on.Visibility = content.ActualWidth > row.ActualWidth + 1 ? Visibility.Visible : Visibility.Collapsed;
            back.IsEnabled = scroll.HorizontalOffset > 1;
            on.IsEnabled = scroll.HorizontalOffset < content.ActualWidth - scroll.ViewportWidth - 1;
        }
        void Move(int way) => scroll.ChangeView(scroll.HorizontalOffset + way * scroll.ViewportWidth * 0.7, null, null);
        back.Click += (_, _) => Move(-1);
        on.Click += (_, _) => Move(1);
        scroll.ViewChanged += (_, _) => Place();
        scroll.SizeChanged += (_, _) => Place();
        content.SizeChanged += (_, _) => Place();
        row.SizeChanged += (_, _) => Place();
        return row;
    }

    /// <summary>
    /// Hover for a row or card with controls inside. Enter and exit bubble up from those controls, so a plain
    /// PointerExited fires while the pointer is still on the row (moving from one of its buttons to another), and
    /// whatever the row changes on hover flashes off and on. <paramref name="enter"/> runs once when the pointer comes
    /// onto the element, <paramref name="leave"/> once when it really leaves it.
    /// </summary>
    public static void Hover(FrameworkElement e, Action enter, Action leave)
    {
        var over = false;
        void Out()
        {
            HoverWatch.Left(e);
            if (!over) return;
            over = false;
            leave();
        }
        e.PointerEntered += (_, _) =>
        {
            HoverWatch.Enter(e, Out);
            if (over) return;
            over = true;
            enter();
        };
        e.PointerExited += (_, a) => { if (over && !StillOver(e, a)) Out(); };
        e.PointerCanceled += (_, _) => Out();
        // Taken off the page under the pointer (a kept row, when its list changes): no exit comes, and it would come back lit.
        e.Unloaded += (_, _) => { if (!e.IsLoaded) Out(); };
    }

    /// <summary>
    /// After a PointerExited on <paramref name="e"/>: the pointer is still over it (it left a control inside). Something
    /// of the element must be under the pointer: a position check alone read a quick move to the row just below as
    /// still inside, at the edge.
    /// </summary>
    internal static bool StillOver(FrameworkElement e, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs a)
    {
        var at = a.GetCurrentPoint(e).Position;
        return at.X >= 1 && at.Y >= 1 && at.X <= e.ActualWidth - 1 && at.Y <= e.ActualHeight - 1
            && e.XamlRoot is not null
            && VisualTreeHelper.FindElementsInHostCoordinates(a.GetCurrentPoint(null).Position, e).Any();
    }

    /// <summary>
    /// A middle click anywhere on the element (on its buttons too) runs <paramref name="action"/>, as a browser opens a
    /// link in a new tab: an issue or a pull request in a tab of its own.
    /// </summary>
    public static void OnMiddleClick(UIElement e, Action action) =>
        e.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, args) =>
        {
            if (!args.GetCurrentPoint(e).Properties.IsMiddleButtonPressed) return;
            args.Handled = true;
            action();
        }), handledEventsToo: true);

    public static Border Pressable(Border card, Action onClick, params FrameworkElement[] own)
    {
        Press(card, onClick);
        var rest = card.Background;
        var hover = Crew.App.Services.Theme.B(Crew.App.Services.Theme.Current.Card2);
        var pressed = Crew.App.Services.Theme.B(Crew.App.Services.Theme.Current.Border);
        var over = false;
        var down = false;
        var inOwn = false;
        foreach (var o in own)
        {
            o.PointerEntered += (_, _) => { inOwn = true; if (!down) card.Background = rest; };
            o.PointerExited += (_, _) => { inOwn = false; if (over && !down) card.Background = hover; };
        }
        void Out()
        {
            over = inOwn = false;
            if (!down) card.Background = rest; // held down: the release or the lost capture decides
        }
        card.PointerEntered += (_, _) => { over = true; HoverWatch.Enter(card, Out); card.Background = down ? pressed : inOwn ? rest : hover; };
        // Leaving a control inside the card also reaches here (the event bubbles): still over the card, stay lit.
        card.PointerExited += (_, e) =>
        {
            if (StillOver(card, e))
            {
                if (!down) card.Background = inOwn ? rest : hover;
                return;
            }
            over = false;
            HoverWatch.Left(card);
            card.Background = rest;
        };
        card.PointerCanceled += (_, _) => { down = over = false; HoverWatch.Left(card); card.Background = rest; };
        // Taken off the page while lit (its list was drawn again): it would come back lit.
        card.Unloaded += (_, _) => { if (card.IsLoaded) return; down = false; HoverWatch.Left(card); Out(); };
        card.PointerCaptureLost += (_, _) => { down = false; card.Background = over ? hover : rest; };
        card.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
            down = over = true; // a finger has no cursor: the check above may have put the card out already
            card.Background = pressed;
            card.CapturePointer(e.Pointer);
        };
        card.PointerReleased += (_, e) =>
        {
            var click = down && over;
            down = false;
            card.ReleasePointerCapture(e.Pointer);
            card.Background = over ? hover : rest;
            // After the pointer event ends: a click that redraws the list holding this card (the Inbox marking a row
            // read) removed the card mid-event, and WinUI's input code failed natively (E_INVALIDARG): Crew closed.
            if (click) AfterPointerEvent(onClick);
        };
        return card;
    }

    /// <summary>App.xaml's popup look (rounded corners, soft shadow): popups with their own presenter style base on it.</summary>
    public static Style? FlyoutBase() =>
        Application.Current.Resources.TryGetValue("CrewFlyoutPresenter", out var s) ? s as Style : null;

    public static Border Card(UIElement child) => new()
    {
        Background = Theme.B(Theme.Current.Card),
        BorderBrush = Theme.B(Theme.Current.Border),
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

    [LibraryImport("user32.dll")]
    private static partial uint GetDoubleClickTime();

    /// <summary>Windows' double-click time (the user's setting): two clicks closer than this are one double-click.</summary>
    public static TimeSpan DoubleClickTime => TimeSpan.FromMilliseconds(GetDoubleClickTime());

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr processId);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachThreadInput(uint idAttach, uint idAttachTo, [MarshalAs(UnmanagedType.Bool)] bool attach);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BringWindowToTop(IntPtr hwnd);
}
