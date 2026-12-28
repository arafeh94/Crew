using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A title-bar button with a dropdown and a tab: a caption-sized icon with a count badge; a click drops down its
/// content (a click again, or a click away, closes it); a double-click, or a pop-out button inside the dropdown
/// (<see cref="PopOut"/>), opens the feature's tab. The content is the feature's own: this holds only the button,
/// the badge, the dropdown and the double-click. The Teams chats use it.
/// <para>
/// Plugging a feature in: build the content, <c>new TitleBarPanelButton(glyph, name, content)</c>, react to
/// <see cref="Opened"/> / <see cref="Closed"/> (read what's new, hold what's open), set <see cref="OpenTab"/>, call
/// <see cref="SetBadge"/> when the count changes, and give the button to <c>MainWindow.AddTitlePanel</c> (it sits in
/// the title bar's row, caption-height, with its room kept clear of the drag area).
/// </para>
/// </summary>
internal sealed class TitleBarPanelButton
{
    /// <summary>Two clicks closer than this are a double-click.</summary>
    private static readonly TimeSpan DoubleClick = TimeSpan.FromMilliseconds(500);

    private readonly Button _button;
    private readonly TitleBadge _badge;
    private readonly Flyout _flyout;
    private DateTimeOffset _lastClick;
    private DateTimeOffset _closedAt;
    private readonly FrameworkElement _content;
    private readonly string _name;
    /// <summary>When the last open began (for its timing line), and whether one has finished yet.</summary>
    private long _openStarted;
    private bool _openedOnce;
    /// <summary>The content while it's laid out ahead of the first open (<see cref="Warm"/>); null otherwise.</summary>
    private Popup? _warming;
    /// <summary>The wait before <see cref="Warm"/>, kept: a timer only a local held was collected before it fired.</summary>
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _warmWait;

    /// <param name="glyph">The button's Segoe Fluent glyph.</param>
    /// <param name="name">Its name (the hint and screen readers): "Chats".</param>
    /// <param name="content">What drops down: the feature's own panel, sized by itself (up to 420 × 720).</param>
    public TitleBarPanelButton(string glyph, string name, FrameworkElement content)
    {
        _content = content;
        _name = name;
        _button = CaptionButton(new FontIcon { Glyph = glyph, FontSize = 15 }, name);
        _badge = new TitleBadge(_button, name);
        Root = _badge.Root;
        _flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
            Content = content,
            FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
            {
                BasedOn = FlyoutBase(),
                Setters =
                {
                    new Setter(Control.PaddingProperty, new Thickness(0)),
                    new Setter(FrameworkElement.MaxWidthProperty, 420.0),
                    new Setter(FrameworkElement.MaxHeightProperty, 720.0),
                    new Setter(Control.BackgroundProperty, Theme.B(Theme.Current.Card)),
                },
            },
            // A second click on the button reaches it through the dropdown's overlay: a double-click opens the tab.
            OverlayInputPassThroughElement = _button,
        };
        _flyout.Opened += (_, _) =>
        {
            Opened?.Invoke();
            if (_openStarted != 0)
                Log.Write($"timing: {_name} dropdown opened in {System.Diagnostics.Stopwatch.GetElapsedTime(_openStarted).TotalMilliseconds:0} ms{(_openedOnce ? "" : " (first)")}");
            _openStarted = 0;
            _openedOnce = true;
        };
        // A first open used to wait about a second while WinUI applied the content's templates and laid it out: that
        // is done ahead, a few seconds after the button shows, while Crew is idle.
        _button.Loaded += (_, _) =>
        {
            if (_openedOnce || _warming is not null || _warmWait is not null) return;
            _warmWait = _button.DispatcherQueue.CreateTimer();
            _warmWait.Interval = TimeSpan.FromSeconds(4);
            _warmWait.IsRepeating = false;
            _warmWait.Tick += (_, _) => Warm();
            _warmWait.Start();
        };
        _flyout.Closed += (_, _) =>
        {
            _closedAt = DateTimeOffset.UtcNow;
            Closed?.Invoke();
        };
        _button.Click += (_, _) => Clicked();
    }

    /// <summary>The button with its badge, for the title bar's row.</summary>
    public Grid Root { get; }

    /// <summary>The button (its height follows the caption buttons').</summary>
    public Button Button => _button;

    /// <summary>The dropdown is open.</summary>
    public bool IsOpen => _flyout.IsOpen;

    /// <summary>A double-click or a pop-out: the feature's tab (null: no tab, a double-click is two clicks).</summary>
    public Action? OpenTab { get; set; }

    /// <summary>Whether the feature's page is on screen already: a click does nothing then.</summary>
    public Func<bool>? InFront { get; set; }

    /// <summary>The dropdown opened (read what's new; the feature's checks may run).</summary>
    public event Action? Opened;

    /// <summary>The dropdown closed.</summary>
    public event Action? Closed;

    /// <summary>Opens the dropdown (nothing when it is open).</summary>
    public void Open()
    {
        if (_flyout.IsOpen) return;
        Cool();
        _openStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        _flyout.ShowAt(_button);
    }

    /// <summary>
    /// Lays the content out once, unseen, before anyone opens the dropdown: in a popup of its own at the dropdown's
    /// size, transparent and not taking clicks, for one layout pass, then back to the dropdown.
    /// </summary>
    private void Warm()
    {
        if (_openedOnce || _flyout.IsOpen || _warming is not null) return;
        if (_button.XamlRoot is null) { Log.Write($"timing: {_name} dropdown not laid out ahead (its button isn't on screen)"); return; }
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        _flyout.Content = null;
        _warming = new Popup
        {
            XamlRoot = _button.XamlRoot,
            Opacity = 0,
            IsHitTestVisible = false,
            Child = new Border { Width = 420, MaxHeight = 720, Child = _content },
        };
        _warming.IsOpen = true;
        _content.UpdateLayout();
        var popup = _warming;
        _button.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!ReferenceEquals(_warming, popup)) return; // a click got there first
            Cool();
            Log.Write($"timing: {_name} dropdown laid out ahead in {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");
        });
    }

    /// <summary>Gives the content back to the dropdown after <see cref="Warm"/>.</summary>
    private void Cool()
    {
        if (_warming is not { } popup) return;
        _warming = null;
        popup.IsOpen = false;
        if (popup.Child is Border holder) holder.Child = null;
        popup.Child = null;
        _flyout.Content = _content;
    }

    /// <summary>Closes the dropdown.</summary>
    public void Close()
    {
        if (_flyout.IsOpen) _flyout.Hide();
    }

    /// <summary>The count on the badge (none at 0), and the button's name with it ("Chats, 3 unread").</summary>
    public void SetBadge(int count, string what = "unread") => _badge.SetBadge(count, what);

    /// <summary>A dot in place of a count, with what it means (<see cref="TitleBadge.SetMark"/>); null takes it away.</summary>
    public void SetMark(string? words) => _badge.SetMark(words);

    /// <summary>A key that drops it down from anywhere in the window (Ctrl+Shift+M for the chats).</summary>
    public void Shortcut(Windows.System.VirtualKey key, Windows.System.VirtualKeyModifiers modifiers)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, e) =>
        {
            e.Handled = true;
            Open();
        };
        _button.KeyboardAccelerators.Add(accelerator);
        _button.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden; // no tooltip: the name shows on a long hover
    }

    /// <summary>
    /// "Open in a tab" for the dropdown's own header: the dropdown closes and <paramref name="open"/> runs (the tab at
    /// what's on show), else <see cref="OpenTab"/>.
    /// </summary>
    public Button PopOut(Action? open = null)
    {
        var b = HeaderButton(new FontIcon { Glyph = "\uE8A7", FontSize = 15 }, "Open");
        b.Click += (_, _) =>
        {
            Close();
            (open ?? OpenTab)?.Invoke();
        };
        return b;
    }

    /// <summary>A dropdown header's icon button: 32 square, rounded, its name on a long hover.</summary>
    public static Button HeaderButton(UIElement icon, string name) => ToolButton(icon, name, 32);

    private void Clicked()
    {
        var now = DateTimeOffset.UtcNow;
        var twice = now - _lastClick < DoubleClick;
        _lastClick = now;
        if (twice && OpenTab is { } tab)
        {
            _lastClick = default;
            Close();
            tab();
            return;
        }
        if (_flyout.IsOpen)
        {
            Close();
            return;
        }
        if (InFront?.Invoke() == true) return;
        if (now - _closedAt < TimeSpan.FromMilliseconds(300)) return; // this click's press closed it (light dismiss)
        Open();
    }
}

/// <summary>
/// The mark on a title-bar button: a count (the chats' unread, the Git tab's threads at work) or a dot with words (a
/// meeting soon, a thread waiting), in the accent colour at the icon's corner, and the button's name with it. One for
/// every title-bar button: <see cref="TitleBarPanelButton"/> holds one, a plain caption button (Git) gets one of its own.
/// The sidebar's panel button has it too, with a ring in the sidebar's colour around it (<c>side</c>).
/// </summary>
internal sealed class TitleBadge
{
    private readonly Button _button;
    private readonly string _name;
    private readonly InfoBadge _badge = new()
    {
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, 4, 6, 0),
        IsHitTestVisible = false,
        Background = Theme.B(Theme.Current.Accent),
        Visibility = Visibility.Collapsed,
    };

    /// <summary>The badge's ring on a sidebar button (it sits on the icon there); null in the title bar.</summary>
    private readonly Border? _ring;

    public TitleBadge(Button button, string name, bool side = false)
    {
        (_button, _name) = (button, name);
        if (side)
        {
            _badge.Margin = default;
            _badge.Foreground = Theme.B(Theme.Current.OnAccent);
            _ring = new Border
            {
                Background = Brush("CrewStripBackground"),
                Padding = new Thickness(2),
                CornerRadius = new CornerRadius(9),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
                Child = _badge,
            };
        }
        Root = new Grid { Children = { button, (UIElement?)_ring ?? _badge } };
    }

    /// <summary>Puts the badge at its place on the button, or takes it off.</summary>
    private void Place(bool shown, Thickness title, Thickness side)
    {
        if (_ring is null) _badge.Margin = title;
        else
        {
            _ring.Margin = side;
            _ring.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        }
        _badge.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The button with its badge, for the title bar's row.</summary>
    public Grid Root { get; }

    /// <summary>The count on the badge (none at 0), and the button's name with it ("Chats, 3 unread").</summary>
    public void SetBadge(int count, string what = "unread")
    {
        _badge.Width = double.NaN; // a count's size, not a mark's (SetMark)
        _badge.Height = _ring is null ? double.NaN : 14; // smaller on the sidebar: it covers less of the icon
        _badge.Background = Theme.B(Theme.Current.Accent);
        _badge.Value = count;
        Place(count > 0, new Thickness(0, 4, 6, 0), new Thickness(0, 1, -2, 0));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_button, count > 0 ? $"{_name}, {count} {what}" : _name);
    }

    /// <summary>
    /// A dot on the button in place of a count (the calendar's "a meeting soon"), and what it means as the button's
    /// name and its hint on a long hover ("Standup in 6 min"); null takes the dot and the hint away. In
    /// <paramref name="colour"/> (something failed, or waits), else the accent.
    /// </summary>
    public void SetMark(string? words, string? colour = null)
    {
        _badge.Value = -1; // no number: InfoBadge draws a dot
        _badge.Width = _badge.Height = 8;
        _badge.Background = Theme.B(colour ?? Theme.Current.Accent);
        Place(words is not null, new Thickness(0, 6, 10, 0), new Thickness(0, 3, 2, 0)); // at the icon's top-right corner
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_button, words is null ? _name : $"{_name}, {words}");
        Hint(_button, words ?? "");
    }
}
