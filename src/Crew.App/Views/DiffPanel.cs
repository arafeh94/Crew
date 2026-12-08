using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The diff side panel, shared by the Pull Requests page and the issue page: a diff (the Diff tab made compact, with
/// Open in tab and close) slides in over the right of the page. The Inbox shows issues in it the same way. Its left edge drags it wider or narrower (the width is
/// kept); Esc, its close button or a click anywhere outside it closes it. Showing another diff swaps it in place.
/// </summary>
internal sealed class DiffPanel
{
    private readonly Grid _host;
    private readonly Grid _panel = new();

    /// <summary>What the panel shows (null when closed): the same key again leaves it as it is.</summary>
    public string? Key { get; private set; }

    public bool IsOpen => _host.Children.Contains(_panel);

    private long _shownAt;

    /// <summary>The panel closed (by any means).</summary>
    public event Action? Closed;

    /// <param name="host">The page's grid the panel lies over (right-aligned, across its rows and columns).</param>
    /// <param name="margin">Out over the host's padding, to the tab's edges.</param>
    /// <param name="keepsOpen">A click on an element this says yes to doesn't close the panel (it switches it instead).</param>
    public DiffPanel(Grid host, Thickness margin, Func<DependencyObject, bool>? keepsOpen = null)
    {
        _host = host;
        var p = Theme.Current;
        Grid.SetRowSpan(_panel, 99);
        Grid.SetColumnSpan(_panel, 99);
        _panel.HorizontalAlignment = HorizontalAlignment.Right;
        _panel.Margin = margin;
        _panel.Background = Theme.B(p.Page);
        _panel.BorderBrush = Theme.B(p.Border);
        _panel.BorderThickness = new Thickness(1, 0, 0, 0);
        _panel.Transitions = [new PaneThemeTransition { Edge = EdgeTransitionLocation.Right }];
        var esc = new KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape };
        esc.Invoked += (_, e) => { e.Handled = true; Close(); };
        _panel.KeyboardAccelerators.Add(esc);
        _panel.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden; // no "Esc" hint

        // A click outside the panel closes it, buttons included (handledEventsToo).
        host.Background ??= new SolidColorBrush(Microsoft.UI.Colors.Transparent); // the page's empty space takes clicks too
        host.AddHandler(UIElement.TappedEvent, new TappedEventHandler((_, e) =>
        {
            // The tap of the button that opened it (outside the panel) comes after its click: not a click outside.
            if (Key is null || Environment.TickCount64 - _shownAt < 400) return;
            for (var d = e.OriginalSource as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
                if (d == _panel || keepsOpen?.Invoke(d) == true) return;
            Close();
        }), handledEventsToo: true);
        host.SizeChanged += (_, e) => _panel.Width = Width(e.NewSize.Width);
    }

    /// <summary>
    /// Slides a diff in (or swaps the one shown). False when <paramref name="key"/> was showing already. The diff's
    /// close works only while the panel still shows it: a merge that finishes later leaves another diff open.
    /// </summary>
    public bool Show(string key, Func<Action, DiffPage> make) => Show(key, close => (UIElement)make(close).Root);

    /// <summary>
    /// The same panel with any page in it (the Inbox's issues: <see cref="IssuePage"/> in panel mode). <paramref name="make"/>
    /// gets the panel's close, for the page's own ✕.
    /// </summary>
    /// <param name="again">Load it afresh even when <paramref name="key"/> is showing (another notification about it).</param>
    public bool Show(string key, Func<Action, UIElement> make, bool again = false)
    {
        var open = IsOpen;
        if (open && !again && string.Equals(Key, key, StringComparison.OrdinalIgnoreCase)) return false;
        Key = key;
        _shownAt = Environment.TickCount64;
        _panel.Children.Clear();
        _panel.Children.Add(make(() => { if (string.Equals(Key, key, StringComparison.OrdinalIgnoreCase)) Close(); }));
        _panel.Children.Add(Grip());
        _panel.Width = Width(_host.ActualWidth);
        if (!open) _host.Children.Add(_panel);
        return true;
    }

    public void Close()
    {
        if (!_host.Children.Remove(_panel)) return;
        _panel.Children.Clear();
        Key = null;
        Closed?.Invoke();
    }

    /// <summary>
    /// The width dragged on the left edge (kept in LocalState), or about 60% of the page, never under 640 px; always
    /// leaving a strip of the page to click.
    /// </summary>
    private static double Width(double page)
    {
        var most = Math.Max(320, page - 48);
        return Math.Clamp(Chosen ?? Math.Max(640, page * 0.6), Math.Min(420, most), most);
    }

    private static string WidthPath => System.IO.Path.Combine(Paths.LocalState, "pr-panel-width.txt");
    private static double? _chosen;
    private static bool _read;

    private static double? Chosen
    {
        get
        {
            if (_read) return _chosen;
            _read = true;
            try
            {
                if (System.IO.File.Exists(WidthPath) && double.TryParse(System.IO.File.ReadAllText(WidthPath).Trim(),
                    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w)) _chosen = w;
            }
            catch (System.IO.IOException) { }
            return _chosen;
        }
    }

    /// <summary>The panel's left edge: drag to make the diff wider or narrower.</summary>
    private ResizeGrip Grip()
    {
        var grip = new ResizeGrip { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-4, 0, 0, 0) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grip, "Resize the diff panel");
        double startX = 0, startWidth = 0;
        var dragging = false;
        grip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            dragging = grip.CapturePointer(e.Pointer);
            startX = e.GetCurrentPoint(_host).Position.X;
            startWidth = _panel.ActualWidth;
            e.Handled = true;
        };
        grip.PointerMoved += (_, e) =>
        {
            if (!dragging) return;
            _chosen = startWidth - (e.GetCurrentPoint(_host).Position.X - startX);
            _read = true;
            _panel.Width = Width(_host.ActualWidth);
            e.Handled = true;
        };
        void Done()
        {
            if (!dragging) return;
            dragging = false;
            _chosen = _panel.Width;
            try { System.IO.File.WriteAllText(WidthPath, Math.Round(_panel.Width).ToString(System.Globalization.CultureInfo.InvariantCulture)); }
            catch (System.IO.IOException ex) { Log.Write("diff panel width: " + ex.Message); }
        }
        grip.PointerReleased += (_, e) => { Done(); grip.ReleasePointerCapture(e.Pointer); e.Handled = true; };
        grip.PointerCaptureLost += (_, _) => Done();
        grip.Tapped += (_, e) => e.Handled = true;
        return grip;
    }
}
