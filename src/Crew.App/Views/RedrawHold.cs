using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Crew.App.Views;

/// <summary>
/// A redraw that waits while a dropdown, menu or flyout is open in the window: a redraw takes away the element the
/// dropdown is anchored to, and that closes it after every pick. The latest waiting redraw runs once they've all
/// closed. A toast or a tooltip doesn't hold it.
/// </summary>
internal sealed class RedrawHold(UIElement anyInWindow)
{
    private static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(250);
    private Action? _waiting;
    private DispatcherTimer? _timer;

    /// <summary>True while a dropdown, menu or flyout is open in this window (not a toast or a tooltip).</summary>
    public static bool DropdownOpen(XamlRoot? root) =>
        root is not null && VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(p => p.Child is not ToolTip && !CrewToast.IsToast(p));

    /// <summary>True while a redraw is waiting for a dropdown to close.</summary>
    public bool Waiting => _waiting is not null;

    /// <summary>Runs <paramref name="redraw"/> now, or once every dropdown is closed (replacing one already waiting).</summary>
    public void Run(Action redraw)
    {
        if (!DropdownOpen(anyInWindow.XamlRoot)) { _waiting = null; redraw(); return; }
        _waiting = redraw;
        if (_timer is null)
        {
            _timer = new DispatcherTimer { Interval = LookEvery };
            _timer.Tick += (_, _) =>
            {
                if (DropdownOpen(anyInWindow.XamlRoot)) return;
                _timer.Stop();
                var run = _waiting;
                _waiting = null;
                run?.Invoke();
            };
        }
        _timer.Start();
    }

    /// <summary>A redraw ran some other way: the waiting one isn't needed.</summary>
    public void Drop() => _waiting = null;
}
