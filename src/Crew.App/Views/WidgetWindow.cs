using System.Runtime.InteropServices;
using Crew.App.Services;
using Crew.Core.Board;
using Crew.Core.Polling;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Widget mode: a small borderless always-on-top panel with one row per person
/// (to do, in progress, stale, done this week) and a button opening their open work in Jira.
/// Drag it by the top strip; ⤢ returns to the full window.
/// </summary>
public sealed partial class WidgetWindow : Window
{
    private const int Width_ = 420;
    private readonly AppHost _host = AppHost.Instance;
    private readonly Grid _table = new() { ColumnSpacing = 4, RowSpacing = 2 };
    private readonly TextBlock _updated = Text("", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush");

    public WidgetWindow()
    {
        Title = "Crew widget";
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
        _host.Polled += OnPolled;
        Closed += (_, _) => _host.Polled -= OnPolled;
        _ = RefreshAsync();
    }

    private void OnPolled(PollResult result) => App.RunOnUi(() => _ = RefreshAsync());

    private UIElement Layout()
    {
        var expand = IconButton("", "Back to the full window");
        expand.Click += (_, _) => App.ExitWidgetMode();
        expand.Width = 28;
        expand.Height = 28;
        ((FontIcon)expand.Content).FontSize = 12;

        var strip = new Grid { Padding = new Thickness(12, 2, 4, 2), ColumnSpacing = 8, Background = Brush("CrewStripBackground") };
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock { Text = "Crew", FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _updated.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_updated, 1);
        Grid.SetColumn(expand, 2);
        strip.Children.Add(title);
        strip.Children.Add(_updated);
        strip.Children.Add(expand);
        // Drag the window by the strip (it has no title bar).
        strip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(strip).Properties.IsLeftButtonPressed || e.OriginalSource is FrameworkElement { Parent: Button }) return;
            ReleaseCapture();
            SendMessage(WindowNative.GetWindowHandle(this), 0xA1 /* WM_NCLBUTTONDOWN */, 2 /* HTCAPTION */, 0);
        };

        var root = new Grid
        {
            Background = Brush("CrewPageBackground"),
            BorderBrush = Brush("CrewDivider"),
            BorderThickness = new Thickness(1),
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var body = new Border { Padding = new Thickness(12, 4, 6, 8), Child = _table };
        Grid.SetRow(body, 1);
        root.Children.Add(strip);
        root.Children.Add(body);
        return root;
    }

    private async Task RefreshAsync()
    {
        try
        {
            var rows = await _host.TeamCountsAsync(CancellationToken.None);
            Render(rows);
            _updated.Text = "updated " + DateTime.Now.ToString("HH:mm");
        }
        catch (Exception ex)
        {
            _updated.Text = "couldn't refresh: " + ex.Message;
        }
    }

    private void Render(IReadOnlyList<TeamCount> rows)
    {
        _table.Children.Clear();
        _table.RowDefinitions.Clear();
        _table.ColumnDefinitions.Clear();
        _table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < 4; i++) _table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        _table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });

        void Cell(UIElement e, int row, int col)
        {
            Grid.SetRow((FrameworkElement)e, row);
            Grid.SetColumn((FrameworkElement)e, col);
            _table.Children.Add(e);
        }
        TextBlock Head(string t, bool right = true) => new()
        {
            Text = t,
            FontSize = 10.5,
            Foreground = Brush("TextFillColorTertiaryBrush"),
            HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 6, 2),
        };
        TextBlock Num(int n, string? brush = null) => new()
        {
            Text = n.ToString(),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush(n == 0 ? "TextFillColorTertiaryBrush" : brush ?? "TextFillColorPrimaryBrush"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };

        _table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Cell(Head("Name", right: false), 0, 0);
        Cell(Head("To do"), 0, 1);
        Cell(Head("Doing"), 0, 2);
        Cell(Head("Stale"), 0, 3);
        Cell(Head("Done"), 0, 4);

        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var row = i + 1;
            _table.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24) });
            Cell(new TextBlock { Text = r.Member.DisplayName, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }, row, 0);
            Cell(Num(r.ToDo), row, 1);
            Cell(Num(r.InProgress, "AccentTextFillColorPrimaryBrush"), row, 2);
            Cell(Num(r.Stale, "SystemFillColorCautionBrush"), row, 3);
            Cell(Num(r.Done, "SystemFillColorSuccessBrush"), row, 4);
            var open = IconButton("", $"Open {r.Member.DisplayName}'s tasks in Jira");
            open.Width = 24;
            open.Height = 24;
            ((FontIcon)open.Content).FontSize = 11;
            var url = r.Url;
            open.Click += async (_, _) => await Windows.System.Launcher.LaunchUriAsync(new Uri(url));
            Cell(open, row, 5);
        }
        if (rows.Count == 0)
        {
            _table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Cell(Text("No team yet: pick people in Settings.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"), 1, 0);
        }
        Fit(rows.Count);
    }

    /// <summary>Sizes the window to the table and keeps it inside the work area.</summary>
    private void Fit(int rows)
    {
        var scale = GetDpiForWindow(WindowNative.GetWindowHandle(this)) / 96.0;
        var height = 32 + 20 + Math.Max(1, rows) * 26 + 14;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(Width_ * scale), (int)(height * scale)));
    }

    /// <summary>Bottom-right of the screen, above the taskbar.</summary>
    public void PlaceBottomRight()
    {
        if (DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary) is not { } area) return;
        var size = AppWindow.Size;
        AppWindow.Move(new Windows.Graphics.PointInt32(
            area.WorkArea.X + area.WorkArea.Width - size.Width - 16,
            area.WorkArea.Y + area.WorkArea.Height - size.Height - 16));
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReleaseCapture();

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(IntPtr hwnd);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
