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
        w.SystemBackdrop = new MicaBackdrop();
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

    public static Brush Brush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var b) && b is Brush brush ? brush : new SolidColorBrush(Colors.Gray);

    public static TextBlock Text(string text, string? style = null, string? brush = null)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        // Only set what was asked for: assigning null would wipe the theme's foreground and hide the text.
        if (style is not null && Style(style) is { } s) t.Style = s;
        if (brush is not null) t.Foreground = Brush(brush);
        return t;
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
