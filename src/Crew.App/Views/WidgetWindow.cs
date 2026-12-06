using System.Runtime.InteropServices;
using Crew.App.Services;
using Crew.Core.Board;
using Crew.Core.Polling;
using Crew.Core.Settings;
using Crew.Core.State;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinRT.Interop;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The glance tile (widget mode): a small borderless always-on-top window with team totals
/// (to do, active, stale, done 7d) and the last 5 changes (name · task · new status). Rows open the issue in Jira.
/// The picture-in-picture button returns to the full window; × hides the tile.
/// The tile is see-through (Settings → General → Glance tile opacity, default 40%) and click-through:
/// clicks pass to the window underneath, except on those two buttons.
/// </summary>
public sealed partial class WidgetWindow : Window
{
    private const int TileWidth = 240;
    private const int FeedRows = 5;
    private readonly AppHost _host = AppHost.Instance;
    private readonly TextBlock _clock = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _totals = new();
    private readonly StackPanel _feed = new() { Spacing = 1 };
    private string? _newestId;
    private readonly List<FrameworkElement> _clickable = [];
    private bool _passThrough;
    private Border _grip = null!;

    /// <summary>Remembers where the tile was dragged (Settings shows "Custom").</summary>
    private void SaveDraggedPosition()
    {
        var s = _host.SettingsStore.Load();
        s.WidgetCorner = "Custom";
        s.WidgetX = AppWindow.Position.X;
        s.WidgetY = AppWindow.Position.Y;
        _host.SettingsStore.Save(s);
        _host.Settings.WidgetCorner = "Custom";
        _host.Settings.WidgetX = s.WidgetX;
        _host.Settings.WidgetY = s.WidgetY;
    }

    public WidgetWindow()
    {
        Title = "Crew";
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "crew.ico"));
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.SetBorderAndTitleBar(false, false);
            p.IsResizable = false;
            p.IsMaximizable = false;
            p.IsMinimizable = false;
            p.IsAlwaysOnTop = true;
        }
        AppWindow.IsShownInSwitchers = false;
        var hwnd = WindowNative.GetWindowHandle(this);
        var round = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));

        Content = Layout();
        if (Content is FrameworkElement root) root.RequestedTheme = Theme.ElementTheme;
        SetOpacity(_host.Settings.WidgetOpacity);

        // Size and place before showing, so it never flashes at a default (large) size.
        RenderFeed();
        RenderTotals([]);
        _clock.Text = DateTime.Now.ToString("HH:mm");
        Fit();
        Place(_host.Settings.WidgetCorner);

        _host.Polled += OnPolled;
        Closed += (_, _) => _host.Polled -= OnPolled;
        _ = RefreshAsync();
        StartClickThrough();

        // The clock keeps time between polls.
        var clock = DispatcherQueue.CreateTimer();
        clock.Interval = TimeSpan.FromSeconds(15);
        clock.Tick += (_, _) => _clock.Text = DateTime.Now.ToString("HH:mm");
        clock.Start();
        Closed += (_, _) => clock.Stop();
    }

    /// <summary>
    /// Click-through: the window ignores the mouse (WS_EX_TRANSPARENT) except while the pointer is over one of
    /// its buttons. A transparent window gets no pointer events, so the pointer position is checked on a timer.
    /// </summary>
    private void StartClickThrough()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(50);
        timer.Tick += (_, _) => UpdatePassThrough();
        timer.Start();
        Closed += (_, _) => timer.Stop();
        UpdatePassThrough();
    }

    private void UpdatePassThrough()
    {
        if (!GetCursorPos(out var cursor)) return;
        var overButton = false;
        if (Content?.XamlRoot is { } root)
        {
            var scale = root.RasterizationScale;
            var origin = AppWindow.Position;
            foreach (var b in _clickable)
            {
                if (b.ActualWidth == 0) continue;
                var r = b.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, b.ActualWidth, b.ActualHeight));
                var left = origin.X + r.X * scale;
                var top = origin.Y + r.Y * scale;
                if (cursor.X >= left && cursor.X < left + r.Width * scale && cursor.Y >= top && cursor.Y < top + r.Height * scale)
                {
                    overButton = true;
                    break;
                }
            }
        }
        SetPassThrough(!overButton);
    }

    private void SetPassThrough(bool on)
    {
        if (on == _passThrough) return;
        _passThrough = on;
        var hwnd = WindowNative.GetWindowHandle(this);
        var ex = GetWindowLongPtr(hwnd, -20 /* GWL_EXSTYLE */);
        ex = on ? ex | 0x20 /* WS_EX_TRANSPARENT */ : ex & ~(nint)0x20;
        SetWindowLongPtr(hwnd, -20, ex | 0x80000 /* keep WS_EX_LAYERED */);
    }

    /// <summary>Whole-window opacity in percent (20–100).</summary>
    public void SetOpacity(int percent)
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        var alpha = (byte)Math.Round(Math.Clamp(percent, 20, 100) * 2.55);
        var ex = GetWindowLongPtr(hwnd, -20 /* GWL_EXSTYLE */);
        SetWindowLongPtr(hwnd, -20, ex | 0x80000 /* WS_EX_LAYERED */);
        SetLayeredWindowAttributes(hwnd, 0, alpha, 0x2 /* LWA_ALPHA */);
    }

    private void OnPolled(PollResult result) => App.RunOnUi(() => _ = RefreshAsync());

    private UIElement Layout()
    {
        var back = CaptionButton(ExitCompactIcon, "Back to the full window", 28);
        back.Width = 34;
        back.Click += (_, _) => App.ExitWidgetMode();
        var close = CaptionButton(CloseIcon, "Hide", 28);
        close.Width = 34;
        close.Click += (_, _) => App.CloseWidget();
        _clickable.Add(back);
        _clickable.Add(close);

        // Grip: drag the tile anywhere (it stays clickable while the rest of the tile is click-through).
        var grip = new Border
        {
            Width = 26,
            Height = 28,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Child = new FontIcon { Glyph = "\uE76F", FontSize = 12, Foreground = Brush("TextFillColorTertiaryBrush"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        grip.PointerEntered += (_, _) => ((FontIcon)grip.Child).Foreground = Brush("TextFillColorPrimaryBrush");
        grip.PointerExited += (_, _) => ((FontIcon)grip.Child).Foreground = Brush("TextFillColorTertiaryBrush");
        grip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            ReleaseCapture();
            SendMessage(WindowNative.GetWindowHandle(this), 0xA1 /* WM_NCLBUTTONDOWN */, 2 /* HTCAPTION */, 0); // returns when the drag ends
            SaveDraggedPosition();
        };
        _clickable.Add(grip);
        _grip = grip;

        var header = new Grid { Padding = new Thickness(10, 0, 0, 0), Height = 28 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Text = "Crew", FontSize = 11.5, FontWeight = FontWeights.SemiBold }, _clock },
        };
        _clock.Foreground = Brush("TextFillColorSecondaryBrush");
        Grid.SetColumn(_grip, 2);
        Grid.SetColumn(back, 3);
        Grid.SetColumn(close, 4);
        header.Children.Add(_grip);
        header.Children.Add(title);
        header.Children.Add(back);
        header.Children.Add(close);

        for (var i = 0; i < 4; i++) _totals.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var totalsBox = new Border { Padding = new Thickness(6, 4, 6, 6), Child = _totals };
        var divider = new Border { Height = 1, Background = Brush("CrewDivider") };
        var feedBox = new Border { Padding = new Thickness(6, 4, 6, 6), Child = _feed };

        return new Border
        {
            Background = Brush("CrewPageBackground"),
            BorderBrush = Brush("CrewDivider"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = new StackPanel { Children = { header, totalsBox, divider, feedBox } },
        };
    }


    private async Task RefreshAsync()
    {
        _clock.Text = DateTime.Now.ToString("HH:mm");
        RenderFeed();
        try { RenderTotals(await _host.TeamCountsAsync(CancellationToken.None)); }
        catch (Exception) { /* keep the last numbers; the feed still updates */ }
        Fit();
    }

    private void RenderTotals(IReadOnlyList<TeamCount> rows)
    {
        _totals.Children.Clear();
        (string n, string label, string? brush)[] items =
        [
            (rows.Count == 0 ? "–" : rows.Sum(r => r.ToDo).ToString(), "to do", null),
            (rows.Count == 0 ? "–" : rows.Sum(r => r.InProgress).ToString(), "in progress", "AccentTextFillColorPrimaryBrush"),
            (rows.Count == 0 ? "–" : rows.Sum(r => r.Stale).ToString(), "stale", "SystemFillColorCautionBrush"),
            (rows.Count == 0 ? "–" : rows.Sum(r => r.Done).ToString(), "done 7d", "SystemFillColorSuccessBrush"),
        ];
        for (var i = 0; i < items.Length; i++)
        {
            var (n, label, brush) = items[i];
            var cell = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    rows.Count == 0
                        ? new Border { Height = 23, Child = Bone(26, 16, 4), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                        : new TextBlock { Text = n, FontSize = 17, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Brush(brush ?? "TextFillColorPrimaryBrush") },
                    new TextBlock { Text = label, FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Brush("TextFillColorTertiaryBrush") },
                },
            };
            Grid.SetColumn(cell, i);
            _totals.Children.Add(cell);
        }
    }

    private void RenderFeed()
    {
        _feed.Children.Clear();
        var s = _host.Settings;
        var events = _host.State.RecentEvents(50).Where(e => e.Kind != EventKind.Notice).Take(FeedRows).ToList();
        if (events.Count == 0)
        {
            _feed.Children.Add(new TextBlock { Text = "No changes yet.", FontSize = 11, Margin = new Thickness(4, 2, 0, 2), Foreground = Brush("TextFillColorTertiaryBrush") });
            return;
        }
        var newest = events[0].HistoryId;
        var flash = _newestId is not null && newest != _newestId;
        _newestId = newest;
        for (var i = 0; i < events.Count; i++) _feed.Children.Add(Row(events[i], s, flash && i == 0));
    }

    private UIElement Row(CrewEvent e, CrewSettings s, bool flash)
    {
        var moved = e.Kind is EventKind.Started or EventKind.StatusChanged;
        var pillText = e.Kind switch
        {
            EventKind.Started or EventKind.StatusChanged => "→ " + (e.To ?? "?"),
            EventKind.Assigned => "assigned",
            EventKind.Unassigned => "unassigned",
            _ => "new",
        };
        // Not the shared WindowHelpers.StatusPill: the Glance tile's rows are 20 px high, so its tag is smaller and also
        // carries "assigned" / "new"; it takes the same colours (Theme.StatusPill).
        var (back, fore) = Theme.StatusPill(moved ? e.To : null);

        var grid = new Grid { ColumnSpacing = 6, Padding = new Thickness(4, 1, 2, 1), Height = 20, CornerRadius = new CornerRadius(4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var name = new TextBlock { Text = ShortName(e.Member.AccountId, e.Member.DisplayName, s.Team), FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var key = new TextBlock { Text = e.IssueKey, FontSize = 11, FontFamily = new FontFamily("Cascadia Mono, Consolas"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Foreground = Brush("TextFillColorSecondaryBrush") };
        var pill = new Border
        {
            Background = back,
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(5, 0, 5, 1),
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 96,
            Child = new TextBlock { Text = pillText, FontSize = 10.5, Foreground = fore, TextTrimming = TextTrimming.CharacterEllipsis },
        };
        Grid.SetColumn(key, 1);
        Grid.SetColumn(pill, 2);
        grid.Children.Add(name);
        grid.Children.Add(key);
        grid.Children.Add(pill);

        // Rows are read-only: the tile is click-through.
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        grid.Background = clear;

        if (flash) Flash(grid, clear);
        return grid;
    }

    /// <summary>Briefly highlights a new row.</summary>
    private void Flash(Grid row, Brush normal)
    {
        row.Background = Theme.Soft(Theme.Current.Accent);
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(1400);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => row.Background = normal;
        timer.Start();
    }

    /// <summary>First name ("Sam"); "M. Hughes" when two people share a first name.</summary>
    public static string ShortName(string accountId, string displayName, IReadOnlyList<TeamMember> team)
    {
        static string[] Parts(string n) => n.Split([' ', '.', '_', '-'], StringSplitOptions.RemoveEmptyEntries);
        static string Cap(string p) => p.Length == 0 ? p : char.ToUpperInvariant(p[0]) + p[1..];
        var parts = Parts(displayName);
        if (parts.Length == 0) return displayName;
        var first = parts[0];
        var clash = team.Any(m => m.AccountId != accountId && Parts(m.DisplayName).FirstOrDefault()?.Equals(first, StringComparison.OrdinalIgnoreCase) == true);
        return clash && parts.Length > 1 ? $"{char.ToUpperInvariant(first[0])}. {Cap(parts[^1])}" : Cap(first);
    }

    /// <summary>Sizes the tile to its content.</summary>
    private void Fit()
    {
        var scale = GetDpiForWindow(WindowNative.GetWindowHandle(this)) / 96.0;
        var rows = Math.Max(1, Math.Min(FeedRows, _feed.Children.Count));
        var height = 28 + 46 + 1 + 10 + rows * 21 + 6;
        var size = new Windows.Graphics.SizeInt32((int)(TileWidth * scale), (int)(height * scale));
        if (size.Width == AppWindow.Size.Width && size.Height == AppWindow.Size.Height) return;
        AppWindow.Resize(size);
        Place(_host.Settings.WidgetCorner); // keep the corner when the height changes
    }

    /// <summary>Moves the tile to a corner of the screen's work area (inside the taskbar), 16 px in.</summary>
    public void Place(string? corner)
    {
        if (DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary) is not { } area) return;
        var size = AppWindow.Size;
        var w = area.WorkArea;
        if (corner == "Custom" && _host.Settings.WidgetX is int x && _host.Settings.WidgetY is int y)
        {
            // Where it was dragged, kept on a screen if displays changed.
            var target = DisplayArea.GetFromPoint(new Windows.Graphics.PointInt32(x, y), DisplayAreaFallback.Nearest).WorkArea;
            AppWindow.Move(new Windows.Graphics.PointInt32(
                Math.Clamp(x, target.X, target.X + Math.Max(0, target.Width - size.Width)),
                Math.Clamp(y, target.Y, target.Y + Math.Max(0, target.Height - size.Height))));
            return;
        }
        var margin = (int)(16 * GetDpiForWindow(WindowNative.GetWindowHandle(this)) / 96.0);
        var left = corner is "TopLeft" or "BottomLeft";
        var top = corner is "TopLeft" or "TopRight";
        AppWindow.Move(new Windows.Graphics.PointInt32(
            left ? w.X + margin : w.X + w.Width - size.Width - margin,
            top ? w.Y + margin : w.Y + w.Height - size.Height - margin));
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReleaseCapture();

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    private struct POINT { public int X; public int Y; }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out POINT point);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(IntPtr hwnd);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(IntPtr hwnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(IntPtr hwnd, int index, nint value);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
}
